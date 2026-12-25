using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

// Generalized source-bound N29 item entries. These are preselected room
// rewards consumed by the existing C43 pickup transaction, not monster drops
// or additional C39 death rewards. Keep the old 4000 box owner unchanged.
public static class LocalNativeSpecialObjectDrops
{
    public const string Policy="NativeSpecialMapMaterials/v1";
    public const string Prefix="native-special:";
    public static bool Enabled(LocalDungeonDefinition? definition)
        =>definition is {NativeSpecialObjectMaterials:true,DisableDrops:false,UsesOrdinaryMonsterDrops:true,UsesOrdinaryRewards:true}
            &&!definition.LostLandItemTables.IsDefaultOrEmpty
            &&definition.LostLandDropHash is {Length:64} hash&&hash.All(Uri.IsHexDigit);
    public static bool IsDrop(LocalDungeonGroundDrop drop)=>drop.DeathKey.StartsWith(Prefix,StringComparison.Ordinal);
    public static bool Owns(LocalDungeonState run,LocalDungeonRoom room,uint code)
        =>Enabled(run.Definition)&&LocalLostLandObjectDrops.Owns(room,code);

    // Reserved unavailable actor 65535 identifies generic PO rewards,
    // whose full native template ID may exceed the actor field width.
    // Every possible roll has a stable slot even when the draw misses or an
    // item template is not locally supported; visit/kill/pickup order is irrelevant.
    internal static uint Key(LocalDungeonDefinition definition,LocalDungeonRoom room,LocalLostLandObjectDrop plan,int cursor)
    {
        int offset=0;
        foreach(var r in definition.Rooms.Prepend(definition.Start).DistinctBy(r=>(r.X,r.Y)).OrderBy(r=>r.X).ThenBy(r=>r.Y))
            foreach(var p in r.LostLandObjectDrops.OrderBy(p=>p.ObjectIndex))
            {
                if(r.X==room.X&&r.Y==room.Y&&r.MapId==room.MapId&&p.ObjectIndex==plan.ObjectIndex&&p.Code==plan.Code)
                {
                    if(cursor<0||cursor>=p.TableIndexes.Length||offset+cursor>=65534)
                        throw new InvalidDataException("Native special material key exceeds its reserved range");
                    return ((uint)ushort.MaxValue<<16)|(uint)(offset+cursor+1);
                }
                offset=checked(offset+p.TableIndexes.Length);
            }
        throw new InvalidDataException("Native special material lacks its admitted object placement");
    }

    internal static int Chance(LocalDungeonState run,LocalDungeonRoom room,int ordinal,int cursor,int span)
    {
        // Distinguish map and resource identities even when ordinal and code are reused.
        string identity=FormattableString.Invariant($"{Policy}|{run.RunId:D}|{run.Seed}|{room.MapId}|{room.X}|{room.Y}|{ordinal}|{cursor}|{run.Definition!.LostLandDropHash}");
        return (int)(BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))%(uint)span);
    }

    internal static uint SelectItem(LocalDungeonState run,LocalDungeonRoom room,LocalLostLandObjectDrop plan,int cursor)
    {
        var table=run.Definition!.LostLandItemTables.SingleOrDefault(t=>t.Index==plan.TableIndexes[cursor]);
        if(table is null||table.Rows.IsDefaultOrEmpty) return 0;
        int roll=Chance(run,room,plan.ObjectIndex,cursor,Math.Max(10000,table.Rows.Sum(row=>row.Weight)));
        foreach(var row in table.Rows)
        {
            if(roll<row.Weight)return row.ItemId;
            roll-=row.Weight;
        }
        return 0;
    }

    private static string DeathKey(LocalLostLandObjectDrop plan,int cursor)
        =>FormattableString.Invariant($"{Prefix}{plan.ObjectIndex}:{cursor}:{plan.Code}");

    public static byte ObjectIndex(LocalDungeonGroundDrop drop)
    {
        var tail=drop.DeathKey.AsSpan(Prefix.Length);
        int split=tail.IndexOf(':');
        if(split<=0)throw new InvalidDataException("Native special material lacks its object ordinal");
        return byte.Parse(tail[..split],CultureInfo.InvariantCulture);
    }

    public static LocalDungeonState SealRoom(LocalDungeonState run,LocalDungeonRoom room,ushort owner,Func<uint,LocalItemTemplate?>? items)
    {
        if(!Enabled(run.Definition)||items is null||run.RunId==Guid.Empty||owner!=run.CharacterId
            ||owner is 0 or ushort.MaxValue||run.InCinematicLayer
            ||run.PartyMemberCount>1&&!LocalOperationHopeAdmission.IsSharedCombatRun(run)
            ||run.LostLandBoxesPlanned.Contains((room.X,room.Y)))return run;
        if(!run.Definition!.Rooms.Prepend(run.Definition.Start).Any(r=>r.X==room.X&&r.Y==room.Y&&r.MapId==room.MapId
            &&r.LostLandObjectDrops.SequenceEqual(room.LostLandObjectDrops)))
            throw new InvalidDataException("Native special material room differs from its admitted map source");
        var ground=run.GroundDrops;int slot=run.NextGroundSlot;
        foreach(var plan in room.LostLandObjectDrops.OrderBy(p=>p.ObjectIndex))
        {
            for(int cursor=0;cursor<plan.TableIndexes.Length;cursor++)
            {
                uint selected=SelectItem(run,room,plan,cursor);
                if(selected==0)continue;
                LocalItemTemplate? template;
                try{template=items(selected);}
                catch(InvalidDataException){continue;}
                if(template is not {Kind:LocalItemKind.Stackable}||!LocalItemRules.ValidTemplate(template)
                    ||template.TemplateId!=selected)continue;
                uint key=Key(run.Definition,room,plan,cursor);
                if(slot is <=0 or >=ushort.MaxValue||ground.ContainsKey(key))
                    throw new InvalidDataException("Native special material ground identity collision or capacity");
                var reward=new LocalDungeonDropReward(0,template){StackCount=1};
                try{LocalDungeonDropRules.ValidateReward(reward);}
                catch(InvalidDataException){continue;}
                ground=ground.Add(key,new LocalDungeonGroundDrop(key,room.X,room.Y,ushort.MaxValue,owner,
                    DeathKey(plan,cursor),reward){SceneSlot=(ushort)slot++});
            }
        }
        return run with {GroundDrops=ground,NextGroundSlot=slot,
            LostLandBoxesPlanned=run.LostLandBoxesPlanned.Add((room.X,room.Y))};
    }

    // Validate the exact admitted placement and deterministic selected item.
    // Called both for currently published rewards and after checkpoint/receipt
    // recovery, never accepts a draw just because it exists in a pool.
    public static void ValidatePublished(LocalDungeonState run,LocalDungeonRoom room,LocalDungeonGroundDrop drop)
    {
        if(!Enabled(run.Definition)||!IsDrop(drop)||!run.LostLandBoxesPlanned.Contains((room.X,room.Y))
            ||drop.MonsterActor!=ushort.MaxValue||(drop.ObjectKey>>16)!=ushort.MaxValue
            ||drop.OwnerActorKey!=run.CharacterId||drop.RoomX!=room.X||drop.RoomY!=room.Y
            ||drop.SceneSlot==0||drop.SceneSlot>=run.NextGroundSlot
            ||drop.Reward?.Template is not {Kind:LocalItemKind.Stackable} template||!LocalItemRules.ValidTemplate(template)
            ||drop.Reward!=new LocalDungeonDropReward(0,template){StackCount=1})
            throw new InvalidDataException("Native special material does not match its frozen room reward");
        LocalDungeonDropRules.ValidateReward(drop.Reward);
        foreach(var plan in room.LostLandObjectDrops)
            for(int cursor=0;cursor<plan.TableIndexes.Length;cursor++)
                if(drop.DeathKey==DeathKey(plan,cursor)&&drop.ObjectKey==Key(run.Definition!,room,plan,cursor)
                    &&SelectItem(run,room,plan,cursor)==template.TemplateId)return;
        throw new InvalidDataException("Native special material lacks its exact frozen draw");
    }

    internal static LocalDungeonGroundDrop? ReadClaimed(LocalDungeonState run,LocalDungeonRoom room,uint objectKey,LocalRewardReceipt receipt)
    {
        if(!Enabled(run.Definition)||(objectKey>>16)!=ushort.MaxValue)return null;
        LocalDungeonGroundDrop? drop;
        try{drop=JsonSerializer.Deserialize<LocalDungeonPickupReceiptResult>(receipt.Result)?.Drop;}
        catch(JsonException error){throw new InvalidDataException("Native special material receipt is malformed",error);}
        if(drop is null||!IsDrop(drop))return null;
        if(drop.ObjectKey!=objectKey)throw new InvalidDataException("Native special material receipt identity differs");
        ValidatePublished(run,room,drop);
        return drop;
    }
}

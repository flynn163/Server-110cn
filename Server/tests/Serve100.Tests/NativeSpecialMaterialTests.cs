using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Globalization;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class NativeSpecialMaterialTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native special material tables scope maze/consensus, zero rows and conditional objects",Grammar);
        yield return("Native special materials reserve object-slot identity across rooms and shared owners, no reroll",Frozen);
        string? pvf=Environment.GetEnvironmentVariable("DNF110_PVF_PATH"),profile=Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if(File.Exists(pvf)&&File.Exists(profile))yield return("Native special material real power station 40 maps, 44 stones, chips, crystals and time stone",()=>Real(pvf!,profile!));
        // Optional locally generated resource-only snapshot from an older parser.
        string? old=Environment.GetEnvironmentVariable("DNF110_PREPARED_CACHE_PATH");
        if(File.Exists(pvf)&&File.Exists(profile)&&File.Exists(old))
            yield return("Native special material old prepared cache migration restores ordinary N29",()=>WarmProduction(pvf!,profile!,old!));
    }
    internal static readonly LocalItemTemplate Stone=new(3341,LocalItemKind.Stackable,121,176,ushort.MaxValue,100,0,1,ushort.MaxValue,new('A',64));
    private static Task Grammar()
    {
        string Table(string row)=>"[special passive object item]\n"+row+"\n[/special passive object item]\n";
        string a=Table("0 -1 1 3341 1500 1 -1 0 2 15 0");
        string b=Table("0 -1 1 3341 1500 3 -1 1 3339 3000");
        string d="[maze info]\n"+a+"[maze info]\n"+b;
        Check.Equal(1500,LocalDungeonCatalog.NativeSpecialMaterialTables(d,"").Single(t=>t.Index==0).Rows[0].Weight);
        Check.True(!LocalDungeonCatalog.NativeSpecialMaterialTables(d,a).Any(t=>t.Index==1));
        var other=Table("0 -1 1 3341 10000");
        var ambiguous=d+"[maze info]\n"+other;
        Check.True(!LocalDungeonCatalog.NativeSpecialMaterialTables(ambiguous,"").Any(t=>t.Index==0));
        Check.Equal(1500,LocalDungeonCatalog.NativeSpecialMaterialTables(ambiguous,a).Single(t=>t.Index==0).Rows[0].Weight);
        Check.Equal(12000,LocalDungeonCatalog.NativeSpecialMaterialTables(Table("0 -1 2 3341 8000 3339 4000"),"").Single().Rows.Sum(row=>row.Weight));
        string map="[special passive object]\n10673 0 0 0 1 `[trap]` 0 1 -1 -1 -1 "+
            "10673 0 0 0 1 `[item]` 0 1 -1 -1 -1 "+
            "10674 0 0 0 1 `[item]` 0 1 0 -1 -1 "+
            "10673 0 0 0 1 `[item]` 0 1 -1 -1 -1\n[/special passive object]";
        var room=new LocalDungeonRoom(0,0,42001,[]);
        var attached=LocalDungeonCatalog.AttachNativeSpecialMaterials(room,map,LocalDungeonCatalog.NativeSpecialMaterialTables(d,a));
        Check.True(attached.LostLandObjectDrops.Select(p=>p.ObjectIndex).SequenceEqual([1,3]));
        Check.True(attached.PassiveObjectCodes.IsEmpty);
        return Task.CompletedTask;
    }

    internal static LocalDungeonDefinition FixtureDefinition()
    {
        var a=new LocalDungeonRoom(0,0,42002,[])
            {LostLandObjectDrops=Enumerable.Range(0,20).Select(i=>new LocalLostLandObjectDrop(10673,[0],i)).ToImmutableArray()};
        var b=new LocalDungeonRoom(1,0,42003,[])
            {LostLandObjectDrops=[new(10673,[0],5),new(10674,[0],6)]};
        return new(104,75,0,1,0,a){Rooms=[a,b],NativeSpecialObjectMaterials=true,
            LostLandItemTables=[new(0,[new(3341,10000)])],LostLandDropHash=new('B',64),ResourceHash=new('C',64)};
    }

    private static Task Frozen()
    {
        var d=FixtureDefinition();var a=d.Start;var b=d.Rooms[1];
        var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,15,[104U],d)
            {Room=a,RunId=Guid.NewGuid(),ActorFirst=402,Seed=123};
        LocalDungeonState Seal(LocalDungeonState s,LocalDungeonRoom room)
            =>LocalNativeSpecialObjectDrops.SealRoom(s with {Room=room},room,s.CharacterId,id=>id==3341?Stone:null);
        var left=Seal(run,a);var both=Seal(left,b);var reverse=Seal(Seal(run,b),a);
        Check.Equal(20,left.GroundDrops.Count);Check.Equal(22,both.GroundDrops.Count);
        Check.True(both.GroundDrops.Keys.ToHashSet().SetEquals(reverse.GroundDrops.Keys));
        Check.True(both.GroundDrops.Keys.All(k=>(k>>16)==65535&&(k&65535)>0));
        Check.Equal(22,both.GroundDrops.Values.Select(x=>x.SceneSlot).Distinct().Count());
        foreach(var drop in both.GroundDrops.Values)
            LocalNativeSpecialObjectDrops.ValidatePublished(both,drop.RoomX==a.X?a:b,drop);
        var invalid=Stone with {CashPackage=true};
        Check.Equal(0,LocalNativeSpecialObjectDrops.SealRoom(run,a,1,id=>invalid).GroundDrops.Count);
        var one=left.GroundDrops.Values.First();
        Check.Throws<InvalidDataException>(()=>LocalNativeSpecialObjectDrops.ValidatePublished(left,a,one with {Reward=one.Reward with {Template=invalid}}));
        Check.Throws<InvalidDataException>(()=>LocalNativeSpecialObjectDrops.ValidatePublished(left,a,one with {Reward=one.Reward with {Template=Stone with {TemplateId=9000}}}));
        Check.Throws<InvalidDataException>(()=>LocalNativeSpecialObjectDrops.ValidatePublished(left,b,one));
        Check.Throws<InvalidDataException>(()=>LocalNativeSpecialObjectDrops.ValidatePublished(left,a,one with {OwnerActorKey=2}));
        var cleared=both with {GroundDrops=both.GroundDrops.Remove(one.ObjectKey)};
        Check.Equal(21,Seal(cleared,a).GroundDrops.Count);
        var wire=Client110DungeonModule.BuildRoomWireRun(left,true);
        Check.Equal(20,wire.ExtraItems.Count);
        Check.Equal(20,wire.ExtraItems.Select(x=>x.ObjectIndex).Distinct().Count());
        var packet=Client110DungeonPackets.RoomStateN29(wire);
        Check.True(packet.Length>300);
        var party=run with {SharedPartyGeneration=Guid.NewGuid(),PartyMemberCount=2,PartyCombatMembers=[1,2],PartyCombatSlots=[0,1]};
        Check.True(LocalOperationHopeAdmission.IsSharedCombatRun(party),"fixture shared ordinary run not admitted");
        var leader=Seal(party,a);var follower=Seal(party with {CharacterId=2},a);
        Check.Equal(20,leader.GroundDrops.Count);Check.Equal(20,follower.GroundDrops.Count);
        Check.True(leader.GroundDrops.Values.All(d=>d.OwnerActorKey==1)&&follower.GroundDrops.Values.All(d=>d.OwnerActorKey==2));
        Check.Throws<InvalidDataException>(()=>LocalNativeSpecialObjectDrops.ValidatePublished(follower,a,leader.GroundDrops.Values.First()));
        return Task.CompletedTask;
    }

    private static Task WarmProduction(string pvf,string profile,string oldSnapshot)
    {
        var cache=Path.Combine(Program.Work,"native-material-production-warm-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cache);
        string copy=Path.Combine(cache,"pvf-prepared-v1.bin");
        File.Copy(oldSnapshot,copy);
        string oldIdentity,oldKey="";
        // The fixture must truly contain the pre-fix graph, not a new/empty cache.
        using(var f=new BinaryReader(File.OpenRead(copy),Encoding.UTF8))
        {
            Check.Equal("S9A1PREP2",Encoding.UTF8.GetString(f.ReadBytes(9)));
            oldIdentity=Encoding.UTF8.GetString(f.ReadBytes(f.ReadInt32()));int count=f.ReadInt32();
            for(int i=0;i<count;i++)
            {
                string key=Encoding.UTF8.GetString(f.ReadBytes(f.ReadInt32()));int size=f.ReadInt32();
                if(!key.StartsWith("mainline-dungeon-catalog\0",StringComparison.Ordinal)){f.BaseStream.Seek(size,SeekOrigin.Current);continue;}
                using var json=JsonDocument.Parse(f.ReadBytes(size),new JsonDocumentOptions{MaxDepth=128});
                var row=json.RootElement.GetProperty("Value").GetProperty("Definitions").EnumerateArray().FirstOrDefault(d=>d.GetProperty("Id").GetUInt32()==104&&d.GetProperty("MazeIndex").GetInt32()==0);
                if(row.ValueKind!=JsonValueKind.Object)continue;
                if(row.TryGetProperty("NativeSpecialObjectMaterials",out var active)&&active.GetBoolean())continue;
                Check.True(row.GetProperty("Rooms").EnumerateArray().All(r=>r.GetProperty("LostLandObjectDrops").GetArrayLength()==0));
                oldKey=key[(key.IndexOf('\0')+1)..];break;
            }
        }
        Check.True(oldKey.Length==64,"Missing pre-fix 104 warm graph");
        string sha;using(var f=File.OpenRead(pvf))sha=Convert.ToHexString(SHA256.HashData(f));
        var culture=CultureInfo.CurrentCulture;
        try
        {
            // Production resource identity includes the process culture. Do not
            // accidentally turn a warm-cache test into a global identity miss.
            PvfResourceProvider Open()=>new(pvf,profile,cache,sha,budgetPolicy:ResourceBudgetPolicy.Client110);
            bool matched=false;
            foreach(var name in new[]{culture.Name,"","zh-CN","en-US"}.Distinct())
            {
                CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo(name);
                using var candidate=Open();
                if(candidate.PreparedIdentity==oldIdentity){matched=true;break;}
            }
            Check.True(matched,"Prepared cache identity differs from actual source/culture");
            string CheckCatalog(PvfResourceProvider resources)
            {
                // Prove the old exact entry is still a real hit, then exercise
                // the production owner catalog (not direct ParseDefinition).
                using var stale=resources.Cached<JsonDocument>("mainline-dungeon-catalog",oldKey,()=>throw new InvalidDataException("Old prepared entry did not hit"));
                var quests=new LocalQuestCatalog(resources);quests.Prepare();
                var items=new LocalPvfItemTemplates(resources);
                var catalog=new LocalDungeonCatalog(resources,quests,itemTemplates:items);
                var definition=catalog.PreparedDefinitions().Single(d=>d.Id==104&&d.MazeIndex==0);
                Check.True(definition.NativeSpecialObjectMaterials,"Production mainline 104 still inherited stale cache");
                Check.Equal(44,definition.Rooms.Sum(r=>r.LostLandObjectDrops.Length));
                Check.True(definition.Rooms.Single(r=>r.MapId==42002).LostLandObjectDrops.Length>0);
                int total=0;
                // Deterministic artificial runs against the actual native map data.
                // No client save, private configuration or played-run ID is needed.
                for(int i=1;i<=64;i++)
                {
                    var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,19,[104U],definition)
                        {RunId=new Guid(i,1,1,new byte[8]),ActorFirst=402,Seed=(uint)i,Room=definition.Start};
                    foreach(var room in definition.Rooms)
                    {
                        run=LocalNativeSpecialObjectDrops.SealRoom(run with {Room=room},room,1,items.Get);
                        var wire=Client110DungeonModule.BuildRoomWireRun(run,true);
                        Check.True(wire.ExtraItems.All(item=>item.ItemId==3341));
                        Check.True(Client110DungeonPackets.RoomStateN29(wire).Length>0);
                        total+=wire.ExtraItems.Count;
                    }
                }
                Check.True(total>0,"Warm resource graph lost all native N29 rewards");
                Console.WriteLine($"Native warm 104 material rolls={64*44}, N29 items={total}, cache hits={resources.PreparationCacheInfo.Hits}, misses={resources.PreparationCacheInfo.Misses}");
                return definition.ResourceHash;
            }
            string hash;
            using(var upgraded=Open()){hash=CheckCatalog(upgraded);Check.True(upgraded.PreparationCacheInfo.Misses>0);upgraded.FlushPreparationCache();}
            using(var reopened=Open()){Check.Equal(hash,CheckCatalog(reopened));Check.Equal(0L,reopened.PreparationCacheInfo.Misses);}
        }
        finally{CultureInfo.CurrentCulture=culture;}
        return Task.CompletedTask;
    }

    private static Task Real(string pvf,string profile)
    {
        string cache=Path.Combine(Program.Work,"native-special-material-"+Guid.NewGuid().ToString("N"));
        using var file=File.OpenRead(pvf);string sourceHash=Convert.ToHexString(SHA256.HashData(file));
        using var provider=new PvfResourceProvider(pvf,profile,cache,sourceHash,budgetPolicy:ResourceBudgetPolicy.Client110);
        int limit=provider.BudgetPolicy.MaxScriptBytes;
        var ds=provider.ReadIndex("dungeon",limit).Entries;
        var maps=provider.ReadIndex("map",limit).Entries;
        var mons=provider.ReadIndex("monster",limit).Entries;
        var aics=provider.ReadIndex("aicharacter",limit).Entries;
        var items=new LocalPvfItemTemplates(provider);
        foreach(uint id in new uint[]{3341,3333,10099829,10158700})
            Check.True(items.Get(id) is {Kind:LocalItemKind.Stackable},"Missing real material "+id);
        LocalDungeonDefinition Read(uint id)
            =>LocalDungeonCatalog.ParseDefinition(id,provider.ReadText(ds[id],limit),
                m=>provider.ReadDungeonMapText(maps[m],limit),m=>mons.ContainsKey(m),
                mainline:true,knownAic:m=>aics.ContainsKey(m),optionalRank:true,isClient110:true)
                ??throw new InvalidDataException("Missing real dungeon "+id);
        foreach(var (id,count) in new (uint,int)[]{(101,5),(102,23),(103,23),(104,44)})
        {
            var d=Read(id);
            Check.True(d.NativeSpecialObjectMaterials,"No special materials in actual dungeon "+id);
            Check.Equal(count,d.Rooms.Sum(r=>r.LostLandObjectDrops.Length));
            Check.True(d.LostLandItemTables.Any(t=>t.Index==0&&t.Rows.Any(r=>r.ItemId==3341&&r.Weight==1500)));
            Console.WriteLine($"ACTUAL special material dungeon={id} rooms={d.Rooms.Length} placements={count}");
            if(id!=104)continue;
            int total=0;const int runs=512;
            for(int i=1;i<=runs;i++)
            {
                var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,15,[id],d)
                    {RunId=new Guid(i,1,1,new byte[8]),ActorFirst=402,Seed=(uint)i,Room=d.Start};
                foreach(var room in d.Rooms)run=LocalNativeSpecialObjectDrops.SealRoom(run with {Room=room},room,1,items.Get);
                total+=run.GroundDrops.Values.Count(drop=>drop.Reward.Template?.TemplateId==3341);
                Check.True(run.GroundDrops.Values.All(drop=>drop.Reward.Template?.TemplateId==3341));
            }
            double p=(double)total/(runs*44);
            Console.WriteLine($"ACTUAL 104 independent stone draws={runs*44} hits={total} p={p:P2}");
            Check.True(p is >0.13 and <0.17);
        }
        foreach(var (id,item) in new (uint,uint)[]{(70,3333),(190,10099829),(311,10158700)})
        {
            var d=Read(id);
            Check.True(d.NativeSpecialObjectMaterials,$"No native material table placements in {id}");
            Check.True(d.LostLandItemTables.SelectMany(t=>t.Rows).Any(r=>r.ItemId==item),$"Expected {item} in {id}");
            Console.WriteLine($"ACTUAL special material dungeon={id} material={item} placements={d.Rooms.Sum(r=>r.LostLandObjectDrops.Length)}");
        }
        return Task.CompletedTask;
    }
}

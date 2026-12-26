using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class DungeonDropIntegrationTests
{
    private sealed class WorldPrefix(LocalItemTemplate template):ILocalDungeonDropCatalog
    {
        public string Hash=>new('C',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
            =>[new(0,template){StackCount=1,PvfDungeonReward=true}];
    }
    private static async Task CompleteWorldTcp()
    {
        foreach(var (first,last,templateId,type,targets) in new (ushort,ushort,uint,string,string)[]{
            (65,120,2600065,"recipe", ""),(121,176,3053,"material", ""),
            (289,360,2550116,"avatar emblem","`[A socket]` `[B socket]` `[C socket]` `[D socket]`")})
        {
            string source=$"[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade delete]`\n[stack limit]\n100\n[stackable type]\n`[{type}]` {(type=="material"?8:0)}\n";
            if(targets.Length!=0)source+="[avatar emblem target type]\n"+targets+"\n[/avatar emblem target type]\n";
            var template=LocalPvfGiftItemTemplates.Parse(templateId,false,source,new('A',64),monsterTemplateSource:true);
            Check.Equal(first,template.FirstBagSlot);Check.Equal(last,template.LastBagSlot);
            var definition=SealDungeon(new LocalDungeonMonster(101,31,0)) with {UsesOrdinaryRewards=true};
            var world=LocalAwakeningMaterialDropCatalog.Parse($"[world drop]\n31 0 {templateId} 100000 -1\n[/world drop]",
                [SealTemplate(3051),SealTemplate(3052),template],[definition]);
            await using var f=await Fixture.Create(materials:world,definition:definition,dropCatalog:new WorldPrefix(template));
            ushort id=await SeedSealInventory(f,LocalGiftBoxRules.Grant(template,2,DateTimeOffset.UnixEpoch));
            using var socket=await f.Open();await LocalEntryTests.List(socket);await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
            var original=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==templateId);Guid uid=original.InstanceId;
            long revision=f.Character.Revision;await SealFailure(f,true);
            await LocalEntryTests.Send(socket,39,Death(402,id),20);
            Check.Bytes([0,0x92,1],(await LocalEntryTests.ReadExpected(socket,1,39,20)).Body);await Barrier(socket,21);
            Check.Equal(revision,f.Character.Revision);Check.True(f.Run.GroundDrops.IsEmpty&&f.Run.DeadActors.IsEmpty);await SealFailure(f,false);
            byte[] notice=await Kill(socket,Death(402,id),22,10);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(notice.AsSpan(2)));
            for(int row=0;row<2;row++)
            {
                Check.Equal(0x01920001U+(uint)row,BinaryPrimitives.ReadUInt32LittleEndian(notice.AsSpan(4+127*row)));
                Check.Bytes(Core((ushort)(row+1),templateId,1,0),notice.AsSpan(8+127*row,119).ToArray());
            }
            var drop=f.Run.GroundDrops[0x01920002];var receipt=f.Assets.Receipts[drop.DeathKey];
            var frozen=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!;
            var proof=frozen.MaterialPolicy??throw new InvalidDataException("Missing world source proof");
            Check.Equal(LocalAwakeningMaterialDropRules.Policy,proof.Policy);
            Check.Equal(1,proof.FirstDrop);Check.Equal(1,proof.Count);
            Check.Equal(2,LocalDungeonCombatRules.ReadCommittedDeath(f.Account,f.Assets,f.Run,f.Run.Room!,402).Drops.Length);
            var invalid=f.Assets with {Receipts=f.Assets.Receipts.SetItem(drop.DeathKey,receipt with {Result=JsonSerializer.Serialize(frozen with
                {MaterialPolicy=proof with {Policy="AwakeningSeals/v3;user-authorized-A21-port;independent-plus-world"}})})};
            Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedDeath(f.Account,invalid,f.Run,f.Run.Room!,402));
            await SealFailure(f,true);revision=f.Character.Revision;
            await LocalEntryTests.Send(socket,43,ItemPickup,24);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,24)).Body);await Barrier(socket,25);
            Check.Equal(revision,f.Character.Revision);Check.Equal(2U,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==templateId).Count);await SealFailure(f,false);
            var picked=await PickupSeal(socket,ItemPickup,26,id,original.Slot,templateId,3,noticeSlot:first);
            revision=f.Character.Revision;var replay=await PickupSeal(socket,ItemPickup,28,id,original.Slot,templateId,3,replay:true,noticeSlot:first);
            Check.Bytes(picked.Update[3..156],replay.Update[3..]);Check.Equal(0,picked.Bag.Length);Check.Equal(revision,f.Character.Revision);
            byte[] second=ItemPickup.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(second,0x01920002);
            await PickupSeal(socket,second,30,id,original.Slot,templateId,4,noticeSlot:first);
            var stored=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==templateId);
            Check.Equal(uid,stored.InstanceId);Check.Equal(4U,stored.Count);Check.Equal(template,stored.Template);Check.True(f.Run.GroundDrops.IsEmpty);
            revision=f.Character.Revision;await LocalEntryTests.Send(socket,39,Death(402,id),32);
            Check.Bytes(Convert.FromHexString("920100000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,32)).Body);await Barrier(socket,33);
            Check.Equal(revision,f.Character.Revision);
            socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
            using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,50);
            var cold=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==templateId);
            Check.True(LocalItemRules.Same(stored,cold));
        }
    }
}

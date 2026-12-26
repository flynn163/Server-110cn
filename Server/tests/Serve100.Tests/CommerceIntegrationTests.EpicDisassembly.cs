using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private sealed class DisassemblyPieces:ILocalEpicPieceCatalog
    {
        public const uint Piece=10300000;
        private static readonly LocalEpicPieceEntry Entry=new(20,Piece,65,1,ImmutableDictionary<uint,uint>.Empty.Add(Piece,1000));
        public LocalEpicPieceEntry? ByEquipment(uint equipment)=>equipment==20?Entry:null;
        public LocalEpicPieceEntry? ByPiece(uint piece)=>piece==Piece?Entry:null;
        public (int Minimum,int Maximum) DisassemblyRange=>(90,110);
    }
    private static Task ActualNativeEpicPieceCatalog()
    {
        using var pvf=new PvfResourceProvider(Environment.GetEnvironmentVariable("DNF110_PVF_PATH")!,Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")!,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalEpicPieceCatalog(pvf);catalog.Prepare();
        Check.Equal(1388,catalog.Count);Check.Equal((90,110),catalog.DisassemblyRange);
        Check.Equal(catalog.Count,catalog.EquipmentReadyCount); Console.WriteLine($"Native epic equipment ready {catalog.EquipmentReadyCount}/{catalog.Count}"); Check.True(catalog.EquipmentTemplate(450004) is not null);
        var stone=catalog.ByEquipment(450004)!;Check.Equal(10300000u,stone.PieceId);Check.Equal(65,stone.MinimumLevel);Check.Equal(30u,stone.CreationWeight);
        Check.Equal(1000u,stone.Recipe[10300000]);Check.Equal(12u,stone.Recipe[10099775]);Check.Equal(12u,stone.Recipe[10158124]);
        Check.Equal(stone,catalog.ByPiece(10300000));Check.Equal(10300519u,catalog.ByEquipment(101000320)!.PieceId);
        Check.Equal(490013739u,catalog.ByEquipment(400340232)!.PieceId);
        Check.True(catalog.ByEquipment(0) is null&&catalog.ByEquipment(3037) is null);
        return Task.CompletedTask;
    }
    private static Task EpicLedgerRules()
    {
        var cat=new DisassemblyPieces();var empty=new LocalAssetsSnapshot(Guid.Empty,0,0,0,[]);
        var before=empty with{EpicPieces=ImmutableDictionary<uint,int>.Empty.Add(10309999,55)};
        var added=LocalEpicBookRules.Apply(before,new Dictionary<uint,int>{{DisassemblyPieces.Piece,100}},cat);
        Check.Equal(100,added.EpicPieces[DisassemblyPieces.Piece]);Check.Equal(55,added.EpicPieces[10309999]);
        Check.True(LocalEpicBookRules.Same(before,LocalEpicBookRules.Apply(added,new Dictionary<uint,int>{{DisassemblyPieces.Piece,-100}},cat)));
        Check.Throws<InvalidDataException>(()=>LocalEpicBookRules.Apply(added,new Dictionary<uint,int>{{DisassemblyPieces.Piece,-101}},cat));
        Check.Throws<InvalidDataException>(()=>LocalEpicBookRules.Apply(added,new Dictionary<uint,int>{{100,90}},cat));
        Check.Throws<InvalidDataException>(()=>LocalEpicBookRules.Apply(added,new Dictionary<uint,int>{{DisassemblyPieces.Piece,0}},cat));
        Check.Throws<OverflowException>(()=>LocalEpicBookRules.Apply(added,new Dictionary<uint,int>{{DisassemblyPieces.Piece,int.MaxValue}},cat));
        Check.Bytes([0,0,0,0,0],LocalEpicBookPackets.Snapshot(empty.EpicPieces));
        LocalEpicBookRules.RequireDisassemblyRewardCapacity(199,56);
        Check.Throws<InvalidDataException>(()=>LocalEpicBookRules.RequireDisassemblyRewardCapacity(200,56));
        return Task.CompletedTask;
    }
    private static async Task EpicDisassemblyStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var store=await path.OpenStoreAsync();var catalog=CommerceTests.FixtureCatalog(equipment:true);var pieces=new DisassemblyPieces();
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new Items(),new LocalEntryExecutor(store,new Characters()),epicPieces:pieces));
        await Enter(owner);
        Check.Equal(LocalCommerceStatus.Bought,(await Run(owner,new LocalNpcBuyCommand(59,20,0,1,2))).Result);
        var bought=await Run(owner,new LocalNpcBuyCommand(60,20,0,1,2));var before=bought.Assets!;
        Check.Equal(2,before.Weapons.Length);Check.True(before.EpicPieces.IsEmpty);
        Check.Throws<OverflowException>(()=>LocalEpicBookRules.Apply(before with {EpicPieces=ImmutableDictionary<uint,int>.Empty.Add(DisassemblyPieces.Piece,int.MaxValue)},new Dictionary<uint,int>{{DisassemblyPieces.Piece,90}},pieces));
        // An ordinary gameplay writer cannot change the book at all.
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var rejected=await store.PrepareGameplayChangeAsync(Account(owner),before,Account(owner).Selected!,before with {EpicPieces=ImmutableDictionary<uint,int>.Empty.Add(DisassemblyPieces.Piece,1)},default);});
        var command=new LocalDisassembleCommand(61,0,ushort.MaxValue,1,[9,10]);
        Sql(path,"CREATE TRIGGER refuse_epic_disassembly BEFORE INSERT ON foundation_state FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='epic disassembly rollback'");
        try
        {
            var refused=await Run(owner,command);Check.Equal(LocalCommerceStatus.PersistenceFailure,refused.Result);
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
        }
        finally {Sql(path,"DROP TRIGGER refuse_epic_disassembly");}
        var result=await Run(owner,command);Check.True(result.Result==LocalCommerceStatus.Disassembled,result.Reason??result.Status);
        var after=result.Assets!;Check.Equal(0,after.Weapons.Length);var count=after.EpicPieces[DisassemblyPieces.Piece];Check.True(count>=180&&count<=220);
        Check.Equal(count,result.EpicPieceGrants[DisassemblyPieces.Piece]);Check.Equal(before.AccountRevision+1,after.AccountRevision);
        Check.True(after.Items.All(x=>x.Template.TemplateId!=DisassemblyPieces.Piece));Check.True(result.Grants.Length>0);
        Check.Equal(LocalCommerceStatus.Replayed,(await Run(owner,command)).Result);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,new LocalDisassembleCommand(62,0,ushort.MaxValue,1,[9,10]))).Result);
        var restored=await (await path.OpenStoreAsync()).ReadAssetsAsync(Account(owner),default);Check.True(LocalItemRules.SameAssets(after,restored));
        var projection=LocalAssetsModule.GameplayPackets(restored).Single(x=>x.Opcode==1140);Check.Bytes(LocalEpicBookPackets.Snapshot(after.EpicPieces),projection.Body);
        var ack=LocalCommercePackets.Disassembled(0,ushort.MaxValue,command.Slots,result.Grants.Select(x=>(x.Slot,x.TemplateId,x.Granted)).Append((ushort.MaxValue,DisassemblyPieces.Piece,(uint)count)).ToArray());
        Check.Equal(ushort.MaxValue,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(ack.AsSpan(ack.Length-10)));
    }
}

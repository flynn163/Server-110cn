using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static string BeforeRentalCardJson(string json)
    {
        string legacy=json.Replace(",\"RentalWeapon\":false","",StringComparison.Ordinal);
        Check.True(legacy!=json);
        return legacy;
    }

    private static Task PaidCardHistoryRules()
    {
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,7,10,[]);
        var run=LocalDungeonState.Empty with {Owner=assets.Owner,Epoch=assets.Epoch,CharacterId=assets.CharacterId,RunId=Guid.NewGuid()};
        var result=new LocalDungeonSettlementReceiptResult(0,0,[],PaidCardReward:PaidPlan());
        var claim=LocalDungeonSettlementRules.PaidCardReceipt(run,result) with
        {
            Revision=10,Grants=[new(Guid.NewGuid(),811,0,9,1)]
        };
        bool Claimed(LocalRewardReceipt row)=>LocalDungeonSettlementRules.HasPaidCardClaim(
            assets with {Receipts=assets.Receipts.Add(row.Key,row)},run,result);
        Check.True(Claimed(claim));
        var old=claim with {Input=BeforeRentalCardJson(claim.Input)};
        Check.True(Claimed(old));
        string missing=old.Input.Replace(",\"CashPackage\":false","",StringComparison.Ordinal);
        Check.True(missing!=old.Input);
        Check.Throws<InvalidDataException>(()=>Claimed(old with {Input=missing}));
        Check.Throws<InvalidDataException>(()=>Claimed(old with {Input=old.Input+" "}));
        Check.Throws<InvalidDataException>(()=>Claimed(old with {Grants=[]}));
        var changed=LocalDungeonSettlementRules.PaidCardReceipt(run,result with {PaidCardReward=PaidPlan(21)});
        Check.Throws<InvalidDataException>(()=>Claimed(old with {Input=BeforeRentalCardJson(changed.Input)}));
        return Task.CompletedTask;
    }

    private static async Task PaidCardHistoryReplay()
    {
        var paid=new PaidRewards();
        await using var f=await PaidRewardFixture("paid-card-history",paid);
        Check.Equal(LocalDungeonSettlementStatus.PaidCard,(await Execute(f,Paid(),paidRewards:paid)).Result);
        var revision=f.Assets.Revision;
        var item=LocalItemRules.All(f.Assets).Single();
        var receipts=f.Assets.Receipts;
        var result=receipts[LocalDungeonSettlementRules.ResultKey(f.Run)];
        var claim=receipts[LocalDungeonSettlementRules.PaidCardKey(f.Run)];
        result=result with {Result=BeforeRentalCardJson(result.Result)};
        claim=claim with {Input=BeforeRentalCardJson(claim.Input)};
        await SaveReceipts(f,receipts.SetItem(result.Key,result).SetItem(claim.Key,claim));

        var cold=await f.ColdStoreAsync();
        f.Account=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await cold.ReadAssetsAsync(f.Account,default);
        var replacement=new PaidRewards(PaidPlan(500,500));
        var executor=new LocalDungeonSettlementExecutor(cold,cold,new FoundationExecutor(),null,replacement);
        foreach(var command in new SessionCommand[]{Play(),Paid()})
        {
            f.Settlement=null;
            var effect=await executor.ExecuteAsync(command,f.Context,default);
            Check.True(effect.Prepared is null);
            var outcome=(LocalDungeonSettlementOutcome)f.Apply(effect).Outcome!;
            Check.Equal(command is LocalDungeonPlayResultCommand?LocalDungeonSettlementStatus.ResultReplay:LocalDungeonSettlementStatus.PaidCard,outcome.Result);
            Check.True(f.Settlement!.PaidCardRevealed);
            Check.Equal(revision,f.Assets.Revision);
            Check.Equal(87L,f.Assets.Gold);
            Check.Equal(item.InstanceId,LocalItemRules.All(f.Assets).Single().InstanceId);
            Check.Equal(result.Result,f.Assets.Receipts[result.Key].Result);
            Check.Equal(claim.Input,f.Assets.Receipts[claim.Key].Input);
        }
        Check.Equal(0,replacement.Calls.Count);
    }
}

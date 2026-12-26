using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

// Called only after the commerce owner has checked town/run/recovery eligibility.
internal sealed class LocalNpcPurchaseExecutor(ILocalAssetsStore store,ILocalCommerceCatalog catalog,Func<DateTimeOffset>? clock)
{
    public async ValueTask<CommandEffect> ExecuteAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalNpcBuyCommand request,CommandContext context,Action preparing,CancellationToken token,LocalDungeonState? dungeon=null,
        LocalChallengeShopScene? challengeShop=null)
    {
        var now=clock?.Invoke()??DateTimeOffset.UtcNow;
        var source=new LocalNpcPurchaseProof(request,now,0){Dungeon=dungeon,ChallengeShop=challengeShop,TownScene=challengeShop is null?LocalChannelTownScene.CaptureTown(context,account):null};
        var offer=LocalNpcPurchaseRules.Resolve(account,source,catalog);
        var rule=offer.Purchase??throw new InvalidDataException("NPC purchase definition is absent");
        string input=JsonSerializer.Serialize(request);
        string scene=$"npc-purchase:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}:{source.TownScene?.TownIdentity}:{LocalCashPurchaseLimits.DayStart(now)}:{dungeon?.RunId}:{dungeon?.Room?.X}:{dungeon?.Room?.Y}";
        if(challengeShop is not null)scene+=$":{challengeShop.ReplayScene}";
        if(context.Snapshot.Get<LocalCommerceReplay>() is {} replay&&replay.Request==input&&replay.Scene==scene
            &&replay.Revision==before.Revision&&replay.AccountRevision==before.AccountRevision)
            return new("LocalCommerce",replay.Result with {Result=LocalCommerceStatus.Replayed,Account=account,Assets=before,Apply=true,Replay=replay});
        uint quality=rule.Product.Kind==LocalItemKind.Stackable?0:(uint)RandomNumberGenerator.GetInt32(1,999999999);
        var proof=source with {QualitySeed=quality};
        var plan=LocalNpcPurchaseRules.Plan(account,before,proof,catalog);
        preparing();
        var write=await store.PrepareNpcPurchaseAsync(account,before,plan.Character,plan.Assets,proof,catalog,token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,before,plan.Character,plan.Assets);
            var grants=LocalAssetMutations.Granted(before,write.ProposedAssets);
            if(grants.IsDefaultOrEmpty||grants.Any(g=>g.TemplateId!=request.Template)||grants.Sum(g=>(long)g.Granted)!=(offer.Equipment?1:request.Count))
                throw new InvalidDataException("NPC purchase materialized a different product or quantity");
            var buyer=challengeShop is null?source.TownScene?.TownCharacter(write.ProposedAccount)??write.ProposedAccount.Selected!:LocalChallengeShopRules.Buyer(write.ProposedAccount,challengeShop);
            var counts=Counts(catalog,buyer,write.ProposedAssets,request.Npc,now,dungeon);
            var result=new LocalCommerceOutcome(LocalCommerceStatus.Bought,write.ProposedAccount,write.ProposedAssets,grants,Apply:true)
                {ExchangeCounts=counts,
                    ValorTraceCounts=rule.AccountLimitProduct==LocalValorTraceTrade.MedalQuotaProduct
                        ? catalog.ValorTraceTrade?.Counts(write.ProposedAssets,now) : null,
                    RefreshCommonInventory=rule.Product.AccountCommonInventory||rule.Product.AccountMaterialInventory||rule.Payments.Any(p=>p.Template.AccountCommonInventory||p.Template.AccountMaterialInventory),
                    RefreshAccountCargo=LocalCommerceExecutor.AccountCargoChanged(before,write.ProposedAssets)};
            var nextReplay=new LocalCommerceReplay(input,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,result){Scene=scene};
            var success=new CommandEffect("LocalCommerce",result with {Replay=nextReplay});
            var failure=new CommandEffect("LocalCommerce",new LocalCommerceOutcome(LocalCommerceStatus.PersistenceFailure,account,before,Reason:"NPC purchase COMMIT failed or crossed its validity boundary")
                {NpcPurchaseStage=LocalNpcPurchaseStage.Commit});
            // Prevent a prepared debit from consuming a source or granting an item after its expiry.
            var plannedRows=LocalItemRules.All(plan.Assets).Where(r=>r.InstanceId!=Guid.Empty).ToDictionary(r=>r.InstanceId);
            var grantedIds=grants.Select(g=>g.InstanceId).ToHashSet();
            long? expiry=LocalItemRules.All(before).Where(r=>!plannedRows.TryGetValue(r.InstanceId,out var retained)||retained.Count<r.Count)
                .Concat(LocalItemRules.All(write.ProposedAssets).Where(r=>grantedIds.Contains(r.InstanceId)))
                .Select(LocalFixedExpirationPolicy.EffectiveDeadline)
                .Append(plan.QuotaDeadline)
                .Where(t=>t is not null).Min();
            return new("LocalCommerce",Prepared:new Prepared(write,success,failure,clock,plan.QuotaNotBefore,expiry));
        }
        catch{write.Dispose();throw;}
    }

    internal async ValueTask<CommandEffect?> TrySellValorTraceAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalSellCommand sale,CommandContext context,CancellationToken token)
    {
        var now = clock?.Invoke() ?? DateTimeOffset.UtcNow;
        var proof = new LocalValorTraceGoldProof(sale,now,LocalChannelTownScene.CaptureTown(context,account));
        string input = JsonSerializer.Serialize(sale);
        string scene = $"valor-trace-gold:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}:{proof.TownScene?.TownIdentity}:{LocalCashPurchaseLimits.WeekStart(now,LocalValorTraceTrade.WeeklyResetDay)}";
        // A full-stack sale has already removed the source item when an immediate retry arrives.
        if (context.Snapshot.Get<LocalCommerceReplay>() is { Result: { Result: LocalCommerceStatus.Sold, ValorTraceCounts: not null } } previous
            && previous.Request == input && previous.Scene == scene
            && previous.Revision == before.Revision && previous.AccountRevision == before.AccountRevision)
            return new("LocalCommerce",previous.Result with {Result=LocalCommerceStatus.Replayed,Account=account,Assets=before,Replay=previous});

        if (catalog.ValorTraceTrade?.IsGoldExchange(before,sale) != true) return null;
        var plan = LocalValorTraceTrade.PlanGold(account,before,proof,catalog);
        var write = await store.PrepareNpcPurchaseAsync(account,before,plan.Character,plan.Assets,proof,catalog,token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,before,plan.Character,plan.Assets);
            var result = new LocalCommerceOutcome(LocalCommerceStatus.Sold,write.ProposedAccount,write.ProposedAssets,[],Apply:true)
                { ValorTraceCounts=catalog.ValorTraceTrade!.Counts(write.ProposedAssets,now) };
            var replay = new LocalCommerceReplay(input,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,result){Scene=scene};
            var success = new CommandEffect("LocalCommerce",result with {Replay=replay});
            var failure = new CommandEffect("LocalCommerce",new LocalCommerceOutcome(LocalCommerceStatus.PersistenceFailure,account,before,
                Reason:"Valor trace gold exchange failed before durable commit"));
            return new("LocalCommerce",Prepared:new Prepared(write,success,failure,clock,plan.QuotaNotBefore,plan.QuotaDeadline));
        }
        catch { write.Dispose(); throw; }
    }

    internal async ValueTask<CommandEffect?> TrySellTradingSystemAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalSellCommand sale,CommandContext context,CancellationToken token)
    {
        var now = clock?.Invoke() ?? DateTimeOffset.UtcNow;
        var proof = new LocalTradingSystemSaleProof(sale,now,LocalChannelTownScene.CaptureTown(context,account));
        string input = JsonSerializer.Serialize(sale);
        string scene = $"trading-system-sale:{account.OwnerGuid:N}:{account.Epoch}:{account.Selected!.Id}:{account.Selected.Town}:{account.Selected.Area}:{proof.TownScene?.TownIdentity}:{LocalCashPurchaseLimits.DayStart(now)}";
        // A full-stack sale has already removed the source item when an immediate retry arrives.
        if (context.Snapshot.Get<LocalCommerceReplay>() is { Result: { Result: LocalCommerceStatus.Sold } } previous
            && previous.Request == input && previous.Scene == scene
            && previous.Revision == before.Revision && previous.AccountRevision == before.AccountRevision)
            return new("LocalCommerce",previous.Result with {Result=LocalCommerceStatus.Replayed,Account=account,Assets=before,Replay=previous});

        if (catalog.TradingSystemTrade?.IsGoldSale(before,sale) != true) return null;
        var plan = LocalTradingSystemTrade.PlanSale(account,before,proof,catalog);
        var write = await store.PrepareNpcPurchaseAsync(account,before,plan.Character,plan.Assets,proof,catalog,token);
        try
        {
            LocalPreparedGameplayProof.Validate(write,account,before,plan.Character,plan.Assets);
            // ban redeemitem：时空石收购不产生回购记录。
            var result = new LocalCommerceOutcome(LocalCommerceStatus.Sold,write.ProposedAccount,write.ProposedAssets,[],Apply:true);
            var replay = new LocalCommerceReplay(input,write.ProposedAssets.Revision,write.ProposedAssets.AccountRevision,result){Scene=scene};
            var success = new CommandEffect("LocalCommerce",result with {Replay=replay});
            var failure = new CommandEffect("LocalCommerce",new LocalCommerceOutcome(LocalCommerceStatus.PersistenceFailure,account,before,
                Reason:"Trading system sale failed before durable commit"));
            return new("LocalCommerce",Prepared:new Prepared(write,success,failure,clock,plan.QuotaNotBefore,plan.QuotaDeadline));
        }
        catch { write.Dispose(); throw; }
    }

    internal static ImmutableArray<LocalFateExchangeCount> Counts(ILocalCommerceCatalog catalog,LocalCharacter buyer,
        LocalAssetsSnapshot assets,uint npc,DateTimeOffset now,LocalDungeonState? dungeon=null)
    {
        var offers=dungeon is null?catalog.NpcPurchaseOffers(buyer,npc):catalog.DungeonPurchaseOffers(buyer,dungeon.Definition!,dungeon.Room!,npc);
        var result=LocalNpcPurchaseRules.Counts(buyer,assets,offers,now);
        if(npc==2&&catalog.SeriaExchange is not null)
        {
            catalog.RequireSale(buyer,2,15);
            result=result.Where(r=>r.Product!=LocalSeriaExchangeRules.Product).Append(new(LocalSeriaExchangeRules.Product,
                (int)Math.Min(1u,LocalSeriaExchangeRules.Purchased(assets,now)))).OrderBy(r=>r.Product).ToImmutableArray();
        }
        return result;
    }

    private sealed class Prepared(IPreparedLocalAssetsWrite write,CommandEffect success,CommandEffect failure,
        Func<DateTimeOffset>? clock,long? notBefore,long? expiry):IPreparedCommandEffect
    {
        private int _disposed;
        public CommandEffect Success=>success;
        public CommandEffect? Commit()
        {
            // The plan already intersects all source and product periods, including legacy weeks.
            long now=(clock?.Invoke()??DateTimeOffset.UtcNow).ToUnixTimeSeconds();
            if(notBefore is {} start&&now<start||expiry is {} end&&now>=end){Dispose();return failure;}
            try{write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return failure;}
        }
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)write.Dispose();}
    }
}

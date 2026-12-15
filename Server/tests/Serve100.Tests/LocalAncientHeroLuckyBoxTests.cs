using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using static Serve100.Tests.LocalGmGameTests;

namespace Serve100.Tests;

internal static class LocalAncientHeroLuckyBoxTests
{
    private static readonly LocalGameplayProfile ReadyProfile=new([],new(0,13,0,0,156,156,0,100,80),
        LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3156,1)},true);
    internal static LocalItemTemplate Template(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new string('D',64))
        {PvfGiftItem=true,WeaponQualification=LocalWeaponQualification.None};
    // Real 110CN PVF registers template 30 as a one-day contract, which activates on grant.
    internal const uint LimitedPrizeId=490799130;
    internal static readonly LocalAncientHeroLuckyBoxDefinition Definition=new(Template(490708135),new string('E',64),
        [new(1,100000),new(2,0),new(3,0),new(4,0)],
        Enumerable.Range(1,4).ToImmutableDictionary(i=>(byte)i,_=>ImmutableArray.Create(new LocalLuckyBoxWeight(1,99999),new(2,1),new(3,0),new(4,0))),
        Enumerable.Range(1,4).ToImmutableDictionary(i=>(byte)i,i=>ImmutableArray.Create(new LocalLuckyBoxReward(Template((uint)(20+i)),(uint)(i+1),100000,0))),
        Enumerable.Range(1,4).ToImmutableDictionary(i=>(byte)i,_=>10u),1000,2,[new(Template(LimitedPrizeId),5,1000,1)]);
    internal sealed class Catalog:ILocalAncientHeroLuckyBoxCatalog
    {public LocalAncientHeroLuckyBoxDefinition? FindLuckyBox(uint id)=>id==Definition.Source.TemplateId?Definition:null;}
    internal sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38&&area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Danjin batch exact debit stale preview capacity and immutable proof",Batch);
        if(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PRIVATE110_PVF")))
            yield return("Danjin batch real 110 PVF sources rewards names and limits",RealBatch);
        yield return("Lucky-box ten-open grade floor doubles only selected ordinary result with sequential gauge",Ten);
        yield return("Lucky-box frozen proof rejects changed rewards gauge source quantities and unrelated state",Proof);
        yield return("Danjin lucky-box activates contracts without temporary bag slots",DanjinContractsAtCapacity);
        yield return("Danjin ten-open reports six in the requested slot even when another stack holds more",DanjinInsufficientSource);
    }
    private sealed class DanjinCatalog(LocalAncientHeroLuckyBoxDefinition definition):ILocalAncientHeroLuckyBoxCatalog
    {
        public LocalAncientHeroLuckyBoxDefinition? FindLuckyBox(uint id)=>id==definition.Source.TemplateId?definition:null;
    }

    private const uint DanjinContractId=490799121,DanjinPrizeId=490799122;

    private static DanjinCatalog DanjinContractCatalog()
    {
        var contract=Template(DanjinContractId);
        LocalContractRegistry.Register(DanjinContractId,new(LocalPremiumRules.Conqueror,1));
        var definition=Definition with
        {
            IsClient110DanjinJar=true,MultiOpenMultiplier=1,
            Grades=ImmutableDictionary<byte,ImmutableArray<LocalLuckyBoxWeight>>.Empty
                .Add(1,[new(1,98100),new(2,1500),new(3,400)]),
            Types=[new(1,100000)],
            Rewards=Definition.Rewards.Remove(4).SetItem(1,[new(contract,1,100000,0)]),
            LimitedRewards=[new(Template(DanjinPrizeId),1,100000,0)]
        };
        return new DanjinCatalog(definition);
    }

    private static LocalAncientHeroLuckyBoxOpenCommand BatchCommand(LocalAssetsSnapshot assets,int count)
    {
        var row=assets.Items[0];
        return new(0,0,row.Slot,row.Template.TemplateId,0)
        {
            Batch=new(Guid.NewGuid(),count,assets.Owner,assets.Epoch,assets.CharacterId,
                assets.Revision,assets.AccountRevision,row.InstanceId,row.Count)
        };
    }

    private static Task Batch()
    {
        var (account,assets)=PlanningInputs();
        var now=DateTimeOffset.UtcNow;
        var towns=new Towns();
        var definition=DanjinContractCatalog().FindLuckyBox(Definition.Source.TemplateId)! with {Source=Template(490711263)};
        var catalog=new DanjinCatalog(definition);
        var jar=assets.Items.Single() with {Template=definition.Source,Count=1000};
        var before=assets with {Items=[jar]};
        var cmd=BatchCommand(before,1000);
        var plan=LocalAncientHeroLuckyBoxRules.Plan(account,before,cmd,catalog,towns,now,_=>0);
        Check.Equal(1000,plan.Results.Length);
        Check.Equal(1000u,plan.Debits.Single().Count);
        Check.Equal(0u,Count(plan.Assets,490711263));
        Check.Equal(1000u,Count(plan.Assets,DanjinPrizeId));
        Check.Equal(1000,plan.ContractGrant!.Contracts);
        Check.Throws<InvalidDataException>(()=>LocalAncientHeroLuckyBoxRules.ValidatePlan(account,before,
            plan with {Request=cmd with {Batch=cmd.Batch! with {Count=999}}},towns));
        var batch=cmd.Batch!;
        foreach(var invalid in new[]{batch with {Count=1001},batch with {Count=0},batch with {Count=-1},
            batch with {Owner=Guid.NewGuid()},batch with {Epoch=2},batch with {Character=2},batch with {Revision=55},
            batch with {AccountRevision=55},batch with {Instance=Guid.NewGuid()},batch with {Available=3},batch with {Operation=Guid.Empty}})
            Check.Throws<InvalidDataException>(()=>LocalAncientHeroLuckyBoxRules.Plan(account,before,
                cmd with {Batch=invalid},catalog,towns,now,_=>throw new InvalidOperationException("Must reject before drawing")));
        Check.Throws<InvalidDataException>(()=>LocalAncientHeroLuckyBoxRules.Plan(account,assets,
            BatchCommand(assets,2),new Catalog(),towns,now,_=>0));
        var filler=Enumerable.Range(4,5).Concat(Enumerable.Range(65,32))
            .Select(slot=>new LocalItemAsset(Guid.NewGuid(),Template((uint)(50000+slot)),1,0,(ushort)slot,
                new(0,0),new byte[119].ToImmutableArray(),[]));
        var full=before with {Items=before.Items.AddRange(filler)};
        Check.Throws<InvalidDataException>(()=>LocalAncientHeroLuckyBoxRules.Plan(account,full,BatchCommand(full,50),catalog,towns,now,_=>0));
        Check.Equal(1000u,Count(full,490711263));
        return Task.CompletedTask;
    }

    private static Task RealBatch()
    {
        var fixedExpiry=LocalFixedExpirationPolicy.DisableFixedExpirations;
        var allExpiry=LocalFixedExpirationPolicy.DisableAllItemExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=true;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=true;
            using var pvf=new PvfResourceProvider(Environment.GetEnvironmentVariable("PRIVATE110_PVF")!,
                Path.GetFullPath("Server/Data/Client110Profile.json"),budgetPolicy:ResourceBudgetPolicy.Client110);
            var catalog=new LocalPvfAncientHeroLuckyBoxCatalog(pvf);
            Check.Equal(2,catalog.Prepare([490711263,490712403]));
            var (account,assets)=PlanningInputs();
            foreach(uint id in new uint[]{490711263,490712403})
            {
                var definition=catalog.FindLuckyBox(id)!;
                Check.True(definition.IsClient110DanjinJar && definition.RewardNames[id].Contains("土罐"));
                var jar=assets.Items.Single() with {Template=definition.Source,Count=1000,Slot=65};
                var before=assets with {Items=[jar]};
                var random=new Random(42);
                var plan=LocalAncientHeroLuckyBoxRules.Plan(account,before,BatchCommand(before,1000),catalog,new Towns(),DateTimeOffset.UtcNow,random.NextInt64);
                Check.Equal(1000u,plan.Debits.Single().Count);
                Check.Equal(1000,plan.Results.Length);
                Check.True(plan.Results.All(r=>r.Count>0 && r.LimitedCount>0 && definition.RewardNames.ContainsKey(r.TemplateId)
                    && definition.RewardNames.ContainsKey(r.LimitedTemplateId)));
            }
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=fixedExpiry;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=allExpiry;
        }
        return Task.CompletedTask;
    }

    private static Task DanjinInsufficientSource()
    {
        var (account, assets) = PlanningInputs();
        var jar = assets.Items.Single();
        var before = assets with
        {
            Items = [jar with { Slot = 92, Count = 6 }, jar with { InstanceId = Guid.NewGuid(), Slot = 93, Count = 1000 }]
        };
        var command = new LocalAncientHeroLuckyBoxOpenCommand(17, 1, 92, jar.Template.TemplateId, 0);
        try
        {
            _ = LocalAncientHeroLuckyBoxRules.Plan(account, before, command, DanjinContractCatalog(),
                new Towns(), DateTimeOffset.UtcNow, _ => throw new InvalidOperationException("Must reject before drawing"));
            throw new InvalidOperationException("The request must debit from its source slot");
        }
        catch (InvalidDataException error)
        {
            Check.Equal("Lucky-box source quantity is below requested count", error.Message);
        }
        Check.Equal(6u, before.Items[0].Count);
        Check.Equal(1000u, before.Items[1].Count);
        return Task.CompletedTask;
    }

    private static Task DanjinContractsAtCapacity()
    {
        var (account,assets)=PlanningInputs();
        var now=DateTimeOffset.UtcNow;
        var filler=Enumerable.Range(4,5).Concat(Enumerable.Range(65,31))
            .Select(slot=>new LocalItemAsset(Guid.NewGuid(),Template((uint)(50000+slot)),1,0,(ushort)slot,
                new(0,0),new byte[119].ToImmutableArray(),[]));
        var before=assets with {Items=assets.Items.AddRange(filler)};
        var open=Request(before,1);
        var catalog=DanjinContractCatalog();
        var plan=LocalAncientHeroLuckyBoxRules.Plan(account,before,open,catalog,new Towns(),now,_=>0);
        LocalAncientHeroLuckyBoxRules.ValidatePlan(account,before,plan,new Towns());
        Check.Equal(10u,Count(plan.Assets,Definition.Source.TemplateId));
        Check.Equal(10u,Count(plan.Assets,DanjinPrizeId));
        Check.Equal(0u,Count(plan.Assets,DanjinContractId));
        Check.Equal(10,plan.ContractGrant!.Contracts);
        Check.Equal(LocalPremiumRules.Grant(before.Premium,LocalPremiumRules.Conqueror,10*86400,now),plan.Assets.Premium);
        var full=before with {Items=before.Items.Add(new(Guid.NewGuid(),Template(59999),1,0,96,
            new(0,0),new byte[119].ToImmutableArray(),[]))};
        Check.Throws<InvalidDataException>(()=>LocalAncientHeroLuckyBoxRules.Plan(account,full,open,catalog,new Towns(),now,_=>0));
        Check.Equal(20u,Count(full,Definition.Source.TemplateId));
        return Task.CompletedTask;
    }
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Lucky-box independent limited result gauge maximum next box guarantee and clear",Single);
        yield return("Lucky-box source room expiry lock quantity and complete bag failure leave assets unchanged",Rejects);
        yield return("Danjin lucky-box commits near-capacity reward and contract together after rollback",DanjinContractsMySql);
    }
    private static async Task DanjinContractsMySql()
    {
        await using var f=await Create();
        var now=DateTimeOffset.UtcNow;
        var slots=LocalItemQuickSlots.AcquisitionSlots(Template(DanjinPrizeId),f.Assets)
            .Except(f.Assets.Items.Where(row=>row.Location==0).Select(row=>(int)row.Slot)).SkipLast(1);
        var filler=slots.Select(slot=>LocalGiftBoxRules.Grant(Template((uint)(51000+slot)),1,now)).ToImmutableArray();
        await f.Save(f.Account.Selected!,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],filler,new()));
        var before=f.Assets;
        var towns=new Towns();
        var plan=LocalAncientHeroLuckyBoxRules.Plan(f.Account,before,Request(before,1),DanjinContractCatalog(),towns,now,_=>0);
        await ExecuteMySql(f,"""
            CREATE TRIGGER reject_danjin_reward BEFORE INSERT ON local_item_assets FOR EACH ROW
            BEGIN
                IF JSON_EXTRACT(CONVERT(NEW.template_json USING utf8mb4),'$.TemplateId')=490799122 THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Danjin reward rollback';
                END IF;
            END
            """);
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
        {
            using var write=await f.AssetsStore.PrepareAncientHeroLuckyBoxAsync(f.Account,before,plan,towns,default);
            write.Commit();
        });
        var rolledBack=await f.ReadColdAssets(f.Account);
        Check.True(LocalItemRules.SameAssets(before,rolledBack));
        Check.Equal(before.Revision,rolledBack.Revision);
        Check.Equal(before.AccountRevision,rolledBack.AccountRevision);
        await ExecuteMySql(f,"DROP TRIGGER reject_danjin_reward");
        using(var write=await f.AssetsStore.PrepareAncientHeroLuckyBoxAsync(f.Account,before,plan,towns,default))
        {
            write.Commit();
            f.Account=write.ProposedAccount;
        }
        var committed=await f.ReadColdAssets(f.Account);
        Check.Equal(10u,Count(committed,Definition.Source.TemplateId));
        Check.Equal(10u,Count(committed,DanjinPrizeId));
        Check.Equal(0u,Count(committed,DanjinContractId));
        Check.Equal(LocalPremiumRules.Grant(before.Premium,LocalPremiumRules.Conqueror,10*86400,now),committed.Premium);
    }
    internal static async Task<Fixture> Create()
    {
        var f=await NewMySql(weight:1);
        try
        {
            var character=f.Account.Selected! with {Level=22,Gameplay=ReadyProfile};
            await f.Save(character,f.Assets);
            character=f.Account.Selected! with {Town=38,Area=1,X=200,Y=240,Revision=checked(f.Account.Selected!.Revision+1)};
            using(var position=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Selected=character,Characters=[character]},false,default))
            {position.Commit();f.Account=position.Proposed;}
            f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
            var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(Definition.Source,20,DateTimeOffset.UtcNow)],new());
            await f.Save(f.Account.Selected!,next);
            return f;
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) PlanningInputs()
    {
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character=new LocalCharacter(1,0,"Cinema",0,22,1,1,template.Stats,38,1,200,240,5,0,template.SourceHash)
            {Gameplay=ReadyProfile};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var source=new LocalItemAsset(Guid.NewGuid(),Definition.Source,20,0,3,new(0,0),new byte[119].ToImmutableArray(),[]);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[])
            {Items=[source],BagExpansion=0};
        return(account,assets);
    }
    internal static LocalAncientHeroLuckyBoxOpenCommand Request(LocalAssetsSnapshot assets,byte mode=0,int selected=0)=>new(17,mode,
        LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==490708135).Slot,490708135,selected);
    private static Func<long,long> Rolls(params long[] values)
    {var pending=new Queue<long>(values);return maximum=>pending.Count>0?pending.Dequeue():maximum-1;}
    private static uint Count(LocalAssetsSnapshot assets,uint id)=>LocalItemRules.All(assets).Where(x=>x.Template.TemplateId==id).Aggregate(0u,(sum,x)=>checked(sum+x.Count));
    private static LocalAncientHeroLuckyBoxPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,Func<long,long> rolls,byte mode=0,int selected=0)
        =>LocalAncientHeroLuckyBoxRules.Plan(account,before,Request(before,mode,selected),new Catalog(),new Towns(),DateTimeOffset.UtcNow,rolls);
    private static async Task Single()
    {
        await using var f=await Create();var before=f.Assets with {TreasureGauge=990};
        var ordinary=Plan(f.Account,before,Rolls(0,0,0,99999));Check.Equal(1000u,ordinary.Assets.TreasureGauge);
        Check.Equal(19u,Count(ordinary.Assets,490708135));Check.Equal(2u,Count(ordinary.Assets,21));Check.Equal(0u,Count(ordinary.Assets,LimitedPrizeId));
        Check.Equal(0u,ordinary.Results[0].LimitedTemplateId);
        var guaranteed=Plan(f.Account,before with {TreasureGauge=1000},Rolls(0,0,0,999));
        Check.Equal(2u,Count(guaranteed.Assets,21));Check.Equal(5u,Count(guaranteed.Assets,LimitedPrizeId));Check.Equal(0u,guaranteed.Assets.TreasureGauge);
        var independent=Plan(f.Account,f.Assets,Rolls(0,0,0,999));Check.Equal(2u,independent.Results[0].Count);
        Check.Equal(5u,independent.Results[0].LimitedCount);Check.Equal(0u,independent.Assets.TreasureGauge);
        Check.Equal(0u,f.Assets.TreasureGauge);Check.Equal(20u,Count(await f.ReadColdAssets(f.Account),490708135));
    }
    private static Task Ten()
    {
        var (account,assets)=PlanningInputs();var rolls=Enumerable.Repeat(0L,33).Concat(new long[]{999}).Concat(Enumerable.Repeat(99999L,9)).ToArray();
        var plan=Plan(account,assets with {TreasureGauge=1000},Rolls(rolls),1,0);
        Check.Equal(10,plan.Results.Length);Check.Equal(1,plan.Results.Count(x=>x.ResultGrade>=2));Check.Equal((byte)2,plan.Results[0].ResultGrade);
        Check.Equal(6u,plan.Results[0].Count);Check.Equal(5u,plan.Results[0].LimitedCount);Check.Equal(5u,Count(plan.Assets,LimitedPrizeId));
        Check.Equal(18u,Count(plan.Assets,21));Check.Equal(6u,Count(plan.Assets,22));Check.Equal(10u,Count(plan.Assets,490708135));Check.Equal(90u,plan.Assets.TreasureGauge);
        // First box fills gauge; only the second box must produce a limited result.
        var sequential=Enumerable.Repeat(0L,33).Concat(new long[]{99999,0}).Concat(Enumerable.Repeat(99999L,8)).ToArray();
        var next=Plan(account,assets with {TreasureGauge=990},Rolls(sequential),1,9);
        Check.Equal(0u,next.Results[0].LimitedTemplateId);Check.Equal(LimitedPrizeId,next.Results[1].LimitedTemplateId);Check.Equal(80u,next.Assets.TreasureGauge);
        Check.Equal(4u,next.Results[9].Count);
        return Task.CompletedTask;
    }
    private static Task Proof()
    {
        var (account,assets)=PlanningInputs();var plan=Plan(account,assets,Rolls(0,0,0,0));
        LocalAncientHeroLuckyBoxRules.ValidatePlan(account,assets,plan,new Towns());
        foreach(var bad in new[]{plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}},
            plan with {Assets=plan.Assets with {TreasureGauge=10}},plan with {Results=plan.Results.SetItem(0,plan.Results[0] with {LimitedCount=10})},
            plan with {Results=plan.Results.SetItem(0,plan.Results[0] with {Count=4})},plan with {Debits=[plan.Debits[0] with {Count=2}]},
            plan with {Character=plan.Character with {Level=23}}})
            Check.Throws<InvalidDataException>(()=>LocalAncientHeroLuckyBoxRules.ValidatePlan(account,assets,bad,new Towns()));
        return Task.CompletedTask;
    }
    private static async Task Rejects()
    {
        await using var f=await Create();var before=f.Assets;string facts=await SelectedFacts(f);int calls=0;long Draw(long maximum){calls++;return 0;}
        var source=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==490708135);
        foreach(var altered in new[]{source with {Count=9},source with {Attributes=source.Attributes with {Locked=true}},
            source with {Attributes=source.Attributes with {ExpiresAt=DateTimeOffset.UtcNow.ToUnixTimeSeconds()-1}}})
        {
            var bad=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==source.InstanceId?altered:x));
            Check.Throws<InvalidDataException>(()=>LocalAncientHeroLuckyBoxRules.Plan(f.Account,bad,Request(bad,1),new Catalog(),new Towns(),DateTimeOffset.UtcNow,Draw));
        }
        var outside=f.Account with {Selected=f.Account.Selected! with {Town=39,Area=0}};
        Check.Throws<InvalidDataException>(()=>LocalAncientHeroLuckyBoxRules.Plan(outside,before,Request(before),new Catalog(),new Towns(),DateTimeOffset.UtcNow,Draw));
        foreach(var invalid in new[]{Request(before) with {Mode=2},Request(before) with {SelectedBoxIndex=1},Request(before,1) with {SelectedBoxIndex=10}})
            Check.Throws<InvalidDataException>(()=>LocalAncientHeroLuckyBoxRules.Plan(f.Account,before,invalid,new Catalog(),new Towns(),DateTimeOffset.UtcNow,Draw));
        Check.Equal(0,calls);
        var grants=Enumerable.Range(0,LocalItemRules.BagLastSlot(Definition.Source,before)-65)
            .Select(i=>LocalGiftBoxRules.Grant(Template((uint)(50000+i)),1,DateTimeOffset.UtcNow)).ToImmutableArray();
        var filled=LocalAssetMutations.PlanChange(f.Account,before,[],grants,new());
        Check.Throws<InvalidDataException>(()=>Plan(f.Account,filled,Rolls(0,0,0,99999)));
        Check.Equal(facts,await SelectedFacts(f));
        var stored=await f.ReadColdAssets(f.Account);
        Check.True(LocalItemRules.SameAssets(before,stored));
        Check.Equal(20u,Count(stored,490708135));
    }
    private static async Task<string> SelectedFacts(Fixture f)
    {
        await using var connection=await f.OpenMySqlAsync();
        using var command=connection.CreateCommand();
        command.CommandText="""
            SELECT c.revision,c.level,c.stats_json,c.gameplay_json,c.gold,c.coin,r.receipts_json
            FROM local_entry_characters c JOIN local_character_receipts r ON r.character_id=c.id
            WHERE c.id=@id
            """;
        command.Parameters.AddWithValue("@id",f.Account.Selected!.Id);
        await using var row=await command.ExecuteReaderAsync();
        Check.True(await row.ReadAsync());
        var values=new object[row.FieldCount];
        row.GetValues(values);
        return JsonSerializer.Serialize(values);
    }
}

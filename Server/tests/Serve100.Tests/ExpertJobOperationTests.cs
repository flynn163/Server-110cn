using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class ExpertJobOperationTests
{
    internal const long Now=1800000000;
    internal const uint Book=510001,Material=510002,Product=510003;
    internal static readonly EquipmentCraftTests.Catalog Equipment=new();
    internal sealed class Templates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id switch
        {
            Book or Product or EquipmentCraftTests.Bead=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('A',64)),
            Material or EquipmentCraftTests.Card=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('A',64)),
            _=>null
        };
    }
    internal sealed class Catalog(byte job=2) : ILocalExpertJobCatalog
    {
        public LocalExpertJobDefinition Definition {get;set;}=new(job,193,
            [new(1,20,20),new(2,133,30),new(3,246,40)],[],[new(0,100,20,20)],300,[new(1,10000,300)],[new(2,30000)],[]);
        public LocalExpertJobRecipe Recipe {get;set;}=new(Book,job,1,1,Product,1,[new(Material,2)]);
        public LocalExpertJobCard? Card {get;set;}
        public LocalExpertJobRecipe? IndexCollision {get;set;}
        public LocalExpertJobDefinition? FindJob(byte id)=>id==Definition.Job?Definition:null;
        public LocalExpertJobRecipe? FindRecipe(uint id)=>id==Recipe.RecipeId?Recipe:null;
        public LocalExpertJobRecipe? FindRecipe(byte id,uint index)=>IndexCollision is {} collision&&id==collision.Job&&index==collision.RecipeIndex?collision:id==Recipe.Job&&index==Recipe.RecipeIndex?Recipe:null;
        public LocalExpertJobCard? FindCard(uint id)=>Card?.CardId==id?Card:null;
        public LocalExpertJobDisassemblyQuote? QuoteDisassembly(uint template,byte machine,uint gold,byte state,Random random,bool selfService=true)
            =>new([new(Material,3)],3,5);
    }
    internal sealed class Commerce : ILocalCommerceCatalog
    {
        public ushort? ServiceTown {get;set;}
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new NotSupportedException();
        public uint SalePrice(uint template)=>1000;
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>ImmutableDictionary<uint,uint>.Empty;
        public void RequireNpc(LocalCharacter character,uint npc){if(npc!=144||(ServiceTown is {} town&&character.Town!=town))throw new InvalidDataException("NPC 144 unavailable in current town");}
    }
    internal static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,Catalog Catalog) Fixture(byte job=2)
    {
        var state=new LocalExpertJobState(job,1,0,300,ImmutableHashSet.Create(Book));
        var c=new LocalCharacter(1,0,"Expert",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),39,0,0,0,0,0,new('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100},ExpertJob=state}};
        var a=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);
        var b=new LocalAssetsSnapshot(a.OwnerGuid,1,1,0,[]){Gold=1000000};
        var t=new Templates();
        b=LocalAssetsRules.PlanGrant(a,b,LocalGiftBoxRules.Grant(t.Get(Book)!,1,DateTimeOffset.FromUnixTimeSeconds(Now)),
            LocalGiftBoxRules.Grant(t.Get(Material)!,10,DateTimeOffset.FromUnixTimeSeconds(Now)));
        b=LocalItemRules.WithItems(b,LocalItemRules.All(b).Select(item=>item with {InstanceId=Guid.NewGuid()}));
        c=c with {Revision=b.Revision};a=a with {Selected=c,Characters=[c]};return(a,b,new Catalog(job));
    }
    private static LocalExpertJobPlan Plan(LocalAccountSnapshot a,LocalAssetsSnapshot b,Catalog catalog,LocalExpertJobCommand? command=null)
        =>LocalExpertJobOperations.Plan(a,b,command??new(1,LocalExpertJobOperation.Craft,Book),catalog,new Templates(),Equipment,new Commerce(),17,Now);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Expert progression preserves saved experience and level when replacement resources lower caps",MonotonicProgression);
        yield return("Expert production success and failure consume exact materials with frozen profession experience",Production);
        yield return("Expert production native recipe item identity never aliases another recipe index",RecipeIdentity);
        yield return("Expert learning native recipe item identity must match the source slot",LearningIdentity);
        yield return("Expert recipe learning checks profession level ownership and expired sources",Learning);
        yield return("Expert production rejects changed receipt or result",Guards);
        yield return("Expert give-up applies capped fees and resets only profession progression and tools",GiveUp);
        yield return("Expert give-up removes only its own fixed skill from an existing duel page for every profession",GiveUpDuelPage);
        yield return("Expert production rejects expired materials and full destination",ExpiryAndCapacity);
        yield return("Expert production falls back to account, personal and extended personal cargo materials in order",CargoMaterials);
        yield return("Expert machine native repair scales missing durability and upgrade requires a full lower-level machine",Maintenance);
        yield return("Expert bead production preserves upgraded card without changing existing plain beads",Beads);
        yield return("Expert disassembly and repair work in ready special lobby and settled special dungeon while enforcing channel NPC town",SpecialLobbyDisassembly);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {yield return("Expert production MySQL rejects forged proof rolls back replays and restores after reconnect",Storage);}
    private static Task RecipeIdentity()
    {
        var(a,b,c)=Fixture();c.IndexCollision=c.Recipe with {RecipeId=519999,RecipeIndex=Book};
        var plan=Plan(a,b,c);Check.Equal((ushort)1,plan.Result.Successes);return Task.CompletedTask;
    }
    private static Task LearningIdentity()
    {
        var(a,b,c)=Fixture();var character=a.Selected! with {Gameplay=a.Selected!.Gameplay with
            {ExpertJob=a.Selected.Gameplay.ExpertJob! with {Recipes=ImmutableHashSet<uint>.Empty}}};
        a=a with {Selected=character,Characters=[character]};
        var request=new LocalExpertJobCommand(2,LocalExpertJobOperation.Learn,Recipe:519999,SourceSlot:(short)b.Items.Single(item=>item.Template.TemplateId==Book).Slot);
        Check.Throws<InvalidDataException>(()=>Plan(a,b,c,request));return Task.CompletedTask;
    }
    private static Task MonotonicProgression()
    {
        var(a,_,c)=Fixture();var state=a.Selected!.Gameplay.ExpertJob! with {Level=3,Experience=1000};
        var changed=LocalExpertJobOperations.Advance(a.Selected,state,1,c.Definition);
        Check.Equal(1000u,changed.Experience);Check.Equal((byte)3,changed.Level);
        var raisedThreshold=c.Definition with {Levels=[new(1,100,20),new(2,200,30),new(3,300,40)]};
        state=state with {Level=2,Experience=20};changed=LocalExpertJobOperations.Advance(a.Selected,state,1,raisedThreshold);
        Check.Equal(21u,changed.Experience);Check.Equal((byte)2,changed.Level);
        return Task.CompletedTask;
    }
    private static Task Production()
    {
        var(a,b,c)=Fixture();var plan=Plan(a,b,c);
        Check.Equal((ushort)1,plan.Result.Successes);Check.Equal((ushort)0,plan.Result.Failures);
        Check.Equal(8u,plan.Assets.Items.Single(item=>item.Template.TemplateId==Material).Count);
        Check.Equal(1u,plan.Assets.Items.Single(item=>item.Template.TemplateId==Product).Count);
        Check.Equal(20u,plan.Character.Gameplay.ExpertJob!.Experience);Check.Equal((byte)2,plan.Character.Gameplay.ExpertJob.Level);
        Check.Equal((byte)1,plan.Character.Gameplay.ExpertJob.MachineLevel);
        LocalExpertJobOperations.ValidatePlan(a,b,plan);
        var replay=Plan(a,b,c);Check.True(LocalItemRules.SameAssets(plan.Assets,replay.Assets));
        c.Definition=c.Definition with {CompoundRates=[new(0,0,20,20)]};var failure=Plan(a,b,c);
        Check.Equal((ushort)0,failure.Result.Successes);Check.Equal((ushort)1,failure.Result.Failures);
        Check.Equal(8u,failure.Assets.Items.Single(item=>item.Template.TemplateId==Material).Count);
        Check.True(!failure.Assets.Items.Any(item=>item.Template.TemplateId==Product));
        Check.Equal(0u,failure.Character.Gameplay.ExpertJob!.Experience);
        return Task.CompletedTask;
    }
    private static Task Learning()
    {
        var(a,b,c)=Fixture();var character=a.Selected! with {Gameplay=a.Selected!.Gameplay with
            {ExpertJob=a.Selected.Gameplay.ExpertJob! with {Recipes=ImmutableHashSet<uint>.Empty}}};
        a=a with {Selected=character,Characters=[character]};
        var request=new LocalExpertJobCommand(2,LocalExpertJobOperation.Learn,Recipe:Book,SourceSlot:(short)b.Items.Single(item=>item.Template.TemplateId==Book).Slot);
        var learned=Plan(a,b,c,request);Check.True(learned.Character.Gameplay.ExpertJob!.Recipes.Contains(Book));
        Check.True(!learned.Assets.Items.Any(item=>item.Template.TemplateId==Book));
        c.Recipe=c.Recipe with {Job=4};Check.Throws<InvalidDataException>(()=>Plan(a,b,c,request));
        c.Recipe=c.Recipe with {Job=2,RequiredLevel=2};Check.Throws<InvalidDataException>(()=>Plan(a,b,c,request));
        c.Recipe=c.Recipe with {RequiredLevel=1};
        var expired=b with {Items=b.Items.Select(item=>item.Template.TemplateId==Book?item with {Template=item.Template with {ResourceExpiration=Now-1}}:item).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>Plan(a,expired,c,request));
        return Task.CompletedTask;
    }
    private static Task GiveUp()
    {
        var (account,assets,catalog)=Fixture();
        var profile=account.Selected!.Gameplay;
        var active=new LocalActiveQuest("fixed",[],ImmutableHashSet<string>.Empty);
        profile=profile with {Quests=profile.Quests with
        {
            Cleared=profile.Quests.Cleared.Add(2708,1).Add(11007,1).Add(359,1),
            Active=profile.Quests.Active.Add(11013,active).Add(360,active)
        }};
        catalog.Definition=catalog.Definition with
        {
            GiveUpCosts=[1000,10000,100000,1000000],
            GiveUpClearQuests=[2702,2708,2710,2712,11007,11013],
            GiveUpDeleteItems=[Book]
        };
        var request=new LocalExpertJobCommand(31,LocalExpertJobOperation.GiveUp);
        foreach(var (count,fee) in new (uint Count,long Fee)[]{(0,1000),(1,10000),(2,100000),(3,1000000),(4,1000000),(255,1000000)})
        {
            var selected=account.Selected with {Gameplay=profile with {ExpertJobGiveUpCount=count}};
            var current=account with {Selected=selected,Characters=[selected]};
            var rejected=assets with {Gold=fee-1};
            Check.Throws<InvalidDataException>(()=>Plan(current,rejected,catalog,request));
            var plan=Plan(current,assets,catalog,request);
            Check.Equal(assets.Gold-fee,plan.Assets.Gold);
            Check.Equal(count+1,plan.Character.Gameplay.ExpertJobGiveUpCount);
            Check.True(plan.Character.Gameplay.ExpertJob is null);
            Check.True(plan.Character.Gameplay.Quests.Active.Keys.SequenceEqual(new ushort[]{360}));
            Check.True(plan.Character.Gameplay.Quests.Cleared.Keys.SequenceEqual(new ushort[]{359}));
            Check.True(plan.Assets.Items.All(item=>item.Template.TemplateId!=Book));
            Check.True(LocalItemRules.Same(assets.Items.Single(item=>item.Template.TemplateId==Material),plan.Assets.Items.Single()));
            LocalExpertJobOperations.ValidatePlan(current,assets,plan);
            var evaded=selected with {Gameplay=profile with {ExpertJobGiveUpCount=count+1}};
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(current,assets,evaded,assets));
            Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(current,assets,plan.Character,plan.Assets));
        }
        return Task.CompletedTask;
    }
    private static Task Guards()
    {
        var(a,b,c)=Fixture();var plan=Plan(a,b,c);
        var receipt=plan.Assets.Receipts.Values.Single();
        Check.Throws<InvalidDataException>(()=>LocalExpertJobOperations.ValidatePlan(a,b,plan with
            {Assets=plan.Assets with {Receipts=plan.Assets.Receipts.SetItem(receipt.Key,receipt with {Result="{}"})}}));
        Check.Throws<InvalidDataException>(()=>LocalExpertJobOperations.ValidatePlan(a,b,plan with {Result=plan.Result with {Successes=99}}));
        return Task.CompletedTask;
    }
    private static Task ExpiryAndCapacity()
    {
        var(a,b,c)=Fixture();
        var expired=b with {Items=b.Items.Select(item=>item.Template.TemplateId==Material?item with {Template=item.Template with {ResourceExpiration=Now-1}}:item).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>Plan(a,expired,c));
        var source=b.Items.Single(item=>item.Template.TemplateId==Book);
        var fillers=Enumerable.Range(65,56).Concat(LocalItemQuickSlots.Eligible(source.Template)?Enumerable.Range(3,6):[])
            .Where(slot=>!b.Items.Any(item=>item.Location==0&&item.Slot==slot))
            .Select(slot=>source with {InstanceId=Guid.NewGuid(),Slot=(ushort)slot});
        var full=b with {Items=b.Items.AddRange(fillers)};LocalAssetsRules.Validate(full,a);
        Check.Throws<InvalidDataException>(()=>Plan(a,full,c));
        return Task.CompletedTask;
    }
    private static Task CargoMaterials()
    {
        var(a,b,c)=Fixture();
        var bagMat=b.Items.Single(item=>item.Template.TemplateId==Material);
        var items=b.Items.Remove(bagMat)
            .Add(bagMat with {Count=1})
            .Add(bagMat with {InstanceId=Guid.NewGuid(),Location=12,Slot=0,Count=5,Attributes=bagMat.Attributes with {Locked=true}})
            .Add(bagMat with {InstanceId=Guid.NewGuid(),Location=12,Slot=1,Count=2})
            .Add(bagMat with {InstanceId=Guid.NewGuid(),Location=2,Slot=0,Count=2})
            .Add(bagMat with {InstanceId=Guid.NewGuid(),Location=LocalItemRules.ExtendedPersonalCargoLocation,Slot=0,Count=2});
        var assets=LocalItemRules.WithItems(b with {AccountCargoCapacity=8,PersonalCargoCapacity=8,ExtendedPersonalCargoCapacity=8},items);
        var plan=Plan(a,assets,c,new(6,LocalExpertJobOperation.Craft,Book,Count:3));
        Check.Equal((ushort)3,plan.Result.Successes);
        var remaining=LocalItemRules.All(plan.Assets).Where(item=>item.Template.TemplateId==Material).ToArray();
        Check.True(!remaining.Any(item=>item.Location==0));
        Check.Equal(5u,remaining.Single(item=>item.Location==12&&item.Slot==0).Count);
        Check.True(!remaining.Any(item=>item.Location==12&&item.Slot==1));
        Check.True(!remaining.Any(item=>item.Location==2&&item.Slot==0));
        Check.Equal(1u,remaining.Single(item=>item.Location==LocalItemRules.ExtendedPersonalCargoLocation&&item.Slot==0).Count);
        LocalExpertJobOperations.ValidatePlan(a,assets,plan);
        return Task.CompletedTask;
    }
    private static Task Maintenance()
    {
        var(a,b,c)=Fixture(3);var character=a.Selected! with {Gameplay=a.Selected!.Gameplay with
            {ExpertJob=a.Selected.Gameplay.ExpertJob! with {Level=2,Experience=20,Durability=151}}};
        a=a with {Selected=character,Characters=[character]};
        c.Definition=c.Definition with {Repairs=[new(1,10000,300),new(2,15000,350)]};
        var repair=Plan(a,b,c,new(4,LocalExpertJobOperation.Repair));
        Check.Equal(b.Gold-4967,repair.Assets.Gold);Check.Equal((ushort)300,repair.Character.Gameplay.ExpertJob!.Durability);
        Check.Throws<InvalidDataException>(()=>Plan(a,b,c,new(5,LocalExpertJobOperation.Upgrade)));
        character=character with {Gameplay=character.Gameplay with {ExpertJob=character.Gameplay.ExpertJob! with {Durability=300}}};
        a=a with {Selected=character,Characters=[character]};var upgrade=Plan(a,b,c,new(5,LocalExpertJobOperation.Upgrade));
        Check.Equal(b.Gold-30000,upgrade.Assets.Gold);Check.Equal((byte)2,upgrade.Character.Gameplay.ExpertJob!.MachineLevel);
        Check.Equal((byte)2,upgrade.Character.Gameplay.ExpertJob.Level);Check.Equal(20u,upgrade.Character.Gameplay.ExpertJob.Experience);
        Check.Equal((ushort)350,upgrade.Character.Gameplay.ExpertJob.Durability);
        return Task.CompletedTask;
    }
    private static Task Beads()
    {
        var(a,b,c)=Fixture(1);var templates=new Templates();
        c.Recipe=c.Recipe with {IsEnchant=true};c.Card=new(EquipmentCraftTests.Card,2,1,EquipmentCraftTests.Bead,Book,[0,1,2]);
        c.Definition=c.Definition with {CompoundRates=[],MonsterCardExperience=[new(1,[100,100,100,100,100],100,20,20)]};
        b=LocalAssetsRules.PlanGrant(a,b,LocalGiftBoxRules.Grant(templates.Get(EquipmentCraftTests.Card)!,1,DateTimeOffset.FromUnixTimeSeconds(Now)),
            LocalGiftBoxRules.Grant(templates.Get(EquipmentCraftTests.Bead)!,3,DateTimeOffset.FromUnixTimeSeconds(Now)));
        b=LocalItemRules.WithItems(b,LocalItemRules.All(b).Select(item=>item with {InstanceId=item.InstanceId==Guid.Empty?Guid.NewGuid():item.InstanceId}));
        var card=b.Items.Single(item=>item.Template.TemplateId==EquipmentCraftTests.Card);
        b=b with {Items=b.Items.Select(item=>item.InstanceId==card.InstanceId?item with
            {Attributes=item.Attributes with {EnchantUpgradeCount=2},Raw119=item.Raw119.SetItem(18,2)}:item).ToImmutableArray()};
        var character=a.Selected! with {Revision=b.Revision};a=a with {Selected=character,Characters=[character]};
        var plan=Plan(a,b,c,new(3,LocalExpertJobOperation.Craft,Book,SourceSlot:(short)card.Slot));
        var beads=plan.Assets.Items.Where(item=>item.Template.TemplateId==EquipmentCraftTests.Bead).ToArray();
        Check.Equal(2,beads.Length);Check.Equal(3u,beads.Single(item=>item.Attributes.EnchantUpgradeCount==0).Count);
        var upgraded=beads.Single(item=>item.Attributes.EnchantUpgradeCount==2);Check.Equal(1u,upgraded.Count);Check.Equal((byte)2,upgraded.Raw119[18]);
        Check.Equal((ushort)300,plan.Character.Gameplay.ExpertJob!.Durability);
        LocalExpertJobOperations.ValidatePlan(a,b,plan);
        return Task.CompletedTask;
    }
    private sealed class MemoryExpertStore(LocalAccountSnapshot account,LocalAssetsSnapshot assets) : ILocalAssetsStore
    {
        public LocalAccountSnapshot Account {get;private set;}=account;
        public LocalAssetsSnapshot Assets {get;private set;}=assets;
        public LocalExpertJobPlan? LastPlan {get;private set;}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(Assets);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareExpertJobAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalExpertJobPlan plan,CancellationToken token)
        {
            plan.TownScene?.RequireTown(expected);
            LocalExpertJobOperations.ValidatePlan(expected,before,plan);
            LastPlan=plan;
            long nextRevision=checked(before.Revision+1);
            var materialized=LocalItemRules.WithItems(plan.Assets with {Revision=nextRevision},
                LocalItemRules.All(plan.Assets).Select(item=>item.InstanceId==Guid.Empty?item with {InstanceId=Guid.NewGuid()}:item));
            var grants=LocalAssetMutations.Granted(before,materialized);
            materialized=LocalReceiptChanges.MapNewReceipts(before,materialized,
                receipt=>receipt with {Revision=nextRevision,Grants=LocalReceiptChanges.MaterializedGrants(receipt,materialized,grants)});
            var nextAccount=LocalAssetsRules.ProposedGameplayAccount(expected,before,plan.Character,materialized);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this,nextAccount,materialized));
        }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
        private sealed class Write(MemoryExpertStore owner,LocalAccountSnapshot nextAccount,LocalAssetsSnapshot nextAssets) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>nextAccount;
            public LocalAssetsSnapshot ProposedAssets=>nextAssets;
            public void Commit(){owner.Account=nextAccount;owner.Assets=nextAssets;}
            public void Dispose(){}
        }
    }
    private static async Task SpecialLobbyDisassembly()
    {
        var(townAccount,baseAssets,catalog)=Fixture(3);
        var equipTemplate=new LocalItemTemplate(700,LocalItemKind.Equipment,9,64,17,1,40,1,ushort.MaxValue,new('A',64)){WornSlotIsNative=true};
        var assets=LocalAssetsRules.PlanGrant(townAccount,baseAssets,LocalGiftBoxRules.Grant(equipTemplate,1,DateTimeOffset.FromUnixTimeSeconds(Now)));
        assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(item=>item with {InstanceId=item.InstanceId==Guid.Empty?Guid.NewGuid():item.InstanceId}));
        var equip=assets.Items.Single(item=>item.Template.TemplateId==700);
        var selected=townAccount.Selected! with
        {
            Revision=assets.Revision,
            Gameplay=townAccount.Selected.Gameplay with
            {
                ExpertJob=townAccount.Selected.Gameplay.ExpertJob! with {Level=2,Experience=20,Durability=250}
            }
        };
        var account=townAccount with {Phase=LocalEntryPhase.Selected,Selected=selected,Characters=[selected]};
        var store=new MemoryExpertStore(account,assets);
        var commerce=new Commerce{ServiceTown=39};
        var executor=new LocalExpertJobExecutor(store,catalog,new Templates(),Equipment,commerce,new FoundationExecutor(),()=>DateTimeOffset.FromUnixTimeSeconds(Now));
        var exileLobby=new LocalChannelState(LocalChannelKind.SpecialLobby,Ready:true,Position:new(93,1,300,200,5))
            {SpecialChannelId=72,PendingPlacement=false,RelaxedClient110Admission=true};

        CommandContext Context(params IModuleState[] extra)
        {
            var states=ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),store.Account)
                .Add(typeof(LocalAssetsSnapshot),store.Assets);
            foreach(var item in extra)states=states.SetItem(item.GetType(),item);
            return new(store.Account.OwnerGuid,new(true,0,null,states));
        }

        // 1) Pure Selected phase without a ready special lobby is still rejected.
        var noChannel=await executor.ExecuteAsync(new LocalExpertJobCommand(1,LocalExpertJobOperation.Disassemble,Owner:selected.Id){SourceSlots=[9]},Context(),default);
        Check.Equal("Rejected",((LocalExpertJobOutcome)noChannel.Outcome!).Status);

        // 2) Pending/unready special lobby is rejected.
        var unready=await executor.ExecuteAsync(new LocalExpertJobCommand(2,LocalExpertJobOperation.Disassemble,Owner:selected.Id){SourceSlots=[9]},
            Context(exileLobby with {PendingPlacement=true}),default);
        Check.Equal("Rejected",((LocalExpertJobOutcome)unready.Outcome!).Status);

        // 3) Ready special lobby (Exile Mountains Town=93) succeeds for personal disassembly and binds TownScene.
        var disEffect=await executor.ExecuteAsync(new LocalExpertJobCommand(3,LocalExpertJobOperation.Disassemble,Owner:selected.Id){SourceSlots=[9]},
            Context(exileLobby),default);
        Check.True(disEffect.Prepared is not null,((LocalExpertJobOutcome?)disEffect.Outcome)?.Reason??"disEffect null");
        using(var write=disEffect.Prepared!)
        {
            Check.True(write.Commit() is null);
            var outcome=(LocalExpertJobOutcome)write.Success.Outcome!;
            Check.Equal("Completed",outcome.Status);
            Check.Equal((ushort)247,outcome.Account.Selected!.Gameplay.ExpertJob!.Durability);
            Check.True(!outcome.Assets!.Items.Any(i=>i.InstanceId==equip.InstanceId));
            Check.Equal((ushort)93,store.LastPlan!.TownScene!.Position.Town);
        }

        // 4) Machine repair works in ready special lobby.
        var repairEffect=await executor.ExecuteAsync(new LocalExpertJobCommand(4,LocalExpertJobOperation.Repair),Context(exileLobby),default);
        Check.True(repairEffect.Prepared is not null,((LocalExpertJobOutcome?)repairEffect.Outcome)?.Reason??"repairEffect null");
        using(var write=repairEffect.Prepared!)
        {
            Check.True(write.Commit() is null);
            var outcome=(LocalExpertJobOutcome)write.Success.Outcome!;
            Check.Equal("Completed",outcome.Status);
            Check.Equal((ushort)300,outcome.Account.Selected!.Gameplay.ExpertJob!.Durability);
        }

        // 5) Upgrade requires NPC 144 in the current channel town (93), not the saved town (39).
        var upgradeRejected=await executor.ExecuteAsync(new LocalExpertJobCommand(5,LocalExpertJobOperation.Upgrade),Context(exileLobby),default);
        Check.Equal("Rejected",((LocalExpertJobOutcome)upgradeRejected.Outcome!).Status);

        // 6) Settled special-lobby dungeon allows personal disassembly.
        var equip2=equip with {InstanceId=Guid.NewGuid(),Slot=10};
        var withEquip2=store.Assets with {Items=store.Assets.Items.Add(equip2)};
        var room=new LocalDungeonRoom(0,0,1,[]);
        var dungeon=new LocalDungeonState(store.Account.OwnerGuid,store.Account.Epoch,selected.Id,LocalDungeonPhase.Ready,
            Gate:0,Permissions:[12361],Definition:new LocalDungeonDefinition(12361,100,0,0,0,room),Seed:1)
            {RunId=Guid.NewGuid(),Room=room,DungeonCleared=true,Client110SpecialLobbyEntry=true};
        var settled=new LocalDungeonSettlementState(store.Account.OwnerGuid,store.Account.Epoch,selected.Id,dungeon.RunId,
            BossActor:402,ResultSent:true);
        var dungeonStore=new MemoryExpertStore(store.Account,withEquip2);
        var dungeonExecutor=new LocalExpertJobExecutor(dungeonStore,catalog,new Templates(),Equipment,commerce,new FoundationExecutor(),()=>DateTimeOffset.FromUnixTimeSeconds(Now));
        var dungeonCtx=new CommandContext(store.Account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),store.Account)
            .Add(typeof(LocalAssetsSnapshot),withEquip2)
            .Add(typeof(LocalChannelState),exileLobby)
            .Add(typeof(LocalDungeonState),dungeon)
            .Add(typeof(LocalDungeonSettlementState),settled)));
        var dungeonDis=await dungeonExecutor.ExecuteAsync(new LocalExpertJobCommand(6,LocalExpertJobOperation.Disassemble,Owner:selected.Id){SourceSlots=[10]},dungeonCtx,default);
        Check.True(dungeonDis.Prepared is not null,((LocalExpertJobOutcome?)dungeonDis.Outcome)?.Reason??"dungeonDis null");
        using(var write=dungeonDis.Prepared!)
        {
            Check.True(write.Commit() is null);
            var outcome=(LocalExpertJobOutcome)write.Success.Outcome!;
            Check.Equal("Completed",outcome.Status);
            Check.Equal((ushort)297,outcome.Account.Selected!.Gameplay.ExpertJob!.Durability);
        }
    }
}

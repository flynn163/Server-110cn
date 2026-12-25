using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class EquipmentCraftTests
{
    private static readonly string Hash=new('A',64),OtherHash=new('B',64);
    internal const uint Weapon=7101,Armor=7102,Material=7103,Reward=7104,Bead=7105,Card=7106,AmplifyTicket=7107,BookTicket=7108,Mythic=7109,
        InvestBook=7110,TwistBook=7111,RandomBook=7112,Wise=7113,Reinforcer=7114,Amplifier=7115,ReinforceProtect=7116,AmplifyProtect=7117,
        SacredAmplifyProtect=10007370;
    internal sealed class Templates : ILocalItemTemplates
    {
        public bool WearBinding {get;init;}
        public bool BindsOnWear(LocalItemTemplate saved)=>WearBinding && saved.TemplateId is Armor or Weapon && saved.ResourceHash==Hash;
        public LocalItemTemplate? Get(uint id)=>id switch
        {
            Weapon or Wise=>new(id,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,Hash){WeaponQualification=LocalWeaponQualification.None},
            Armor=>new(id,LocalItemKind.Equipment,9,64,17,1,50,1,ushort.MaxValue,Hash){WornSlotIsNative=true},
            Mythic=>new(id,LocalItemKind.Equipment,9,64,17,1,50,100,ushort.MaxValue,Hash)
                {WornSlotIsNative=true,MythologyHash=Hash,MythologyOptions=3},
            Material or Reward or ReinforceProtect or AmplifyProtect or SacredAmplifyProtect
                =>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,10000,0,1,ushort.MaxValue,Hash),
            Bead or AmplifyTicket or BookTicket or InvestBook or TwistBook or RandomBook or Reinforcer or Amplifier
                =>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash),
            _=>null
        };
    }
    internal sealed class Catalog(ushort town=39) : ILocalEquipmentCraftCatalog
    {
        public LocalEquipmentCraftQuote Cost {get;set;}=new(100,Material,2,50000,1,0,ImmutableDictionary<uint,uint>.Empty){ResourceHash=Hash};
        public int QuoteCalls {get;private set;}
        public string EquipmentHash {get;init;}=Hash;
        public int EquipmentRarity {get;init;}=4;
        public LocalEquipmentEnchantDefinition Enchant {get;init;}=new(Bead,Card,[0,1,2],["[weapon]","[shoes]"],[],[],Hash,OtherHash);
        public ImmutableDictionary<uint,LocalEquipmentTicketDefinition> Tickets {get;init;}=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty;
        public ImmutableDictionary<uint,LocalEquipmentPortableDefinition> PortableDevices {get;init;}=ImmutableDictionary<uint,LocalEquipmentPortableDefinition>.Empty;
        public ImmutableDictionary<uint,LocalEquipmentProtectionDefinition> ProtectionTickets {get;init;}=ImmutableDictionary<uint,LocalEquipmentProtectionDefinition>.Empty;
        public bool WiseRemodel {get;init;}=true;
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>id switch
        {
            Weapon=>new(id,EquipmentHash,"[weapon]",12,60,1,EquipmentRarity),
            Armor or Mythic=>new(id,EquipmentHash,"[shoes]",17,id==Mythic?100:60,1,id==Mythic?7:4),
            Wise=>new(id,EquipmentHash,"[weapon]",12,100,106,4){CanRemodel=WiseRemodel,RemodelGroup=1},
            _=>null
        };
        public LocalEquipmentTicketDefinition? FindEquipmentTicket(uint id)=>Tickets.GetValueOrDefault(id);
        public LocalEquipmentPortableDefinition? FindPortableDevice(uint id)=>PortableDevices.GetValueOrDefault(id);
        public LocalEquipmentProtectionDefinition? FindProtectionTicket(uint id)=>ProtectionTickets.GetValueOrDefault(id);
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)=>id==Bead?Enchant:null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel,LocalEquipmentCraftMethod method)
        {QuoteCalls++;return Cost;}
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel)
        {QuoteCalls++;return Cost;}
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)
        {if(character.Town!=town || character.Area!=0 || command.Method is LocalEquipmentCraftMethod.Reinforce or LocalEquipmentCraftMethod.Amplify && command.Npc!=1
            || command.Method==LocalEquipmentCraftMethod.Forge && command.Npc is not (-1 or 1))throw new InvalidDataException("Synthetic craft NPC absent");}
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        foreach(var test in TradedBeadTests.Cases())yield return test;
        foreach(var test in EpicExchangeModeProtocolTests.Cases())yield return test;
        foreach(var test in MythologyTransformTests.Cases())yield return test;
        foreach(var test in EquipmentAmalgamationTests.Cases())yield return test;
        foreach(var test in EquipmentSelectionCoreTests.Cases())yield return test;
        foreach(var test in EquipmentSelectionTests.Cases())yield return test;
        foreach(var test in EquipmentTextureTests.Cases())yield return test;
        foreach(var test in EquipmentInheritanceTests.Cases())yield return test;
        foreach(var test in EpicExchangeTests.Cases())yield return test;
        foreach(var test in LocalTitleEnchantTransactionTests.Cases())yield return test;
        foreach(var test in EquipmentCraftPreparationTests.Cases())yield return test;
        yield return ("Card upgrade C595 reads the observed request and rejects invalid material fields",LocalCardUpgradeTests.Packets);
        yield return ("110CN C595 only base cards may be spent, upgraded targets remain eligible",LocalCardUpgradeTests.MaterialLevels);
        yield return ("Card upgrade reads the five native rarity probability rows",CardUpgradeProbability);
        yield return ("Card upgrade targets require contiguous effect stages and exclude material-only cards",LocalCardUpgradeResourceTests.TargetStages);
        foreach(var test in LocalEmblemUpgradeTests.Cases())yield return test;
        yield return ("Special equipment amplification accepts native zero durability and legacy synthetic durability",SpecialDurability);
        yield return ("Equipment crafting four methods preserve complete target identities and deterministic failure penalties",Methods);
        yield return ("Equipment crafting refuses locked opaque targets wrong materials and ineligible enchant sources",Rejections);
        yield return ("Equipment crafting rejects ordinary items masquerading as protection tickets",UnverifiedProtection);
        yield return ("Reinforcement and amplification protection tickets prevent destruction reset to zero and stay unconsumed on success",ProtectionTickets);
        yield return ("Equipment enchant gift rarity restrictions reject zero cost and revalidate before commit",EnchantRarities);
        yield return ("Equipment crafting exact SQLite transaction rejects forged receipts and generic writers then survives rollback cancellation and reconnect",Storage);
        yield return ("Amplify ticket returns native repair error for damaged weapon without consuming ticket",DamagedTicket);
        yield return ("Equipment tickets consume their own slot and the book applies the selected attribute",Tickets);
        yield return ("110CN B73 craft reinforcement refuses a ticket beyond the open bag",()=>UpgradeTicketSource(LocalEquipmentTicketKind.Reinforce,closed:true));
        yield return ("110CN B73 craft amplification refuses an opaque ticket core",()=>UpgradeTicketSource(LocalEquipmentTicketKind.Amplify,opaque:true));
        yield return ("110CN B73 craft traded reinforcement ticket works after opening the bag slot",()=>UpgradeTicketSource(LocalEquipmentTicketKind.Reinforce));
        yield return ("110CN B73 craft traded amplification ticket works in a quick slot",()=>UpgradeTicketSource(LocalEquipmentTicketKind.Amplify));
        yield return ("Portable reinforcement and amplification consume their device without NPC gold or ordinary materials",PortableDevices);
        yield return ("Amplification book keeps mythology variant tail on a mythic target",MythicBook);
        yield return ("Mythic equipment accepts direct and ticket reinforcement and amplification while preserving its variant tail",MythicCraft);
        yield return ("Amplification books invest twist and random upgrade according to their registration",BookActions);
        yield return ("Wisdom product remodeling keeps custom detail advances stages and applies weighted downgrade or destruction",Remodel);
        yield return ("Unsealed initial-sealed equipment and titles accept enchant reinforce and repair while mismatched binding refuses",UnsealedInitialSealedCraft);
        yield return ("110CN B53 craft bound armor reinforcement preserves trade state and rejects forged receipts",()=>WearBoundCraft(LocalEquipmentCraftMethod.Reinforce));
        yield return ("110CN B53 craft bound armor amplification preserves binding on paid failure",()=>WearBoundCraft(LocalEquipmentCraftMethod.Amplify));
        yield return ("110CN B53 craft bound weapon forging retains its exhausted trade counter",()=>WearBoundCraft(LocalEquipmentCraftMethod.Forge));
        yield return ("110CN B53 craft bound armor accepts a matching bead without releasing the binding",()=>WearBoundCraft(LocalEquipmentCraftMethod.Enchant));
        yield return ("110CN B53 craft bound armor consumes a reinforcement ticket and stays bound",()=>WearBoundCraft(LocalEquipmentCraftMethod.Ticket));
    }
    private static Task UpgradeTicketSource(LocalEquipmentTicketKind kind,bool closed=false,bool opaque=false)
    {
        var fixture=EquipmentSelectionTests.Fixture();
        var templates=new Templates();
        bool amplify=kind==LocalEquipmentTicketKind.Amplify;
        uint id=amplify?AmplifyTicket:Reinforcer;
        var catalog=new Catalog{Tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty
            .Add(id,new(id,kind,12,[],Hash){ChancePercent=70})};
        var armor=templates.Get(Armor)!;
        var target=new LocalItemAsset(Guid.NewGuid(),armor,1,0,9,new(12345,armor.MaximumDurability),new byte[119].ToImmutableArray(),[]);
        if(amplify)target=LocalEquipmentCraftRules.WithAttributes(target,target.Attributes with {AmplificationType=1,AmplificationValue=12});
        var ticket=templates.Get(id)! with {PvfGiftItem=true,RelativeLifetimeSeconds=2592000,AccountAfterFirstTrade=true,TradePolicy=new(1,true,Hash)};
        var grant=LocalGiftBoxRules.Grant(ticket,2,DateTimeOffset.UtcNow);
        ushort slot=amplify?(ushort)3:(ushort)97;
        var stack=LocalItemTradeRules.AdvanceTransfer(new(Guid.NewGuid(),ticket,2,0,slot,grant.Attributes,grant.Raw119,[]));
        if(opaque)stack=stack with {Raw119=stack.Raw119.SetItem(41,1)};
        var(account,before)=EquipmentSelectionTests.Match(fixture.Account,LocalItemRules.WithItems(fixture.Assets,[target,stack])
            with {BagExpansion=closed?(ushort)0:(ushort)8});
        // Stored inventory may contain unopened slots and opaque bytes. Consumption is stricter.
        LocalAssetsRules.Validate(before,account);
        var command=new LocalEquipmentCraftCommand(2,amplify?LocalEquipmentCraftMethod.Amplify:LocalEquipmentCraftMethod.Ticket,
            0,9,Armor,MaterialSlot:checked((short)slot)){RawMethod=amplify?(byte)1:(byte)2};
        if(closed||opaque)
        {
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(account,before,command,catalog,templates,0));
            return Task.CompletedTask;
        }
        foreach(int draw in new[]{69999,70000})
        {
            var plan=LocalEquipmentCraftRules.Plan(account,before,command,catalog,templates,draw);
            Check.Equal(draw<70000,plan.Result.Succeeded);
            Check.Equal(before.Gold,plan.Assets.Gold);
            Check.True(LocalItemRules.Same(stack with {Count=1},Item(plan.Assets,id)));
            var expected=draw<70000?LocalEquipmentCraftRules.WithAttributes(target,target.Attributes with {Reinforcement=12}):target;
            Check.True(LocalItemRules.Same(expected,Item(plan.Assets,Armor)));
            LocalEquipmentCraftRules.ValidateTransition(account,before,account.Selected!,plan.Assets,catalog,templates);
            var reset=Replace(plan.Assets,id,row=>row with {Attributes=grant.Attributes});
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(account,before,account.Selected!,reset,catalog,templates));
        }
        return Task.CompletedTask;
    }
    private static Task WearBoundCraft(LocalEquipmentCraftMethod method)
    {
        var fixture=EquipmentSelectionTests.Fixture();
        var templates=new Templates{WearBinding=true};
        var catalog=new Catalog(fixture.Account.Selected!.Town)
        {
            Tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty.Add(AmplifyTicket,
                new(AmplifyTicket,LocalEquipmentTicketKind.Reinforce,12,[],Hash))
        };
        uint id=method==LocalEquipmentCraftMethod.Forge?Weapon:Armor;
        bool ticket=method==LocalEquipmentCraftMethod.Ticket,bead=method==LocalEquipmentCraftMethod.Enchant;
        bool failed=method==LocalEquipmentCraftMethod.Amplify;
        var equipment=templates.Get(id)!;
        var state=new LocalItemTradeState(1,1,true,Hash){BoundByWear=true};
        var row=new LocalItemAsset(Guid.NewGuid(),equipment,1,0,9,new(12345,equipment.MaximumDurability){TradeState=state},
            new byte[119].ToImmutableArray(),[]);
        if(failed)row=LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {AmplificationType=1,Reinforcement=3});
        var cost=templates.Get(ticket?AmplifyTicket:bead?Bead:Material)!;
        var stack=new LocalItemAsset(Guid.NewGuid(),cost,3,0,cost.FirstBagSlot,new(0,0),new byte[119].ToImmutableArray(),[]);
        var before=EquipmentSelectionTests.Match(fixture.Account,LocalItemRules.WithItems(fixture.Assets,[row,stack]));
        var command=ticket?new LocalEquipmentCraftCommand(2,method,0,9,id,MaterialSlot:checked((short)stack.Slot)){RawMethod=2}
            :Command(before.Assets,method,id);
        var plan=LocalEquipmentCraftRules.Plan(before.Account,before.Assets,command,catalog,templates,failed?0:99999);
        Check.Equal(!failed,plan.Result.Succeeded);
        Check.Equal(before.Assets.Gold-(ticket||bead?0:100),plan.Assets.Gold);
        Check.Equal(ticket||bead?2u:1u,Item(plan.Assets,cost.TemplateId).Count);
        var expected=method switch
        {
            LocalEquipmentCraftMethod.Enchant=>row.Attributes with {Enchantment=Card},
            LocalEquipmentCraftMethod.Forge=>row.Attributes with {Forge=1},
            LocalEquipmentCraftMethod.Amplify=>row.Attributes,
            _=>row.Attributes with {Reinforcement=ticket?(byte)12:(byte)1}
        };
        var changed=Item(plan.Assets,id);
        Check.True(LocalItemRules.Same(LocalEquipmentCraftRules.WithAttributes(row,expected),changed));
        Check.Throws<InvalidDataException>(()=>LocalItemTradeRules.AdvanceTransfer(changed));
        Check.True(LocalEquipmentCraftRules.ValidateTransition(before.Account,before.Assets,before.Account.Selected!,plan.Assets,catalog,templates)
            .SetEquals([row.InstanceId]));
        var forged=Replace(plan.Assets,id,x=>x with {Attributes=x.Attributes with {TradeState=null}});
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(before.Account,before.Assets,
            before.Account.Selected!,forged,catalog,templates));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(before.Account,before.Assets,command,catalog,new Templates(),0));
        foreach(var invalid in new[]{row.Attributes with {TradeState=state with {Completed=0}},
            row.Attributes with {TradeState=state with {ResourceHash=OtherHash}},row.Attributes with {Locked=true}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(before.Account,
                Replace(before.Assets,id,x=>x with {Attributes=invalid}),command,catalog,templates,0));
        return Task.CompletedTask;
    }
    private static Task CardUpgradeProbability()
    {
        string source = """
            [upgrade infos]
            [upgrade info]
            0 100 0 0 0 0
            [upgrade info]
            1 80 100 0 0 0
            [upgrade info]
            2 60 100 0 0 0
            [upgrade info]
            3 40 80 100 0 0
            [upgrade info]
            6 40 80 100 0 0
            [/upgrade infos]
            """;
        var rates = Serve100.Infrastructure.Resources.LocalCardUpgradeCatalog.ParseUpgradeRates(source);
        if (rates.Count != 5 || !rates[0].AsSpan().SequenceEqual(new byte[]{100,0,0,0,0})
            || !rates[2].AsSpan().SequenceEqual(new byte[]{60,100,0,0,0})
            || !rates[6].AsSpan().SequenceEqual(new byte[]{40,80,100,0,0}))
            throw new Exception("Card upgrade probability rows differ from the PVF");
        return Task.CompletedTask;
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        foreach(var test in TradedBeadTests.MySqlCases())yield return test;
        yield return ("Card upgrade C595 MySQL commits one target, 3 materials, unchanged gold and a paid-material failure",LocalCardUpgradeTests.MySql);
        foreach(var test in EquipmentAmalgamationActualPairTests.Cases())yield return test;
        foreach(var test in EquipmentAmalgamationLegacyMySqlTests.Cases())yield return test;
        yield return ("Equipment separation C1739 MySQL rollback replay and reconnect",EquipmentAmalgamationTests.MySqlSeparation);
        yield return ("Mythology transformation MySQL rollback replay and cold complete equipment",MythologyTransformTests.MySql);
        yield return ("Mythology transformation special lobby MySQL scene proof rollback replay and cold restore",MythologyTransformTests.MySqlChannelLobby);
        yield return ("Equipment inheritance MySQL NPC and portable rollback replay cold read",EquipmentInheritanceTests.MySql);
        yield return ("Equipment amalgamation C1740 MySQL rollback replay and restored native attribute rows",EquipmentAmalgamationTests.MySqlReroll);
        yield return ("Equipment amalgamation MySQL rollback replay and restored native rows for scent and film",EquipmentAmalgamationTests.MySqlRoundTrips);
        foreach(var test in CommerceIntegrationTests.EquipmentSelectionCases())yield return test;
        foreach(var test in EquipmentSelectionTransactionTests.MySqlCases())yield return test;
        foreach(var test in LocalTitleEnchantTransactionTests.MySqlCases())yield return test;
        foreach(var test in CommerceIntegrationTests.EquipmentCraftCases())yield return test;
    }
    private static LocalItemAsset Item(LocalAssetsSnapshot assets,uint id)=>LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==id);
    private static async Task PortableDevices()
    {
        await using var f=await Seed("portable-devices");
        var templates=new Templates();
        foreach(var (method,device) in new[]{(LocalEquipmentCraftMethod.Reinforce,Reinforcer),(LocalEquipmentCraftMethod.Amplify,Amplifier)})
        {
            var before=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
                [new LocalAssetGrant(templates.Get(device)!,2,new(0,0))],new());
            if(method==LocalEquipmentCraftMethod.Amplify)
                before=Replace(before,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,
                    row.Attributes with {AmplificationType=1,AmplificationValue=12}));
            var target=Item(before,Weapon);var source=Item(before,device);
            var command=new LocalEquipmentCraftCommand(1,method,0,target.Slot,Weapon,
                MaterialSlot:checked((short)source.Slot),Npc:-1);
            var catalog=new Catalog {PortableDevices=ImmutableDictionary<uint,LocalEquipmentPortableDefinition>.Empty.Add(device,
                new(device,method,1,100,Hash){MaximumUpgradeLevel=6})};
            var tooHigh=Replace(before,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=7}));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,tooHigh,command,catalog,templates,99999));
            var success=LocalEquipmentCraftRules.Plan(f.Account,before,command,catalog,templates,99999);
            Check.True(success.Result.Succeeded);
            Check.Equal((byte)1,Item(success.Assets,Weapon).Attributes.Reinforcement);
            Check.Equal(1u,Item(success.Assets,device).Count);
            Check.Equal(before.Gold,success.Assets.Gold);
            Check.Equal(Item(before,Material).Count,Item(success.Assets,Material).Count);
            Check.Equal(1,catalog.QuoteCalls);
            long expires=DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
            LocalItemAsset WithExpiry(LocalItemAsset row,long end)
            {
                var raw=row.Raw119.ToArray();
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)end));
                return row with {Template=row.Template with {PvfGiftItem=true,FatigueTimeMonthlyDeletion=true},
                    Attributes=row.Attributes with {ExpiresAt=end},Raw119=raw.ToImmutableArray()};
            }
            var timed=Replace(before,device,row=>WithExpiry(row,expires));
            Check.True(LocalItemRules.OrdinaryNew(Item(timed,device)),"Timed device must preserve a valid expiry core");
            foreach(int draw in new[]{99999,0})
            {
                var timedPlan=LocalEquipmentCraftRules.Plan(f.Account,timed,command,catalog,templates,draw);
                Check.Equal(draw==99999,timedPlan.Result.Succeeded);
                var remaining=Item(timedPlan.Assets,device);
                Check.Equal(source.InstanceId,remaining.InstanceId);Check.Equal(1u,remaining.Count);
                Check.Equal((long?)expires,remaining.Attributes.ExpiresAt);
                Check.Equal(before.Gold,timedPlan.Assets.Gold);
                Check.Equal(Item(before,Material).Count,Item(timedPlan.Assets,Material).Count);
                LocalEquipmentCraftRules.ValidateTransition(f.Account,timed,f.Account.Selected!,timedPlan.Assets,catalog,templates);
            }
            var expired=Replace(before,device,row=>WithExpiry(row,1));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,expired,command,catalog,templates,99999));
            var failed=LocalEquipmentCraftRules.Plan(f.Account,before,command,catalog,templates,0);
            Check.True(!failed.Result.Succeeded);
            Check.Equal((byte)1,failed.Result.ResultCode);
            Check.Equal(target.Attributes.Reinforcement,Item(failed.Assets,Weapon).Attributes.Reinforcement);
            Check.Equal(1u,Item(failed.Assets,device).Count);
            Check.Equal(before.Gold,failed.Assets.Gold);
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,command with {Npc=1},catalog,templates,99999));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,command,
                new Catalog {PortableDevices=ImmutableDictionary<uint,LocalEquipmentPortableDefinition>.Empty.Add(device,
                    new(device,method,61,100,Hash))},templates,99999));
            var locked=Replace(before,device,row=>row with {Attributes=row.Attributes with {Locked=true}});
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,locked,command,catalog,templates,99999));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,
                command with {Method=method==LocalEquipmentCraftMethod.Reinforce?LocalEquipmentCraftMethod.Amplify:LocalEquipmentCraftMethod.Reinforce},
                catalog,templates,99999));
        }
    }
    private static LocalEquipmentCraftCommand Command(LocalAssetsSnapshot assets,LocalEquipmentCraftMethod method,uint target=Weapon)
    {
        var item=Item(assets,target);return new(1,method,item.Location,item.Slot,target,
            MaterialSlot:method==LocalEquipmentCraftMethod.Enchant?(short)-1:checked((short)Item(assets,Material).Slot),Npc:1,
            SourceSlot:method==LocalEquipmentCraftMethod.Enchant?Item(assets,Bead).Slot:ushort.MaxValue);
    }
    private static LocalAssetsSnapshot Replace(LocalAssetsSnapshot assets,uint id,Func<LocalItemAsset,LocalItemAsset> change)
        =>LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(x=>x.Template.TemplateId==id?change(x):x));
    internal static async Task<QuestCinematicTests.Fixture> Seed(string name,Guid? owner=null,MySqlTestDatabase? database=null)
    {
        var f=database is null?await QuestCinematicTests.Fixture.Create("equipment-craft-"+name,owner):await QuestCinematicTests.Fixture.CreateMySql(owner,database:database);
        try
        {
        var templates=new Templates();
        var grants=new[]{new LocalAssetGrant(templates.Get(Weapon)!,1,new(123456,45)),
            new LocalAssetGrant(templates.Get(Armor)!,1,new(987654,50)),
            new LocalAssetGrant(templates.Get(Material)!,20,new(0,0)),new LocalAssetGrant(templates.Get(Bead)!,3,new(0,0))};
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants.ToImmutableArray(),new(Gold:10000));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        return f;
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static async Task SpecialDurability()
    {
        await using var f=await Seed("special-durability");
        var catalog=new Catalog();var templates=new Templates();
        foreach(ushort slot in new ushort[]{19,20,21,22,23,25})
        foreach(var (maximum,current) in new[]{((ushort)0,(ushort)0),((ushort)45,(ushort)45),((ushort)45,(ushort)0)})
        {
            var input=Replace(f.Assets,Armor,row=>LocalEquipmentCraftRules.WithAttributes(row with
                {Template=row.Template with {WornSlot=slot,MaximumDurability=maximum}},
                row.Attributes with {Durability=current,AmplificationType=1,AmplificationValue=12}));
            var target=Item(input,Armor);var raw=target.Raw119.ToArray();
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11),current);
            input=Replace(input,Armor,row=>row with {Raw119=raw.ToImmutableArray()});
            var plan=LocalEquipmentCraftRules.Plan(f.Account,input,Command(input,LocalEquipmentCraftMethod.Amplify,Armor),catalog,templates,99999);
            Check.True(plan.Result.Succeeded);var after=Item(plan.Assets,Armor);
            Check.Equal((byte)1,after.Attributes.Reinforcement);Check.Equal(target.InstanceId,after.InstanceId);
            Check.Equal(current,after.Attributes.Durability);Check.Equal(maximum,after.Template.MaximumDurability);
            Check.Equal(input.Gold-100,plan.Assets.Gold);Check.Equal(18u,Item(plan.Assets,Material).Count);
        }
        var damaged=Replace(f.Assets,Armor,row=>row with {Attributes=row.Attributes with {Durability=49}});
        var damagedResult=LocalEquipmentCraftRules.Plan(f.Account,damaged,Command(damaged,LocalEquipmentCraftMethod.Reinforce,Armor),catalog,templates,99999);
        Check.True(damagedResult.Result.Succeeded);
        Check.Equal((ushort)49,Item(damagedResult.Assets,Armor).Attributes.Durability);
    }
    private static Task AssertTarget(LocalItemAsset original,LocalItemAsset next)
    {
        Check.Equal(original.InstanceId,next.InstanceId);Check.Equal(original.Template,next.Template);
        Check.Equal(original.Location,next.Location);Check.Equal(original.Slot,next.Slot);
        Check.Equal(original.Attributes.QualitySeed,next.Attributes.QualitySeed);Check.Equal(original.Attributes.Durability,next.Attributes.Durability);
        Check.True(original.Detail.SequenceEqual(next.Detail));return Task.CompletedTask;
    }
    private static async Task Methods()
    {
        var f=await Seed("methods");var catalog=new Catalog();var templates=new Templates();var before=f.Assets;
        var original=Item(before,Weapon);var armor=Item(before,Armor);
        foreach(var method in new[]{LocalEquipmentCraftMethod.Reinforce,LocalEquipmentCraftMethod.Forge,LocalEquipmentCraftMethod.Amplify})
        {
            var input=method==LocalEquipmentCraftMethod.Amplify?Replace(before,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with
                {AmplificationType=1,AmplificationValue=12})):before;
            var plan=LocalEquipmentCraftRules.Plan(f.Account,input,Command(input,method),catalog,templates,99999);
            Check.True(plan.Result.Succeeded);Check.Equal(9900L,plan.Assets.Gold);Check.Equal(18U,Item(plan.Assets,Material).Count);
            var target=Item(plan.Assets,Weapon);await AssertTarget(original,target);Check.True(LocalItemRules.Same(armor,Item(plan.Assets,Armor)));
            Check.Equal((byte)1,method==LocalEquipmentCraftMethod.Forge?target.Attributes.Forge:target.Attributes.Reinforcement);
            Check.Equal((byte)(method==LocalEquipmentCraftMethod.Amplify?1:0),target.Attributes.AmplificationType);
            Check.Equal(1,plan.Assets.Receipts.Count(x=>x.Key.StartsWith("equipment-craft:",StringComparison.Ordinal)));
        }
        var previous=Replace(before,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Enchantment=9999,EnchantUpgradeCount=2}));
        var enchanted=LocalEquipmentCraftRules.Plan(f.Account,previous,Command(previous,LocalEquipmentCraftMethod.Enchant),catalog,templates,0);
        var targetEnchant=Item(enchanted.Assets,Weapon);await AssertTarget(original,targetEnchant);
        Check.Equal(Card,targetEnchant.Attributes.Enchantment);Check.Equal((byte)0,targetEnchant.Attributes.EnchantUpgradeCount);
        Check.Equal(before.Gold,enchanted.Assets.Gold);Check.Equal(2U,Item(enchanted.Assets,Bead).Count);
        Check.True(LocalItemRules.Same(Item(before,Material),Item(enchanted.Assets,Material)));
        var socketed=Replace(before,Weapon,row=>row with {Raw119=row.Raw119.SetItem(60,(byte)2).SetItem(61,(byte)7).SetItem(62,(byte)9)});
        var socketPlan=LocalEquipmentCraftRules.Plan(f.Account,socketed,Command(socketed,LocalEquipmentCraftMethod.Enchant),catalog,templates,0);
        Check.True(socketPlan.Result.Succeeded);var socketTarget=Item(socketPlan.Assets,Weapon);
        Check.Equal((byte)2,socketTarget.Raw119[60]);Check.Equal((byte)7,socketTarget.Raw119[61]);Check.Equal((byte)9,socketTarget.Raw119[62]);
        var level3=Replace(before,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=3}));
        var downgradeCatalog=new Catalog{Cost=catalog.Cost with {FailureWeight=100000,PenaltyType=2,PenaltyLoss=2}};
        var failed=LocalEquipmentCraftRules.Plan(f.Account,level3,Command(level3,LocalEquipmentCraftMethod.Reinforce),downgradeCatalog,templates,0);
        Check.True(!failed.Result.Succeeded);Check.Equal((byte)2,failed.Result.ResultCode);Check.Equal((byte)1,Item(failed.Assets,Weapon).Attributes.Reinforcement);
        Check.Equal(9900L,failed.Assets.Gold);Check.Equal(18U,Item(failed.Assets,Material).Count);await AssertTarget(original,Item(failed.Assets,Weapon));
        var destroyCatalog=new Catalog{Cost=catalog.Cost with {FailureWeight=100000,PenaltyType=3,DestroyRewards=ImmutableDictionary<uint,uint>.Empty.Add(Reward,7)}};
        var destroyed=LocalEquipmentCraftRules.Plan(f.Account,level3,Command(level3,LocalEquipmentCraftMethod.Reinforce),destroyCatalog,templates,0);
        Check.Equal((byte)3,destroyed.Result.ResultCode);Check.True(LocalItemRules.All(destroyed.Assets).All(x=>x.InstanceId!=original.InstanceId));
        Check.Equal(7U,Item(destroyed.Assets,Reward).Count);Check.Equal(9900L,destroyed.Assets.Gold);Check.Equal(18U,Item(destroyed.Assets,Material).Count);
        Check.True(LocalItemRules.Same(armor,Item(destroyed.Assets,Armor)));
    }
    private static async Task UnverifiedProtection()
    {
        var f=await Seed("unverified-protection");var catalog=new Catalog();var templates=new Templates();
        var command=Command(f.Assets,LocalEquipmentCraftMethod.Reinforce) with
            {ProtectionSlot=checked((short)Item(f.Assets,Bead).Slot)};
        foreach(int draw in new[]{0,99999})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,f.Assets,command,catalog,templates,draw));
    }
    private static async Task Rejections()
    {
        var f=await Seed("reject");var catalog=new Catalog();var templates=new Templates();var before=f.Assets;
        var command=Command(before,LocalEquipmentCraftMethod.Reinforce);
        foreach(var mutate in new Func<LocalItemAsset,LocalItemAsset>[]
        {
            row=>row with {Attributes=row.Attributes with {Locked=true}},row=>row with {Raw119=row.Raw119.SetItem(100,1)},
            row=>row with {Detail=[1]},row=>row with {Attributes=row.Attributes with {ExpiresAt=1}},
            row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Durability=0})
        })Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,Replace(before,Weapon,mutate),command,catalog,templates,99999));
        foreach(var bad in new[]{command with {MaterialSlot=checked((short)Item(before,Bead).Slot)},command with {ProtectionSlot=1},
            command with {Npc=2},command with {TemplateId=999},command with {List=12},Command(before,LocalEquipmentCraftMethod.Forge,Armor),
            Command(before,LocalEquipmentCraftMethod.Amplify)})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,bad,catalog,templates,99999));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before with {Gold=99},command,catalog,templates,99999));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,command,new Catalog{EquipmentHash=OtherHash},templates,99999));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,command,new Catalog{Cost=catalog.Cost with {MaterialCount=21}},templates,99999));
        var full=before with {BagExpansion=0};
        full=LocalItemRules.WithItems(full,LocalItemRules.All(full).Concat(Enumerable.Range(122,31).Select(slot=>
            Item(before,Material) with {InstanceId=Guid.NewGuid(),Slot=checked((ushort)slot),Count=1})));
        var risky=new Catalog{Cost=catalog.Cost with {FailureWeight=50000,PenaltyType=3,DestroyRewards=ImmutableDictionary<uint,uint>.Empty.Add(Reward,7)}};
        foreach(int draw in new[]{0,99999})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,full,command,risky,templates,draw));
        var enchantCommand=Command(before,LocalEquipmentCraftMethod.Enchant);
        foreach(var mutate in new Func<LocalItemAsset,LocalItemAsset>[]
        {
            row=>row with {Raw119=row.Raw119.SetItem(100,1)},row=>row with {Raw119=row.Raw119.SetItem(18,255)},
            row=>row with {Attributes=row.Attributes with {Locked=true}},row=>row with {Detail=[1]},
            row=>row with {Attributes=row.Attributes with {EnchantUpgradeCount=2}}
        })Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,Replace(before,Bead,mutate),enchantCommand,catalog,templates,0));
        foreach(var restricted in new[]{catalog.Enchant with {EquipmentTypes=["[coat]"]},catalog.Enchant with {TargetTemplateIds=[Armor]},
            catalog.Enchant with {LimitedTemplateIds=[Armor]},catalog.Enchant with {ResourceHash=OtherHash},
            catalog.Enchant with {TargetRarities=[6,7]}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,enchantCommand,new Catalog{Enchant=restricted},templates,0));
    }
    private static async Task EnchantRarities()
    {
        await using var f=await Seed("enchant-rarities");var templates=new Templates();var before=f.Assets;
        var command=Command(before,LocalEquipmentCraftMethod.Enchant);
        var original=new Catalog();
        foreach(var allowed in new[]{ImmutableArray.Create(4,6,7),ImmutableArray.Create(3,4,5,6,7)})
        {
        var restricted=original.Enchant with {TargetRarities=allowed};
        foreach(int rarity in Enumerable.Range(0,8))
        {
            var catalog=new Catalog{EquipmentRarity=rarity,Enchant=restricted};
            if(!allowed.Contains(rarity))
                Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,before,command,catalog,templates,0));
            else
            {
                var plan=LocalEquipmentCraftRules.Plan(f.Account,before,command,catalog,templates,0);
                Check.Equal(Card,Item(plan.Assets,Weapon).Attributes.Enchantment);
                Check.Equal(Item(before,Bead).Count-1,Item(plan.Assets,Bead).Count);
                Check.Equal(before.Gold,plan.Assets.Gold);
                Check.True(LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,plan.Assets,catalog,templates).SetEquals([Item(before,Weapon).InstanceId]));
                Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(f.Account,before,f.Account.Selected!,plan.Assets,
                    new Catalog{EquipmentRarity=allowed[0]-1,Enchant=restricted},templates));
            }
        }
        }
        var saved=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        Check.Equal(before.Revision,saved.Revision);Check.Equal(before.Gold,saved.Gold);
        Check.True(LocalItemRules.All(before).All(row=>LocalItemRules.Same(row,LocalItemRules.All(saved).Single(next=>next.InstanceId==row.InstanceId))));
    }
    private static async Task DamagedTicket()
    {
        await using var f=await Seed("damaged-ticket");
        var templates=new Templates();
        var catalog=new Catalog{Tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty
            .Add(AmplifyTicket,new(AmplifyTicket,LocalEquipmentTicketKind.Amplify,12,[],Hash){ChancePercent=90})};
        var grants=ImmutableArray.Create(new LocalAssetGrant(templates.Get(Weapon)!,1,new(123,27)),
            new LocalAssetGrant(templates.Get(Weapon)!,1,new(124,0)),
            new LocalAssetGrant(templates.Get(AmplifyTicket)!,1,new(0,0)));
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants,new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var ticket=Item(f.Assets,AmplifyTicket);
        var executor=new LocalEquipmentCraftExecutor(f.Store,catalog,templates,new FoundationExecutor(),()=>0);
        foreach(ushort durability in new ushort[]{27,0})
        {
            var target=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==Weapon&&row.Attributes.Durability==durability);
            var use=new LocalEquipmentCraftCommand(22,LocalEquipmentCraftMethod.Amplify,target.Location,target.Slot,Weapon,
                MaterialSlot:checked((short)ticket.Slot));
            var effect=await executor.ExecuteAsync(use,f.Context(),default);
            Check.True(effect.Prepared is null);
            var rejection=(LocalEquipmentCraftOutcome)effect.Outcome!;
            Check.Equal("Equipment target durability is not full",rejection.Reason);
            Check.Equal((ushort?)7,rejection.ErrorCode);
        }
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
    }
    private static async Task Tickets()
    {
        var f=await Seed("tickets");var templates=new Templates();
        var tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty
            .Add(AmplifyTicket,new(AmplifyTicket,LocalEquipmentTicketKind.Amplify,10,ImmutableArray<(int Value,int Weight)>.Empty,Hash)
                {ChancePercent=90})
            .Add(BookTicket,new(BookTicket,LocalEquipmentTicketKind.Book,0,ImmutableArray.Create((3,50),(4,30),(5,15),(6,5)),Hash));
        var catalog=new Catalog{Tickets=tickets};
        var grants=new[]{
            new LocalAssetGrant(templates.Get(AmplifyTicket)!,1,new(0,0)),
            new LocalAssetGrant(templates.Get(BookTicket)!,1,new(0,0))};
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants.ToImmutableArray(),new(Gold:0));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var amplified=Replace(f.Assets,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {AmplificationType=1,AmplificationValue=12}));
        var target=Item(amplified,Weapon);var ticket=Item(amplified,AmplifyTicket);
        // A ticket in the material slot is the cost; no crafting NPC is involved.
        var use=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Amplify,target.Location,target.Slot,Weapon,
            MaterialSlot:checked((short)ticket.Slot));
        var plan=LocalEquipmentCraftRules.Plan(f.Account,amplified,use,catalog,templates,0);
        Check.True(plan.Result.Succeeded);Check.Equal((byte)10,Item(plan.Assets,Weapon).Attributes.Reinforcement);
        Check.True(LocalItemRules.All(plan.Assets).All(row=>row.Template.TemplateId!=AmplifyTicket));
        Check.Equal(f.Assets.Gold,plan.Assets.Gold);
        // A failed 90% roll keeps the equipment as it was, still consumes the ticket
        // and reports result code 1 so the client does not replay a success effect.
        var failed=LocalEquipmentCraftRules.Plan(f.Account,amplified,use,catalog,templates,99000);
        Check.True(!failed.Result.Succeeded);Check.Equal((byte)1,failed.Result.ResultCode);
        Check.Equal((byte)0,Item(failed.Assets,Weapon).Attributes.Reinforcement);
        Check.Equal((byte)1,Item(failed.Assets,Weapon).Attributes.AmplificationType);
        Check.True(LocalItemRules.All(failed.Assets).All(row=>row.Template.TemplateId!=AmplifyTicket));
        // Named emerald tickets share the fixed12 / 70% native effect. Crossing
        // the probability boundary consumes exactly one ticket in either outcome.
        var emerald=new Catalog{Tickets=tickets.SetItem(AmplifyTicket,
            new(AmplifyTicket,LocalEquipmentTicketKind.Reinforce,12,[],Hash){ChancePercent=70})};
        var emeraldTarget=Item(f.Assets,Weapon);
        var emeraldUse=new LocalEquipmentCraftCommand(2,LocalEquipmentCraftMethod.Ticket,emeraldTarget.Location,
            emeraldTarget.Slot,Weapon,MaterialSlot:checked((short)ticket.Slot)){RawMethod=2};
        foreach(int draw in new[]{69999,70000})
        {
            var result=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,emeraldUse,emerald,templates,draw);
            Check.Equal(draw<70000,result.Result.Succeeded);
            Check.Equal((byte)(draw<70000?12:0),Item(result.Assets,Weapon).Attributes.Reinforcement);
            Check.Equal(f.Assets.Gold,result.Assets.Gold);
            Check.True(LocalItemRules.All(result.Assets).All(row=>row.Template.TemplateId!=AmplifyTicket));
            Check.Equal(emeraldTarget.InstanceId,Item(result.Assets,Weapon).InstanceId);
        }
        // Resource target-level limits must be enforced by the server as well.
        foreach(var (minimum,maximum) in new[]{(61,100),(1,59)})
        {
            var json=System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(emerald.FindEquipmentTicket(AmplifyTicket)))!;
            json["MinimumTargetLevel"]=minimum;json["MaximumTargetLevel"]=maximum;
            var restricted=new Catalog{Tickets=tickets.SetItem(AmplifyTicket,JsonSerializer.Deserialize<LocalEquipmentTicketDefinition>(json.ToJsonString())!)};
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,f.Assets,emeraldUse,restricted,templates,0));
        }
        var clean=Item(f.Assets,Weapon);var book=Item(f.Assets,BookTicket);
        var bookUse=new LocalEquipmentCraftCommand(2,LocalEquipmentCraftMethod.Ticket,clean.Location,clean.Slot,Weapon,
            MaterialSlot:checked((short)book.Slot),Selection:4);
        var bookPlan=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,bookUse,catalog,templates,0);
        var applied=Item(bookPlan.Assets,Weapon);
        Check.Equal((byte)4,applied.Attributes.AmplificationType);Check.Equal((byte)0,applied.Attributes.AmplificationValue);
        Check.Equal((byte)3,applied.Attributes.Reinforcement);
        Check.True(LocalItemRules.All(bookPlan.Assets).All(row=>row.Template.TemplateId!=BookTicket));
        var existing=Item(amplified,Weapon);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,amplified,
            bookUse with {List=existing.Location,Slot=existing.Slot,Selection=1},catalog,templates,0));
    }
    private static async Task MythicBook()
    {
        await using var f=await Seed("mythic-book");var templates=new Templates();
        var tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty
            .Add(BookTicket,new(BookTicket,LocalEquipmentTicketKind.Book,0,ImmutableArray.Create((3,50),(4,30),(5,15),(6,5)),Hash));
        var catalog=new Catalog{Tickets=tickets};
        var state=new LocalMythologyState(Hash,3,1,2,3);
        var raw=new byte[119];state.Bytes().CopyTo(raw,114);
        var grants=new[]{
            new LocalAssetGrant(templates.Get(Mythic)!,1,new LocalItemAttributes(700001,50){Mythology=state},raw.ToImmutableArray()),
            new LocalAssetGrant(templates.Get(BookTicket)!,1,new(0,0))};
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants.ToImmutableArray(),new(Gold:0));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var target=Item(f.Assets,Mythic);var book=Item(f.Assets,BookTicket);
        Check.True(LocalMythologyRules.SupportedNew(target),"The preserved mythology fixture must have a complete valid core and tail");
        var use=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Ticket,target.Location,target.Slot,Mythic,
            MaterialSlot:checked((short)book.Slot),Selection:4);
        var plan=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,use,catalog,templates,0);
        var applied=Item(plan.Assets,Mythic);
        Check.True(plan.Result.Succeeded);Check.Equal((byte)4,applied.Attributes.AmplificationType);
        Check.Equal(state,applied.Attributes.Mythology);Check.True(applied.Raw119.AsSpan(114,5).SequenceEqual(state.Bytes()));
        Check.True(LocalItemRules.All(plan.Assets).All(row=>row.Template.TemplateId!=BookTicket));
        LocalEquipmentCraftRules.ValidateTransition(f.Account,f.Assets,f.Account.Selected!,plan.Assets,catalog,templates);
        Check.Equal((ushort)0,applied.Attributes.AmplificationValue);
        // The next independent request observes the committed asset revision.
        using var bookWrite=await f.Store.PrepareEquipmentCraftAsync(f.Account,f.Assets,plan.Assets,catalog,templates,default);
        bookWrite.Commit();
        var upgraded=LocalEquipmentCraftRules.Plan(bookWrite.ProposedAccount,bookWrite.ProposedAssets,
            Command(bookWrite.ProposedAssets,LocalEquipmentCraftMethod.Amplify,Mythic) with {Sequence=2},catalog,templates,99999);
        Check.True(upgraded.Result.Succeeded);
        Check.Equal(checked((byte)(applied.Attributes.Reinforcement+1)),Item(upgraded.Assets,Mythic).Attributes.Reinforcement);
        Check.Equal(state,Item(upgraded.Assets,Mythic).Attributes.Mythology);
        LocalEquipmentCraftRules.ValidateTransition(bookWrite.ProposedAccount,bookWrite.ProposedAssets,
            bookWrite.ProposedAccount.Selected!,upgraded.Assets,catalog,templates);
        var invalidBook=new Catalog{Tickets=tickets.SetItem(BookTicket,
            new(BookTicket,LocalEquipmentTicketKind.Book,0,[],Hash){BookAction=-1})};
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,f.Assets,use,invalidBook,templates,0));
        var broken=Replace(f.Assets,Mythic,row=>row with {Raw119=row.Raw119.SetItem(114,(byte)9)});
        Check.True(!LocalMythologyRules.SupportedNew(Item(broken,Mythic)));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,broken,use,catalog,templates,0));
    }
    private static async Task MythicCraft()
    {
        await using var f=await Seed("mythic-craft");var templates=new Templates();
        var tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty
            .Add(Reinforcer,new(Reinforcer,LocalEquipmentTicketKind.Reinforce,10,[],Hash))
            .Add(AmplifyTicket,new(AmplifyTicket,LocalEquipmentTicketKind.Amplify,10,[],Hash));
        var catalog=new Catalog{Tickets=tickets};
        var state=new LocalMythologyState(Hash,3,1,2,3);var raw=new byte[119];
        state.Bytes().CopyTo(raw,114);System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11),50);
        var mythic=templates.Get(Mythic)! with {MaximumDurability=50};
        var grants=new[]{
            new LocalAssetGrant(mythic,1,new LocalItemAttributes(700001,50){Mythology=state},raw.ToImmutableArray()),
            new LocalAssetGrant(templates.Get(Reinforcer)!,1,new(0,0)),
            new LocalAssetGrant(templates.Get(AmplifyTicket)!,1,new(0,0))};
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants.ToImmutableArray(),new(Gold:0));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var target=Item(f.Assets,Mythic);
        var reinforced=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,Command(f.Assets,LocalEquipmentCraftMethod.Reinforce,Mythic),catalog,templates,99999);
        Check.True(reinforced.Result.Succeeded);var reinforcedTarget=Item(reinforced.Assets,Mythic);
        Check.Equal((byte)1,reinforcedTarget.Attributes.Reinforcement);
        Check.Equal(state,reinforcedTarget.Attributes.Mythology);
        Check.True(reinforcedTarget.Raw119.AsSpan(114,5).SequenceEqual(state.Bytes()));
        var amplifiedInput=Replace(f.Assets,Mythic,row=>LocalEquipmentCraftRules.WithAttributes(row,
            row.Attributes with {AmplificationType=1,AmplificationValue=12}));
        var amplified=LocalEquipmentCraftRules.Plan(f.Account,amplifiedInput,Command(amplifiedInput,LocalEquipmentCraftMethod.Amplify,Mythic),catalog,templates,99999);
        Check.True(amplified.Result.Succeeded);var amplifiedTarget=Item(amplified.Assets,Mythic);
        Check.Equal((byte)1,amplifiedTarget.Attributes.Reinforcement);
        Check.Equal(state,amplifiedTarget.Attributes.Mythology);
        var reinforceTicket=Item(f.Assets,Reinforcer);
        var reinforcedByTicket=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,
            new LocalEquipmentCraftCommand(2,LocalEquipmentCraftMethod.Ticket,target.Location,target.Slot,Mythic,
                MaterialSlot:checked((short)reinforceTicket.Slot),Npc:1),catalog,templates,0);
        Check.True(reinforcedByTicket.Result.Succeeded);
        Check.Equal((byte)10,Item(reinforcedByTicket.Assets,Mythic).Attributes.Reinforcement);
        Check.Equal(state,Item(reinforcedByTicket.Assets,Mythic).Attributes.Mythology);
        var amplifyTicket=Item(f.Assets,AmplifyTicket);var amplifiedTargetItem=Item(amplifiedInput,Mythic);
        var amplifiedByTicket=LocalEquipmentCraftRules.Plan(f.Account,amplifiedInput,
            new LocalEquipmentCraftCommand(3,LocalEquipmentCraftMethod.Ticket,amplifiedTargetItem.Location,amplifiedTargetItem.Slot,Mythic,
                MaterialSlot:checked((short)amplifyTicket.Slot),Npc:1),catalog,templates,0);
        Check.True(amplifiedByTicket.Result.Succeeded);
        Check.Equal((byte)10,Item(amplifiedByTicket.Assets,Mythic).Attributes.Reinforcement);
        Check.Equal(state,Item(amplifiedByTicket.Assets,Mythic).Attributes.Mythology);
    }
    // The archive registration decides what each book may do to a target: invest
    // requires clean equipment, twist keeps the level and random upgrade supplies it.
    private static async Task BookActions()
    {
        var f=await Seed("book-actions");var templates=new Templates();
        var tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty
            .Add(InvestBook,new(InvestBook,LocalEquipmentTicketKind.Book,0,ImmutableArray<(int Value,int Weight)>.Empty,Hash)
                {BookAction=0,BookOption=5,BookMaterialCount=2})
            .Add(TwistBook,new(TwistBook,LocalEquipmentTicketKind.Book,0,ImmutableArray<(int Value,int Weight)>.Empty,Hash)
                {BookAction=1,BookOption=5,BookMaximumUpgradeLevel=5})
            .Add(RandomBook,new(RandomBook,LocalEquipmentTicketKind.Book,0,ImmutableArray.Create((3,50),(4,30),(5,15),(6,5)),Hash)
                {BookAction=2,BookOption=6,BookTypeWeights=ImmutableArray.Create((1,1),(2,1),(3,1),(4,1))});
        var catalog=new Catalog{Tickets=tickets};
        var grants=new[]{
            new LocalAssetGrant(templates.Get(InvestBook)!,2,new(0,0)),
            new LocalAssetGrant(templates.Get(TwistBook)!,1,new(0,0)),
            new LocalAssetGrant(templates.Get(RandomBook)!,1,new(0,0))};
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants.ToImmutableArray(),new(Gold:0));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        LocalEquipmentCraftCommand Use(LocalAssetsSnapshot assets,uint book,byte action,int selection)
        {
            var target=Item(assets,Weapon);var source=Item(assets,book);
            return new(1,LocalEquipmentCraftMethod.Ticket,target.Location,target.Slot,Weapon,
                MaterialSlot:checked((short)source.Slot),Selection:selection){BookAction=action};
        }
        // Invest cleans nothing beyond assigning an attribute and consumes its two books.
        var investUse=Use(f.Assets,InvestBook,0,3);
        var invested=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,investUse,catalog,templates,0);
        var clean=Item(invested.Assets,Weapon);
        Check.True(invested.Result.Succeeded);Check.Equal((byte)3,clean.Attributes.AmplificationType);
        Check.Equal((byte)0,clean.Attributes.Reinforcement);
        Check.True(LocalItemRules.All(invested.Assets).All(row=>row.Template.TemplateId!=InvestBook));
        var amplified=Replace(f.Assets,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with
            {AmplificationType=1,AmplificationValue=12,Reinforcement=5}));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,amplified,
            Use(amplified,InvestBook,0,3),catalog,templates,0));
        var twistUse=Use(amplified,TwistBook,1,2);
        // Twist redirects an existing amplification and keeps its level untouched.
        var twisted=LocalEquipmentCraftRules.Plan(f.Account,amplified,twistUse,catalog,templates,0);
        var result=Item(twisted.Assets,Weapon);
        Check.Equal((byte)2,result.Attributes.AmplificationType);Check.Equal((byte)5,result.Attributes.Reinforcement);
        Check.True(LocalItemRules.All(twisted.Assets).All(row=>row.Template.TemplateId!=TwistBook));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,amplified,
            twistUse with {Selection=1},catalog,templates,0));
        var tooHigh=Replace(amplified,Weapon,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=6}));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,tooHigh,
            Use(tooHigh,TwistBook,1,2),catalog,templates,0));
        // A random upgrade book owns its weighted levels and reads the random option.
        var randomUse=Use(f.Assets,RandomBook,2,6);
        var upgraded=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,randomUse,catalog,templates,0,rewardSeed:1);
        var randomTarget=Item(upgraded.Assets,Weapon);
        Check.Equal((byte)2,randomTarget.Attributes.AmplificationType);
        Check.True(randomTarget.Attributes.Reinforcement is >=3 and <=6);
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,f.Assets,
            randomUse with {Selection=5},catalog,templates,0));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,f.Assets,
            Use(f.Assets,TwistBook,2,2),catalog,templates,0));
    }
    private static async Task Remodel()
    {
        var f=await Seed("remodel");var templates=new Templates();var catalog=new Catalog();
        var grants=new[]{new LocalAssetGrant(templates.Get(Wise)!,1,new(123457,45))};
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants.ToImmutableArray(),new(Gold:0));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        // Wisdom products carry an opaque five-byte custom ability that remodeling must preserve.
        var detail=ImmutableArray.Create((byte)1,(byte)2,(byte)3,(byte)4,(byte)5);
        var wise=Replace(f.Assets,Wise,row=>row with {Detail=detail});
        var command=Command(wise,LocalEquipmentCraftMethod.Remodel,Wise);
        var plan=LocalEquipmentCraftRules.Plan(f.Account,wise,command,catalog,templates,99999);
        var target=Item(plan.Assets,Wise);
        Check.True(plan.Result.Succeeded);Check.Equal((byte)0,plan.Result.ResultCode);
        Check.Equal((byte)1,target.Attributes.Reinforcement);Check.True(target.Detail.SequenceEqual(detail));
        Check.Equal(9900L,plan.Assets.Gold);Check.Equal(18U,Item(plan.Assets,Material).Count);
        Check.Equal(1,plan.Assets.Receipts.Count(x=>x.Key.StartsWith("equipment-craft:",StringComparison.Ordinal)));
        var level3=Replace(wise,Wise,row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=3}));
        var keepCatalog=new Catalog{Cost=catalog.Cost with {FailureWeight=100000,
            RemodelPenalties=ImmutableArray.Create((0,80000),(1,20000))}};
        var kept=LocalEquipmentCraftRules.Plan(f.Account,level3,command,keepCatalog,templates,0);
        Check.True(!kept.Result.Succeeded);Check.Equal((byte)1,kept.Result.ResultCode);
        Check.Equal((byte)3,Item(kept.Assets,Wise).Attributes.Reinforcement);
        Check.Equal(9900L,kept.Assets.Gold);Check.Equal(18U,Item(kept.Assets,Material).Count);
        var lost=LocalEquipmentCraftRules.Plan(f.Account,level3,command,keepCatalog,templates,0,rewardSeed:80000);
        Check.True(!lost.Result.Succeeded);Check.Equal((byte)2,lost.Result.ResultCode);
        Check.Equal((byte)2,Item(lost.Assets,Wise).Attributes.Reinforcement);
        Check.True(Item(lost.Assets,Wise).Detail.SequenceEqual(detail));
        var destroyCatalog=new Catalog{Cost=catalog.Cost with {FailureWeight=100000,
            RemodelPenalties=ImmutableArray.Create((-1,50000),(0,50000)),
            DestroyRewards=ImmutableDictionary<uint,uint>.Empty.Add(Reward,3)}};
        var destroyed=LocalEquipmentCraftRules.Plan(f.Account,level3,command,destroyCatalog,templates,0);
        Check.Equal((byte)3,destroyed.Result.ResultCode);
        Check.True(LocalItemRules.All(destroyed.Assets).All(row=>row.Template.TemplateId!=Wise));
        Check.Equal(3U,Item(destroyed.Assets,Reward).Count);
        Check.Equal(9900L,destroyed.Assets.Gold);Check.Equal(18U,Item(destroyed.Assets,Material).Count);
        foreach(var mutate in new Func<LocalItemAsset,LocalItemAsset>[]
        {
            row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=31}),
            row=>LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {AmplificationType=1,AmplificationValue=5}),
            row=>row with {Detail=ImmutableArray.Create((byte)1)}
        })Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,Replace(wise,Wise,mutate),command,catalog,templates,99999));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,wise,command,
            new Catalog{WiseRemodel=false},templates,99999));
    }
    private static async Task Storage()
    {
        var f=await Seed("storage");var catalog=new Catalog();var templates=new Templates();var before=f.Assets;
        var command=Command(before,LocalEquipmentCraftMethod.Reinforce);
        var plan=LocalEquipmentCraftRules.Plan(f.Account,before,command,catalog,templates,99999).Assets;
        async Task Reject(LocalAssetsSnapshot next,bool generic=false)
        {
            await Check.ThrowsAsync<InvalidDataException>(async()=>
            {using var write=generic?await f.Store.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,next,default)
                :await f.Store.PrepareEquipmentCraftAsync(f.Account,before,next,catalog,templates,default);});
        }
        await Reject(plan,generic:true);await Reject(plan with {Receipts=before.Receipts},generic:true);
        await Reject(plan with {Gold=plan.Gold+1});
        var receipt=plan.Receipts.Single(x=>!before.Receipts.ContainsKey(x.Key));
        var input=JsonSerializer.Deserialize<LocalEquipmentCraftInput>(receipt.Value.Input)!;
        await Reject(plan with {Receipts=plan.Receipts.SetItem(receipt.Key,receipt.Value with
            {Input=JsonSerializer.Serialize(input with {Draw=0})})});
        await Reject(plan with {Receipts=plan.Receipts.SetItem(receipt.Key,receipt.Value with
            {Input=JsonSerializer.Serialize(input with {Quote=input.Quote with {Gold=0}})})});
        using(await f.Store.PrepareEquipmentCraftAsync(f.Account,before,plan,catalog,templates,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        await Check.ThrowsAsync<OperationCanceledException>(async()=>
        {using var write=await f.Store.PrepareEquipmentCraftAsync(f.Account,before,plan,catalog,templates,new CancellationToken(true));});
        f.Sql("CREATE TRIGGER reject_equipment_craft BEFORE UPDATE OF attributes_json ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'craft rollback'); END");
        try
        {await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.Store.PrepareEquipmentCraftAsync(f.Account,before,plan,catalog,templates,default);write.Commit();});}
        finally{f.Sql("DROP TRIGGER reject_equipment_craft");}
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        async Task Commit(LocalAssetsSnapshot next)
        {using var write=await f.Store.PrepareEquipmentCraftAsync(f.Account,f.Assets,next,catalog,templates,default);write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        await Commit(plan);
        var afterReinforce=f.Assets;Check.Equal((byte)1,Item(afterReinforce,Weapon).Attributes.Reinforcement);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await f.Store.PrepareEquipmentCraftAsync(f.Account,before,plan,catalog,templates,default);});
        var forge=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,Command(f.Assets,LocalEquipmentCraftMethod.Forge),catalog,templates,99999);
        await Commit(forge.Assets);
        var enchant=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,Command(f.Assets,LocalEquipmentCraftMethod.Enchant),catalog,templates,0);
        await Commit(enchant.Assets);
        var retired=f.Account;var saved=f.Assets;await f.Reconnect(Guid.NewGuid());
        Check.Equal(9800L,f.Assets.Gold);Check.Equal(16U,Item(f.Assets,Material).Count);Check.Equal(2U,Item(f.Assets,Bead).Count);
        var target=Item(f.Assets,Weapon);Check.Equal((byte)1,target.Attributes.Reinforcement);Check.Equal((byte)1,target.Attributes.Forge);
        Check.Equal(Card,target.Attributes.Enchantment);Check.Equal((byte)0,target.Attributes.EnchantUpgradeCount);
        Check.True(LocalItemRules.All(saved).All(old=>LocalItemRules.All(f.Assets).Any(row=>LocalItemRules.Same(old,row))));
        Check.Equal(3,f.Assets.Receipts.Count(x=>x.Key.StartsWith("equipment-craft:",StringComparison.Ordinal)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await f.Store.PrepareEquipmentCraftAsync(retired,saved,saved,catalog,templates,default);});
    }
    private static async Task UnsealedInitialSealedCraft()
    {
        await using var f=await Seed("unsealed-initial-sealed");
        var catalog=new Catalog();var templates=new Templates();
        var sealedTemplate=templates.Get(Armor)! with {PvfGiftItem=true,InitialSealed=true};
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [LocalGiftBoxRules.Grant(sealedTemplate,1,DateTimeOffset.UtcNow,12345)],new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var row=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==Armor&&x.Template.InitialSealed);
        Check.Equal((byte)1,row.Attributes.Binding);
        var equip=LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,new(1,0,row.Slot,Armor,1,3,17,0,0,uint.MaxValue,0,0));
        using(var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,equip.Next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var worn=f.Assets.Worn.Single(x=>x.Slot==17);
        Check.True(worn.Template.InitialSealed&&worn.Attributes.Binding==0&&worn.Raw119[13]==0);
        var enchantCmd=new LocalEquipmentCraftCommand(2,LocalEquipmentCraftMethod.Enchant,3,17,0,Npc:0,SourceSlot:Item(f.Assets,Bead).Slot);
        var enchanted=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,enchantCmd,catalog,templates,0);
        using(var write=await f.Store.PrepareEquipmentCraftAsync(f.Account,f.Assets,enchanted.Assets,catalog,templates,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(Card,f.Assets.Worn.Single(x=>x.Slot==17).Attributes.Enchantment);
        var unequip=LocalAssetsRules.PlanContainerMove(f.Account,f.Assets,new(3,0,row.Slot,0,1,3,17,Armor,0,uint.MaxValue,0,0));
        using(var write=await f.Store.PrepareAssetsAsync(f.Account,f.Assets,unequip.Next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var bagTarget=LocalItemRules.All(f.Assets).Single(x=>x.InstanceId==row.InstanceId);
        var reinforceCmd=new LocalEquipmentCraftCommand(4,LocalEquipmentCraftMethod.Reinforce,0,bagTarget.Slot,Armor,
            MaterialSlot:checked((short)Item(f.Assets,Material).Slot),Npc:1);
        var reinforced=LocalEquipmentCraftRules.Plan(f.Account,f.Assets,reinforceCmd,catalog,templates,99999);
        using(var write=await f.Store.PrepareEquipmentCraftAsync(f.Account,f.Assets,reinforced.Assets,catalog,templates,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal((byte)1,LocalItemRules.All(f.Assets).Single(x=>x.InstanceId==row.InstanceId).Attributes.Reinforcement);
        var mismatched=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(x=>x.InstanceId==row.InstanceId?x with {Raw119=x.Raw119.SetItem(13,1)}:x));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,mismatched,reinforceCmd,catalog,templates,99999));
    }
    private static async Task ProtectionTickets()
    {
        await using var f=await Seed("protection-tickets");
        var templates=new Templates();
        var catalog=new Catalog
        {
            Cost=new(100,Material,2,50000,3,0,ImmutableDictionary<uint,uint>.Empty.Add(Reward,1)){ResourceHash=Hash},
            ProtectionTickets=ImmutableDictionary<uint,LocalEquipmentProtectionDefinition>.Empty
                .Add(ReinforceProtect,new(ReinforceProtect,LocalEquipmentCraftMethod.Reinforce,0,31,Hash))
                .Add(AmplifyProtect,new(AmplifyProtect,LocalEquipmentCraftMethod.Amplify,0,31,Hash))
        };
        var granted=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [LocalGiftBoxRules.Grant(templates.Get(ReinforceProtect)!,2,DateTimeOffset.UtcNow,0),
             LocalGiftBoxRules.Grant(templates.Get(AmplifyProtect)!,2,DateTimeOffset.UtcNow,0)],new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}

        // 1. +12 weapon reinforce failure with explicit ProtectionSlot: preserved at +0, ticket consumed, no destruction rewards:
        var weapon=Item(f.Assets,Weapon);
        var plus12=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.InstanceId==weapon.InstanceId
            ?LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=12}):row));
        var rpRow=Item(plus12,ReinforceProtect);var apRow=Item(plus12,AmplifyProtect);
        var failReinforce=new LocalEquipmentCraftCommand(10,LocalEquipmentCraftMethod.Reinforce,0,weapon.Slot,Weapon,
            MaterialSlot:checked((short)Item(plus12,Material).Slot),ProtectionSlot:checked((short)rpRow.Slot),Npc:1);
        var planFail=LocalEquipmentCraftRules.Plan(f.Account,plus12,failReinforce,catalog,templates,1000);
        Check.True(!planFail.Result.Succeeded);Check.Equal((byte)2,planFail.Result.ResultCode);Check.Equal((byte)0,planFail.Result.NewLevel);
        Check.Equal(checked((short)rpRow.Slot),planFail.Result.ConsumedProtectionSlot);
        Check.Equal((byte)0,LocalItemRules.All(planFail.Assets).Single(x=>x.InstanceId==weapon.InstanceId).Attributes.Reinforcement);
        Check.Equal(1u,Item(planFail.Assets,ReinforceProtect).Count);
        Check.True(!LocalItemRules.All(planFail.Assets).Any(x=>x.Template.TemplateId==Reward));

        // 2. Success does NOT consume protection ticket:
        var planOk=LocalEquipmentCraftRules.Plan(f.Account,plus12,failReinforce with {Sequence=11},catalog,templates,90000);
        Check.True(planOk.Result.Succeeded);Check.Equal((byte)13,planOk.Result.NewLevel);
        Check.Equal((short?)null,planOk.Result.ConsumedProtectionSlot);
        Check.Equal(2u,Item(planOk.Assets,ReinforceProtect).Count);

        // 3. Wrong ticket kind (amplify protect for reinforce) is rejected:
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,plus12,
            failReinforce with {Sequence=12,ProtectionSlot=checked((short)apRow.Slot)},catalog,templates,1000));

        // 4. +10 amplify failure with ProtectionSlot == -1 auto-matches AmplifyProtect in bag, keeps AmplificationType, resets to +0:
        var ampWeapon=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.InstanceId==weapon.InstanceId
            ?LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=10,AmplificationType=1,AmplificationValue=5}):row));
        var failAmpAuto=new LocalEquipmentCraftCommand(13,LocalEquipmentCraftMethod.Amplify,0,weapon.Slot,Weapon,
            MaterialSlot:checked((short)Item(ampWeapon,Material).Slot),ProtectionSlot:-1,Npc:1);
        var planAmpFail=LocalEquipmentCraftRules.Plan(f.Account,ampWeapon,failAmpAuto,catalog,templates,1000);
        Check.True(!planAmpFail.Result.Succeeded);Check.Equal((byte)2,planAmpFail.Result.ResultCode);Check.Equal((byte)0,planAmpFail.Result.NewLevel);
        Check.Equal(checked((short)apRow.Slot),planAmpFail.Result.ConsumedProtectionSlot);
        var surviving=LocalItemRules.All(planAmpFail.Assets).Single(x=>x.InstanceId==weapon.InstanceId);
        Check.Equal((byte)0,surviving.Attributes.Reinforcement);Check.Equal((byte)1,surviving.Attributes.AmplificationType);
        Check.Equal(1u,Item(planAmpFail.Assets,AmplifyProtect).Count);

        // 5. Sacred amplify protection ticket: takes priority over ordinary amplify ticket (both auto and explicit ordinary slot),
        //    preserves amplification level (+12) with ResultCode=1, and keeps ordinary ticket untouched:
        var sacredCatalog=new Catalog
        {
            Cost=catalog.Cost,
            ProtectionTickets=catalog.ProtectionTickets.Add(SacredAmplifyProtect,
                new(SacredAmplifyProtect,LocalEquipmentCraftMethod.Amplify,0,31,Hash){PreserveLevelOnFailure=true})
        };
        var withSacred=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],
            [LocalGiftBoxRules.Grant(templates.Get(SacredAmplifyProtect)!,2,DateTimeOffset.UtcNow,0)],new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,withSacred,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var amp12=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.InstanceId==weapon.InstanceId
            ?LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=12,AmplificationType=1,AmplificationValue=5}):row));
        var ordAmp=Item(amp12,AmplifyProtect);var sacredRow=Item(amp12,SacredAmplifyProtect);
        Check.True(ordAmp.Slot<sacredRow.Slot);
        foreach(short reqProtSlot in new short[]{-1,checked((short)ordAmp.Slot),checked((short)sacredRow.Slot)})
        {
            var cmd=new LocalEquipmentCraftCommand(20,LocalEquipmentCraftMethod.Amplify,0,weapon.Slot,Weapon,
                MaterialSlot:checked((short)Item(amp12,Material).Slot),ProtectionSlot:reqProtSlot,Npc:1);
            var sacredFail=LocalEquipmentCraftRules.Plan(f.Account,amp12,cmd,sacredCatalog,templates,1000);
            Check.True(!sacredFail.Result.Succeeded);Check.Equal((byte)1,sacredFail.Result.ResultCode);
            Check.Equal((byte)12,sacredFail.Result.PreviousLevel);Check.Equal((byte)12,sacredFail.Result.NewLevel);
            Check.Equal(checked((short)sacredRow.Slot),sacredFail.Result.ConsumedProtectionSlot);
            var kept=LocalItemRules.All(sacredFail.Assets).Single(x=>x.InstanceId==weapon.InstanceId);
            Check.Equal((byte)12,kept.Attributes.Reinforcement);Check.Equal((byte)1,kept.Attributes.AmplificationType);
            Check.Equal((ushort)5,kept.Attributes.AmplificationValue);
            Check.Equal(1u,Item(sacredFail.Assets,SacredAmplifyProtect).Count);
            Check.Equal(ordAmp.Count,Item(sacredFail.Assets,AmplifyProtect).Count);
            Check.True(!LocalItemRules.All(sacredFail.Assets).Any(x=>x.Template.TemplateId==Reward));
            LocalEquipmentCraftRules.ValidateTransition(f.Account,amp12,f.Account.Selected!,sacredFail.Assets,sacredCatalog,templates);
        }

        // 6. Sacred amplify protection ticket is NOT consumed on success:
        var sacredOk=LocalEquipmentCraftRules.Plan(f.Account,amp12,new LocalEquipmentCraftCommand(21,LocalEquipmentCraftMethod.Amplify,0,weapon.Slot,Weapon,
            MaterialSlot:checked((short)Item(amp12,Material).Slot),ProtectionSlot:checked((short)sacredRow.Slot),Npc:1),sacredCatalog,templates,90000);
        Check.True(sacredOk.Result.Succeeded);Check.Equal((byte)13,sacredOk.Result.NewLevel);
        Check.Equal((short?)null,sacredOk.Result.ConsumedProtectionSlot);
        Check.Equal(2u,Item(sacredOk.Assets,SacredAmplifyProtect).Count);

        // 7. Non-destruction downgrade stage (+7 -> +8, PenaltyType=2, PenaltyLoss=3) does NOT consume sacred ticket and still downgrades:
        var downgradeCatalog=new Catalog
        {
            Cost=new(100,Material,2,50000,2,3,ImmutableDictionary<uint,uint>.Empty){ResourceHash=Hash},
            ProtectionTickets=sacredCatalog.ProtectionTickets
        };
        var amp7=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.InstanceId==weapon.InstanceId
            ?LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=7,AmplificationType=1,AmplificationValue=5}):row));
        var downFail=LocalEquipmentCraftRules.Plan(f.Account,amp7,new LocalEquipmentCraftCommand(22,LocalEquipmentCraftMethod.Amplify,0,weapon.Slot,Weapon,
            MaterialSlot:checked((short)Item(amp7,Material).Slot),ProtectionSlot:-1,Npc:1),downgradeCatalog,templates,1000);
        Check.True(!downFail.Result.Succeeded);Check.Equal((byte)2,downFail.Result.ResultCode);Check.Equal((byte)4,downFail.Result.NewLevel);
        Check.Equal((short?)null,downFail.Result.ConsumedProtectionSlot);
        Check.Equal(2u,Item(downFail.Assets,SacredAmplifyProtect).Count);

        // 8. Sacred amplify protection ticket is rejected for reinforcement:
        var rein12=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.InstanceId==weapon.InstanceId
            ?LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=12,AmplificationType=0,AmplificationValue=0}):row));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,rein12,
            new LocalEquipmentCraftCommand(23,LocalEquipmentCraftMethod.Reinforce,0,weapon.Slot,Weapon,
                MaterialSlot:checked((short)Item(rein12,Material).Slot),ProtectionSlot:checked((short)sacredRow.Slot),Npc:1),
            sacredCatalog,templates,1000));
    }
}

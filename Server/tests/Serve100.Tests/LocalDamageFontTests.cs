using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDamageFontTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN shared effect consumes the Dusky Island firecracker in town",DuskyIslandFirecracker);
        yield return("Damage-font C1565 admitted special and native lobbies preserve durable phase and saved town",ChannelTownSelection);
        yield return("Damage-font action203 verifies actual lobby village or Seria scene without borrowing saved town",ChannelTownUse);
        yield return("Damage-font native1545 1546 and1565 independent vectors and malformed selection rejection",Packets);
        yield return("Damage-font selection refusal reports exact bounded fields without issuing a game command",SelectionDiagnostics);
        yield return("Damage-font203 debits exact source once preserves other facts and forbids duplicate invalid or foreign selections",Rules);
        yield return("Damage-font optional profile defaults and complete source metadata remain compatible",Resources);
        yield return("110CN PVF damage font preserves acquisition template eligibility",Client110FontRules);
        yield return("Ozma hard3 party request frame 490021214 parses unlocks selects and projects independently of Siroco",OzmaPartyFrame);
        yield return("Client110 skin selection type6 selects default, 99999999 or owned damage fonts and encodes N1546",BuffDamageFontType6);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual PVF action203 festival fonts and raid cut-in and request frame unlock and select",ActualResources);
        yield return("Raid Siroco coin C251 N219 authentic resource reusable ownership cooldown and MySQL reconnect",RaidCoin);
    }
    private static async Task DuskyIslandFirecracker()
    {
        const uint sourceId=10351704;
        const uint rewardId=490034101;
        var (account,before,_)=Seed();
        var source=Definition().Template with {TemplateId=sourceId,ResourceExpiration=null};
        var reward=source with {TemplateId=rewardId};
        var templates=new SharedEffectTemplates(source,reward);
        before=LocalAssetsRules.PlanGrant(account,before,LocalGiftBoxRules.Grant(source,2,DateTimeOffset.UtcNow));
        before=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row with {InstanceId=Guid.NewGuid()}));
        var slot=before.Items.Single(item=>item.Template.TemplateId==sourceId).Slot;
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var use=new LocalRaidEffectCoinUse(sourceId,slot);
        var definition=new LocalFirecrackerDefinition(source,reward);
        var (character,after)=LocalRaidEffectCoinExecutor.PlanUse(account,before,use,templates,new Towns(),null,now,definition);
        var sourceBefore=before.Items.Single(item=>item.Template.TemplateId==sourceId);
        var sourceAfter=after.Items.Single(item=>item.Template.TemplateId==sourceId);
        Check.Equal(1u,sourceAfter.Count);
        Check.Equal(sourceBefore.InstanceId,sourceAfter.InstanceId);
        Check.Equal(1u,after.Items.Single(item=>item.Template.TemplateId==rewardId).Count);
        Check.Equal(now+100,character.Gameplay.PotionCooldowns["item:10351704"]);
        var current=account with {Selected=character,Characters=[character]};
        foreach(var (snapshot,request,towns,prepared) in new (LocalAccountSnapshot,LocalRaidEffectCoinUse,Towns,LocalFirecrackerDefinition?)[]
        {
            (current,use,new(),definition),
            (account,use with {IsNew=false},new(),definition),
            (account,use with {Slot=120},new(),definition),
            (account,use,new(){Room=true},definition),
            (account,use,new(),null)
        })
            Check.Throws<InvalidDataException>(()=>LocalRaidEffectCoinExecutor.PlanUse(snapshot,before,request,templates,towns,null,now,prepared));
        var locked=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(item=>item==sourceBefore
            ?item with {Attributes=item.Attributes with {Locked=true}}:item));
        Check.Throws<InvalidDataException>(()=>LocalRaidEffectCoinExecutor.PlanUse(account,locked,use,templates,new Towns(),null,now,definition));
        var full=LocalItemRules.WithItems(before,LocalItemRules.All(before).Concat(
            Enumerable.Range(65,56).Select(slot=>sourceBefore with {Slot=(ushort)slot,Count=1,InstanceId=Guid.NewGuid()})));
        Check.Throws<InvalidDataException>(()=>LocalRaidEffectCoinExecutor.PlanUse(account,full,use,templates,new Towns(),null,now,definition));

        var store=new Client110BakalRaidTests.InMemoryBakalMailStore();
        var executor=new LocalRaidEffectCoinExecutor(store,templates,new Towns(),new FoundationExecutor(),definition);
        await using var owner=new GameSession(8,new FirecrackerBootstrap(store,executor));
        store.Seed(account with {OwnerGuid=owner.Id},before with {Owner=owner.Id});
        await owner.SubmitAsync(new ObserveFrameCommand("FirecrackerBoot"));
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_) =>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var handler=LocalRaidEffectCoinModule.Routes().Single().Value;
        var body=new PacketWriter(6).U32(sourceId).U16(slot).Bytes();
        var accepted=await handler.HandleAsync(Request(251,1,body),context,default);
        Check.Equal("LocalRaidEffectCoinUsed",accepted.Outcome);
        Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{251,13,219}));
        Check.Bytes([1,(byte)slot,(byte)(slot>>8),0],frames[0].Body);
        Check.Bytes(Client110FestivalItemsModule.OrdinaryBagPacket188(store.CurrentAssets),frames[1].Body);
        Check.Bytes(LocalRaidEffectCoinPackets.Shared(account.Selected!.Id,sourceId,0),frames[2].Body);
        var committed=store.CurrentAssets;
        Check.Equal(1u,committed.Items.Single(item=>item.Template.TemplateId==sourceId).Count);
        Check.True(committed.Items.Single(item=>item.Template.TemplateId==rewardId).InstanceId!=Guid.Empty);
        frames.Clear();
        var replay=await handler.HandleAsync(Request(251,1,body),context with {NativeRequestIsNew=false},default);
        Check.Equal("LocalRaidEffectCoinRejected",replay.Outcome);
        Check.Bytes([0,1,0],frames.Single().Body);
        Check.Equal(committed,store.CurrentAssets);
    }

    private sealed class FirecrackerBootstrap(Client110BakalRaidTests.InMemoryBakalMailStore store,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"FirecrackerBoot"}
                ?ValueTask.FromResult(new CommandEffect("FirecrackerBoot",new BootOutcome(store.Account,store.CurrentAssets)))
                :inner.ExecuteAsync(command,context,token);
    }

    private sealed class SharedEffectTemplates(params LocalItemTemplate[] templates):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>templates.SingleOrDefault(template=>template.TemplateId==id);
    }

    private static async Task RaidCoin()
    {
        const uint id=LocalRaidEffectCoinExecutor.Item;
        using var resources=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        string path=resources.ReadCommerceIndex("stackable").Entries[id];var script=resources.ReadText(path,1024*1024);
        string hash=resources.Probe(path).Sha256;
        var items=new LocalPvfItemTemplates(resources);
        var template=LocalPvfGiftItemTemplates.Parse(id,false,script,hash,shopProductSource:true);
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,false,script.Replace("300000 ","299999 "),hash,shopProductSource:true));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(id,false,script.Replace("[random reward item]","[waste]"),hash,shopProductSource:true));
        Check.Equal(1,items.Prepare([id]));Check.Equal(template,items.Get(id));
        items.RegisterGiftTemplates([template]);await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var coin=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==id);var use=new LocalRaidEffectCoinUse(id,coin.Slot);
        long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();var towns=new Towns();
        Check.Throws<InvalidDataException>(()=>LocalRaidEffectCoinExecutor.Plan(f.Account,f.Assets,use,items,new Towns{Room=true},null,now));
        Check.Throws<InvalidDataException>(()=>LocalRaidEffectCoinExecutor.Plan(f.Account,f.Assets,use with {IsNew=false},items,towns,null,now));
        var executor=new LocalRaidEffectCoinExecutor(f.AssetsStore,items,towns,new FoundationExecutor());
        await using var owner=new GameSession(8,new Bootstrap(f,executor));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("FontBoot"));
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var handler=LocalRaidEffectCoinModule.Routes().Single().Value;
        var body=new PacketWriter(6).U32(id).U16(coin.Slot).Bytes();
        var accepted=await handler.HandleAsync(Request(251,1,body),context,default);
        Check.Equal("LocalRaidEffectCoinUsed",accepted.Outcome);
        Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{251,219}));
        Check.Bytes(LocalRaidEffectCoinPackets.Accepted(coin.Slot),frames[0].Body);
        byte effect=frames[1].Body[^1];Check.True(effect<=2);
        Check.Bytes(LocalRaidEffectCoinPackets.Shared(f.Account.Selected!.Id,id,effect),frames[1].Body);
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        long firstExpiry=f.Account.Selected!.Gameplay.PotionCooldowns["item:490018229"];
        Check.True(firstExpiry>=now+300000);
        frames.Clear();var rejected=await handler.HandleAsync(Request(251,2,body),context,default);
        Check.Equal("LocalRaidEffectCoinRejected",rejected.Outcome);
        Check.Bytes(LocalRaidEffectCoinPackets.Rejected(),frames.Single().Body);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(firstExpiry,f.Account.Selected!.Gameplay.PotionCooldowns["item:490018229"]);
        Check.Equal(coin.InstanceId,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==id&&row.Count==1).InstanceId);
        Check.Throws<InvalidDataException>(()=>LocalRaidEffectCoinExecutor.Plan(f.Account,f.Assets,use,items,towns,null,firstExpiry-1));
        Check.Equal(firstExpiry+300000,LocalRaidEffectCoinExecutor.Plan(f.Account,f.Assets,use,items,towns,null,firstExpiry).Gameplay.PotionCooldowns["item:490018229"]);
        Check.Equal((id,(ushort)65),LocalRaidEffectCoinPackets.Read(Convert.FromHexString("b515351d4100")));
        Check.Bytes([1,65,0,0],LocalRaidEffectCoinPackets.Accepted(65));Check.Bytes([0,1,0],LocalRaidEffectCoinPackets.Rejected());
        Check.Bytes(Convert.FromHexString("0100b515351d02"),LocalRaidEffectCoinPackets.Shared(1,id,2));
    }
    private static Task ActualResources()
    {
        if(string.IsNullOrWhiteSpace(Program.ExternalFixtures))throw new InvalidDataException("Explicit read-only PVF evidence is required");
        using var resources=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalDamageFontCatalog(resources);Check.Equal(6,catalog.Prepare());
        var giftBoxes=new LocalPvfGiftBoxCatalog(resources);giftBoxes.Prepare([490021199u,490023186u]);
        Check.True(giftBoxes.Get(490021199u) is {RandomUse:true} frameBox&&frameBox.RandomPools.SelectMany(p=>p.Entries).All(e=>e.Reward.UnavailableReason is null));
        Check.True(giftBoxes.Get(490023186u) is {RandomUse:true} auraBox&&auraBox.RandomPools.SelectMany(p=>p.Entries).All(e=>e.Reward.UnavailableReason is null));
        foreach(var (id,kind,skin,expectedPlace) in new[]{(490018228u,LocalSkinSelectionKind.PartyFrame,440000001u,"seria room"),(490020090u,LocalSkinSelectionKind.SkillCutIn,430000157u,"seria room"),(490021214u,LocalSkinSelectionKind.PartyFrame,50008u,"village")})
        {
            var source=catalog.Get(id)!;
            Check.Equal(skin,source.Skin);Check.True(source.Places.Contains(expectedPlace));
            var (account,before,_)=Seed();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var next=LocalAssetsRules.PlanGrant(account,before,LocalGiftBoxRules.Grant(source.Template,1,DateTimeOffset.UtcNow));
            next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row.Template.TemplateId==id?row with {InstanceId=Guid.NewGuid()}:row));
            var slot=LocalItemRules.All(next).Single(row=>row.Template.TemplateId==id).Slot;
            var plan=LocalDamageFontRules.Use(account,next,new(1,slot),catalog,new Towns(),now);
            LocalDamageFontRules.ValidatePlan(account,next,plan);
            Check.True(LocalItemRules.All(plan.Assets).All(row=>row.Template.TemplateId!=id));
            var unlocked=account with {Selected=plan.Character,Characters=[plan.Character]};
            Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Select(account,before,new(2,skin,kind),now));
            var selected=LocalDamageFontRules.Select(unlocked,plan.Assets,new(2,skin,kind),now);
            LocalDamageFontRules.ValidatePlan(unlocked,plan.Assets,selected);
            var state=LocalDamageFontRules.State(selected.Character.Gameplay);
            Check.Equal(skin,kind==LocalSkinSelectionKind.SkillCutIn?state.SelectedCutIn:state.SelectedRequestFrame);
        }
        foreach(var row in new[]{(Source:490708638u,Skin:400000035u),(Source:490708639u,Skin:400000036u),(Source:490709232u,Skin:400000038u)})
        {var source=catalog.Get(row.Source)!;Check.Equal(row.Skin,source.Skin);Check.True(source.Template.ResourceExpiration> DateTimeOffset.UtcNow.ToUnixTimeSeconds());}
        string cutIn=resources.ReadCommerceIndex("skin").Entries[30000];
        Check.Equal("Skin/SkillCutscene/default.skn",cutIn);
        Check.Equal("`skill cutscene`",new GiftResourceScript(resources.ReadText(cutIn,1024*1024)).Section("type"));
        Check.True(catalog.Get(490708649) is null);return Task.CompletedTask;
    }
    private static Task Packets()
    {
        Check.Bytes(Convert.FromHexString("02020001000000000000002384D717000000000000"),LocalDamageFontPackets.Owned([400000035]));
        Check.Bytes(Convert.FromHexString("022384D717"),LocalDamageFontPackets.Selected(400000035));
        var raw=Convert.FromHexString("020000002384D717"+new string('0',72));
        var font=LocalDamageFontPackets.ReadApply(raw);
        Check.Equal(new LocalSkinApplyRequest(2,400000035),font);
        Check.Bytes(new byte[]{1}.Concat(raw).ToArray(),LocalDamageFontPackets.Applied(font));
        Check.Bytes([0,0,0],LocalDamageFontPackets.Rejected());
        foreach(int length in new[]{0,43,45})Check.Throws<ProtocolException>(()=>LocalDamageFontPackets.ReadApply(new byte[length]));
        raw[0]=4;Check.Throws<ProtocolException>(()=>LocalDamageFontPackets.ReadApply(raw));raw[0]=2;
        raw[8]=1;Check.Throws<ProtocolException>(()=>LocalDamageFontPackets.ReadApply(raw));
        var defaultSkillCutIn=Convert.FromHexString("0100000030750000"+new string('0',72));
        var cutIn=LocalDamageFontPackets.ReadApply(defaultSkillCutIn);
        Check.Equal(new LocalSkinApplyRequest(1,30000),cutIn);
        Check.Bytes(new byte[]{1}.Concat(defaultSkillCutIn).ToArray(),LocalDamageFontPackets.Applied(cutIn));
        defaultSkillCutIn[43]=1;Check.Throws<ProtocolException>(()=>LocalDamageFontPackets.ReadApply(defaultSkillCutIn));
        Check.Bytes(Convert.FromHexString("00204E000001DE391A"),LocalDamageFontPackets.PartyFrames(20000,440000001));
        Check.Bytes(Convert.FromHexString("0101001D48A119"),LocalDamageFontPackets.CutIns(430000157,0));
        return Task.CompletedTask;
    }
    private sealed class NoFontSelection:ICommandExecutor
    {
        public int Calls;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {Calls++;throw new InvalidOperationException("Rejected font fields reached the game owner");}
    }
    private static async Task SelectionDiagnostics()
    {
        var executor=new NoFontSelection();await using var owner=new GameSession(8,executor);
        var handler=LocalDamageFontModule.Routes([]).Single(route=>route.Key.Opcode==1565).Value;
        var frames=new List<WirePacket>();var context=new RouteContext(owner,(raw,_)=>
            {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        byte[] combined=new PacketWriter(44).I32(4).U32(0).U32(11).U32(0).U32(22).U32(0).U32(0).U32(0).U32(0).U32(0).U32(33).Bytes();
        byte[] overflow=new PacketWriter(44).I32(2).U32(uint.MaxValue).Raw(new byte[36]).Bytes();
        foreach(var (body,details) in new (byte[],string[])[]
        {
            (combined,["type=4","skin=0","tail=[11,0,22,0,0,0,0,0,33]","type must be 0, 1, 2 or 6","skin must be positive",
                "tail[0] must be 0","tail[2] must be 0","tail[8] must be 0"]),
            (overflow,["type=2","skin=4294967295","tail=[0,0,0,0,0,0,0,0,0]","skin exceeds native signed width"]),
            (new byte[43],["expected=44","actual=43"]),(new byte[45],["expected=44","actual=45"])
        })
        {
            frames.Clear();var result=await handler.HandleAsync(Request(1565,37,body),context,default);
            Check.Equal("LocalDamageFontRejected",result.Outcome);
            foreach(string detail in details)Check.True(result.Detail?.Contains(detail,StringComparison.Ordinal)==true,
                $"Missing font refusal detail '{detail}' in '{result.Detail}'");
            Check.Equal(1,frames.Count);Check.Equal((byte)1,frames[0].Class);Check.Equal((ushort)1565,frames[0].Opcode);
            Check.Equal((ushort)37,frames[0].Sequence);Check.Bytes([0,0,0],frames[0].Body);
            Check.Equal(0,executor.Calls);Check.True(owner.Snapshot.Active);Check.Equal(0L,owner.Snapshot.ProcessedCommands);
        }
    }
    internal sealed class Towns:ILocalTownRoutes
    {
        public bool Room {get;set;}
        public bool IsRoom(ushort town,ushort area)=>Room;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    internal sealed class Catalog(LocalDamageFontDefinition definition):ILocalDamageFontCatalog
    {
        public LocalDamageFontDefinition? Get(uint id)=>id==definition.Template.TemplateId?definition:null;
    }
    internal static LocalDamageFontDefinition Definition()=>new(new LocalItemTemplate(490708638,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64))
        {PvfGiftItem=true,ResourceExpiration=2000000000},400000035,["village"]);
    internal static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,Catalog Catalog) Seed()
    {
        var c=new LocalCharacter(1,0,"FONT",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),30,1,433,311,0,0,new string('C',64))
            {Gameplay=new LocalGameplayProfile([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]);
        var definition=Definition();var next=LocalAssetsRules.PlanGrant(account,before,LocalGiftBoxRules.Grant(definition.Template,2,DateTimeOffset.UtcNow));
        return(account,LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row with {InstanceId=Guid.NewGuid()})),new(definition));
    }
    private static Task Rules()
    {
        var(account,before,catalog)=Seed();var source=before.Items.Single();var towns=new Towns();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var request=new LocalDamageFontUseCommand(1,source.Slot);
        var plan=LocalDamageFontRules.Use(account,before,request,catalog,towns,now);
        LocalDamageFontRules.ValidatePlan(account,before,plan);
        Check.Equal(1u,plan.Assets.Items.Single().Count);Check.Equal(source.InstanceId,plan.Assets.Items.Single().InstanceId);
        Check.True(LocalDamageFontRules.State(plan.Character.Gameplay).Owned.SequenceEqual(new uint[]{400000035}));
        Check.Equal(1u,LocalDamageFontRules.State(plan.Character.Gameplay).Selected);
        var unlocked=account with {Selected=plan.Character,Characters=[plan.Character]};
        Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Use(unlocked,plan.Assets,request,catalog,towns,now));
        Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Select(account,before,new(1,400000035),now));
        var selected=LocalDamageFontRules.Select(unlocked,plan.Assets,new(2,400000035),now);
        LocalDamageFontRules.ValidatePlan(unlocked,plan.Assets,selected);
        Check.Equal(400000035u,LocalDamageFontRules.State(selected.Character.Gameplay).Selected);
        Check.True(LocalItemRules.SameAssets(plan.Assets,selected.Assets));
        var current=unlocked with {Selected=selected.Character,Characters=[selected.Character]};
        var defaultCutIn=new LocalDamageFontSelectCommand(3,30000,LocalSkinSelectionKind.SkillCutIn);
        var cutIn=LocalDamageFontRules.Select(current,selected.Assets,defaultCutIn,now);
        LocalDamageFontRules.ValidatePlan(current,selected.Assets,cutIn);
        Check.Equal(selected.Character,cutIn.Character);Check.True(LocalItemRules.SameAssets(selected.Assets,cutIn.Assets));
        foreach(var invalid in new[]{defaultCutIn with {Skin=30001},defaultCutIn with {Skin=400000035},defaultCutIn with {Kind=LocalSkinSelectionKind.DamageFont}})
            Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Select(current,selected.Assets,invalid,now));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets));
        Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.ValidatePlan(account,before,plan with {Assets=plan.Assets with {Gold=1}}));
        foreach(var invalid in new[]{request with {List=1},request with {Reserved=1},request with {Argument0=1},request with {Argument1=1},request with {Action=204}})
            Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Use(account,before,invalid,catalog,towns,now));
        towns.Room=true;Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Use(account,before,request,catalog,towns,now));
        var locked=source with {Attributes=source.Attributes with {Locked=true}};
        Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Use(account,before with {Items=[locked]},request,catalog,new Towns(),now));
        Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Use(account,before,request,catalog,new Towns(),2000000001));
        Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.ValidateState(new([400000035,400000035],1)));
        Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.ValidateState(new([],400000035)));
        return Task.CompletedTask;
    }
    internal static string Source="""
        [name]
        `字体`
        [grade]
        1
        [rarity]
        3
        [usable job]
        `[all]`
        [/usable job]
        [attach type]
        `[account]`
        [minimum level]
        1
        [weight]
        1
        [stackable type]
        `[waste]` 0
        [expiration date]
        `2030-06-03 06:00:00`
        [action type]
        `[add skin storage]` 400000035
        [/action type]
        [action target]
        `[character]`
        [action usable place]
        `[village]`
        [/action usable place]
        [action expiration info]
        `[unlimit]`
        """;
    private static Task Resources()
    {
        var definition=LocalDamageFontCatalog.Parse(490708638,Source,new string('D',64));Check.Equal(400000035u,definition.Skin);
        Check.Equal(1u,LocalDamageFontRules.State(LocalGameplayProfile.Empty).Selected);
        var json=JsonSerializer.Serialize(LocalGameplayProfile.Empty);Check.True(!json.Contains("DamageFonts"));
        Check.True(JsonSerializer.Deserialize<LocalGameplayProfile>(json)!.DamageFonts is null);
        foreach(string invalid in new[]{Source.Replace("400000035","400000036"),Source.Replace("`[unlimit]`","`[limit]`"),Source+"\n[unknown font field]\n1\n"})
            Check.Throws<InvalidDataException>(()=>LocalDamageFontCatalog.Parse(490708638,invalid,new string('D',64)));
        return Task.CompletedTask;
    }
    private const uint Client110SourceId=490714260, Client110FontSkin=400000054;

    private static string Client110FontArchive(string label)
    {
        string voucher=Source.Replace("400000035","400000054")
            .Replace("`2030-06-03 06:00:00`","`2024-04-04 06:00:00`")
            +"\n[action usable place]\n`[seria room]` `[village]` `[dont use assult]`\n[/action usable place]\n";
        return ResourceCacheTests.Write(label,
            ("list/equipment.lst",Encoding.ASCII.GetBytes("120 `equipment/unused.equ`"),0),
            ("list/stackable.lst",Encoding.ASCII.GetBytes("490714260 `stackable/font.stk` 490714261 `stackable/frame.stk`"),0),
            ("list/skin.lst",Encoding.ASCII.GetBytes("1 `skin/default.skn` 400000054 `skin/font.skn` 400000055 `skin/frame.skn`"),0),
            ("stackable/font.stk",Encoding.ASCII.GetBytes(voucher),0),
            ("stackable/frame.stk",Encoding.ASCII.GetBytes(voucher.Replace("400000054","400000055")),0),
            ("skin/default.skn",Encoding.ASCII.GetBytes("[type]\n`damage font`\n"),0),
            ("skin/font.skn",Encoding.ASCII.GetBytes("[type]\n`damage font`\n"),0),
            ("skin/frame.skn",Encoding.ASCII.GetBytes("[type]\n`party frame`\n[sub type]\n`party request frame`\n"),0));
    }

    private static Task Client110FontRules()
    {
        string path=Client110FontArchive("font-110-qualified");
        bool previous=LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=true;
            using var provider=new PvfResourceProvider(path,budgetPolicy:ResourceBudgetPolicy.Client110);
            var catalog=new LocalDamageFontCatalog(provider);
            var template=new LocalPvfItemTemplates(provider).Get(Client110SourceId)!;
            var (account,_,_)=Seed();
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,0,[]);
            var assets=LocalAssetsRules.PlanGrant(account,empty,LocalGiftBoxRules.Grant(template,2,DateTimeOffset.UtcNow));
            assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row=>row with {InstanceId=Guid.NewGuid(),Slot=118}));
            var source=assets.Items.Single();
            var request=new LocalDamageFontUseCommand(1,source.Slot);
            var plan=LocalDamageFontRules.Use(account,assets,request,catalog,new Towns(),now);
            LocalDamageFontRules.ValidatePlan(account,assets,plan);
            Check.Equal(1u,plan.Assets.Items.Single().Count);
            Check.True(LocalDamageFontRules.State(plan.Character.Gameplay).Owned.SequenceEqual(new[]{Client110FontSkin}));
            var owned=account with {Selected=plan.Character,Characters=[plan.Character]};
            Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Use(owned,plan.Assets,request,catalog,new Towns(),now));
            var locked=LocalItemRules.WithItems(assets,[source with {Attributes=source.Attributes with {Locked=true}}]);
            Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Use(account,locked,request,catalog,new Towns(),now));
            Check.True(catalog.Get(Client110SourceId+1) is null);

            using var legacyProvider=new PvfResourceProvider(path,budgetPolicy:ResourceBudgetPolicy.Default100);
            Check.True(new LocalDamageFontCatalog(legacyProvider).Get(Client110SourceId) is null);
            Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Use(account,assets,request,
                new Catalog(new LocalDamageFontDefinition(template,Client110FontSkin,["village"])),new Towns(),now));

            LocalFixedExpirationPolicy.DisableFixedExpirations=false;
            using var datedProvider=new PvfResourceProvider(path,budgetPolicy:ResourceBudgetPolicy.Client110);
            var datedCatalog=new LocalDamageFontCatalog(datedProvider);
            var datedTemplate=new LocalPvfItemTemplates(datedProvider).Get(Client110SourceId)!;
            Check.True(datedTemplate.ResourceExpiration<=now);
            var dated=LocalAssetsRules.PlanGrant(account,empty,LocalGiftBoxRules.Grant(datedTemplate,1,DateTimeOffset.FromUnixTimeSeconds(1700000000)));
            dated=LocalItemRules.WithItems(dated,LocalItemRules.All(dated).Select(row=>row with {InstanceId=Guid.NewGuid(),Slot=118}));
            LocalDamageFontRules.Use(account,dated,request,datedCatalog,new Towns(),1700000000);
            Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Use(account,dated,request,datedCatalog,new Towns(),now));
        }
        finally {LocalFixedExpirationPolicy.DisableFixedExpirations=previous;}
        return Task.CompletedTask;
    }

    private static Task OzmaPartyFrame()
    {
        const string ozmaSource="""
            [name]
            `浸染黑色的混沌组队申请边框`
            [explain]
            `使用后， 该物品移入皮肤仓库。`
            [grade]
            1
            [rarity]
            2
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[trade]`
            [minimum level]
            1
            [value]
            0
            [icon]
            `Item/stackable/consumption_event.img` 10
            [field image]
            `Item/FieldImage.img` 20
            [stackable type]
            `[waste]` 0
            [move wav]
            `CLOTH_TOUCH`
            [action type]
            `[add skin storage]` 50008
            [/action type]
            [action target]
            `[character]`
            [action expiration info]
            `[unlimit]`
            [action usable place]
            `[village]`
            [/action usable place]
            [stack limit]
            1
            """;
        var definition=LocalDamageFontCatalog.Parse(490021214,ozmaSource,new string('E',64));
        Check.Equal(LocalDamageFontRules.OzmaPartyFrame,definition.Skin);
        Check.True(definition.Places.SequenceEqual(["village"]));
        foreach(string bad in new[]{ozmaSource.Replace("50008","50009"),ozmaSource.Replace("`[trade]`","`[account]`"),ozmaSource.Replace("`[village]`","`[seria room]`"),ozmaSource+"\n[extra]\n1\n"})
            Check.Throws<InvalidDataException>(()=>LocalDamageFontCatalog.Parse(490021214,bad,new string('E',64)));

        // Legacy profile JSON omits OwnsOzmaPartyFrame when false.
        Check.True(!JsonSerializer.Serialize(LocalDamageFontState.Empty).Contains("OwnsOzmaPartyFrame",StringComparison.Ordinal));
        var (account,before,_)=Seed();
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var seeded=LocalAssetsRules.PlanGrant(account,before,LocalGiftBoxRules.Grant(definition.Template,1,DateTimeOffset.UtcNow));
        seeded=LocalItemRules.WithItems(seeded,LocalItemRules.All(seeded).Select(row=>row.Template.TemplateId==490021214?row with {InstanceId=Guid.NewGuid()}:row));
        ushort slot=LocalItemRules.All(seeded).Single(row=>row.Template.TemplateId==490021214).Slot;
        var catalog=new Catalog(definition);
        Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Select(account,seeded,new(1,50008,LocalSkinSelectionKind.PartyFrame),now));
        Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Use(account,seeded,new(1,slot),catalog,new Towns{Room=true},now));

        var used=LocalDamageFontRules.Use(account,seeded,new(1,slot),catalog,new Towns(),now);
        LocalDamageFontRules.ValidatePlan(account,seeded,used);
        var state=LocalDamageFontRules.State(used.Character.Gameplay);
        Check.True(state.OwnsOzmaPartyFrame&&!state.OwnsSirocoPartyFrame);
        var unlocked=account with {Selected=used.Character,Characters=[used.Character]};
        var selected=LocalDamageFontRules.Select(unlocked,used.Assets,new(2,50008,LocalSkinSelectionKind.PartyFrame),now);
        LocalDamageFontRules.ValidatePlan(unlocked,used.Assets,selected);
        Check.Equal(50008u,LocalDamageFontRules.State(selected.Character.Gameplay).SelectedRequestFrame);
        Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Select(unlocked,used.Assets,new(3,LocalDamageFontRules.SirocoPartyFrame,LocalSkinSelectionKind.PartyFrame),now));

        // Coexistence with Siroco party frame allows switching between default, Siroco and Ozma frames.
        var both=unlocked with {Selected=selected.Character with {Gameplay=selected.Character.Gameplay with {DamageFonts=LocalDamageFontRules.State(selected.Character.Gameplay) with {OwnsSirocoPartyFrame=true}}}};
        both=both with {Characters=[both.Selected!]};
        Check.Equal(LocalDamageFontRules.SirocoPartyFrame,LocalDamageFontRules.State(LocalDamageFontRules.Select(both,used.Assets,new(4,LocalDamageFontRules.SirocoPartyFrame,LocalSkinSelectionKind.PartyFrame),now).Character.Gameplay).SelectedRequestFrame);
        Check.Equal(LocalDamageFontRules.OzmaPartyFrame,LocalDamageFontRules.State(LocalDamageFontRules.Select(both,used.Assets,new(5,LocalDamageFontRules.OzmaPartyFrame,LocalSkinSelectionKind.PartyFrame),now).Character.Gameplay).SelectedRequestFrame);
        Check.Equal(LocalDamageFontRules.DefaultRequestFrame,LocalDamageFontRules.State(LocalDamageFontRules.Select(both,used.Assets,new(6,LocalDamageFontRules.DefaultPartyFrame,LocalSkinSelectionKind.PartyFrame),now).Character.Gameplay).SelectedRequestFrame);
        return Task.CompletedTask;
    }
    private static Task BuffDamageFontType6()
    {
        byte[] body=new PacketWriter(44).I32(LocalDamageFontPackets.BuffDamageFontType).U32(400000054).Raw(new byte[36]).Bytes();
        var req=LocalDamageFontPackets.ReadApply(body);
        Check.Equal(6,req.Type);Check.Equal(400000054u,req.Skin);Check.Equal(0u,req.Additional);
        Check.Bytes([6,0x36,0x84,0xD7,0x17],LocalDamageFontPackets.SelectedBuffFont(400000054));
        Check.Equal(45,LocalDamageFontPackets.Applied(req).Length);
        Check.True(!JsonSerializer.Serialize(LocalDamageFontState.Empty).Contains("SelectedBuffFont",StringComparison.Ordinal));

        var (account,assets,_)=Seed();
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // 未拥有 400000054 时拒绝，但允许选默认 1 和 99999999
        Check.Throws<InvalidDataException>(()=>LocalDamageFontRules.Select(account,assets,new(1,400000054,LocalSkinSelectionKind.BuffDamageFont),now));
        var defPlan=LocalDamageFontRules.Select(account,assets,new(2,1,LocalSkinSelectionKind.BuffDamageFont),now);
        LocalDamageFontRules.ValidatePlan(account,assets,defPlan);
        Check.Equal(1u,LocalDamageFontRules.State(defPlan.Character.Gameplay).SelectedBuffFont);
        var clearPlan=LocalDamageFontRules.Select(account,assets,new(3,LocalDamageFontRules.DefaultBuffDamageFont,LocalSkinSelectionKind.BuffDamageFont),now);
        Check.Equal(99999999u,LocalDamageFontRules.State(clearPlan.Character.Gameplay).SelectedBuffFont);

        // 拥有 400000054 后允许选择
        var ownedChar=account.Selected! with {Gameplay=account.Selected!.Gameplay with {DamageFonts=new([400000054],1)}};
        var ownedAcct=account with {Selected=ownedChar,Characters=[ownedChar]};
        var ownedPlan=LocalDamageFontRules.Select(ownedAcct,assets,new(4,400000054,LocalSkinSelectionKind.BuffDamageFont),now);
        LocalDamageFontRules.ValidatePlan(ownedAcct,assets,ownedPlan);
        Check.Equal(400000054u,LocalDamageFontRules.State(ownedPlan.Character.Gameplay).SelectedBuffFont);
        return Task.CompletedTask;
    }
}

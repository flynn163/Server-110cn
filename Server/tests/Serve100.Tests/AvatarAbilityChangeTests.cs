using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class AvatarAbilityChangeTests
{
    private static readonly string Hash=new('A',64);
    private const string Source="[name]\n`Ability box`\n[grade]\n1\n[rarity]\n3\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n[minimum level]\n1\n[stackable type]\n`[etc]` 0\n[avatar select ability change]\n`[all]` `[all]` 4 0\n";
    private const string Target="[equipment type]\n`[hat avatar]`\n[grade]\n4\n[avatar select ability]\n2 `[MAGICAL_ATTACK]` `+` 25 3 `[CAST_SPEED]` `+` 12 4 `[SKILL_LEVEL]` `[swordman]` 41 1\n[/avatar select ability]\n";
    private sealed class Catalog:ILocalAvatarAbilityChangeCatalog
    {
        // This already-owned box has an NPC exchange price. Its C451 use must
        // succeed without charging or requiring those purchase materials again.
        public LocalAvatarAbilityChangeDefinition SourceRule=LocalPvfAvatarAbilityChangeCatalog.ParseSource(7602,
            Source+"[need material]\n10015553 52\n[/need material]\n",Hash);
        public LocalAvatarAbilityChangeTarget TargetRule=LocalPvfAvatarAbilityChangeCatalog.ParseTarget(100,Target,Hash,"");
        public LocalAvatarAbilityChangeDefinition? GetSource(uint id)=>id==7602?SourceRule:null;
        public LocalAvatarAbilityChangeTarget? GetTarget(uint id)=>id==100?TargetRule:null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Avatar ability indexed roots scale beyond32768 with atomic publication and missing IDs",PreparationScale);
        yield return("Avatar ability shared cases reuse immutable selections across batches and isolate invalid skills",SharedCases);
        yield return("Avatar ability451 independent wire vectors and strict resource source choice boundaries",ResourcesAndWire);
        yield return("Avatar ability change preserves complete detail and rejects stale identity locked same skill choices",Rules);
        yield return("Avatar ability advanced rare artifact learned skill options preserve job and source grade eligibility",SkillChoices);
        yield return("Avatar ability all four grades and pants permit eligible unlearned skills without granting ranks",UnlearnedChoices);
    }
    private static Task SharedCases()
    {
        const string head="[equipment type]\n`[hat avatar]`\n[grade]\n4\n";
        const string shared=head+"[ability case index]\n50\n";
        const string valid="[ability case]\n50 2 `[CAST_SPEED]` `+` 12 4 `[SKILL_LEVEL]` `[swordman]` 41 1\n[/ability case]\n";
        const string invalid="[ability case]\n51 4 `[SKILL_LEVEL]` `[common]` 512 1\n[/ability case]\n";
        var index=Enumerable.Range(1,130).ToDictionary(i=>(long)i,_=>"same");
        index[131]="bad";index[132]="conflict";index[133]="inline";index[134]="mixed";
        var texts=new Dictionary<string,string>
        {
            ["skill/abilitydatas.dat"]=invalid+valid,["same"]=shared+"[ability case index]\n050\n",
            ["bad"]=head+"[ability case index]\n51\n",["conflict"]=shared+"[ability case index]\n51\n",
            ["inline"]=Target+"[avatar select ability]\n6 `[SKILL_LEVEL]` `[common]` 511 1\n[/avatar select ability]\n",
            ["mixed"]=Target+"[ability case index]\n50\n"
        };
        var indices=new Dictionary<string,IReadOnlyDictionary<long,string>>{{"equipment",index}};
        var catalog=LocalPvfAvatarAbilityChangeCatalog.Parse(texts,indices);
        Check.Equal(1,catalog.Prepare([1]));
        Check.Equal(131,catalog.Prepare(Enumerable.Range(2,133).Select(i=>(uint)i)));
        var first=catalog.GetTarget(1)!;
        Check.Equal((ushort)41,first.Skills[4]);Check.Equal((ushort)1,first.Jobs[4]);
        Check.True(first.Abilities.SetEquals(new byte[]{2,4}));
        Check.True(ReferenceEquals(first.Skills,catalog.GetTarget(130)!.Skills));
        Check.True(ReferenceEquals(first.Abilities,catalog.GetTarget(65)!.Abilities));
        Check.Equal(3,catalog.UnavailableReasons.Count);
        foreach(uint id in new uint[]{131,132,134})
            Check.True(catalog.GetTarget(id) is null&&catalog.UnavailableReasons.ContainsKey(id));
        var inline=catalog.GetTarget(133)!;
        Check.True(inline.Abilities.SetEquals(new byte[]{6}));Check.Equal((ushort)511,inline.Skills[6]);
        Check.Equal(1,inline.Skills.Count);
        texts["skill/abilitydatas.dat"]=valid+valid;
        var duplicate=LocalPvfAvatarAbilityChangeCatalog.Parse(texts,indices);
        for(int i=0;i<2;i++)Check.Throws<InvalidDataException>(()=>duplicate.Prepare([1]));
        Check.True(duplicate.GetTarget(1) is null);
        return Task.CompletedTask;
    }
    private static Task PreparationScale()
    {
        var index=Enumerable.Range(1,40000).ToDictionary(i=>(long)i,_=>"plain");index[40001]="source";
        var catalog=LocalPvfAvatarAbilityChangeCatalog.Parse(new Dictionary<string,string>{{"source",Source},{"plain","[name]\n`material`\n"}},
            new Dictionary<string,IReadOnlyDictionary<long,string>>{{"stackable",index}});
        Check.Equal(0,catalog.Prepare(Enumerable.Range(1,40000).Select(i=>(uint)i)));
        Check.Throws<InvalidDataException>(()=>catalog.Prepare([40001,0]));
        Check.True(catalog.GetSource(40001) is null);
        Check.Equal(1,catalog.Prepare([40001]));var prepared=catalog.GetSource(40001);
        Check.Equal(1,catalog.Prepare([1,40001,1,40001]));
        Check.Equal(1,catalog.Prepare(Enumerable.Range(50000,40000).Select(i=>(uint)i)));
        foreach(uint invalid in new[]{0u,uint.MaxValue})Check.Throws<InvalidDataException>(()=>catalog.Prepare([invalid]));
        Check.Equal(prepared!,catalog.GetSource(40001)!);return Task.CompletedTask;
    }
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Avatar ability change atomic debit core rollback forgery replay stale owner and reconnect",Storage);
        yield return("Avatar ability451 result retains target identity with avatar refresh before ACK and source bag after",()=>Handler());
        yield return("Avatar ability451 learned skill handler debits once and persists selected core",()=>Handler(true));
        yield return("Avatar ability451 unlearned skill handler uses prepared eligibility and never trains the skill",()=>Handler(true,true));
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual avatar ability three mall sources and native grade4 ordinary choices preserve NPC purchase material metadata",Actual);}
    private static Task ResourcesAndWire()
    {
        byte[] bytes=Convert.FromHexString("410022001A0002006400000003");
        Check.Equal(((ushort)65,1703970u,(ushort)2,100u,(byte)3),LocalAvatarAbilityChangePackets.Read(bytes));
        Check.Bytes([1,2,0,3],LocalAvatarAbilityChangePackets.Accepted(2,3));Check.Bytes([0],LocalAvatarAbilityChangePackets.Rejected());
        foreach(byte[] bad in new[]{bytes[..12],bytes.Concat(new byte[]{0}).ToArray(),Convert.FromHexString("410022001A00E0016400000003"),
            Convert.FromHexString("41000000000002006400000003"),Convert.FromHexString("410022001A00020064000000FF")})
            Check.Throws<ProtocolException>(()=>LocalAvatarAbilityChangePackets.Read(bad));
        var target=LocalPvfAvatarAbilityChangeCatalog.ParseTarget(100,Target,Hash,"");
        Check.True(target.Abilities.SetEquals(new byte[]{2,3,4}));Check.Equal((ushort)41,target.Skills[4]);Check.Equal((ushort)1,target.Jobs[4]);
        string shared="[equipment type]\n`[hat avatar]`\n[grade]\n4\n[ability case index]\n50\n";
        string cases="[ability case]\n50 2 `[MAGICAL_ATTACK]` `+` 25 3 `[CAST_SPEED]` `+` 12 4 `[SKILL_LEVEL]` `[swordman]` 41 1\n[/ability case]\n";
        Check.True(LocalPvfAvatarAbilityChangeCatalog.ParseTarget(100,shared,Hash,cases).Abilities.SetEquals(target.Abilities));
        Check.Throws<InvalidDataException>(()=>LocalPvfAvatarAbilityChangeCatalog.ParseTarget(100,shared,Hash,""));
        var exchange=LocalPvfAvatarAbilityChangeCatalog.ParseSource(7602,Source+"[need material]\n10015553 12\n[/need material]\n",Hash);
        Check.Equal((byte)4,exchange.Grade);Check.Equal(Hash,exchange.Source.ResourceHash);
        foreach(string suffix in new[]{"[need material]\n10015553 0\n[/need material]\n","[need material]\n10015553 12\n",
            "[need material]\n10015553 12 10015553 52\n[/need material]\n","[need material]\n10015553\n[/need material]\n",
            "[use only with period avatar]\n","[hp recovery]\n30\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfAvatarAbilityChangeCatalog.ParseSource(7602,Source+suffix,Hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfAvatarAbilityChangeCatalog.ParseTarget(100,"[equipment type]\n`[hat avatar]`\n[grade]\n4\n",Hash,""));
        Check.True(LocalPvfAvatarAbilityChangeCatalog.ParseTarget(100,Target.Replace("2 `[MAGICAL_ATTACK]` `+` 25 3 `[CAST_SPEED]` `+` 12 ","",StringComparison.Ordinal),Hash,"").Abilities.SetEquals(new byte[]{4}));
        foreach(string badSkill in new[]{"0","-1","512","65536","1.5"})
            Check.Throws<InvalidDataException>(()=>LocalPvfAvatarAbilityChangeCatalog.ParseTarget(100,Target.Replace("41 1",badSkill+" 1"),Hash,""));
        return Task.CompletedTask;
    }
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create()
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            var c=new Catalog();
            var (profile,assets)=AvatarServiceTestSeed.PlanGrant(f.Account,f.Assets,c.SourceRule.Source);
            using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected! with {Gameplay=profile},assets,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
            return(f,c);
        }
        catch
        {
            await f.DisposeAsync();
            throw;
        }
    }
    private static LocalAvatarAbilityChangeCommand Request()=>new(451,3,7602,0,100,3);
    private static LocalAvatarAbilityChangePlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,Catalog c)
        =>LocalAvatarAbilityChangeRules.Plan(account,assets,Request(),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    private static LocalSpecialAsset Avatar(LocalAccountSnapshot a)=>a.Selected!.Gameplay.SpecialAssets.Items.Single();
    private static Task Rules()
    {
        var c=new Catalog();var f=AvatarServiceTestSeed.Materialized(c.SourceRule.Source);var original=Avatar(f.Account);
        // Pure rule input models an existing modified avatar; acquisition remains
        // the strict ordinary creation factory, without granting fabricated detail.
        original=original with {Avatar=original.Avatar! with {Colors=[7,0,0,0],Option=17}};
        f.Account=f.Account with {Selected=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {SpecialAssets=new([original])}}};
        var plan=Plan(f.Account,f.Assets,c);var changed=Avatar(f.Account with {Selected=plan.Character});
        byte[] core=original.Core153.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(core.AsSpan(11),3);
        Check.True(LocalSpecialAssetsRules.Same(original with {Attributes=original.Attributes with {Durability=3},Core153=core.ToImmutableArray()},changed));
        Check.Equal(2u,plan.Assets.Items.Single().Count);Check.Equal(original.InstanceId,changed.InstanceId);
        LocalAvatarAbilityChangeRules.ValidatePlan(f.Account,f.Assets,plan);
        foreach(var bad in new[]{Request() with {SourceTemplate=7603},Request() with {AvatarTemplate=101},Request() with {Ability=2},
            Request() with {Ability=4},Request() with {SourceSlot=66},Request() with {AvatarSlot=1}})
            Check.Throws<InvalidDataException>(()=>LocalAvatarAbilityChangeRules.Plan(f.Account,f.Assets,bad,c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        c.TargetRule=c.TargetRule with {Grade=3};Check.Throws<InvalidDataException>(()=>Plan(f.Account,f.Assets,c));
        c.SourceRule=c.SourceRule with {Inclusive=true};_=Plan(f.Account,f.Assets,c);
        c.SourceRule=c.SourceRule with {Inclusive=false};c.TargetRule=c.TargetRule with {Grade=4};
        foreach(var bad in new[]{original with {Location=3},original with {Attributes=original.Attributes with {Locked=true}},
            original with {Attributes=original.Attributes with {ExpiresAt=1}},original with {Template=original.Template with {ResourceHash=new('B',64)}}})
        {
            var account=f.Account with {Selected=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {SpecialAssets=new([bad])}}};
            Check.Throws<InvalidDataException>(()=>LocalAvatarAbilityChangeRules.Plan(account,f.Assets,Request(),c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }
        Check.Throws<InvalidDataException>(()=>LocalAvatarAbilityChangeRules.ValidatePlan(f.Account,f.Assets,plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}}));
        var forged=plan.Character with {Gameplay=plan.Character.Gameplay with {SpecialAssets=new([changed with {Avatar=changed.Avatar! with {Option=18}}])}};
        Check.Throws<InvalidDataException>(()=>LocalAvatarAbilityChangeRules.ValidatePlan(f.Account,f.Assets,plan with {Character=forged}));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        var(f,c)=await Create();await using var fixture=f;var before=f.Assets;var original=Avatar(f.Account);var plan=Plan(f.Account,f.Assets,c);string facts=await f.ReadFactsAsync();
        using(var discarded=await f.AssetsStore.PrepareAvatarAbilityChangeAsync(f.Account,before,plan,default)){}
        Check.Equal(facts,await f.ReadFactsAsync());
        await f.ExecuteMySqlAsync("CREATE TRIGGER reject_avatar_ability BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='ability rollback'");
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var w=await f.AssetsStore.PrepareAvatarAbilityChangeAsync(f.Account,before,plan,default);w.Commit();});}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_avatar_ability");}
        Check.Equal(facts,await f.ReadFactsAsync());Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.AssetsStore.PrepareAvatarAbilityChangeAsync(f.Account,before,plan with {Character=plan.Character with {Level=99}},default);});
        var executor=new LocalAvatarAbilityChangeExecutor(f.AssetsStore,c,new FoundationExecutor());var effect=await executor.ExecuteAsync(Request(),f.Context(),default);
        using(var prepared=effect.Prepared!){Check.True(prepared.Commit() is null);var outcome=(LocalAvatarAbilityChangeOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalAvatarAbilityChangeStatus.Used,outcome.Result);f.Account=outcome.Account;f.Assets=outcome.Assets!;
            var context=f.Context();context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalAvatarAbilityChangeReplay),outcome.Replay!)}};
            var replay=await executor.ExecuteAsync(Request(),context,default);Check.Equal(LocalAvatarAbilityChangeStatus.Replay,((LocalAvatarAbilityChangeOutcome)replay.Outcome!).Result);Check.True(replay.Prepared is null);}
        Check.Equal(2u,f.Assets.Items.Single().Count);Check.Equal(before.Gold,f.Assets.Gold);
        var committed=Avatar(f.Account);Check.Equal((ushort)3,committed.Attributes.Durability);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var stale=await f.AssetsStore.PrepareAvatarAbilityChangeAsync(f.Account,before,plan,default);});
        await f.Reconnect(Guid.NewGuid());Check.True(LocalSpecialAssetsRules.Same(committed,Avatar(f.Account)));Check.Equal(2u,f.Assets.Items.Single().Count);
        Check.Equal(original.Avatar!.Option,Avatar(f.Account).Avatar!.Option);Check.Throws<InvalidDataException>(()=>Plan(f.Account,f.Assets,c));
    }
    private static Task SkillChoices()
    {
        var c=new Catalog();var f=AvatarServiceTestSeed.Materialized(c.SourceRule.Source);var original=f.Account.Selected!;
        f.Account=f.Account with {Selected=original with {Gameplay=original.Gameplay with
            {Skills=original.Gameplay.Skills.Where(s=>s.Id!=41).Append(new LocalLearnedSkill(41,1,250)).ToImmutableArray()}}};
        var request=Request() with {Ability=4};
        foreach(var (grade,inclusive) in new[]{((byte)2,true),((byte)3,false),((byte)4,false)})
        {
            c.SourceRule=c.SourceRule with {Grade=grade,Inclusive=inclusive};c.TargetRule=c.TargetRule with {Grade=grade};
            var plan=LocalAvatarAbilityChangeRules.Plan(f.Account,f.Assets,request,c,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Check.Equal((ushort)4,Avatar(f.Account with {Selected=plan.Character}).Attributes.Durability);
            Check.Equal(2u,plan.Assets.Items.Single().Count);Check.Equal((byte)1,plan.Character.Gameplay.Skills.Single(s=>s.Id==41).Level);
        }
        var jobs=c.TargetRule.Jobs;c.TargetRule=c.TargetRule with {Jobs=jobs.SetItem(4,2)};
        Check.Throws<InvalidDataException>(()=>LocalAvatarAbilityChangeRules.Plan(f.Account,f.Assets,request,c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        c.TargetRule=c.TargetRule with {Jobs=jobs};f.Account=f.Account with {Selected=original};
        Check.Throws<InvalidDataException>(()=>LocalAvatarAbilityChangeRules.Plan(f.Account,f.Assets,request,c,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        return Task.CompletedTask;
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"AbilityBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"AbilityBoot"}?ValueTask.FromResult(new CommandEffect("AbilityBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(command,context,token);
    }
    private sealed class SelectionSkills:ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==0&&id==41
            ?new(41,true,90,1,[3],[3,0,0,0,0,0],[],[],[],[1],[],0,Hash):null;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
    }
    private static Task UnlearnedChoices()
    {
        var c=new Catalog();var f=AvatarServiceTestSeed.Materialized(c.SourceRule.Source);var account=f.Account;var original=account.Selected!;
        Check.True(!original.Gameplay.Skills.Any(s=>s.Id==41));
        var available=new LocalAvatarAbilityChangeSkillCatalog(c,new SelectionSkills());var request=Request() with {Ability=4};
        foreach(string part in new[]{"hat avatar","pants avatar"})
        foreach(byte grade in new byte[]{1,2,3,4})
        {
            c.SourceRule=c.SourceRule with {Grade=grade,Inclusive=grade==2};
            c.TargetRule=LocalPvfAvatarAbilityChangeCatalog.ParseTarget(100,Target.Replace("hat avatar",part).Replace("[grade]\n4","[grade]\n"+grade),Hash,"");
            var plan=LocalAvatarAbilityChangeRules.Plan(account,f.Assets,request,available,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            Check.Equal((ushort)4,Avatar(account with {Selected=plan.Character}).Attributes.Durability);
            Check.True(plan.Character.Gameplay.Skills.SequenceEqual(original.Gameplay.Skills));Check.Equal(2u,plan.Assets.Items.Single().Count);
        }
        var forbidden=account with {Selected=original with {Gameplay=original.Gameplay with {Progression=original.Gameplay.Progression with {GrowType=1}}}};
        Check.Throws<InvalidDataException>(()=>LocalAvatarAbilityChangeRules.Plan(forbidden,f.Assets,request,available,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        c.TargetRule=c.TargetRule with {Skills=c.TargetRule.Skills.SetItem(4,42)};
        Check.Throws<InvalidDataException>(()=>LocalAvatarAbilityChangeRules.Plan(account,f.Assets,request,available,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        return Task.CompletedTask;
    }
    private static async Task Handler(bool skill=false,bool unlearned=false)
    {
        var(f,c)=await Create();await using var fixture=f;byte ability=skill?(byte)4:(byte)3;
        if(skill&&!unlearned)
        {
            var character=f.Account.Selected!;var changed=character with {Gameplay=character.Gameplay with
                {Skills=character.Gameplay.Skills.Where(s=>s.Id!=41).Append(new LocalLearnedSkill(41,1,250)).ToImmutableArray()}};
            var assets=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(),nextCharacter:changed);
            using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,changed,assets,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        ILocalAvatarAbilityChangeCatalog qualified=unlearned?new LocalAvatarAbilityChangeSkillCatalog(c,new SelectionSkills()):c;
        await using var owner=new GameSession(8,new Bootstrap(f,new LocalAvatarAbilityChangeExecutor(f.AssetsStore,qualified,new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("AbilityBoot"));
        var target=c.TargetRule;c.TargetRule=null!;int prepares=0;
        var handler=LocalAvatarAbilityChangeModule.Routes([],ids=>{Check.True(ids.SequenceEqual(new uint[]{7602,100}));c.TargetRule=target;prepares++;}).Single().Value;var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        byte[] body=Convert.FromHexString("0300B21D000000006400000003");
        body[^1]=ability;
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,451,451,body),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(packet,context,default);
        Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,13),(1,451),(0,13)}));
        Check.Equal((byte)1,frames[0].Body[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(frames[0].Body.AsSpan(3)));
        Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(frames[0].Body.AsSpan(5)));
        Check.Equal(100u,BinaryPrimitives.ReadUInt32LittleEndian(frames[0].Body.AsSpan(7)));
        Check.Equal((ushort)ability,BinaryPrimitives.ReadUInt16LittleEndian(frames[0].Body.AsSpan(16)));
        Check.Bytes([1,0,0,ability],frames[1].Body);Check.Equal(1,prepares);Check.Equal((byte)0,frames[2].Body[0]);
        Check.Equal(2u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
        Check.Equal((ushort)ability,Avatar(owner.Snapshot.Get<LocalAccountSnapshot>()!).Attributes.Durability);
        if(unlearned)Check.True(!owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Skills.Any(s=>s.Id==41));
        string facts=await f.ReadFactsAsync();frames.Clear();await handler.HandleAsync(packet,context,default);
        Check.Equal((byte)1,frames[0].Body[0]);Check.Bytes([0],frames[1].Body);Check.Equal((byte)0,frames[2].Body[0]);Check.Equal(3,frames.Count);Check.Equal(facts,await f.ReadFactsAsync());
        Check.Equal(2u,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single().Count);
        frames.Clear();int beforeForged=prepares;body[2]++;
        var forged=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,451,452,body),TransportKind.Game,PacketDirection.ClientToServer);
        await handler.HandleAsync(forged,context,default);Check.Equal(beforeForged,prepares);Check.Bytes([0],frames[0].Body);
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalPvfAvatarAbilityChangeCatalog(provider);
        uint[] targets=[405570076,413520234,406520106,414520196,415520177,401520115,416520144,409520099,402520102];
        catalog.Prepare(new uint[]{2660834,2660452,490706391,113550010,113550041}.Concat(targets));
        var source=catalog.GetSource(490706391);Check.True(source is not null);Check.Equal((byte)4,source!.Grade);Check.True(!source.Inclusive);
        Check.Equal("804CEEA1052B943DFFD1A4F5C25D66FE4CF1EF7FE382CAD8D111CE61AB3C3F77",source.Source.ResourceHash);
        var advanced=catalog.GetSource(2660834);var rare=catalog.GetSource(2660452);
        Check.True(advanced is not null && rare is not null);Check.Equal((byte)2,advanced!.Grade);Check.True(advanced.Inclusive);
        Check.Equal((byte)3,rare!.Grade);Check.True(!rare.Inclusive);
        Check.Equal("ABA8CAC4E6888DD57DF66C0404B5267C4DA081DA9166DC456071BAEF6C3886A3",advanced.Source.ResourceHash);
        Check.Equal("0803FCB860374A747C32B1DDEFBF8DD44D1C3E0DD3530244EA2825953474B63F",rare.Source.ResourceHash);
        Check.Equal((byte)2,catalog.GetTarget(113550010)!.Grade);Check.True(catalog.GetTarget(113550010)!.Abilities.Count>1);
        Check.Equal((byte)3,catalog.GetTarget(113550041)!.Grade);Check.True(catalog.GetTarget(113550041)!.Abilities.Count>1);
        Check.True(catalog.GetTarget(405560108) is null);catalog.Prepare([405560108,405500077]);
        Check.True(catalog.GetTarget(405560108)!.Abilities.SetEquals(new byte[]{0,1,2,3,4}));
        Check.Equal((ushort)261,catalog.GetTarget(405500077)!.Skills[91]);Check.Equal((ushort)(1<<5),catalog.GetTarget(405500077)!.Jobs[91]);
        Check.Equal((ushort)260,catalog.GetTarget(405500077)!.Skills[90]);
        catalog.Prepare([1650031]);Check.Equal((ushort)175,catalog.GetTarget(1650031)!.Skills[14]);
        Check.Equal(ushort.MaxValue,catalog.GetTarget(1650031)!.Jobs[14]);
        var skillCatalog=new LocalSkillCatalog(provider);skillCatalog.Prepare([5]);
        var available=new LocalAvatarAbilityChangeSkillCatalog(catalog,skillCatalog);
        Check.True(available.GetSkill(5,260)!.Cap(byte.MaxValue,36)>0);
        Check.Equal(0,available.GetSkill(5,260)!.Cap(byte.MaxValue,33));
        foreach(uint id in targets)
        {
            var target=catalog.GetTarget(id);Check.True(target is not null,"Missing verified grade4 representative: "+id);
            Check.Equal((byte)4,target!.Grade);Check.True(target.Abilities.Count>1);Check.Equal(64,target.ResourceHash.Length);
        }
        provider.Dispose();Check.True(catalog.GetSource(490706391) is not null);Check.True(targets.All(id=>catalog.GetTarget(id) is not null));
        return Task.CompletedTask;
    }
}

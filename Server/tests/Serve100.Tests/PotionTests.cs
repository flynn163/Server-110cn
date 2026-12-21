using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class PotionTests
{
    internal const string PotionTcpCase="Potion native44 TCP success old source ordering replay refusal rollback and reconnect";
    internal static readonly string Hash=new('A',64);
    internal static LocalItemTemplate Template(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,99,0,1,ushort.MaxValue,Hash);
    internal static string Text(string effect="[hp recovery]\n`+` 180 1000 `myself`\n",string group="[cooltime group]\n0\n")=>
        "[name]\n`Synthetic potion`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[attach type]\n`[free]`\n[stackable type]\n`[waste]` 4\n[item group name]\n`potion`\n[cool time]\n10000\n"+group+effect;
    // Independent fixture values, including the two resource variants per effect.
    internal static readonly (uint Id,int Jump,int Attack,int Move,uint Duration,byte Minimum)[] OculusStatCases=
        [(10313330,20,0,0,30000,45),(10313331,0,150,150,60000,1),(10313949,0,0,180,60000,1),
         (490015881,20,0,0,30000,45),(490015882,0,150,150,60000,1),(490015883,0,0,180,60000,1)];
    internal static string OculusStatText(uint id)
    {
        var row=OculusStatCases.Single(c=>c.Id==id);
        string effect=row.Jump!=0?"`+` 20 `jump power`":row.Attack!=0?"`+` 150 `attack speed` `+` 150 `move speed`":"`+` 180 `move speed`";
        return "[name]\n`Synthetic dungeon stat potion`\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n"
            +(row.Jump!=0?"[minimum level]\n45\n[item group name]\n`potion`\n":row.Attack!=0?"[minimum level]\n1\n":"")
            +"[price]\n5000\n[value]\n0\n[stackable type]\n`[waste]` 1\n[stack limit]\n5\n[cool time]\n"+row.Duration
            +"\n[cooltime group]\n10\n[stat change]\n"+effect+"\n[/stat change]\n[stat change duration]\n"+row.Duration
            +" `myself`\n[weekly delete item]\n4\n[action usable place]\n`[dungeon]`\n[/action usable place]\n[action usable dungeon]\n"
            +(id<400000000?"100000007 100002669":"400000389")+"\n[/action usable dungeon]\n"
            +(id==490015883?"":"[impossible contents]\n`ban redeemitem`\n[/impossible contents]\n");
    }
    internal sealed class Catalog : ILocalPotionCatalog
    {
        public LocalPotionDefinition? GetPotion(uint id)=>id switch
        {
            10 or 12=>LocalPvfPotionCatalog.Parse(Template(id),Text()),
            11=>LocalPvfPotionCatalog.Parse(Template(id),Text("[mp recovery]\n`+` 150 1000 `myself`\n","[cooltime group]\n1\n")),
            13=>LocalPvfPotionCatalog.Parse(Template(id),Text("[hp recovery]\n`%` 12.5 1000 `myself`\n[mp recovery]\n`+` 10 0 `myself`\n","").Replace("10000\n","0\n")),
            _=>null
        };
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return(PotionTcpCase,CommerceIntegrationTests.PotionTcp);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Potion and teleport notices distinguish resources eligibility storage and unknown reasons",Feedback);
        yield return("Potion PVF flat percent mixed duration group0 and unsupported effect grammar",Resources);
        yield return("Potion family acquisition lifetimes and transfer metadata preserve expiry and reject hidden use restrictions",Metadata);
        yield return("Potion independent command44 success and failure vectors and malformed inputs",Protocol);
        yield return("Potion SQLite recovery debit shared cooldown exact deadline replay reconnect and restart",Lifecycle);
        yield return("Potion committed revival resets ordinary cooldown preserves maintained groups and fences duplicate revival",RevivalCooldown);
        yield return("Potion dungeon return clears non-maintained combat cooldowns while preserving 1/1/1 and town cooldowns",DungeonReturnCooldownMaintenance);
        yield return("110CN element attack flasks consume only in a loaded dungeon",ElementAttackPotion);
        yield return("110CN throw consumables parse types 1-3 with dungeon scope unlimited flag and reject unsupported actions",ThrowConsumablePotion);
        yield return("Potion scene source identity expiry cancellation and SQL rollback keep all facts",Guards);
        yield return("Potion dungeon permission rejects town other mode unloaded scene and preserves cooldown through SQLite rollback and reconnect",DungeonScope);
        yield return("Oculus six exact native stat potions preserve raw values self duration and closed acquisition permissions",OculusStatResources);
        yield return("Oculus native stat C44 commits only quantity and shared cooldown with rollback replay mode and reconnect guards",OculusStatUse);
        yield return("Potion uncertain COMMIT preserves original cause retires owner and recovers durable result",UnknownCommit);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Potion actual PVF 1107 1113 percent1119 and ordinary resource registration",ActualResources);
        yield return("Potion family actual PVF transfer metadata timed and daily deletion registration",ActualFamilyResources);
    }
    private static Task Feedback()
    {
        Check.Equal("该目的地没有可用的默认落点。",LocalTeleportModule.Failure(LocalTeleportStatus.Rejected,"Teleport destination has no resource default arrival"));
        Check.Equal("暂时无法前往该目的地，请检查地区等级和前置任务。",LocalTeleportModule.Failure(LocalTeleportStatus.Rejected,"Teleport destination level or quest conditions are not met"));
        Check.Equal("瞬间移动保存失败，请稍后再试。",LocalTeleportModule.Failure(LocalTeleportStatus.PersistenceFailure,"prepare"));
        Check.Equal("角色达到100级后可使用普利昂追击药水。",LocalPotionModule.PrionFailure("Prion potion level is too low"));
        Check.Equal("请返回城镇，等待加载完成后再使用普利昂追击药水。",LocalPotionModule.PrionFailure("Prion potion requires a ready town"));
        Check.Equal("普利昂追击药水的效果暂不可用。",LocalPotionModule.PrionFailure("Prion potion requires its complete five-entry town resource"));
        Check.Equal("当前无法使用普利昂追击药水。",LocalPotionModule.PrionFailure("internal"));
        Check.Equal("请选择已经学习的主动技能。",LocalBuffRegistrationModule.Failure(LocalGameplayStatus.Rejected,"Buff selection must reference a learned active skill"));
        Check.Equal("BUFF强化登记保存失败，请稍后再试。",LocalBuffRegistrationModule.Failure(LocalGameplayStatus.PersistenceFailure,"stage"));
        Check.Equal("租赁操作保存失败，请稍后再试。",LocalWeaponRentalModule.Failure(LocalWeaponRentalStatus.PersistenceFailure,"stage"));
        Check.Equal("金币不足，无法兑换幸运星",LocalWeaponRentalModule.Failure(LocalWeaponRentalStatus.Rejected,"金币不足，无法兑换幸运星"));
        Check.Equal("角色已满级，无法使用经验书。",LocalExperienceItemModule.BookFailure(LocalExperienceItemStatus.Rejected,"Experience book requires a character below the level cap"));
        Check.Equal("该栏位中没有经验书。",LocalExperienceItemModule.BookFailure(LocalExperienceItemStatus.Rejected,"Experience book source slot is empty"));
        return Task.CompletedTask;
    }

    private static Task Resources()
    {
        var hp=LocalPvfPotionCatalog.Parse(Template(10),Text());Check.Equal(180m,hp.Hp!.Amount);Check.Equal(1000u,hp.Hp.DurationMilliseconds);
        Check.Equal(10000u,hp.CooldownMilliseconds);Check.Equal(0u,hp.CooldownGroup!.Value);Check.True(hp.Mp is null);
        var mixed=new Catalog().GetPotion(13)!;Check.True(mixed.Hp!.Percent);Check.Equal(12.5m,mixed.Hp.Amount);Check.True(mixed.CooldownGroup is null);
        var frozen=new LocalPvfPotionCatalog();Check.True(frozen.Prepare(Template(10),Text()));Check.Equal(hp,frozen.GetPotion(10)!);
        Check.True(!frozen.Prepare(Template(20),Text()+"[stat change]\n`%` 10 `attack`\n[/stat change]\n"));Check.True(frozen.GetPotion(20) is null);
        Check.Equal(1u,LocalPvfPotionCatalog.Parse(Template(10),Text()+"[cool time]\n1\n").CooldownMilliseconds);
        foreach(string invalid in new[]{Text().Replace("180 1000","-1 1000"),Text().Replace("180 1000","0 1000"),
            Text().Replace("180 1000","180 -1"),Text().Replace("myself","party"),Text().Replace("`+` 180","`%` 101"),
            Text()+"[action type]\n`[level up]`\n[/action type]\n",
            Text()+"[hp recovery]\n`+` 1 0 `myself`\n",Text().Replace("10000\n","-1\n"),
            Text()+"[cooltime maintenance]\n0 0 0\n",Text()+"[cooltime maintenance]\n1 1 1\n",
            Text().Replace("[cooltime group]\n0","[cooltime group]\n"),Text().Replace("[minimum level]\n1","[minimum level]\n0"),
            Text().Replace("[hp recovery]\n`+` 180 1000 `myself`\n","")})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(Template(10),invalid));
        const string scope="[weekly delete item]\n4\n[action usable place]\n`[dungeon]`\n[/action usable place]\n[action usable dungeon]\n100000007 100002669\n[/action usable dungeon]\n[impossible contents]\n`ban redeemitem`\n[/impossible contents]\n";
        string dedicated=Text("[hp recovery]\n`%` 30 500 `myself`\n[mp recovery]\n`%` 30 500 `myself`\n","[cooltime group]\n102\n")
            .Replace("`[free]`","`[account]`",StringComparison.Ordinal).Replace("`[waste]` 4","`[waste]` 0",StringComparison.Ordinal)+scope;
        var dedicatedTemplate=LocalPvfGiftItemTemplates.Parse(10312870,false,dedicated,Hash);
        var dedicatedPotion=LocalPvfPotionCatalog.Parse(dedicatedTemplate,dedicated);
        Check.True(dedicatedPotion.Dungeons.SetEquals(new uint[]{100000007,100002669}));Check.Equal((byte)4,dedicatedTemplate.WeeklyDeletionDay!.Value);
        foreach(string bad in new[]{dedicated.Replace("100000007 100002669","400000389",StringComparison.Ordinal),
            dedicated.Replace("`[dungeon]`","`[town]`",StringComparison.Ordinal),dedicated.Replace("[weekly delete item]\n4","[weekly delete item]\n6",StringComparison.Ordinal),
            dedicated+"[stat change]\n`%` 15 `attack`\n[/stat change]\n",dedicated.Replace("[impossible contents]\n`ban redeemitem`\n[/impossible contents]\n","",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(dedicatedTemplate,bad));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(dedicatedTemplate with {PvfGiftItem=false},dedicated));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(Template(10),Text()+scope));
        return Task.CompletedTask;
    }
    private static Task OculusStatResources()
    {
        foreach(var row in OculusStatCases)
        {
            string text=OculusStatText(row.Id);var template=LocalPvfGiftItemTemplates.Parse(row.Id,false,text,Hash);
            var potion=LocalPvfPotionCatalog.Parse(template,text);var frozen=new LocalPvfPotionCatalog();
            Check.Equal(new LocalPotionNativeSelfStats(row.Jump,row.Attack,row.Move,row.Duration),potion.NativeSelfStats!);
            Check.True(potion.Hp is null&&potion.Mp is null);Check.Equal(row.Minimum,potion.MinimumLevel);
            Check.Equal((byte)255,potion.MaximumLevel);Check.Equal(ushort.MaxValue,potion.UsableJobs);
            Check.Equal(row.Duration,potion.CooldownMilliseconds);Check.Equal(10U,potion.CooldownGroup!.Value);
            Check.True(potion.Dungeons.SetEquals(row.Id<400000000?new uint[]{100000007,100002669}:new uint[]{400000389}));
            Check.True(template.PvfGiftItem);Check.Equal(5U,template.StackLimit);Check.Equal((byte)4,template.WeeklyDeletionDay!.Value);
            Check.True(frozen.Prepare(template,text));Check.True(frozen.Prepare(template,text));Check.Equal(potion,frozen.GetPotion(row.Id)!);
            string raw=row.Jump!=0?"20":row.Attack!=0?"150":"180";
            foreach(string bad in new[]{
                text.Replace("`+` "+raw,"`+` 21",StringComparison.Ordinal),text.Replace("`+` "+raw,"`%` "+raw,StringComparison.Ordinal),
                text.Replace(row.Jump!=0?"`jump power`":"`move speed`","`physical attack`",StringComparison.Ordinal),
                text.Replace(" `myself`"," `party`",StringComparison.Ordinal),text.Replace("[stat change duration]\n"+row.Duration,"[stat change duration]\n1",StringComparison.Ordinal),
                text.Replace("[/stat change]\n","",StringComparison.Ordinal),text+"[stat change]\n`+` 1 `move speed`\n[/stat change]\n",
                text.Replace("[cooltime group]\n10","[cooltime group]\n11",StringComparison.Ordinal),
                text.Replace("[cool time]\n"+row.Duration,"[cool time]\n1",StringComparison.Ordinal),
                text.Replace("`[waste]` 1","`[waste]` 0",StringComparison.Ordinal),text.Replace("[stack limit]\n5","[stack limit]\n6",StringComparison.Ordinal),
                text.Replace("[weekly delete item]\n4","[weekly delete item]\n6",StringComparison.Ordinal),
                text.Replace("[weekly delete item]\n4\n","",StringComparison.Ordinal),text.Replace("`[account]`","`[free]`",StringComparison.Ordinal),
                text.Replace("`[all]`","`[swordman]`",StringComparison.Ordinal),text+"[minimum level]\n2\n",text+"[maximum level]\n100\n",
                text.Replace("`[dungeon]`","`[town]`",StringComparison.Ordinal),
                text.Replace(row.Id<400000000?"100000007 100002669":"400000389","6",StringComparison.Ordinal),
                text.Replace("[/action usable dungeon]\n","",StringComparison.Ordinal),
                row.Id==490015883?text+"[impossible contents]\n`ban redeemitem`\n[/impossible contents]\n":text.Replace("[/impossible contents]\n","",StringComparison.Ordinal),
                row.Id==490015883?text+"[/impossible contents]\n":text.Replace("[impossible contents]\n`ban redeemitem`\n[/impossible contents]\n","",StringComparison.Ordinal),
                text+"[hp recovery]\n`+` 1 0 `myself`\n",text+"[use after server response]\n",text+"[effect maintenance]\n1\n",
                text+"[action type]\n`[oculus time bonus]` 2\n[/action type]\n"})
            {
                Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,bad));
                Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(row.Id,false,bad,Hash));
            }
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(900,false,text,Hash));
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template with {TemplateId=900},text));
        }
        return Task.CompletedTask;
    }
    private sealed class OculusStatCatalog : ILocalPotionCatalog
    {
        public LocalPotionDefinition? GetPotion(uint id)
        {
            if(!OculusStatCases.Any(row=>row.Id==id))return null;string text=OculusStatText(id);
            return LocalPvfPotionCatalog.Parse(LocalPvfGiftItemTemplates.Parse(id,false,text,Hash),text);
        }
    }
    private static async Task OculusStatUse()
    {
        foreach(bool guide in new[]{false,true})
        {
            var f=await Fixture.Create();f.PotionCatalog=new OculusStatCatalog();
            // Asset debits also validate against wall-clock expiry. Keep this
            // synthetic Monday before its next Thursday without an aging fixed date.
            var future=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).AddDays(7);
            var now=new DateTimeOffset(future.Year,future.Month,future.Day,12,0,0,future.Offset).AddDays(1-(int)future.DayOfWeek);
            f.Now=now.ToUnixTimeMilliseconds();
            await f.F.Save(f.F.Account.Selected! with {Level=100});
            var rows=OculusStatCases.Where(row=>(row.Id>=400000000)==guide).ToArray();
            var grants=rows.Select(row=>LocalGiftBoxRules.Grant(LocalPvfGiftItemTemplates.Parse(row.Id,false,OculusStatText(row.Id),Hash),2,now)).ToArray();
            var granted=LocalAssetsRules.PlanGrant(f.F.Account,f.F.Assets,grants);
            using(var write=await f.F.Store.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,f.F.Account.Selected!,granted,default))
            {write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;}
            LocalDungeonState Run(uint id)
            {
                var account=f.F.Account;var room=new LocalDungeonRoom(0,0,1,[]);
                return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,1,[],new(id,1,0,0,0,room){ResourceHash=Hash})
                    {RunId=Guid.NewGuid(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
            }
            uint dungeon=guide?400000389U:100002669U;var before=f.F.Assets;string facts=f.F.Facts();var request=f.Request(rows[0].Id);
            foreach(var run in new LocalDungeonState?[]{null,Run(guide?100002669U:400000389U),Run(dungeon) with {Phase=LocalDungeonPhase.Loading},
                Run(dungeon) with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},Run(dungeon) with {DungeonCleared=true}})
            {f.Run=run;await f.Apply(LocalPotionStatus.Rejected,request);await f.Unchanged(facts,before);}
            f.Run=Run(dungeon);var definition=f.PotionCatalog.GetPotion(rows[0].Id)!;
            foreach(var invalid in new[]{definition with {NativeSelfStats=null,Hp=new(false,1,0)},
                definition with {NativeSelfStats=new(21,0,0,30000)},definition with {CooldownGroup=11},
                definition with {Dungeons=ImmutableHashSet<uint>.Empty},definition with {WeeklyDeletionDay=null}})
                Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.F.Account,before,request,invalid,f.Now,f.Run));
            var original=LocalItemRules.All(before).Single(i=>i.Template.TemplateId==rows[0].Id);
            foreach(var template in new[]{original.Template with {MinimumLevel=1},original.Template with {UsableJobs=1},
                original.Template with {StackLimit=6},original.Template with {WeeklyDeletionDay=6}})
            {
                var changed=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(i=>i.InstanceId==original.InstanceId?i with {Template=template}:i));
                Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.F.Account,changed,request,definition,f.Now,f.Run));
            }
            f.F.Sql("CREATE TRIGGER reject_native_stat BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'native stat rollback'); END");
            try{await f.Apply(LocalPotionStatus.PersistenceFailure,request);await f.Unchanged(facts,before);}
            finally{f.F.Sql("DROP TRIGGER reject_native_stat");}
            var character=f.F.Account.Selected!;var source=LocalItemRules.All(before).Single(i=>i.Template.TemplateId==rows[0].Id);
            await f.Apply(LocalPotionStatus.Used,request);Check.Equal(1U,f.Count(rows[0].Id));
            var remainder=LocalItemRules.All(f.F.Assets).Single(i=>i.Template.TemplateId==rows[0].Id);
            Check.Equal(source.InstanceId,remainder.InstanceId);Check.Equal(source.Attributes.ExpiresAt,remainder.Attributes.ExpiresAt);
            Check.True(source.Raw119.SequenceEqual(remainder.Raw119));
            Check.Equal(character.Stats,f.F.Account.Selected!.Stats);Check.Equal(character.Gameplay.Progression,f.F.Account.Selected.Gameplay.Progression);
            Check.Equal(f.Now+30000,f.F.Account.Selected.Gameplay.PotionCooldowns["group:10"]);
            facts=f.F.Facts();before=f.F.Assets;await f.Apply(LocalPotionStatus.Replay,request);await f.Unchanged(facts,before);
            await f.Apply(LocalPotionStatus.Rejected,f.Request(rows[1].Id,322));await f.Unchanged(facts,before);
            await f.F.Reconnect(Guid.NewGuid());f.Replay=null;f.Run=Run(dungeon);
            facts=f.F.Facts();before=f.F.Assets;
            await f.Apply(LocalPotionStatus.Rejected,f.Request(rows[1].Id,323));await f.Unchanged(facts,before);
            f.Now+=30000;await f.Apply(LocalPotionStatus.Used,f.Request(rows[1].Id,324));
            Check.Equal(f.Now+60000,f.F.Account.Selected!.Gameplay.PotionCooldowns["group:10"]);
            f.Now+=60000;await f.Apply(LocalPotionStatus.Used,f.Request(rows[2].Id,325));
            Check.Equal(1U,f.Count(rows[1].Id));Check.Equal(1U,f.Count(rows[2].Id));
            Check.True(character.Stats.Values.OrderBy(p=>p.Key).SequenceEqual(f.F.Account.Selected!.Stats.Values.OrderBy(p=>p.Key)));
            Check.Equal(character.Gameplay.Progression,f.F.Account.Selected.Gameplay.Progression);
            var restarted=new SqliteStateStore(f.F.File);await restarted.InitializeLocalEntryAsync(default);
            var persisted=(await restarted.ReadLocalEntryAsync(f.F.Account.OwnerGuid,f.F.Account.Epoch,default)).Selected!;
            Check.Equal(f.Now+60000,persisted.Gameplay.PotionCooldowns["group:10"]);
            Check.True(character.Stats.Values.OrderBy(p=>p.Key).SequenceEqual(persisted.Stats.Values.OrderBy(p=>p.Key)));
            Check.Equal(character.Gameplay.Progression,persisted.Gameplay.Progression);
        }
    }
    private static Task Metadata()
    {
        const string metadata="[impossible contents]\n`gift`\n[/impossible contents]\n[item category]\n[/item category]\n";
        foreach(string subtype in new[]{"0","1","4"})
        foreach(string lifetime in new[]{"[expiration date]\n`2030-11-30 06:00:00`\n","[usable period]\n7\n",
            "[daily delete item]\n1\n","[weekly delete item]\n0\n"})
        {
            string text=Text().Replace("`[waste]` 4","`[waste]` "+subtype)+metadata+lifetime;
            var acquired=LocalPvfGiftItemTemplates.Parse(10,false,text,Hash);
            Check.True(acquired.PvfGiftItem);var parsed=LocalPvfPotionCatalog.Parse(acquired,text);
            Check.Equal(180m,parsed.Hp!.Amount);Check.Equal(10000u,parsed.CooldownMilliseconds);Check.Equal(Hash,parsed.ResourceHash);
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(acquired with {PvfGiftItem=false},text));
            if(acquired.ResourceExpiration is {} expiry)
                Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(acquired with {ResourceExpiration=expiry+1},text));
            if(acquired.RelativeLifetimeSeconds!=0)
                Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(acquired with {RelativeLifetimeSeconds=1},text));
        }
        foreach(string block in new[]{metadata,metadata.Replace("`gift`","`ban redeemitem`")})
            Check.Equal(180m,LocalPvfPotionCatalog.Parse(Template(10),Text()+block).Hp!.Amount);
        foreach(string bad in new[]{metadata.Replace("`gift`","`raid dungeon`"),metadata.Replace("`gift`","`beast dungeon`"),
            metadata.Replace("[item category]\n","[item category]\n`disible limit dungeon`\n"),
            metadata.Replace("[/impossible contents]\n",""),metadata+metadata,
            "[need material]\n3037 1\n[/need material]\n","[action usable place]\n`[dungeon]`\n[/action usable place]\n",
            "[active status recovery]\n`any` 999 `myself`\n","[stat change]\n`+` 100 `attack speed` 10000\n[/stat change]\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(Template(10),Text()+bad));
        return Task.CompletedTask;
    }
    private static Task Protocol()
    {
        byte[] raw=Convert.FromHexString("410000040302010A00000000000000");var use=LocalPotionPackets.Read(raw);
        Check.Equal((ushort)65,use.Slot);Check.Equal(0x01020304u,use.NativeReference);Check.Equal(10u,use.TemplateId);
        Check.Bytes(Convert.FromHexString("01410000040302010A000000"),LocalPotionPackets.Accepted(use));
        Check.Bytes(Convert.FromHexString("00000000040302010A000000"),LocalPotionPackets.Rejected(use));
        // C44 preserves both fields for the use handler. Neither value is a malformed frame.
        Check.Equal(use with {NativeReference=0},LocalPotionPackets.Read(Convert.FromHexString("410000000000000A00000000000000")));
        Check.Equal(use with {Reserved=1},LocalPotionPackets.Read(Convert.FromHexString("410000040302010A00000001000000")));
        foreach(byte[] bad in new[]{raw[..14],raw.Concat(new byte[]{0}).ToArray(),Convert.FromHexString("410001040302010A00000000000000"),
            Convert.FromHexString("410007040302010A00000000000000"),Convert.FromHexString("410000040302010000000000000000"),
            Convert.FromHexString("41000004030201FFFFFFFF00000000")})
            Check.Throws<ProtocolException>(()=>LocalPotionPackets.Read(bad));
        return Task.CompletedTask;
    }
    internal sealed class Fixture : IAsyncDisposable
    {
        public required QuestCinematicTests.Fixture F;
        public required FaultStore Store;
        public long Now=1_000_000;
        public LocalPotionReplay? Replay;
        public LocalDungeonState? Run;
        public LocalTownRecovery? Recovery {get;set;}
        public LocalDungeonSettlementState? Settlement {get;set;}
        public ILocalPotionCatalog PotionCatalog {get;set;}=new Catalog();
        public LocalPotionUseCommand Request(uint id=10,ushort sequence=321)=>new(sequence,LocalItemRules.All(F.Assets).First(i=>i.Template.TemplateId==id).Slot,0,0x01020304,id);
        public ICommandExecutor Executor=>new LocalPotionExecutor(Store,PotionCatalog,new FoundationExecutor(),()=>Now);
        public CommandContext Context(LocalAccountSnapshot? account=null)
        {
            var context=F.Context(account);var modules=context.Snapshot.Modules!;
            if(Replay is not null)modules=modules.SetItem(typeof(LocalPotionReplay),Replay);
            if(Run is not null)modules=modules.SetItem(typeof(LocalDungeonState),Run);
            if(Recovery is not null)modules=modules.SetItem(typeof(LocalTownRecovery),Recovery);
            if(Settlement is not null)modules=modules.SetItem(typeof(LocalDungeonSettlementState),Settlement);
            return context with {Snapshot=context.Snapshot with {Modules=modules}};
        }
        public async Task<LocalPotionOutcome> Apply(LocalPotionStatus expected,LocalPotionUseCommand? command=null)
        {
            var effect=await Executor.ExecuteAsync(command??Request(),Context(),default);using var prepared=effect.Prepared;
            var result=(LocalPotionOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
            Check.True(expected==result.Result,$"Expected {expected}, got {result.Result}: {result.Reason}");
            foreach(var state in result.StateChanges)switch(state){case LocalAccountSnapshot a:F.Account=a;break;case LocalAssetsSnapshot a:F.Assets=a;break;case LocalPotionReplay p:Replay=p;break;}
            return result;
        }
        public uint Count(uint id)=>LocalItemRules.All(F.Assets).Where(i=>i.Template.TemplateId==id).Aggregate(0u,(n,i)=>n+i.Count);
        public static async Task<Fixture> Create(Guid? owner=null)
            =>await CreateCore(await QuestCinematicTests.Fixture.Create("potion",owner));
        public static async Task<Fixture> CreateMySql(MySqlTestDatabase database,Guid? owner=null)
            =>await CreateCore(await QuestCinematicTests.Fixture.CreateMySql(owner,database:database));
        private static async Task<Fixture> CreateCore(QuestCinematicTests.Fixture f)
        {
            try
            {
                var c=f.Account.Selected!;
                await f.Save(c with {Stats=c.Stats with {Values=c.Stats.Values.SetItem("hp_max",10000).SetItem("mp_max",8000)},
                    Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Hp=1000,Mp=500}}});
                var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new uint[]{10,11,12,13}
                    .Select(id=>new LocalAssetGrant(Template(id),3,new(0,0))).ToArray());
                // Use tests start with explicit bag positions; acquisition ordering
                // is covered by ItemQuickSlotsTests, independently of this fixture.
                next=LocalItemRules.WithItems(next,LocalItemRules.All(next).Select(row=>row with {Slot=checked((ushort)(65+row.Template.TemplateId-10))}));
                using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
                {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
                return new(){F=f,Store=new(f.AssetsStore)};
            }
            catch{await f.DisposeAsync();throw;}
        }
        public ValueTask DisposeAsync()=>F.DisposeAsync();
        public async Task Unchanged(string facts,LocalAssetsSnapshot before)
        {Check.Equal(facts,F.Facts());Check.True(LocalItemRules.SameAssets(before,await F.Store.ReadAssetsAsync(F.Account,default)));}
    }
    private static async Task RevivalCooldown()
    {
        var f=await Fixture.Create();await f.Apply(LocalPotionStatus.Used);
        var maintained=f.F.Account.Selected! with {Gameplay=f.F.Account.Selected!.Gameplay with
            {PotionCooldowns=f.F.Account.Selected.Gameplay.PotionCooldowns.SetItem("group:490709559",1_060_000).SetItem("group:800",1_002_000)}};
        using(var seed=await f.F.Store.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,maintained,f.F.Assets with {Coin=2},default))
        {seed.Commit();f.F.Account=seed.ProposedAccount;f.F.Assets=seed.ProposedAssets;}
        var account=f.F.Account;var room=new LocalDungeonRoom(0,0,1,[]);
        f.Run=new(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,1,[],new(1,1,0,0,0,room))
            {RunId=Guid.NewGuid(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var executor=new LocalRevivalExecutor(f.F.Store,new FoundationExecutor(),()=>1000);
        async Task<LocalRevivalOutcome> Revive(SessionCommand command)
        {
            var effect=await executor.ExecuteAsync(command,f.Context(),default);using var prepared=effect.Prepared;
            var outcome=(LocalRevivalOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
            foreach(var state in outcome.StateChanges)switch(state)
            {case LocalAccountSnapshot a:f.F.Account=a;break;case LocalAssetsSnapshot a:f.F.Assets=a;break;case LocalDungeonState r:f.Run=r;break;}
            return outcome;
        }
        Check.Equal(LocalRevivalStatus.Dead,(await Revive(new LocalPlayerDeathCommand(0,0,0))).Result);
        Check.Equal(1_010_000L,f.F.Account.Selected!.Gameplay.PotionCooldowns["group:0"]);
        Check.Equal(LocalRevivalStatus.Rejected,(await Revive(new LocalCoinRevivalCommand(checked((ushort)(account.Selected.Id+1))))).Result);
        Check.Equal(1_010_000L,f.F.Account.Selected.Gameplay.PotionCooldowns["group:0"]);
        Check.Equal(LocalRevivalStatus.Revived,(await Revive(new LocalCoinRevivalCommand(account.Selected.Id))).Result);
        Check.True(!f.F.Account.Selected!.Gameplay.PotionCooldowns.ContainsKey("group:0"));
        Check.Equal(1_060_000L,f.F.Account.Selected.Gameplay.PotionCooldowns["group:490709559"]);
        Check.Equal(1_002_000L,f.F.Account.Selected.Gameplay.PotionCooldowns["group:800"]);Check.Equal(1L,f.F.Assets.Coin);
        await f.Apply(LocalPotionStatus.Used,f.Request(10,322));
        var assets=f.F.Assets;string facts=f.F.Facts();
        Check.Equal(LocalRevivalStatus.Replay,(await Revive(new LocalCoinRevivalCommand(account.Selected.Id))).Result);
        await f.Unchanged(facts,assets);Check.Equal(1_010_000L,f.F.Account.Selected.Gameplay.PotionCooldowns["group:0"]);
        await f.F.Reconnect(Guid.NewGuid());f.Run=null;f.Replay=null;
        await f.Apply(LocalPotionStatus.Rejected,f.Request(10,323));
    }
    private static Task ThrowConsumablePotion()
    {
        var bomb=Template(10002001);
        string script="[name]\n`Synthetic throw bomb`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[attach type]\n`[free]`\n"
            +"[stackable type]\n`[throw]` 2\n[cool time]\n5000\n[cooltime group]\n12\n[cooltime maintenance]\n1 1\n";
        var parsed=LocalPvfPotionCatalog.Parse(bomb,script,isClient110:true);
        Check.True(parsed is {Client110ClientEffect:true,Client110DungeonOnly:true,Client110TownOnly:false,
            PreserveStack:false,CooldownMilliseconds:5000,CooldownGroup:12u,KeepCooldownOnRevival:true,KeepCooldownOnDungeonReturn:true});

        var unlimited=LocalPvfPotionCatalog.Parse(Template(10002002),script.Replace("`[throw]` 2","`[throw]` 3")+"[unlimited waste]\n1\n",isClient110:true);
        Check.True(unlimited is {Client110ClientEffect:true,Client110DungeonOnly:true,PreserveStack:true});

        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(bomb,script,isClient110:false));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(bomb,script+"[summon apc]\n100\n",isClient110:true));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(bomb,script.Replace("`[throw]` 2","`[throw]` 4"),isClient110:true));
        return Task.CompletedTask;
    }

    private static Task ElementAttackPotion()
    {
        const long now=1_800_000_000_000L;
        var fire=Template(10329185);
        string script="[name]\n`火蜥蜴药水`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[attach type]\n`[trade delete]`\n"
            +"[stackable type]\n`[waste]`\n\t5\n[item group name]\n`potion`\n[cool time]\n10000\n[cooltime group]\n10\n[stack limit]\n1000\n"
            +"[element attack posion]\n\t`fire`\n\t0\t60000\t`party`\n\t1000\t0\n";
        var definition=LocalPvfPotionCatalog.Parse(fire,script,isClient110:true);
        Check.True(definition is {Client110ClientEffect:true,Client110DungeonOnly:true,Client110TownOnly:false,
            CooldownMilliseconds:10000,CooldownGroup:10u});
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(fire,script,isClient110:false));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(fire,script.Replace("`fire`","`earth`"),true));
        var dark=LocalPvfPotionCatalog.Parse(Template(10329184),script.Replace("`fire`","`dark`").Replace("`party`","`myself`").Replace("1000 0","0 0"),true);
        Check.True(dark.Client110DungeonOnly);

        var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("hp_max",3000).Add("mp_max",2000));
        LocalQuestDefinition UseQuest(ushort id,string objective,params int[] data)=>new(id,LocalQuestKind.ClientAction,0,data.ToImmutableArray(),"use-stackable",
            40,110,-1,-1,0,"guide",0,[],[],[],[],[],[],[],[],null){Client110Verified=true,ObjectiveType=objective};
        var useQuest=UseQuest(9166,"use stackable",10329185,10329186);
        var otherQuest=UseQuest(9167,"level up",10329185);
        var questCatalog=new StackableQuestCatalog(useQuest,otherQuest);
        LocalActiveQuest Open(LocalQuestDefinition quest)=>new(quest.Hash,[1u],ImmutableHashSet<string>.Empty);
        var character=new LocalCharacter(6,0,"DuskyRunner",0,110,0,1,stats,38,1,0,0,0,0,Hash)
        {
            Gameplay=LocalGameplayProfile.Empty with
            {
                Initialized=true,
                Progression=LocalProgressionState.Empty with {Hp=2500,Mp=1800},
                Quests=new(ImmutableDictionary<ushort,LocalActiveQuest>.Empty.Add(useQuest.Id,Open(useQuest)).Add(otherQuest.Id,Open(otherQuest)),
                    ImmutableDictionary<ushort,byte>.Empty)
            }
        };
        var owner=Guid.NewGuid();
        var account=new LocalAccountSnapshot("cloud:1",owner,1,LocalEntryPhase.TownReady,[character],character);
        var source=new LocalItemAsset(Guid.NewGuid(),fire,5,0,65,new(0,0),new byte[119].ToImmutableArray(),[]);
        var assets=new LocalAssetsSnapshot(owner,1,character.Id,character.Revision,[]){Items=[source]};
        var room=new LocalDungeonRoom(0,0,1,[]);
        var run=new LocalDungeonState(owner,1,character.Id,LocalDungeonPhase.Ready,1,[],new(4000,1,0,0,0,room))
            {RunId=Guid.NewGuid(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var use=new LocalPotionUseCommand(1,65,0,0x11,fire.TemplateId);
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(account,assets,use,definition,now));
        var applied=LocalPotionRules.Plan(account,assets,use,definition,now,run);
        Check.Equal(4u,applied.Assets.Items.Single().Count);
        Check.Equal(now+10000,applied.Character.Gameplay.PotionCooldowns["group:10"]);
        Check.Equal(1u,applied.Character.Gameplay.Quests.Active[useQuest.Id].Remaining[0]);
        var unrelated=LocalQuestsRules.RecordClient110StackableUse(applied.Character,questCatalog,1);
        Check.True(ReferenceEquals(unrelated,applied.Character));
        var progressed=LocalQuestsRules.RecordClient110StackableUse(applied.Character,questCatalog,fire.TemplateId);
        Check.Equal(0u,progressed.Gameplay.Quests.Active[useQuest.Id].Remaining[0]);
        Check.Equal(1u,progressed.Gameplay.Quests.Active[otherQuest.Id].Remaining[0]);
        Check.True(ReferenceEquals(LocalQuestsRules.RecordClient110StackableUse(progressed,questCatalog,10329186),progressed));
        var after=account with {Selected=applied.Character,Characters=[applied.Character]};
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(after,applied.Assets,use with {Sequence=2,NativeReference=0x12},definition,now+9999,run));
        return Task.CompletedTask;
    }

    private static async Task DungeonReturnCooldownMaintenance()
    {
        const long now=1_800_000_000_000L;
        var combatTpl=Template(490703930);
        var revOnlyTpl=Template(490020123);
        var fullMaintTpl=Template(7377);
        var combatDef=LocalPvfPotionCatalog.Parse(combatTpl,
            "[name]\n`魔界战力释放秘药`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[attach type]\n`[account]`\n[stackable type]\n`[waste]` 0\n[cool time]\n300000\n[cooltime group]\n61\n[stat change]\n`+` 150 `physical attack` `+` 150 `magical attack`\n[/stat change]\n[stat change duration]\n300000 `myself`\n",
            isClient110:true);
        var revOnlyDef=LocalPvfPotionCatalog.Parse(revOnlyTpl,
            "[name]\n`[活动]斗神之吼秘药`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[attach type]\n`[account]`\n[stackable type]\n`[waste]` 0\n[cool time]\n60000\n[cooltime group]\n14\n[cooltime maintenance]\n1 0 0\n[stat change]\n`+` 100 `physical attack`\n[/stat change]\n[stat change duration]\n60000 `myself`\n",
            isClient110:true);
        var fullMaintDef=LocalPvfPotionCatalog.Parse(fullMaintTpl,
            "[name]\n`远古精灵的秘药`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[attach type]\n`[account]`\n[stackable type]\n`[waste]` 0\n[cool time]\n600000\n[cooltime group]\n99\n[cooltime maintenance]\n1 1 1\n[hp recovery]\n`+` 100 1000 `myself`\n",
            isClient110:true);
        Check.True(!combatDef.KeepCooldownOnRevival&&!combatDef.KeepCooldownOnDungeonReturn);
        Check.True(revOnlyDef.KeepCooldownOnRevival&&!revOnlyDef.KeepCooldownOnDungeonReturn);
        Check.True(fullMaintDef.KeepCooldownOnRevival&&fullMaintDef.KeepCooldownOnDungeonReturn);

        var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("hp_max",3000).Add("mp_max",2000));
        var ch=new LocalCharacter(6,0,"DuskyRunner",0,110,0,1,stats,38,1,0,0,0,0,Hash)
        {
            Gameplay=LocalGameplayProfile.Empty with
            {
                Initialized=true,
                Progression=LocalProgressionState.Empty with {Hp=2500,Mp=1800},
                PotionCooldowns=ImmutableDictionary<string,long>.Empty
                    .Add("group:490709559",now+60_000)
                    .Add("item:9999",now+600_000)
            }
        };
        var owner=Guid.NewGuid();
        var account=new LocalAccountSnapshot("cloud:1",owner,1,LocalEntryPhase.TownReady,[ch],ch);
        var items=ImmutableArray.Create(
            new LocalItemAsset(Guid.NewGuid(),combatTpl,5,0,65,new(0,0),new byte[119].ToImmutableArray(),[]),
            new LocalItemAsset(Guid.NewGuid(),revOnlyTpl,5,0,66,new(0,0),new byte[119].ToImmutableArray(),[]),
            new LocalItemAsset(Guid.NewGuid(),fullMaintTpl,5,0,67,new(0,0),new byte[119].ToImmutableArray(),[]));
        var assets=new LocalAssetsSnapshot(owner,1,ch.Id,ch.Revision,[]){Coin=3,Items=items};
        var room=new LocalDungeonRoom(0,0,1,[]);
        var run=new LocalDungeonState(owner,1,ch.Id,LocalDungeonPhase.Ready,1,[],new(100003431,1,0,0,0,room))
            {RunId=Guid.NewGuid(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};

        void ApplyPlan(LocalPotionPlan plan)
        {
            account=LocalAssetsRules.ProposedGameplayAccount(account,assets,plan.Character,plan.Assets);
            assets=plan.Assets with {Revision=account.Selected!.Revision};
        }

        // Use all 3 potions inside dungeon 1
        ApplyPlan(LocalPotionRules.Plan(account,assets,new(1,65,0,1,combatTpl.TemplateId),combatDef,now,run));
        ApplyPlan(LocalPotionRules.Plan(account,assets,new(2,66,0,2,revOnlyTpl.TemplateId),revOnlyDef,now+100,run));
        ApplyPlan(LocalPotionRules.Plan(account,assets,new(3,67,0,3,fullMaintTpl.TemplateId),fullMaintDef,now+200,run));
        Check.Equal(now+300_000,account.Selected!.Gameplay.PotionCooldowns["group:61"]);
        Check.Equal(now+60_100,account.Selected.Gameplay.PotionCooldowns["group:14"]);
        Check.Equal(now+600_200,account.Selected.Gameplay.PotionCooldowns["group:99"]);

        // Same dungeon before return: combat elixir still on cooldown
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(account,assets,new(4,65,0,4,combatTpl.TemplateId),combatDef,now+5_000,run));

        // Revival (event 1): group:61 (0 0 0) cleared; group:14 (1 0 0), group:99 (1 1 1), group:490709559 retained
        var revivedGameplay=LocalPotionRules.ClearCooldownsOnRevival(account.Selected.Gameplay);
        Check.True(!revivedGameplay.PotionCooldowns.ContainsKey("group:61"));
        Check.True(revivedGameplay.PotionCooldowns.ContainsKey("group:14"));
        Check.True(revivedGameplay.PotionCooldowns.ContainsKey("group:99"));
        Check.True(revivedGameplay.PotionCooldowns.ContainsKey("group:490709559"));

        // Dungeon return via LocalRevivalExecutor (event 2): group:61 (0 0 0) and group:14 (1 0 0) cleared;
        // group:99 (1 1 1), group:490709559 (Prion), item:9999 (town item) all preserved!
        var store=new MemoryRevivalStore();
        var executor=new LocalRevivalExecutor(store,new FoundationExecutor(),()=>1000);
        var ctx=new CommandContext(owner,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)));
        var effect=await executor.ExecuteAsync(new LocalDungeonReturnCommand(),ctx,CancellationToken.None);
        using var prepared=effect.Prepared!;
        var returned=(LocalRevivalOutcome)prepared.Success.Outcome!;
        Check.Equal(LocalRevivalStatus.Returned,returned.Result);
        var afterReturn=returned.Account.Selected!.Gameplay;
        Check.True(!afterReturn.PotionCooldowns.ContainsKey("group:61"));
        Check.True(!afterReturn.PotionCooldowns.ContainsKey("group:14"));
        Check.True(afterReturn.PotionCooldowns.ContainsKey("group:99"));
        Check.True(afterReturn.PotionCooldowns.ContainsKey("group:490709559"));
        Check.True(afterReturn.PotionCooldowns.ContainsKey("item:9999"));
        Check.True(afterReturn.DungeonReturnResetCooldowns is null);

        // Immediately enter next dungeon 5 seconds later: combat elixir & 1/0/0 elixir usable again, 1/1/1 still blocked!
        account=returned.Account;
        assets=returned.Assets!;
        var run2=run with {RunId=Guid.NewGuid()};
        ApplyPlan(LocalPotionRules.Plan(account,assets,new(5,65,0,5,combatTpl.TemplateId),combatDef,now+5_000,run2));
        ApplyPlan(LocalPotionRules.Plan(account,assets,new(6,66,0,6,revOnlyTpl.TemplateId),revOnlyDef,now+5_100,run2));
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(account,assets,new(7,67,0,7,fullMaintTpl.TemplateId),fullMaintDef,now+5_200,run2));
    }
    private sealed class MemoryRevivalStore : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot after,CancellationToken token)
        {
            var committed=LocalReceiptChanges.MapNewReceipts(before,after with {Revision=before.Revision+1},receipt=>receipt with {Revision=before.Revision+1});
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Prepared(LocalAssetsRules.ProposedGameplayAccount(account,before,character,committed),committed));
        }
        private sealed record Prepared(LocalAccountSnapshot ProposedAccount,LocalAssetsSnapshot ProposedAssets) : IPreparedLocalAssetsWrite
        {
            public void Commit(){}
            public void Dispose(){}
        }
    }
    private static async Task Lifecycle()
    {
        var f=await Fixture.Create();var before=f.F.Account.Selected!;var source=LocalItemRules.All(f.F.Assets).First(i=>i.Template.TemplateId==10);
        var request=f.Request();await f.Apply(LocalPotionStatus.Used,request);Check.Equal(2u,f.Count(10));
        var character=f.F.Account.Selected!;Check.Equal(2800u,character.Gameplay.Progression.Hp);Check.Equal(500u,character.Gameplay.Progression.Mp);
        Check.Equal(before.Gameplay.Quests,character.Gameplay.Quests);Check.Equal(before.Stats,character.Stats);Check.Equal(before.Level,character.Level);
        Check.Equal(source.InstanceId,LocalItemRules.All(f.F.Assets).First(i=>i.Template.TemplateId==10).InstanceId);
        Check.Equal(1_010_000L,character.Gameplay.PotionCooldowns["group:0"]);Check.Equal(0,f.F.Assets.Receipts.Count);
        string facts=f.F.Facts();var saved=f.F.Assets;await f.Apply(LocalPotionStatus.Replay,request);await f.Unchanged(facts,saved);
        await f.Apply(LocalPotionStatus.Rejected,f.Request(12,322));await f.Unchanged(facts,saved);
        await f.Apply(LocalPotionStatus.Used,f.Request(11,323));Check.Equal(2000u,f.F.Account.Selected!.Gameplay.Progression.Mp);
        await f.Apply(LocalPotionStatus.Used,f.Request(13,324));Check.Equal(4050u,f.F.Account.Selected!.Gameplay.Progression.Hp);Check.Equal(2100u,f.F.Account.Selected.Gameplay.Progression.Mp);
        await f.F.Reconnect(Guid.NewGuid());f.Replay=null;
        await f.Apply(LocalPotionStatus.Rejected,f.Request(12,325));Check.Equal(3u,f.Count(12));
        var restarted=new SqliteStateStore(f.F.File);await restarted.InitializeLocalEntryAsync(default);
        Check.Equal(4050u,(await restarted.ReadLocalEntryAsync(f.F.Account.OwnerGuid,f.F.Account.Epoch,default)).Selected!.Gameplay.Progression.Hp);
        f.Now=1_009_999;await f.Apply(LocalPotionStatus.Rejected,f.Request(12,326));
        f.Now=1_010_000;await f.Apply(LocalPotionStatus.Used,f.Request(12,327));Check.Equal(5850u,f.F.Account.Selected!.Gameplay.Progression.Hp);
        // Saturation and the last stack unit are independently checked through the real store.
        f.Now+=10_000;await f.Apply(LocalPotionStatus.Used,f.Request(10,328));f.Now+=10_000;await f.Apply(LocalPotionStatus.Used,f.Request(10,329));Check.Equal(0u,f.Count(10));
        await f.Apply(LocalPotionStatus.Rejected,request with {Sequence=330});
        var saturated=f.F.Account.Selected!;await f.F.Save(saturated with {Gameplay=saturated.Gameplay with {Progression=saturated.Gameplay.Progression with {Hp=9999,Mp=7999}}});
        await f.Apply(LocalPotionStatus.Used,f.Request(13,331));Check.Equal(10000u,f.F.Account.Selected!.Gameplay.Progression.Hp);Check.Equal(8000u,f.F.Account.Selected.Gameplay.Progression.Mp);
    }
    private static async Task Guards()
    {
        var f=await Fixture.Create();var request=f.Request();string facts=f.F.Facts();var before=f.F.Assets;
        foreach(var bad in new[]{request with {TemplateId=11},request with {Slot=64},request with {List=2},request with {Reserved=1},request with {NativeReference=0}})
        {await f.Apply(LocalPotionStatus.Rejected,bad);await f.Unchanged(facts,before);}
        var account=f.F.Account;
        var definition=new Catalog().GetPotion(10)!;
        foreach(var invalid in new[]{definition with {MinimumLevel=23},definition with {MaximumLevel=21},definition with {UsableJobs=2},
            definition with {ResourceHash=new string('B',64)},definition with {Hp=null,Mp=null},definition with {WeeklyDeletionDay=4}})
            Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(account,before,request,invalid,f.Now));
        var dead=account with {Selected=account.Selected! with {Gameplay=account.Selected.Gameplay with {Progression=account.Selected.Gameplay.Progression with {Hp=0}}}};
        Check.True(!LocalPotionRules.CanUse(dead,null,null,null));
        Check.True(LocalPotionRules.CanUse(account,null,null,null));
        var room=new LocalDungeonRoom(0,0,1,[]);var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,1,[],new(1,1,0,0,0,room)){RunId=Guid.NewGuid()};
        Check.True(LocalPotionRules.CanUse(account,run,null,null));Check.True(!LocalPotionRules.CanUse(account,run with {Phase=LocalDungeonPhase.Loading},null,null));
        Check.True(!LocalPotionRules.CanUse(account,run with {Owner=Guid.NewGuid()},null,null));
        Check.True(!LocalPotionRules.CanUse(account,run with {RunId=Guid.Empty},null,null));
        Check.True(!LocalPotionRules.CanUse(account,run with {Definition=null},null,null));
        Check.True(!LocalPotionRules.CanUse(account,run with {Death=new(0,0,0,0,"")},null,null));
        Check.True(!LocalPotionRules.CanUse(account,run,null,new(account.OwnerGuid,account.Epoch,account.Selected.Id,run.RunId,402)));
        Check.True(!LocalPotionRules.CanUse(account,null,new(account.OwnerGuid,account.Epoch,account.Selected.Id,Guid.NewGuid()),null));
        foreach(var attrs in new[]{new LocalItemAttributes(0,0,Locked:true),new LocalItemAttributes(0,0,ExpiresAt:1)})
        {
            var source=LocalItemRules.All(before).First(i=>i.Template.TemplateId==10);
            var invalid=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(i=>i.InstanceId==source.InstanceId?i with {Attributes=attrs}:i));
            Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(account,invalid,request,new Catalog().GetPotion(10)!,f.Now));
        }
        // Old inventory without a creation deadline cannot acquire a fresh one
        // on every use/reconnect when the resource declares daily deletion.
        var dailyDefinition=new Catalog().GetPotion(10)! with {AcquisitionTemplate=Template(10) with {PvfGiftItem=true,DailyDeletion=true}};
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(account,before,request,dailyDefinition,f.Now));
        using(var cancel=new CancellationTokenSource()){cancel.Cancel();await Check.ThrowsAsync<OperationCanceledException>(async()=>await f.Executor.ExecuteAsync(request,f.Context(),cancel.Token));}
        var discarded=await f.Executor.ExecuteAsync(request,f.Context(),default);Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();await f.Unchanged(facts,before);
        f.F.Sql("CREATE TRIGGER reject_potion BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'potion rollback'); END");
        try{await f.Apply(LocalPotionStatus.PersistenceFailure,request);await f.Unchanged(facts,before);}
        finally{f.F.Sql("DROP TRIGGER reject_potion");}
        f.Run=run;await f.Apply(LocalPotionStatus.Used,request);Check.True(ReferenceEquals(run,f.Run));
        var stale=f.Context();await f.F.Reconnect(Guid.NewGuid());
        var staleResult=await f.Executor.ExecuteAsync(request with {Sequence=999},stale,default);Check.Equal(LocalPotionStatus.LeaseLost,((LocalPotionOutcome)staleResult.Outcome!).Result);
    }
    private sealed class ScopedCatalog:ILocalPotionCatalog
    {
        public LocalPotionDefinition? GetPotion(uint id)=>new Catalog().GetPotion(id) is {} definition
            ?definition with {Dungeons=ImmutableHashSet.Create(100000007u,100002669u)}:null;
    }
    private static async Task DungeonScope()
    {
        var f=await Fixture.Create();f.PotionCatalog=new ScopedCatalog();var request=f.Request();var before=f.F.Assets;string facts=f.F.Facts();
        LocalDungeonState Run(uint id)
        {
            var account=f.F.Account;var room=new LocalDungeonRoom(0,0,1,[]);
            return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,1,[],new(id,1,0,0,0,room){ResourceHash=Hash})
                {RunId=Guid.NewGuid(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        }
        await f.Apply(LocalPotionStatus.Rejected,request);await f.Unchanged(facts,before);
        foreach(var run in new[]{Run(1),Run(400000389),Run(100000007) with {Phase=LocalDungeonPhase.Loading},
            Run(100000007) with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty},Run(100000007) with {Room=null},
            Run(100000007) with {DungeonCleared=true}})
        {f.Run=run;await f.Apply(LocalPotionStatus.Rejected,request);await f.Unchanged(facts,before);}
        f.Run=Run(100000007);
        f.F.Sql("CREATE TRIGGER reject_scoped_potion BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'scoped potion rollback'); END");
        try{await f.Apply(LocalPotionStatus.PersistenceFailure,request);await f.Unchanged(facts,before);}
        finally{f.F.Sql("DROP TRIGGER reject_scoped_potion");}
        await f.Apply(LocalPotionStatus.Used,request);Check.Equal(2u,f.Count(10));
        var granted=f.F.Assets;facts=f.F.Facts();await f.Apply(LocalPotionStatus.Replay,request);await f.Unchanged(facts,granted);
        await f.F.Reconnect(Guid.NewGuid());f.Run=Run(100002669);
        await f.Apply(LocalPotionStatus.Rejected,request with {Sequence=322});Check.Equal(2u,f.Count(10));
        f.Now+=10000;await f.Apply(LocalPotionStatus.Used,request with {Sequence=323});Check.Equal(1u,f.Count(10));
        Check.Equal(4600u,f.F.Account.Selected!.Gameplay.Progression.Hp);
    }
    internal enum Fault { None,Before,After }
    internal sealed class FaultStore(ILocalAssetsStore actual):ILocalAssetsStore
    {
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareTownSceneGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalCharacter character,LocalAssetsSnapshot next,LocalChannelTownScene scene,CancellationToken token)
        {var write=await actual.PrepareTownSceneGameplayChangeAsync(expected,before,character,next,scene,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        public Fault Next;public int Calls,Disposals;public IOException Cause {get;}=new("Synthetic uncertain potion COMMIT");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public LocalAssetsSnapshot? LastReadHint {get;private set;}
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot? previous,CancellationToken token)
        {
            LastReadHint=previous;
            return actual.ReadAssetsAsync(expected,previous,token);
        }
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PreparePetCareAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetCarePlan plan,CancellationToken token)
        {var write=await actual.PreparePetCareAsync(expected,before,plan,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        public async ValueTask<IPreparedLocalAssetsWrite> PreparePetRenameAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalPetRenamePlan plan,CancellationToken token)
        {var write=await actual.PreparePetRenameAsync(expected,before,plan,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {var write=await actual.PrepareGameplayChangeAsync(expected,before,character,next,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareAuraSkinAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAuraSkinPlan plan,CancellationToken token)
        {var write=await actual.PrepareAuraSkinAsync(expected,before,plan,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDyeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarDyePlan plan,CancellationToken token)
        {var write=await actual.PrepareAvatarDyeAsync(expected,before,plan,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarCompoundPlan plan,CancellationToken token)
        {var write=await actual.PrepareAvatarCompoundAsync(expected,before,plan,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareAbsoluteAvatarCompoundAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAbsoluteAvatarPlan plan,CancellationToken token)
        {var write=await actual.PrepareAbsoluteAvatarCompoundAsync(expected,before,plan,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareUniqueAvatarAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalUniqueAvatarPlan plan,CancellationToken token)
        {var write=await actual.PrepareUniqueAvatarAsync(expected,before,plan,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDrillAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarDrillPlan plan,CancellationToken token)
        {var write=await actual.PrepareAvatarDrillAsync(expected,before,plan,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarAbilityChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarAbilityChangePlan plan,CancellationToken token)
        {var write=await actual.PrepareAvatarAbilityChangeAsync(expected,before,plan,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarConversionAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarConversionPlan plan,CancellationToken token)
        {var write=await actual.PrepareAvatarConversionAsync(expected,before,plan,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarDisassemblyAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarDisassemblyPlan plan,CancellationToken token)
        {var write=await actual.PrepareAvatarDisassemblyAsync(expected,before,plan,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareAvatarCloneMoveAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAvatarCloneMovePlan plan,CancellationToken token)
        {var write=await actual.PrepareAvatarCloneMoveAsync(expected,before,plan,token);var fault=Next;Next=Fault.None;return new Write(this,write,fault);}
        private sealed class Write(FaultStore owner,IPreparedLocalAssetsWrite actual,Fault fault):IPreparedLocalAssetsWrite
        {
            private bool _disposed;public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit(){owner.Calls++;if(fault==Fault.Before)throw owner.Cause;actual.Commit();if(fault==Fault.After)throw owner.Cause;}
            public void Dispose(){if(_disposed)return;_disposed=true;owner.Disposals++;actual.Dispose();}
        }
    }
    private sealed record Boot(Fixture Fixture):IModuleOutcome
    {public string Status=>"SyntheticPotionBoot";public ImmutableArray<IModuleState> StateChanges=>[Fixture.F.Account,Fixture.F.Assets];}
    private sealed class Bootstrap:ICommandExecutor
    {
        public Fixture Fixture=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)=>command is ObserveFrameCommand {Name:"SyntheticPotionBoot"}
            ?ValueTask.FromResult(new CommandEffect("SyntheticPotionBoot",new Boot(Fixture))):Fixture.Executor.ExecuteAsync(command,context,token);
    }
    private static async Task UnknownCommit()
    {
        foreach(var fault in new[]{Fault.Before,Fault.After})
        {
            var boot=new Bootstrap();await using var owner=new GameSession(8,boot);var f=await Fixture.Create(owner.Id);boot.Fixture=f;
            await owner.SubmitAsync(new ObserveFrameCommand("SyntheticPotionBoot"));var before=f.F.Assets;f.Store.Next=fault;
            Exception? observed=null;try{await owner.SubmitAsync(f.Request());}catch(Exception ex){observed=ex;}
            Check.True(ReferenceEquals(f.Store.Cause,observed));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active);Check.True(ReferenceEquals(observed,owner.UncertainCommit!.Cause));Check.Equal(1,f.Store.Calls);Check.Equal(1,f.Store.Disposals);
            Check.True(LocalItemRules.SameAssets(before,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
            await f.F.Reconnect(Guid.NewGuid());bool committed=fault==Fault.After;
            Check.Equal(committed?2u:3u,f.Count(10));Check.Equal(committed?2800u:1000u,f.F.Account.Selected!.Gameplay.Progression.Hp);
            Check.Equal(committed?1_010_000L:0L,f.F.Account.Selected.Gameplay.PotionCooldowns.GetValueOrDefault("group:0"));
            Check.Equal(0,f.F.Assets.Receipts.Count);await f.Apply(committed?LocalPotionStatus.Rejected:LocalPotionStatus.Used);
        }
    }
    private static Task ActualFamilyResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        uint[] ids=[10092436,10158696,10318854,490705234,2683253,490013846,490016803,10156344];
        var items=new LocalPvfItemTemplates(provider);items.Prepare(ids);
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare(ids);items.RegisterGiftTemplates(gifts.Templates.Values);
        foreach(uint id in ids.Take(5))Check.True(items.GetPotion(id) is not null,"Expected complete potion family resource: "+id);
        var daily=items.Get(10158696)!;Check.True(daily.PvfGiftItem&&daily.DailyDeletion);
        Check.Equal(15m,items.GetPotion(10158696)!.Hp!.Amount);Check.Equal(5000u,items.GetPotion(10158696)!.Mp!.DurationMilliseconds);
        var timed=items.Get(10318854)!;Check.Equal(new DateTimeOffset(2030,9,24,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds(),timed.ResourceExpiration!.Value);
        Check.Equal(30m,items.GetPotion(10092436)!.Hp!.Amount);Check.Equal(15000u,items.GetPotion(10092436)!.CooldownMilliseconds);
        Check.True(items.GetPotion(490705234)!.Mp is null);Check.Equal(30m,items.GetPotion(2683253)!.Mp!.Amount);
        Check.True(items.GetPotion(2683253)!.CooldownGroup is null);
        foreach(uint id in ids.Skip(5))Check.True(items.GetPotion(id) is null,"Unimplemented use restrictions remain rejected: "+id);
        return Task.CompletedTask;
    }
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);items.Prepare([1107u,1113u,1119u]);
        var hp=items.GetPotion(1107)??throw new InvalidDataException("PVF HP potion did not prepare");
        var mp=items.GetPotion(1113)??throw new InvalidDataException("PVF MP potion did not prepare");
        var percent=items.GetPotion(1119)??throw new InvalidDataException("PVF percent potion without an item-group label did not prepare");
        Check.Equal(180m,hp.Hp!.Amount);Check.Equal(150m,mp.Mp!.Amount);Check.Equal(1000u,hp.Hp.DurationMilliseconds);Check.Equal(10000u,hp.CooldownMilliseconds);
        Check.Equal(0u,hp.CooldownGroup!.Value);Check.Equal(1u,mp.CooldownGroup!.Value);Check.Equal((byte)6,hp.MinimumLevel);
        Check.True(percent.Mp!.Percent);Check.Equal(30m,percent.Mp.Amount);Check.True(percent.CooldownGroup is null);Check.Equal(0u,percent.CooldownMilliseconds);
        Check.Equal(items.Get(1107)!.ResourceHash,hp.ResourceHash);items.Prepare([1107u,1113u]);Check.True(ReferenceEquals(hp,items.GetPotion(1107)));
        items.Prepare([10312870u,490015880u]);
        foreach(uint id in new uint[]{10312870,490015880})
        {
            var template=items.Get(id)??throw new InvalidDataException("Dedicated recovery acquisition was not prepared");
            var recovery=items.GetPotion(id)??throw new InvalidDataException("Dedicated recovery use definition was not prepared");
            Check.True(template.PvfGiftItem);Check.Equal((byte)4,template.WeeklyDeletionDay!.Value);Check.Equal(5u,template.StackLimit);
            Check.True(recovery.Dungeons.SetEquals(id==10312870?new uint[]{100000007,100002669}:new uint[]{400000389}));
            Check.Equal((byte)4,recovery.WeeklyDeletionDay!.Value);
            Check.Equal(30m,recovery.Hp!.Amount);Check.True(recovery.Hp.Percent);Check.Equal(30m,recovery.Mp!.Amount);Check.True(recovery.Mp.Percent);
            Check.Equal(500u,recovery.Hp.DurationMilliseconds);Check.Equal(500u,recovery.Mp.DurationMilliseconds);
            Check.Equal(10000u,recovery.CooldownMilliseconds);Check.Equal(102u,recovery.CooldownGroup!.Value);
            items.RegisterGiftTemplates([template]);Check.True(ReferenceEquals(recovery,items.GetPotion(id)));
        }
        items.Prepare(OculusStatCases.Select(row=>row.Id));
        foreach(var row in OculusStatCases)
        {
            var template=items.Get(row.Id)??throw new InvalidDataException("Native Oculus stat acquisition was not prepared: "+row.Id);
            var potion=items.GetPotion(row.Id)??throw new InvalidDataException("Native Oculus stat use was not prepared: "+row.Id);
            Check.True(template.PvfGiftItem);Check.Equal(5U,template.StackLimit);Check.Equal((byte)4,template.WeeklyDeletionDay!.Value);
            Check.Equal(row.Minimum,template.MinimumLevel);Check.Equal(ushort.MaxValue,template.UsableJobs);
            Check.Equal(new LocalPotionNativeSelfStats(row.Jump,row.Attack,row.Move,row.Duration),potion.NativeSelfStats!);
            Check.True(potion.Hp is null&&potion.Mp is null);Check.Equal(row.Minimum,potion.MinimumLevel);Check.Equal((byte)255,potion.MaximumLevel);
            Check.Equal(row.Duration,potion.CooldownMilliseconds);Check.Equal(10U,potion.CooldownGroup!.Value);
            Check.True(potion.Dungeons.SetEquals(row.Id<400000000?new uint[]{100000007,100002669}:new uint[]{400000389}));
            items.RegisterGiftTemplates([template]);Check.Equal(potion,items.GetPotion(row.Id)!);
        }
        items.Prepare([10312869U,490015879U,10313638U]);
        Check.True(new uint[]{10312869,490015879,10313638}.All(id=>items.GetPotion(id) is null));
        return Task.CompletedTask;
    }
    private sealed class StackableQuestCatalog(params LocalQuestDefinition[] quests) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id)=>quests.FirstOrDefault(quest=>quest.Id==id);
        public ImmutableArray<LocalQuestDefinition> All=>quests.ToImmutableArray();
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>0;
    }
}

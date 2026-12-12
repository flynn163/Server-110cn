using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class AccountStoryQuestTests
{
    internal const string Text="""
        [grade]
        `[side]`
        [difficulty]
        `g`
        [npc index]
        11
        [complete npc index]
        2
        [job]
        `[all]`
        [grow type]
        -1
        [level]
        30 10000
        [type]
        `[meet npc]`
        [sub type]
        -1
        [int data]
        2
        [/int data]
        [reward type]
        `[item]`
        [reward int data]
        0 0
        [/reward int data]
        [account quest]
        1
        """;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Account story accepts only the registered qualification shapes",Grammar);
        yield return ("110CN hidden quest matches C876, ACK876 and N810 payload boundaries",HiddenQuestWire);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Actual account stories share progress atomically with rewards across roles and cold login",ActualMySql);
        yield return ("Legacy account story flags block other roles and preserve the original personal receipt",LegacyMySql);
        yield return ("C876 hidden quest opens once per owner and completes only after arriving", HiddenQuestMySql);
        yield return ("C876 Strange Aura checks both prerequisites and persists one account dialogue claim", StrangeAuraMySql);
    }
    private static Task HiddenQuestWire()
    {
        const uint quest = 21304;
        byte[] padded = Convert.FromHexString("38530000FFFFFFFFFFFFFFFF00000000FFFFFFFFFFFFFFFF0000000000000000");
        Check.Equal(quest, Client110QuestPackets.ReadOpenHiddenQuest(padded));
        Check.Equal(quest, Client110QuestPackets.ReadOpenHiddenQuest(padded.AsSpan(0, 28)));
        Check.Equal(28, Client110PacketCodec.TrimKnownC2SPadding(1, 876, padded).Length);
        padded[31] = 1;
        Check.Equal(32, Client110PacketCodec.TrimKnownC2SPadding(1, 876, padded).Length);
        Check.Throws<ProtocolException>(() => Client110QuestPackets.ReadOpenHiddenQuest(padded));
        Check.Equal("0138530000", Convert.ToHexString(Client110QuestPackets.OpenHiddenQuestAck(quest, accepted: true)));
        Check.Equal("00120038530000", Convert.ToHexString(Client110QuestPackets.OpenHiddenQuestAck(quest, accepted: false, error: 18)));
        Check.Equal("00120038530000", Convert.ToHexString(Client110QuestPackets.OpenHiddenQuestAck(quest, accepted: false, error: 0)));
        Check.Equal("0100000038530000", Convert.ToHexString(Client110QuestPackets.HiddenQuestOpened(quest)));
        return Task.CompletedTask;
    }

    internal sealed class HiddenQuestCatalog : ILocalQuestCatalog
    {
        private const ushort Quest = LocalAccountStoryRules.Client110SeonHiddenQuest;
        private readonly LocalQuestDefinition _prerequisite = LocalQuestCatalog.Parse(21237, LocalGameplayRulesTests.MeetNpc);
        private readonly LocalQuestDefinition _secondPrerequisite = LocalQuestCatalog.Parse(21637, LocalGameplayRulesTests.MeetNpc);
        private readonly LocalQuestDefinition _quest = new(Quest, LocalQuestKind.ReachRange, 1,
            [169, 1, 923, 148, 100, 100], LocalAccountStoryRules.Client110SeonHiddenQuestHash, 110, 255,
            -1, -1, -1, "hidden", 0, [[21237]], [], [], [new(16, 1, -1)], [], [], [], [], null)
        { AccountStory = true, Client110Verified = true, HiddenFromNpc = true };
        private readonly LocalQuestDefinition _aura = new(21321, LocalQuestKind.MeetNpc, -1,
            [100002054], "B337C020B28A103DB1485648FC10DA28A279BE5AEB878D18769EF55A0B267AF8", 110, 255,
            -1, -1, -1, "hidden", 0, [[21237,21637]], [], [], [], [], [], [], [], null)
        { AccountStory = true, Client110Verified = true, HiddenFromNpc = true };
        public LocalQuestDefinition? Get(ushort id) => id switch
        {
            Quest => _quest, 21321 => _aura, 21237 => _prerequisite, 21637 => _secondPrerequisite, _ => null
        };
        public ImmutableArray<LocalQuestDefinition> All => [_prerequisite, _secondPrerequisite, _quest, _aura];
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
    }

    private static async Task StrangeAuraMySql()
    {
        const ushort quest = 21321;
        var open = new LocalQuestAcceptCommand(quest) { OpenHidden = true };
        await using var f = await QuestCinematicTests.Fixture.CreateMySql(catalog: new HiddenQuestCatalog());
        var c = f.Account.Selected!;
        await f.Save(c with { Level = 110, Gameplay = c.Gameplay with
            { Quests = c.Gameplay.Quests with { Cleared = c.Gameplay.Quests.Cleared.SetItem(21237, 1) } } });
        await f.Reject(open);
        c = f.Account.Selected!;
        await f.Save(c with { Gameplay = c.Gameplay with
            { Quests = c.Gameplay.Quests with { Cleared = c.Gameplay.Quests.Cleared.SetItem(21637, 1) } } });
        await f.Reject(new LocalQuestAcceptCommand(quest));
        await f.Apply(open, LocalGameplayStatus.Accepted);
        await f.Reconnect(Guid.NewGuid());
        string before = await f.ReadFactsAsync();
        await f.Apply(open, LocalGameplayStatus.Accepted);
        Check.Equal(before, await f.ReadFactsAsync());
        await f.Reject(new LocalQuestCompleteCommand(quest));
        await f.Apply(new LocalQuestTriggerCommand(quest, 0x10, 0), LocalGameplayStatus.Progressed);
        Check.True(f.Account.Selected!.Gameplay.Quests.Active[quest].NpcMet);
        var executor = new LocalQuestsExecutor(f.AssetsStore, f.Catalog, new StableProgression(110), _ => null, new FoundationExecutor());
        var effect = await executor.ExecuteAsync(new LocalQuestCompleteCommand(quest), f.Context(), default);
        using (var prepared = effect.Prepared)
        {
            var result = (LocalGameplayOutcome)(prepared?.Success ?? effect).Outcome!;
            Check.True(result.Result == LocalGameplayStatus.Completed, result.Reason ?? result.Result.ToString());
            Check.True(prepared is not null && prepared.Commit() is null);
        }
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(c.Id, f.Account.Adventure.StoryClaims[quest].Character);
        Check.True(!f.Account.Selected!.Gameplay.Quests.Active.ContainsKey(quest));
        Check.Equal((byte)1, f.Account.Selected.Gameplay.Quests.Cleared[quest]);
        await f.Reject(open);
    }

    private static async Task HiddenQuestMySql()
    {
        const ushort quest = LocalAccountStoryRules.Client110SeonHiddenQuest;
        var open = new LocalQuestAcceptCommand(quest) { OpenHidden = true };
        await using var fixture = await QuestCinematicTests.Fixture.CreateMySql(catalog: new HiddenQuestCatalog());
        // The generic fixture provisions 100-cap schema. Match the existing 110CN Archer constraint.
        await fixture.ExecuteMySqlAsync("ALTER TABLE local_entry_characters DROP CHECK local_entry_characters_chk_4, "
            + "ADD CONSTRAINT local_entry_characters_chk_4 CHECK (job BETWEEN 0 AND 16)");
        await fixture.Save(fixture.Account.Selected! with { Level = 110 });
        await Qualify();
        await fixture.Reject(open);
        ushort first = await CreateAndSelect("SeonFirst");
        await fixture.Reject(open);
        await Qualify();
        await fixture.Reject(new LocalQuestAcceptCommand(quest));
        await fixture.Apply(open, LocalGameplayStatus.Accepted);
        Check.True(fixture.Account.Selected!.Gameplay.Quests.Active.ContainsKey(quest));
        Check.True(fixture.Account.Adventure.StoryClaims.IsEmpty);
        Check.Equal((byte)0, fixture.Account.Selected.Gameplay.Quests.Cleared.GetValueOrDefault(quest));
        string before = await fixture.ReadFactsAsync();
        Check.Equal(LocalQuestReply.AckOnly, (await fixture.Apply(open, LocalGameplayStatus.Accepted)).QuestReply);
        Check.Equal(LocalQuestReply.Suppressed, (await fixture.Apply(open, LocalGameplayStatus.Accepted)).QuestReply);
        Check.Equal(before, await fixture.ReadFactsAsync());
        await fixture.Reject(new LocalQuestCompleteCommand(quest));
        var outside = await fixture.Apply(new LocalQuestTriggerCommand(quest, 0, 0), LocalGameplayStatus.Progressed);
        Check.Equal(1u, outside.Remaining);
        Check.True(!LocalQuestTownRange.HasArrival(fixture.Account.Selected!.Gameplay.Quests.Active[quest],
            fixture.Catalog.Get(quest)!));
        await fixture.Position(169, 1, 923, 148);
        await fixture.Apply(new LocalQuestTriggerCommand(quest, 0, 0), LocalGameplayStatus.Progressed);
        var executor = new LocalQuestsExecutor(fixture.AssetsStore, fixture.Catalog,
            new StableProgression(110, 16), _ => null, new FoundationExecutor());
        var effect = await executor.ExecuteAsync(new LocalQuestCompleteCommand(quest), fixture.Context(), default);
        using (var prepared = effect.Prepared)
        {
            var outcome = (LocalGameplayOutcome)(prepared?.Success ?? effect).Outcome!;
            Check.True(outcome.Result == LocalGameplayStatus.Completed, outcome.Reason ?? outcome.Result.ToString());
            Check.True(prepared is not null && prepared.Commit() is null);
            fixture.Account = outcome.Account;
            fixture.Assets = outcome.Assets!;
        }
        Check.Equal(first, fixture.Account.Adventure.StoryClaims[quest].Character);
        Check.True(fixture.Account.Selected!.Gameplay.Quests.Cleared.ContainsKey(quest));
        Check.True(!fixture.Account.Selected.Gameplay.Quests.Active.ContainsKey(quest));
        await CreateAndSelect("SeonSecond");
        await Qualify();
        await fixture.Reject(open);
        await fixture.Reject(new LocalQuestCompleteCommand(quest));

        async Task Qualify()
        {
            var c = fixture.Account.Selected!;
            await fixture.Save(c with { Gameplay = c.Gameplay with
                { Quests = c.Gameplay.Quests with { Cleared = c.Gameplay.Quests.Cleared.SetItem(21237, 1) } } });
        }

        async Task<ushort> CreateAndSelect(string name)
        {
            using (var write = await fixture.EntryStore.PrepareSaveAsync(fixture.Account,
                fixture.Account with { Phase = LocalEntryPhase.CharacterList, Selected = null }, false, default))
            { write.Commit(); fixture.Account = write.Proposed; }
            var template = new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {
                Job = 16, Gameplay = new([], new(0, 13, 0, 1, 156, 156, 0, 100, 80), LocalQuestState.Empty, true)
            };
            using (var write = await fixture.EntryStore.PrepareCreateAsync(fixture.Account, name, template, 1, default))
            { write.Commit(); fixture.Account = write.Proposed; }
            var selected = fixture.Account.Characters.Single(c => c.Name == name);
            using (var write = await fixture.EntryStore.PrepareSaveAsync(fixture.Account,
                fixture.Account with { Phase = LocalEntryPhase.TownReady, Selected = selected }, false, default))
            { write.Commit(); fixture.Account = write.Proposed; }
            fixture.Assets = await fixture.AssetsStore.ReadAssetsAsync(fixture.Account, default);
            fixture.Replay = LocalQuestAcceptReplay.Empty;
            await fixture.Save(fixture.Account.Selected! with { Level = 110 });
            await fixture.Position(38, 1, 561, 234);
            return selected.Id;
        }
    }

    private static Task Grammar()
    {
        string text=Text.Replace("\r","");
        Check.True(LocalQuestCatalog.Parse(3100,text).AccountStory);
        Check.True(LocalQuestCatalog.Parse(3101,text.Replace("11","144")).AccountStory);
        foreach(string bad in new[]{text.Replace("30 10000","1 10000"),text.Replace("[account quest]", "[is account quest]"),
            text.Replace("`g`","`G`"),text+"\n[exp random set]\n1\n",text.Replace("0 0","100 1"),
            text.Replace("2\n[/int data]","3\n[/int data]")})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3100,bad));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(3102,Text));
        Check.True(LocalQuestCatalog.ParseTicket(3100,text).ProhibitedFlags.Contains("account quest"));
        Check.True(LocalQuestCatalog.ParsePast(3100,text.Replace("`[side]`","`[epic]`")) is null);
        var claims=LocalAdventureState.Empty with {StoryClaims=ImmutableDictionary<ushort,LocalAccountStoryClaim>.Empty.Add(3100,
            new(1,new string('A',64),JsonSerializer.Serialize(new LocalQuestCompleteCommand(3100)),
                JsonSerializer.Serialize(new LocalQuestCompletionReceipt(3100,new string('A',64),100,30,13,0,[]))))};
        var profile=LocalGameplayProfile.Empty;
        var inherited=LocalAccountStoryRules.Inherit(profile,claims);
        Check.Equal((byte)1,inherited.Quests.Cleared[3100]);Check.Equal((byte)0,profile.Quests.Cleared.GetValueOrDefault((ushort)3100));
        Check.True(!claims.Same(LocalAdventureState.Empty));Check.True(claims.Same(claims with {}));
        return Task.CompletedTask;
    }

    private static async Task ActualMySql()
    {
        string pvf=Path.Combine(Program.Root,"Data","Pvf");
        using var resources=new PvfResourceProvider(Path.Combine(pvf,"Script.pvf"),Path.Combine(pvf,"Client100Profile.json"));
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare([3100,3101]);
        foreach(ushort id in new ushort[]{3100,3101})
        {
            var q=catalog.Get(id)!;
            Check.True(q.AccountStory&&!q.HasUnsupportedEligibility&&q.UnsupportedReason is null);
            Check.Equal(LocalQuestKind.MeetNpc,q.Kind);Check.Equal((byte)30,q.MinimumLevel);
            Check.True(q.Data.SequenceEqual(new[]{2})&&q.Rewards.IsEmpty);
            Check.True(catalog.ExperienceReward(q,30)>0);Check.True(catalog.GoldReward(q,30)>0);
        }
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(catalog:catalog);
        var first=f.Account.Selected!.Id;
        await f.Reject(new LocalQuestAcceptCommand(3100)); // Actual min-level qualification.
        await f.Save(f.Account.Selected! with {Level=30});
        await Apply(new LocalQuestAcceptCommand(3100),LocalGameplayStatus.Accepted);
        await f.Reject(new LocalQuestCompleteCommand(3100));
        await List();
        ushort second=await Create("BookSecond");
        await Select(second);await f.Save(f.Account.Selected! with {Level=30});
        await Apply(new LocalQuestAcceptCommand(3100),LocalGameplayStatus.Accepted);
        await SelectRole(first);
        await f.Reject(new LocalQuestTriggerCommand(3100,0,1));
        await Apply(new LocalQuestTriggerCommand(3100,0,0),LocalGameplayStatus.Progressed);
        var ready=f.Account;var readyAssets=f.Assets;
        string before=await Facts();
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER account_story_failure BEFORE INSERT ON local_account_adventure FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='account story failure'
            """);
        try{await f.Reject(new LocalQuestCompleteCommand(3100),LocalGameplayStatus.PersistenceFailure);}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER account_story_failure");}
        Check.Equal(before,await Facts());
        Check.True(ReferenceEquals(ready,f.Account)&&ReferenceEquals(readyAssets,f.Assets));

        uint award=catalog.ExperienceReward(catalog.Get(3100)!,30),gold=catalog.GoldReward(catalog.Get(3100)!,30);
        var old=f.Account.Selected!;long oldGold=f.Assets.Gold;
        await Apply(new LocalQuestCompleteCommand(3100),LocalGameplayStatus.Completed);
        Check.Equal(old.Gameplay.Progression.Experience+award,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(oldGold+gold,f.Assets.Gold);Check.Equal(1,f.Account.Adventure.StoryClaims.Count);
        Check.Equal(first,f.Account.Adventure.StoryClaims[3100].Character);
        Check.True(f.Account.Characters.All(c=>c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)3100)==1&&!c.Gameplay.Quests.Active.ContainsKey(3100)));
        Check.Equal(1,f.Assets.Receipts.Count);
        before=await Facts();await Apply(new LocalQuestCompleteCommand(3100),LocalGameplayStatus.Completed);Check.Equal(before,await Facts());
        await f.Reject(new LocalQuestAcceptCommand(3100));
        await SelectRole(second);
        Check.Equal(0L,f.Assets.Gold);Check.Equal(0U,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal(0,f.Assets.Receipts.Count);
        await f.Reject(new LocalQuestAcceptCommand(3100));await f.Reject(new LocalQuestCompleteCommand(3100));
        await Apply(new LocalQuestAcceptCommand(3101),LocalGameplayStatus.Accepted);
        await Apply(new LocalQuestTriggerCommand(3101,0,0),LocalGameplayStatus.Progressed);
        before=await Facts();
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER account_story_peer_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN IF OLD.id<>NEW.id OR (OLD.id=1 AND OLD.gameplay_json<>NEW.gameplay_json) THEN
              SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='account story peer failure'; END IF; END
            """);
        try{await f.Reject(new LocalQuestCompleteCommand(3101),LocalGameplayStatus.PersistenceFailure);}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER account_story_peer_failure");}
        Check.Equal(before,await Facts());
        await Apply(new LocalQuestCompleteCommand(3101),LocalGameplayStatus.Completed);
        Check.Equal(2,f.Account.Adventure.StoryClaims.Count);Check.Equal(second,f.Account.Adventure.StoryClaims[3101].Character);
        Check.True(f.Account.Characters.All(c=>c.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)3101)==1));
        var stale=f.Account;before=await Facts();
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        var cold=await f.ColdMySqlStoreAsync();
        using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var list=await cold.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();f.Account=list.Proposed;}
        Check.Equal(2,f.Account.Adventure.StoryClaims.Count);
        ushort third=await Create("BookThird");await Select(third);
        Check.True(f.Account.Selected!.Gameplay.Quests.Cleared[3100]==1&&f.Account.Selected.Gameplay.Quests.Cleared[3101]==1);
        Check.Equal(0,f.Assets.Receipts.Count);Check.Equal(0L,f.Assets.Gold);
        await f.Reject(new LocalQuestAcceptCommand(3100));await f.Reject(new LocalQuestCompleteCommand(3101));
        await f.Reject(new LocalQuestCompleteCommand(3101),LocalGameplayStatus.LeaseLost,account:stale);
        // A permanent account fact does not depend on the original role continuing
        // to exist. There is no character-delete route in this baseline; simulate
        // roster removal solely inside this isolated schema and cold-read it.
        await List();
        await f.ExecuteMySqlAsync($"DELETE FROM local_character_receipt_appends WHERE character_id={first}");
        await f.ExecuteMySqlAsync($"DELETE FROM local_character_receipts WHERE character_id={first}");
        await f.ExecuteMySqlAsync($"DELETE FROM local_entry_characters WHERE id={first}");
        await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await cold.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var list=await cold.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();f.Account=list.Proposed;}
        ushort fourth=await Create("BookFourth");await Select(fourth);
        Check.Equal(2,f.Account.Adventure.StoryClaims.Count);Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared[3100]);
        await f.Reject(new LocalQuestCompleteCommand(3100));

        LocalQuestsExecutor Executor()=>new(f.AssetsStore,catalog,new StableProgression(),_=>null,new FoundationExecutor());
        async Task Apply(SessionCommand command,LocalGameplayStatus expected)
        {
            var effect=await Executor().ExecuteAsync(command,f.Context(),default);using var prepared=effect.Prepared;
            var publication=prepared?.Success??effect;Check.True(prepared?.Commit() is null);
            var outcome=(LocalGameplayOutcome)publication.Outcome!;Check.True(expected==outcome.Result,$"Expected {expected}, got {outcome.Result}: {outcome.Reason}");
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;f.Replay=outcome.QuestReplay??f.Replay;}
        }
        async Task List()
        {
            using var write=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default);
            write.Commit();f.Account=write.Proposed;f.Replay=LocalQuestAcceptReplay.Empty;
        }
        async Task<ushort> Create(string name)
        {
            var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
                {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
            using var write=await f.EntryStore.PrepareCreateAsync(f.Account,name,template,1,default);
            write.Commit();f.Account=write.Proposed;return f.Account.Characters.Single(c=>c.Name==name).Id;
        }
        async Task Select(ushort id)
        {
            using var write=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(c=>c.Id==id)},false,default);
            write.Commit();f.Account=write.Proposed;f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);f.Replay=LocalQuestAcceptReplay.Empty;
        }
        async Task SelectRole(ushort id){await List();await Select(id);}
        async Task<string> Facts()
        {
            var rows=new List<string>();await using var db=await f.OpenMySqlAsync();using var query=db.CreateCommand();
            query.CommandText="SELECT CONCAT(c.id,':',c.revision,':',c.level,':',c.gold,':',HEX(c.gameplay_json),':',HEX(r.receipts_json)) FROM local_entry_characters c JOIN local_character_receipts r ON r.character_id=c.id ORDER BY c.id";
            await using(var reader=await query.ExecuteReaderAsync())while(await reader.ReadAsync())rows.Add(reader.GetString(0));
            query.CommandText="SELECT HEX(state_json) FROM local_account_adventure";rows.Add(Convert.ToString(await query.ExecuteScalarAsync())??"");
            return string.Join('|',rows);
        }
    }
    private sealed class StableProgression(byte maximumLevel = LocalProgressionRules.MaximumLevel, byte maximumJob = 15):ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel => maximumLevel;
        public byte EffectiveMaxJob => maximumJob;
        public long ThresholdForNext(byte level)=>1_000_000_000;
        public ushort SkillPointsAtLevel(byte level)=>13;
        public LocalCharacterStats Growth(byte job,byte level,byte grow,LocalCharacterStats saved)=>saved;
    }

    private static async Task LegacyMySql()
    {
        string pvf=Path.Combine(Program.Root,"Data","Pvf");
        using var resources=new PvfResourceProvider(Path.Combine(pvf,"Script.pvf"),Path.Combine(pvf,"Client100Profile.json"));
        var catalog=new LocalQuestCatalog(resources);catalog.Prepare([3100,3101]);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(catalog:catalog);
        const ushort id=3100;var q=catalog.Get(id)!;ushort original=f.Account.Selected!.Id;
        // Seed pre-upgrade personal facts without a new account story record.
        var paid=f.Account.Selected! with {Level=30,Gameplay=f.Account.Selected.Gameplay with
            {Quests=f.Account.Selected.Gameplay.Quests with {Cleared=f.Account.Selected.Gameplay.Quests.Cleared.SetItem(id,1)},
                Progression=f.Account.Selected.Gameplay.Progression with {Experience=123}}};
        var receipt=new LocalRewardReceipt("quest:"+id,JsonSerializer.Serialize(new LocalQuestCompleteCommand(id)),
            JsonSerializer.Serialize(new LocalQuestCompletionReceipt(id,q.Hash,123,30,13,0,[]){GoldAward=321}));
        var assets=LocalAssetsRules.PlanChange(f.Account,f.Assets,[],[],new(Gold:321),receipt,paid);
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,paid,assets,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal(0,f.Account.Adventure.StoryClaims.Count);
        await List();
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        using(var create=await f.EntryStore.PrepareCreateAsync(f.Account,"LegacyOther",template,1,default))
        {create.Commit();f.Account=create.Proposed;}
        ushort other=f.Account.Characters.Single(c=>c.Id!=original).Id;
        await Select(other);await f.Save(f.Account.Selected! with {Level=30});
        await f.Reject(new LocalQuestAcceptCommand(id));await f.Reject(new LocalQuestTriggerCommand(id,0,0));await f.Reject(new LocalQuestCompleteCommand(id));
        Check.Equal(0L,f.Assets.Gold);Check.Equal(0UL,f.Account.Selected!.Gameplay.Progression.Experience);Check.Equal(0,f.Assets.Receipts.Count);
        // Imported clients may already have projected the old completion on
        // every role. The original role's verified receipt remains read-only.
        await f.Save(f.Account.Selected with {Gameplay=f.Account.Selected.Gameplay with
            {Quests=f.Account.Selected.Gameplay.Quests with {Cleared=f.Account.Selected.Gameplay.Quests.Cleared.SetItem(id,1)}}});
        await List();await Select(original);string before=await f.ReadFactsAsync();
        await f.Apply(new LocalQuestCompleteCommand(id),LocalGameplayStatus.Completed);
        Check.Equal(before,await f.ReadFactsAsync());Check.Equal(321L,f.Assets.Gold);Check.Equal(123UL,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(0,f.Account.Adventure.StoryClaims.Count);Check.Equal(1,f.Assets.Receipts.Count);
        async Task List()
        {
            using var write=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default);
            write.Commit();f.Account=write.Proposed;
        }
        async Task Select(ushort selected)
        {
            using var write=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(c=>c.Id==selected)},false,default);
            write.Commit();f.Account=write.Proposed;f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
        }
    }
}

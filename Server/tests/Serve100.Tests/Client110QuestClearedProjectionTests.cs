using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110QuestClearedProjectionTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN N342 town unlocks never mark current quests cleared and preserve explicit channel compatibility", CurrentQuestsRemainAcceptable);
        yield return ("110CN N342 channel compatibility never advances town phases and respects native entry levels", ChannelFlagsRespectProgression);
        yield return ("110CN Unknown Forest absent entry quest21269 projects only at110 without mutating progression", UnknownForestAbsentEntryFlag);
    }

    public static IEnumerable<(string, Func<Task>)> FullCases()
    {
        yield return ("110CN actual PVF Q3155 observed branch remains acceptable through common and return-town projection", ActualSeriaBranch);
        yield return ("110CN GaeBolg introduction MySQL completion persists the real channel88 flag across reentry", GaeBolgIntroductionMySql);
    }

    private static async Task GaeBolgIntroductionMySql()
    {
        LocalQuestDefinition Reach(ushort id,ushort prerequisite,string grade,int[] target)=>Quest(id,grade) with
        {
            Kind=LocalQuestKind.ReachRange,Subtype=1,Data=target.ToImmutableArray(),MinimumLevel=110,
            Required=[[prerequisite]]
        };
        // Independent vectors match the actual 110CN objective and prerequisite tuples.
        var ending=Reach(21092,21091,"epic",[6,3,699,220,1500,130]);
        var first=Reach(21244,21092,"side",[139,0,0,0,2000,1000]);
        var second=Reach(21245,21244,"side",[176,1,0,0,1000,750]);
        var catalog=new Catalog([Quest(21091,"epic"),ending,first,second]);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(catalog:catalog);
        var executor=new LocalQuestsExecutor(f.AssetsStore,catalog,new GaeBolgProgression(),_=>null,new FoundationExecutor());
        await f.Save(f.Account.Selected! with {Level=110,Gameplay=f.Account.Selected.Gameplay with
            {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(21091,1)}}});
        Check.True(!Client110QuestsCommerceModule.BuildAvailableQuestIds(f.Account.Selected!,catalog).Contains((ushort)21244));
        Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(f.Account.Selected!,true,catalog).Contains(21245u));
        await f.Reject(new LocalQuestAcceptCommand(21244));
        foreach(var (quest,town,area,x,y) in new[]{(ending,(ushort)6,(byte)3,(ushort)700,(ushort)250),
            (first,(ushort)139,(byte)0,(ushort)500,(ushort)250),(second,(ushort)176,(byte)1,(ushort)500,(ushort)250)})
        {
            await f.Position(town,area,x,y);
            await f.Apply(new LocalQuestAcceptCommand(quest.Id),LocalGameplayStatus.Accepted);
            Check.True(LocalQuestTownRange.HasArrival(f.Account.Selected!.Gameplay.Quests.Active[quest.Id],quest));
            Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(f.Account.Selected,true,catalog).Contains((uint)quest.Id));
            var completion=await executor.ExecuteAsync(new LocalQuestCompleteCommand(quest.Id),f.Context(),default);
            using(var write=completion.Prepared)
            {
                Check.True(write?.Commit() is null);
                var outcome=(LocalGameplayOutcome)(write?.Success??completion).Outcome!;
                Check.True(outcome.Result==LocalGameplayStatus.Completed,$"Q{quest.Id}: {outcome.Result}: {outcome.Reason}");
                if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;f.Replay=outcome.QuestReplay??f.Replay;}
            }
            Check.Equal((byte)1,f.Account.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault(quest.Id));
            Check.True(f.Assets.Receipts.ContainsKey("quest:"+quest.Id));
        }
        var completed=f.Assets;
        await f.Reconnect(Guid.NewGuid());
        Check.True(LocalItemRules.SameAssets(completed with {Owner=f.Assets.Owner,Epoch=f.Assets.Epoch},f.Assets));
        using(var select=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected},false,default))
        {select.Commit();f.Account=select.Proposed;}
        Check.True(LocalSpecialChannelRules.Eligible(LocalSpecialChannelRules.Find(88)!,f.Account.Selected!));
        var cleared=Client110QuestsCommerceModule.BuildClearedQuestIds(f.Account.Selected!,true,catalog);
        Check.True(cleared.Contains(21245u));
        byte[] packet=Client110QuestPackets.ClearedQuests(cleared);
        uint count=BinaryPrimitives.ReadUInt32LittleEndian(packet);
        Check.True(Enumerable.Range(0,(int)count).Any(i=>BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4+i*4))==21245u));
    }

    private sealed class GaeBolgProgression:ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel=>110;
        public long ThresholdForNext(byte level)=>level*100;
        public ushort SkillPointsAtLevel(byte level)=>13;
        public LocalCharacterStats Growth(byte job,byte level,byte grow,LocalCharacterStats saved)=>saved;
    }

    private static LocalCharacter Actor() => new(3, 0, "QuestProjection", 16, 15, 1, 0,
        new(ImmutableDictionary<string, long>.Empty), 38, 1, 561, 234, 5, 0, "SYNTHETIC")
    {
        Gameplay = LocalGameplayProfile.Empty with
        {
            Initialized = true,
            Progression = LocalGameplayProfile.Empty.Progression with { GrowType = 2, Hp = 21700, Mp = 21200 },
            Quests = LocalQuestState.Empty with
            {
                Cleared = new ushort[] { 3145, 3146, 3147, 3148, 3149, 3150, 3151, 3154, 4873 }
                    .ToImmutableDictionary(id => id, _ => (byte)1)
            }
        }
    };

    private static Task CurrentQuestsRemainAcceptable()
    {
        var previous = Client110QuestsCommerceModule.TownUnlockQuestIdsResolver;
        try
        {
            var catalog = new Catalog([Quest(3155, "epic"), Quest(10100, "side"), Quest(12422, "epic")]);
            var actor = Actor();
            Client110QuestsCommerceModule.TownUnlockQuestIdsResolver = _ => [3155, 10100, 12422, 7000, 6352, 12312, 21019, 0, 40000];
            var available = Client110QuestsCommerceModule.BuildAvailableQuestIds(actor, catalog);
            Check.True(available.Contains((ushort)3155), "Fixture must expose Q3155 in N21");
            var cleared = Client110QuestsCommerceModule.BuildClearedQuestIds(actor, true, catalog);
            Check.True(!cleared.Contains(3155u), "N342 falsely completes Q3155: native accept checks the cleared map before sending C31");
            Check.True(!cleared.Contains(10100u), "Side quests must not be falsely completed either");
            Check.True(!cleared.Contains(12422u), "Low-level characters must not receive high-level channel completion flags");
            Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(actor with { Level = 110 }, true, catalog).Contains(12422u),
                "Level alone must not hide story NPCs through the Ozma ending");
            Check.True(cleared.Contains(7000u), "Absent legacy town flags retain relaxed compatibility");
            Check.True(!cleared.Contains(21019u), "Known mainline endpoint remains protected with a partial catalog");
            Check.True(cleared.Contains(3154u), "Real completed prerequisite must remain projected");
            Check.True(!cleared.Contains(6352u) && !cleared.Contains(12312u), "A partial catalog must not reintroduce phase flags through town unlocks");
            Check.True(!cleared.Any(id => available.Contains((ushort)id)),
                "N342 cleared flags must never contradict the N21 available quest list");
            var noCatalog = Client110QuestsCommerceModule.BuildClearedQuestIds(actor, true);
            Check.True(noCatalog.Except(Client110QuestPackets.SpecialChannelUnlockQuestIds)
                .SequenceEqual(Client110QuestsCommerceModule.BuildClearedQuestIds(actor)),
                "Without a catalog there is no evidence that a town unlock flag is obsolete");
            Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(actor, true, new Catalog([])).Contains(12422u),
                "A missing special-channel definition must not bypass its level through town unlocks");
            var specialActive = actor with { Level = 110, Gameplay = actor.Gameplay with { Quests = actor.Gameplay.Quests with
                { Active = actor.Gameplay.Quests.Active.Add(12422, new("synthetic", [1], [])) } } };
            Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(specialActive, true, new Catalog([])).Contains(12422u),
                "An active special-channel quest remains uncompleted even with a partial catalog");
            var active = actor with { Gameplay = actor.Gameplay with { Quests = actor.Gameplay.Quests with
                { Active = actor.Gameplay.Quests.Active.Add(7000, new("synthetic", [1], [])) } } };
            Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(active, true, catalog).Contains(7000u));
            var done = LocalQuestsRules.MarkCompleted(actor, catalog.Get(3155)!);
            Check.True(Client110QuestsCommerceModule.BuildClearedQuestIds(done, true, catalog).Contains(3155u),
                "Genuine completion must be sent once saved");
            Check.True(!actor.Gameplay.Quests.Cleared.ContainsKey(3155), "Projection must not modify player state");
        }
        finally { Client110QuestsCommerceModule.TownUnlockQuestIdsResolver = previous; }
        return Task.CompletedTask;
    }

    private static Task ChannelFlagsRespectProgression()
    {
        var catalog = new Catalog([Quest(6352, "epic"), Quest(8718, "side"), Quest(8721, "side"), Quest(12312, "epic"), Quest(12422, "epic")]);
        foreach (byte level in new byte[] { 15, 85, 90, 95, 100, 110 })
        {
            var actor = Actor() with { Level = level };
            foreach (var source in new ILocalQuestCatalog?[] { catalog, null })
            {
                var flags = Client110QuestsCommerceModule.BuildClearedQuestIds(actor, true, source);
                // All existing special-channel / Weiyang / raid quests must NEVER be fabricated in N342.
                foreach (uint protectedId in Client110QuestPackets.ProtectedSpecialChannelQuestIds)
                    Check.True(!flags.Contains(protectedId), $"Lv{level}: existing prerequisite Q{protectedId} must not be synthesized into N342");
                // Only removed PVF client-hardcoded gate flags (21268 ch87, 26533 Nightmare) project at Lv110.
                Check.Equal(level >= 110, flags.Contains(21268u));
                Check.Equal(level >= 110, flags.Contains(26533u));
            }
            var real = actor with { Gameplay = actor.Gameplay with { Quests = actor.Gameplay.Quests with
                { Cleared = actor.Gameplay.Quests.Cleared.SetItem(6352, 1).SetItem(8718, 1).SetItem(8721, 1).SetItem(12312, 1) } } };
            var completed = Client110QuestsCommerceModule.BuildClearedQuestIds(real, true, catalog);
            Check.True(completed.Contains(6352u) && completed.Contains(8718u) && completed.Contains(8721u) && completed.Contains(12312u),
                "Persisted progression still projects real cleared quests");
        }
        return Task.CompletedTask;
    }

    private static Task UnknownForestAbsentEntryFlag()
    {
        var actor = Actor() with { Level = 110 };
        var missing = new Catalog([]);
        var flags = Client110QuestsCommerceModule.BuildClearedQuestIds(actor, true, missing);
        Check.True(flags.Contains(21269u));
        byte[] packet = Client110DungeonModule.BuildClearedQuestsN342(actor, true, missing);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(packet);
        Check.True(Enumerable.Range(0, checked((int)count)).Any(i => BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4 + i * 4)) == 21269u));
        Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(actor with { Level = 109 }, true, missing).Contains(21269u));
        Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(actor, false, missing).Contains(21269u));
        Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(actor, true).Contains(21269u));
        Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(actor, true, new Catalog([Quest(21269, "side")])).Contains(21269u));
        var active = actor with { Gameplay = actor.Gameplay with { Quests = actor.Gameplay.Quests with
            { Active = actor.Gameplay.Quests.Active.Add(21269, new("synthetic", [1], [])) } } };
        Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(active, true, missing).Contains(21269u));
        Check.True(!actor.Gameplay.Quests.Cleared.ContainsKey(21269));
        Check.True(!active.Gameplay.Quests.Cleared.ContainsKey(21269));
        return Task.CompletedTask;
    }

    private static Task ActualSeriaBranch()
    {
        string path = Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? @"C:\Games\110CN\110CN\Script.pvf";
        string profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")
            ?? @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        using var provider = new PvfResourceProvider(path, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var quests = new LocalQuestCatalog(provider);
        quests.Prepare();
        var towns = new LocalTownRoutes(provider) { RelaxedClient110QuestGates = true };
        var actor = Actor();
        var assets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, actor.Id, actor.Revision, []) { Gold = 2910 };
        var q = quests.Get(3155)!;
        Check.Equal("C78B41A400B715BBFFA712537BC2995FA4195D40180FBBE39EBFB3BF1A359614", q.Hash);
        Check.True(towns.CollectUnlockQuestIds(15).Contains(3155u), "Actual town configuration must exercise the reported collision");
        Check.True(LocalQuestsRules.AcceptanceIssue(actor, q, quests) is null);
        Check.True(Client110QuestsCommerceModule.BuildAvailableQuestIds(actor, quests, assets).Contains((ushort)3155));
        var previous = Client110QuestsCommerceModule.TownUnlockQuestIdsResolver;
        try
        {
            Client110QuestsCommerceModule.TownUnlockQuestIdsResolver = level => towns.CollectUnlockQuestIds(level);
            foreach (byte level in new byte[] { 14, 15, 17, 50, 99, 100, 110 })
            {
                var candidate = actor with { Level = level };
                var cleared = Client110QuestsCommerceModule.BuildClearedQuestIds(candidate, true, quests);
                foreach (var quest in quests.All)
                    Check.True(!cleared.Contains((uint)quest.Id) || candidate.Gameplay.Quests.Cleared.GetValueOrDefault(quest.Id) != 0,
                        $"Lv{level}: uncompleted Q{quest.Id} ({quest.Grade}) was forged as cleared");
                var townPacket = Client110DungeonModule.BuildClearedQuestsN342(candidate, true, quests);
                Check.Equal((uint)cleared.Length, BinaryPrimitives.ReadUInt32LittleEndian(townPacket));
                for (int i = 0; i < cleared.Length; i++)
                    Check.Equal(cleared[i], BinaryPrimitives.ReadUInt32LittleEndian(townPacket.AsSpan(4 + 4 * i)));
            }
            var accepted = LocalQuestsRules.Accept(actor, assets, q, quests);
            Check.True(accepted.Gameplay.Quests.Active.ContainsKey(3155));
            Check.Equal(1u, LocalQuestsRules.Remaining(accepted, assets, q, quests));
            Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(accepted, true, quests).Contains(3155u));
            var done = LocalQuestsRules.MarkCompleted(accepted, q);
            Check.True(Client110QuestsCommerceModule.BuildClearedQuestIds(done, true, quests).Contains(3155u));

            // 真实 110CN PVF 回归：Lv110 角色完成未央 8717 (1/5) 后，8718 (2/5) 必须出现在 N21 且绝不出现在 N342，
            // 且 N21 与 N342 在真实 110CN PVF 全部可接任务上零冲突。
            var weiyangActor = actor with
            {
                Level = 110,
                Gameplay = actor.Gameplay with
                {
                    Quests = LocalQuestState.Empty with
                    {
                        Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(8717, 1)
                    }
                }
            };
            var weiyangAvailable = Client110QuestsCommerceModule.BuildAvailableQuestIds(weiyangActor, quests, assets);
            var weiyangCleared = Client110QuestsCommerceModule.BuildClearedQuestIds(weiyangActor, true, quests);
            Check.True(weiyangAvailable.Contains((ushort)8718), "Lv110 with Q8717 cleared must expose Q8718 in N21");
            Check.True(weiyangCleared.Contains(8717u), "N342 must contain real cleared Q8717");
            Check.True(!weiyangCleared.Contains(8718u) && !weiyangCleared.Contains(8721u),
                "N342 must not synthesize Weiyang Q8718/Q8721 and block native C31 acceptance");
            Check.True(!weiyangCleared.Any(id => weiyangAvailable.Contains((ushort)id)),
                "Actual 110CN PVF N342 must never collide with N21 available quests");
            var q8718 = quests.Get(8718)!;
            var accepted8718 = LocalQuestsRules.Accept(weiyangActor, assets, q8718, quests);
            Check.True(accepted8718.Gameplay.Quests.Active.ContainsKey(8718), "Q8718 must be accepted cleanly after Q8717");
        }
        finally { Client110QuestsCommerceModule.TownUnlockQuestIdsResolver = previous; }
        return Task.CompletedTask;
    }

    private static LocalQuestDefinition Quest(ushort id, string grade) => new(id, LocalQuestKind.MeetNpc, 0, [1],
        new string('A', 64), 1, 255, -1, -1, -1, grade, 0, [], [], [], [], [], [], [], [], null)
        { Client110Verified = true };

    private sealed class Catalog(ImmutableArray<LocalQuestDefinition> definitions) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => definitions.FirstOrDefault(q => q.Id == id);
        public ImmutableArray<LocalQuestDefinition> All => definitions;
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
    }
}

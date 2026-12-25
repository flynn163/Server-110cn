using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110ChnWeeklyMissionTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Client110ChnWeeklyMission_WireCodecs_ExactNativeByteLayouts", VerifyWireCodecsAsync);
        yield return ("Client110ChnWeeklyMission_CatalogParser_AndRealPvf", VerifyCatalogParserAsync);
        yield return ("Client110ChnWeeklyMission_Rules_SelectProgressClaimLimitReset", VerifyRulesFullLoopAsync);
        yield return ("Client110ChnWeeklyMission_HardSirocoAdmissionReselectionAndFinalClear", VerifyHardSirocoAsync);
        yield return ("Client110ChnWeeklyMission_N342_ProjectsRemovedOpenQuest8734", VerifyN342OpenQuest8734Async);
    }

    private static Task VerifyWireCodecsAsync()
    {
        // C1824: 34B logical payload, padded to 48B by AES-128-ECB (bs=16B)
        var padded = new byte[48];
        padded[0x0D] = 1; // reqType = 1
        BinaryPrimitives.WriteInt32LittleEndian(padded.AsSpan(0x0E, 4), 5); // category 5
        BinaryPrimitives.WriteInt32LittleEndian(padded.AsSpan(0x12, 4), 26);
        BinaryPrimitives.WriteInt32LittleEndian(padded.AsSpan(0x16, 4), 36);
        BinaryPrimitives.WriteInt32LittleEndian(padded.AsSpan(0x1A, 4), 32);
        BinaryPrimitives.WriteInt32LittleEndian(padded.AsSpan(0x1E, 4), 35);

        byte[] trimmed = Client110PacketCodec.TrimKnownC2SPadding(1, Client110ChnWeeklyMissionPackets.CommandOpcode, padded);
        if (trimmed.Length != Client110ChnWeeklyMissionPackets.RequestBytes)
            throw new Exception($"Expected C1824 trimmed length 34, got {trimmed.Length}");

        var decoded = Client110ChnWeeklyMissionPackets.ReadCommand1824(trimmed);
        if (decoded.RequestType != 1 || decoded.Category != 5
            || decoded.Mission0 != 26 || decoded.Mission1 != 36 || decoded.Mission2 != 32 || decoded.Mission3 != 35)
            throw new Exception("C1824 decoded fields mismatch");

        // Also accept un-trimmed 48B directly
        var decodedPadded = Client110ChnWeeklyMissionPackets.ReadCommand1824(padded);
        if (decodedPadded != decoded)
            throw new Exception("C1824 padded decode differs from trimmed decode");

        // ACK1824: 6B accepted (result=1 + U8(0) + I32(errorCode)), 3B rejected
        byte[] ackOk = Client110ChnWeeklyMissionPackets.Accepted1824(0);
        if (ackOk.Length != 6 || ackOk[0] != 1 || BinaryPrimitives.ReadInt32LittleEndian(ackOk.AsSpan(2, 4)) != 0)
            throw new Exception("ACK1824 ok layout mismatch");
        byte[] ackErr = Client110ChnWeeklyMissionPackets.Accepted1824(Client110ChnWeeklyMissionPackets.ErrorLevelTooLow);
        if (ackErr.Length != 6 || ackErr[0] != 1 || BinaryPrimitives.ReadInt32LittleEndian(ackErr.AsSpan(2, 4)) != 4)
            throw new Exception("ACK1824 level error layout mismatch");
        byte[] ackRej = Client110ChnWeeklyMissionPackets.Rejected1824(1);
        if (ackRej.Length != 3 || ackRej[0] != 0)
            throw new Exception("ACK1824 rejected layout mismatch");

        // N1956: exact 135B (0x87) layout
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk = Encoding.GetEncoding(936);
        byte[] n1956 = Client110ChnWeeklyMissionPackets.Notice1956(new Client110ChnWeeklyMissionNoticeWire(
            IsSelected: true,
            IsRewarded: false,
            Category: 5,
            Slots:
            [
                new(26, 12, true),
                new(36, 2, true),
                new(32, 1, false),
                new(35, 22, true)
            ],
            Participants:
            [
                new(1, "红眼测试号"),
                new(1, "剑魂二号")
            ]));

        if (n1956.Length != Client110ChnWeeklyMissionPackets.NoticeBytes)
            throw new Exception($"Expected N1956 length 135, got {n1956.Length}");
        if (n1956[0x00] != 1 || n1956[0x01] != 0 || BinaryPrimitives.ReadInt32LittleEndian(n1956.AsSpan(0x02, 4)) != 5)
            throw new Exception("N1956 header mismatch");
        if (BinaryPrimitives.ReadUInt16LittleEndian(n1956.AsSpan(0x16, 2)) != 26
            || BinaryPrimitives.ReadUInt16LittleEndian(n1956.AsSpan(0x18, 2)) != 12
            || n1956[0x1A] != 1)
            throw new Exception("N1956 slot 0 mismatch");
        if (BinaryPrimitives.ReadUInt16LittleEndian(n1956.AsSpan(0x25, 2)) != 35
            || BinaryPrimitives.ReadUInt16LittleEndian(n1956.AsSpan(0x27, 2)) != 22
            || n1956[0x29] != 1)
            throw new Exception("N1956 slot 3 mismatch");
        if (n1956[0x2A] != 1 || n1956[0x2B] != 1 || n1956[0x2C] != 0)
            throw new Exception("N1956 serverGroup slots mismatch");
        string name0 = gbk.GetString(n1956.AsSpan(0x2D, 30)).TrimEnd('\0');
        string name1 = gbk.GetString(n1956.AsSpan(0x2D + 30, 30)).TrimEnd('\0');
        if (name0 != "红眼测试号" || name1 != "剑魂二号")
            throw new Exception($"N1956 GBK names mismatch: '{name0}', '{name1}'");

        return Task.CompletedTask;
    }

    private static Task VerifyCatalogParserAsync()
    {
        var parsed = Client110ChnWeeklyMissionCatalog.Parse(SampleEtc);
        if (!parsed.IsEnabled || parsed.LimitLevel != 96 || parsed.OpenQuestId != 8734)
            throw new Exception("Sample chn_weeklymissionsystem.etc header parse failed");
        if (parsed.Missions.Count != 4 || parsed.Categories.Count != 1)
            throw new Exception($"Expected 4 missions and 1 category, got {parsed.Missions.Count}/{parsed.Categories.Count}");
        if (!parsed.Missions[36].ValueList.Contains(100000386u) || parsed.Missions[30].ClearTarget != 40)
            throw new Exception("Sample mission fields mismatch");

        // If local 110CN Script.pvf is available on this dev machine, verify real PVF load end-to-end
        string pvfPath = Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? @"C:\Games\110CN\110CN\Script.pvf";
        string profilePath = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") ?? @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (File.Exists(pvfPath) && File.Exists(profilePath))
        {
            using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
            var templates = new LocalPvfItemTemplates(pvf);
            var realCatalog = Client110ChnWeeklyMissionCatalog.Load(pvf, templates);
            if (!realCatalog.IsEnabled || realCatalog.LimitLevel != 96 || realCatalog.OpenQuestId != 8734)
                throw new Exception("Real 110CN PVF chn_weeklymissionsystem.etc header mismatch");
            if (realCatalog.Missions.Count != 37 || realCatalog.Categories.Count != 5)
                throw new Exception($"Expected 37 missions and 5 categories in real PVF, got {realCatalog.Missions.Count}/{realCatalog.Categories.Count}");
            if (realCatalog.RewardTemplates.Count < 14)
                throw new Exception($"Expected 14 reward templates loaded from real PVF, got {realCatalog.RewardTemplates.Count}");
        }

        return Task.CompletedTask;
    }

    internal static Client110ChnWeeklyMissionCatalogData RaidCatalog()
    {
        var catalog = Client110ChnWeeklyMissionCatalog.Parse(SampleEtc);
        var category = catalog.Categories[5];
        return catalog with
        {
            HardSirocoEnabled = true,
            Missions = catalog.Missions.Add(33, new(33, 4, 0, [], ["siroco"], 2, 490018257, 1))
                .Add(34, new(34, 12, 0, [], ["siroco"], 1, 490018257, 1))
                .Add(37, catalog.Missions[35] with { Id = 37 }),
            Categories = catalog.Categories.SetItem(5, category with
            {
                SelectGroups = category.SelectGroups.SetItem(3, [30, 33, 34]).SetItem(4, [35, 37])
            })
        };
    }

    private static Task VerifyHardSirocoAsync()
    {
        var now = new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.FromHours(8));
        var account = CreateAccount("acct_weekly", 101, "周常角色", level: 110);
        var enabled = RaidCatalog();
        var disabled = enabled with { HardSirocoEnabled = false };
        var choose = new Client110ChnWeeklyMissionCommand(1, Client110ChnWeeklyMissionOperation.SelectMissions,
            Category: 5, MissionIds: [26, 36, 34, 35]);
        var empty = Client110ChnWeeklyMissionState.Empty;
        Client110ChnWeeklyMissionPlan? Select(Client110ChnWeeklyMissionCatalogData catalog,
            Client110ChnWeeklyMissionState current, int third, int fourth = 35) =>
            Client110ChnWeeklyMissionRules.Plan(choose with { MissionIds = [26, 36, third, fourth] },
                account, null, current, catalog, null, now).Plan;
        Check.True(Select(disabled, empty, 34) is null);
        var state = Select(enabled, empty, 34)!.Next;
        Check.True(Select(enabled, state, 33) is null);
        var run = new Client110ChnWeeklyMissionCommand(0, Client110ChnWeeklyMissionOperation.RecordDungeonClear,
            ExplicitDungeonType: "dark temple dungeon");
        var saved = Client110ChnWeeklyMissionRules.RecordClear(state, 101, null, run, enabled, now);
        Check.Equal((ushort)1, saved.FindCharacter(101)!.Slots[0].Progress);
        Check.Equal((byte)0, Client110ChnWeeklyMissionModule.BuildNotice1956(saved, 101, disabled)[0]);
        Check.Equal((byte)1, Client110ChnWeeklyMissionModule.BuildNotice1956(saved, 101, enabled)[0]);
        Check.True(Select(disabled, saved, 33, 37) is null);
        var replaced = Select(disabled, saved, 33)!.Next;
        Check.Equal(1, replaced.Characters.Length);
        Check.Equal(saved.FindCharacter(101)!.Slots[0], replaced.FindCharacter(101)!.Slots[0]);
        Check.Equal((ushort)33, replaced.FindCharacter(101)!.Slots[2].MissionId);
        Check.True(Select(disabled, replaced, 30) is null);
        var clear = run with { ExplicitDungeonType = "siroco", RaidModeKind = Client110ChnWeeklyMissionRules.RaidModeHard };
        foreach (int wrong in new[] { 0, 1, 2 })
            Check.True(ReferenceEquals(saved, Client110ChnWeeklyMissionRules.RecordClear(saved, 101, null,
                clear with { RaidModeKind = wrong }, enabled, now)));
        Check.True(ReferenceEquals(saved, Client110ChnWeeklyMissionRules.RecordClear(saved, 101, null, clear, enabled, now.AddDays(-7))));
        var completed = Client110ChnWeeklyMissionRules.RecordClear(saved, 101, null, clear, enabled, now);
        Check.True(completed.FindCharacter(101)!.Slots[2] is { IsCleared: true, Progress: 1 });
        Check.True(Select(disabled, completed, 33) is null);
        Check.True(ReferenceEquals(completed, Client110ChnWeeklyMissionRules.RecordClear(completed, 101, null, clear, enabled, now)));
        return Task.CompletedTask;
    }

    private static Task VerifyRulesFullLoopAsync()
    {
        var rewardIds = new uint[] { 490017511u, 490019773u, 490018257u, 490017518u };
        const string validHash = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
        var templates = rewardIds.ToImmutableDictionary(
            id => id,
            id => new LocalItemTemplate(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 9999, 0, 1, ushort.MaxValue, validHash));

        var catalog = Client110ChnWeeklyMissionCatalog.Parse(SampleEtc) with
        {
            RewardTemplates = templates
        };

        var thursdayMorning = new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.FromHours(8));
        var account = CreateAccount("acct_weekly", 101, "剑帝一号", level: 110);
        var assets = new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, 101, 1, []);
        var state = Client110ChnWeeklyMissionState.Empty;

        // 1. Level < 96 rejected with ErrorLevelTooLow (4)
        var lowAccount = CreateAccount("acct_weekly", 100, "小号", level: 95);
        var (lowPlan, _, lowCode) = Client110ChnWeeklyMissionRules.Plan(
            new(1, Client110ChnWeeklyMissionOperation.SelectMissions, Category: 5, MissionIds: [26, 36, 30, 35]),
            lowAccount, assets, state, catalog, null, thursdayMorning);
        if (lowPlan is not null || lowCode != Client110ChnWeeklyMissionPackets.ErrorLevelTooLow)
            throw new Exception($"Expected level rejection code 4, got plan={lowPlan is not null} code={lowCode}");

        // 2. Select valid 4 missions for character 101
        var (selPlan, selErr, selCode) = Client110ChnWeeklyMissionRules.Plan(
            new(2, Client110ChnWeeklyMissionOperation.SelectMissions, Category: 5, MissionIds: [26, 36, 30, 35]),
            account, assets, state, catalog, null, thursdayMorning);
        if (selPlan is null || selCode != 0)
            throw new Exception($"SelectMissions failed: {selErr}");
        state = selPlan.Next;

        // 3. Cannot claim before all 4 missions are cleared
        var (earlyClaim, _, _) = Client110ChnWeeklyMissionRules.Plan(
            new(3, Client110ChnWeeklyMissionOperation.ClaimReward),
            account, assets, state, catalog, null, thursdayMorning);
        if (earlyClaim is not null)
            throw new Exception("Should reject reward claim before all 4 missions are cleared");

        // 4. Advance all 4 missions:
        //    - mission 26 (dark temple, target 2): clear 100000179 twice
        //    - mission 36 (exile, target 1): clear 100000386 once
        //    - mission 30 (ruby >= 40F): clear ruby floor 42 once
        //    - mission 35 (proper dungeon, target 2): clear 110CN proper dungeon 100002801 twice
        Client110ChnWeeklyMissionCommand[] clears =
        [
            new(4, Client110ChnWeeklyMissionOperation.RecordDungeonClear, DungeonId: 100000179u),
            new(5, Client110ChnWeeklyMissionOperation.RecordDungeonClear, DungeonId: 100000179u),
            new(6, Client110ChnWeeklyMissionOperation.RecordDungeonClear, DungeonId: 100000386u),
            new(7, Client110ChnWeeklyMissionOperation.RecordDungeonClear, DungeonId: 9741u, RubyFloor: 42),
            new(8, Client110ChnWeeklyMissionOperation.RecordDungeonClear, DungeonId: 100000002u),
            new(9, Client110ChnWeeklyMissionOperation.RecordDungeonClear, DungeonId: 100000002u)
        ];
        foreach (var cmd in clears)
        {
            var (p, err, _) = Client110ChnWeeklyMissionRules.Plan(cmd, account, assets, state, catalog, null, thursdayMorning);
            if (p is null) throw new Exception($"RecordDungeonClear failed: {err}");
            state = p.Next;
        }

        var chState = state.FindCharacter(101) ?? throw new Exception("Character 101 missing from weekly state");
        if (!chState.IsAllCleared())
            throw new Exception("Expected all 4 missions cleared");
        if (chState.Slots[2].Progress != 40 || !chState.Slots[2].IsCleared)
            throw new Exception($"Expected ruby mission clamped to 40/cleared, got {chState.Slots[2]}");

        // 5. Claim reward: delivers 4 mails and sets IsRewarded = true
        var (claimPlan, claimErr, _) = Client110ChnWeeklyMissionRules.Plan(
            new(10, Client110ChnWeeklyMissionOperation.ClaimReward),
            account, assets, state, catalog, null, thursdayMorning);
        if (claimPlan is null || !claimPlan.MailDelivered || claimPlan.Character is null)
            throw new Exception($"ClaimReward failed: {claimErr}");
        if (claimPlan.Character.Gameplay.Mailbox.Mails.Length != 4)
            throw new Exception($"Expected 4 reward mails, got {claimPlan.Character.Gameplay.Mailbox.Mails.Length}");
        state = claimPlan.Next;
        if (state.FindCharacter(101)?.IsRewarded != true)
            throw new Exception("Expected IsRewarded=true after claim");

        // 6. Duplicate claim rejected
        var (dupClaim, _, _) = Client110ChnWeeklyMissionRules.Plan(
            new(11, Client110ChnWeeklyMissionOperation.ClaimReward),
            account, assets, state, catalog, null, thursdayMorning);
        if (dupClaim is not null)
            throw new Exception("Duplicate reward claim must be rejected");

        // 7. Account 3-character weekly limit: characters 102 & 103 succeed, 104 rejected
        foreach (ushort cid in new ushort[] { 102, 103 })
        {
            var acc = CreateAccount("acct_weekly", cid, $"角色{cid}", 110);
            var (p, err, _) = Client110ChnWeeklyMissionRules.Plan(
                new(12, Client110ChnWeeklyMissionOperation.SelectMissions, Category: 5, MissionIds: [26, 36, 30, 35]),
                acc, assets, state, catalog, null, thursdayMorning);
            if (p is null) throw new Exception($"Character {cid} select failed: {err}");
            state = p.Next;
        }
        var acc4 = CreateAccount("acct_weekly", 104, "第四号", 110);
        var (p4, _, code4) = Client110ChnWeeklyMissionRules.Plan(
            new(13, Client110ChnWeeklyMissionOperation.SelectMissions, Category: 5, MissionIds: [26, 36, 30, 35]),
            acc4, assets, state, catalog, null, thursdayMorning);
        if (p4 is not null || code4 != 2)
            throw new Exception($"Expected 4th character rejected with code 2, got plan={p4 is not null} code={code4}");

        // 8. Crossing next Thursday 06:00 resets weekly state and allows 4th character
        var nextThursday = thursdayMorning.AddDays(7);
        var (p4NextWeek, err4Next, _) = Client110ChnWeeklyMissionRules.Plan(
            new(14, Client110ChnWeeklyMissionOperation.SelectMissions, Category: 5, MissionIds: [26, 36, 30, 35]),
            acc4, assets, state, catalog, null, nextThursday);
        if (p4NextWeek is null || p4NextWeek.Next.Characters.Length != 1 || p4NextWeek.Next.Characters[0].CharacterId != 104)
            throw new Exception($"Weekly reset failed: {err4Next}");

        return Task.CompletedTask;
    }

    private static Task VerifyN342OpenQuest8734Async()
    {
        var lv96 = CreateCharacter(201, "满级角色", 96);
        var cleared96 = Client110QuestsCommerceModule.BuildClearedQuestIds(lv96, quests: null);
        if (Array.IndexOf(cleared96, 8734u) < 0)
            throw new Exception("Expected N342 to include removed open quest 8734 for level >= 96");

        var lv95 = CreateCharacter(202, "低级角色", 95);
        var cleared95 = Client110QuestsCommerceModule.BuildClearedQuestIds(lv95, quests: null);
        if (Array.IndexOf(cleared95, 8734u) >= 0)
            throw new Exception("Level 95 character must not receive quest 8734");

        return Task.CompletedTask;
    }

    private static LocalAccountSnapshot CreateAccount(string accountName, ushort characterId, string name, byte level)
    {
        var ch = CreateCharacter(characterId, name, level);
        return new LocalAccountSnapshot(accountName, Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [ch], ch);
    }

    private static LocalCharacter CreateCharacter(ushort characterId, string name, byte level)
    {
        const string validHash = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
        return new LocalCharacter(
            characterId,
            0,
            name,
            0,
            level,
            0,
            1,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty),
            0,
            0,
            400,
            250,
            0,
            0,
            validHash);
    }

    private const string SampleEtc = """
        [limit level]
        96
        [postal]
        1919 1920
        [open quest index]
        8734
        [mission data table]
        [id]
        26
        [type]
        5
        [value]
        0
        [dungeon type]
        `crypt of pain dungeon` `dark temple dungeon`
        [/dungeon type]
        [clear]
        2
        [reward]
        490017511 1
        [/mission data table]
        [mission data table]
        [id]
        36
        [type]
        13
        [value list]
        100000386 100000381
        [/value list]
        [dungeon type]
        `Mt range of exile`
        [/dungeon type]
        [clear]
        1
        [reward]
        490019773 1
        [/mission data table]
        [mission data table]
        [id]
        30
        [type]
        9
        [value]
        0
        [dungeon type]
        `curse of bloodyfruit dungeon`
        [/dungeon type]
        [clear]
        40
        [reward]
        490018257 1
        [/mission data table]
        [mission data table]
        [id]
        35
        [type]
        1
        [value]
        0
        [dungeon type]
        [/dungeon type]
        [clear]
        2
        [reward]
        490017518 1
        [/mission data table]
        [mission category]
        5
        [select group]
        1
        [mission id]
        26
        [/mission id]
        [select group]
        2
        [mission id]
        36
        [/mission id]
        [select group]
        3
        [mission id]
        30
        [/mission id]
        [select group]
        4
        [mission id]
        35
        [/mission id]
        [/mission category]
        """;
}

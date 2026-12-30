using System.Globalization;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 冒险团「每周地下城信息」路由模块：
/// - C782 (ENUM_CMDPACKET_REQUEST_WEEKLY_DUNGEON_INFO) -> ACK782([1]) + N706(账号下各角色周常/日常计数)
/// - C783 (ENUM_CMDPACKET_SET_WEEKLY_DUNGEON_INFO_CONFIG) -> 持久化表头 5 列配置至 LocalAdventureState.WeeklyDungeonConfig
///   （进城同步由 Client110AccountFlagModule.SynchronizeTown110Async 推送 N708 恢复）
/// </summary>
public static class Client110WeeklyDungeonModule
{
    private static readonly LocalOperationHopeQuota OperationHopeQuota = new(3, 6, DayOfWeek.Thursday);

    private static readonly int[] Level100Types =
    [
        0,  // [prey] 普雷·伊希斯攻坚战
        1,  // [fiend] 超时空漩涡
        4,  // [operationhope] 代号 : 希望
        6,  // [towerofdazzlement] 眩惑之塔
        7,  // [evildomwar] 魔界大战
        8,  // [guilddungeon] 公会地下城
        9,  // [oculus] 洞察之眼 : 复活圣殿
        10, // [themineofabyss] 无底坑道
        11, // [thelandofmemory] 记忆之地
        12, // [cryptofpain] 痛苦地下室
        13, // [darktemple] 暗黑神殿
        14, // [oculusextend] 洞察之眼 : 深渊
        15, // [siroco] 希洛克攻坚战
        17, // [mtrangeofexile] 流放者山脉
        19, // [blackpurgatory] 黑鸦之境 (特殊频道)
        20, // [sirocochallenge] 希洛克挑战
        21, // [night_revelation] 启示之夜
        22, // [paradiseofruin] 黑鸦之境 (普通频道)
        26, // [ilrustrea] 红玉的诅咒
        27  // [ozma] 奥兹玛攻坚战
    ];

    private static readonly int[] Level110Types =
    [
        28, // [bakal] 机械崛起 : 巴卡尔攻坚战
        29, // [ispins] 失落之地 : 伊斯大陆
        30, // [outrage of storm] 风暴幽城 / 风暴逆鳞
        31, // [pre bakal] 机械崛起 : 开战
        32, // [myres] 次元回廊
        33, // [codenamegaebolg] 代号 : 盖波加
        34, // [duskyisland] 幽暗岛
        38, // [nobless code] 贵族机要
        39, // [nobless code dusk] 贵族机要 : 暮色
        40, // [destroyed castle of dead] 毁坏的寂静城
        41, // [meister laboratory] 机械七战神实验室
        42, // [white cloud valley] 白云溪谷
        43  // [solidaris] 索利达里斯
    ];

    private static readonly (int Type, uint BucketDungeonId)[] AdvancedDungeonMappings =
    [
        (28, Client110AdvancedDungeonWeeklyRules.BakalRaidBucketDungeonId),
        (29, Client110AdvancedDungeonWeeklyRules.IspinsBucketDungeonId),
        (31, Client110AdvancedDungeonWeeklyRules.PreBakalBucketDungeonId),
        (32, Client110AdvancedDungeonWeeklyRules.CloisterBucketDungeonId),
        (33, Client110AdvancedDungeonWeeklyRules.GaeBolgF1DungeonId),
        (34, Client110AdvancedDungeonWeeklyRules.DuskyIslandBucketDungeonId),
        (38, Client110AdvancedDungeonWeeklyRules.NoblesseBoardFinalDungeonId),
        (39, Client110AdvancedDungeonWeeklyRules.NoblesseSemiDungeonId),
        (40, Client110AdvancedDungeonWeeklyRules.DcodDungeonId),
        (41, Client110AdvancedDungeonWeeklyRules.MeisterPhase1DungeonId),
        (42, Client110AdvancedDungeonWeeklyRules.WhiteCloudValleyDungeonId),
        (43, Client110AdvancedDungeonWeeklyRules.SolidarisDungeonId)
    ];

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        ILocalGmOfflineGrantStore? offlineStore = null,
        IClient110AdvancedDungeonStore? advancedStore = null,
        Func<DateTimeOffset>? clock = null)
    {
        yield return new(
            new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110WeeklyDungeonPackets.RequestInfoOpcode),
            new RequestInfoHandler(offlineStore, advancedStore, clock));
        yield return new(
            new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, Client110WeeklyDungeonPackets.SetConfigOpcode),
            new SetConfigHandler());
    }

    internal static Client110WeeklyDungeonCharacterRow BuildCharacterRow(
        LocalAccountSnapshot account,
        LocalCharacter character,
        LocalAssetsSnapshot? assets,
        Client110AdvancedDungeonWeeklyState? weeklyState,
        DateTimeOffset now,
        long dayKey,
        long weekKey)
    {
        int[] weeklyUsed = new int[Client110WeeklyDungeonPackets.SlotCount];
        int[] dailyUsed = new int[Client110WeeklyDungeonPackets.SlotCount];
        byte[] canEnter = new byte[Client110WeeklyDungeonPackets.SlotCount];
        int[] rewardUsed = new int[Client110WeeklyDungeonPackets.SlotCount];

        if (character.Level >= 100)
        {
            foreach (int t in Level100Types)
                canEnter[t] = 1;
        }
        if (character.Level >= 110)
        {
            foreach (int t in Level110Types)
                canEnter[t] = 1;
        }

        // 1. 代号：希望 (type 4) — 直接存储在 character.Gameplay.OperationHopeEntries
        try
        {
            var hopeRem = LocalOperationHopeAdmission.Remaining(character.Gameplay, OperationHopeQuota, now);
            dailyUsed[4] = Math.Max(0, OperationHopeQuota.Daily - hopeRem.Daily);
            weeklyUsed[4] = Math.Max(0, OperationHopeQuota.Weekly - hopeRem.Weekly);
        }
        catch (InvalidDataException)
        {
            // 忽略异常旧档，保持 0
        }

        // 2. 风暴逆鳞 / 风暴幽城 (type 30) — 存储在 account.Adventure.StormWrathWeek
        {
            var stormWeek = account.Adventure.StormWrathWeek;
            bool stormCleared = stormWeek is not null && stormWeek.Week == weekKey
                && stormWeek.Cleared.Contains(character.Id);
            weeklyUsed[30] = stormCleared ? 1 : 0;
            rewardUsed[30] = stormCleared ? 1 : 0;
        }

        // 3. 110 级高级地下城 & 盖波加 (types 33, 38..43) — 存储在 Client110AdvancedDungeonWeeklyState
        foreach (var (type, bucketId) in AdvancedDungeonMappings)
        {
            var usage = Client110AdvancedDungeonWeeklyRules.ReadUsage(weeklyState, weekKey, character.Id, bucketId);
            weeklyUsed[type] = usage.EntryUsed;
            rewardUsed[type] = usage.RewardUsed;
        }

        // 4. 军团本与开战 (types 29, 31, 32, 34) 的入场/奖励计数保存在 Client110LegionPreBakalModule 私有运行时状态，
        // 上游未提供跨模块持久化读取接口，此处保持 0 而不伪造计数。

        // 5. 依赖角色资产回执的日常特殊奖励与 100 级半团本 (types 7, 9, 10..13, 17, 19)
        if (assets is not null)
        {
            dailyUsed[10] = LocalDungeonSpecialRewardRules.Used(assets, dayKey, LocalDungeonSpecialRewardRules.MineOfAbyss);
            dailyUsed[11] = LocalDungeonSpecialRewardRules.Used(assets, dayKey, LocalDungeonSpecialRewardRules.MemoryLand);
            dailyUsed[12] = LocalDungeonSpecialRewardRules.Used(assets, dayKey, LocalDungeonSpecialRewardRules.CryptOfPain);
            dailyUsed[13] = LocalDungeonSpecialRewardRules.Used(assets, dayKey, LocalDungeonSpecialRewardRules.DarkTemple);

            var periods = LocalOculusEntryRules.Periods(now);

            // 魔界大战 (type 7)
            var evildom = LocalEvildomWarAdmissionRules.Read(assets, now, unlimitedChallenges: false);
            dailyUsed[7] = evildom.DailyUsed;
            weeklyUsed[7] = evildom.WeeklyUsed;

            // 洞察之眼 (type 9)
            var oculus = LocalOculusEntryRules.Read(assets, now);
            byte oculusReward = LocalOculusRewardEntitlements.Used(assets, now);
            dailyUsed[9] = oculus.DailyUsed;
            weeklyUsed[9] = oculus.WeeklyUsed;
            rewardUsed[9] = oculusReward;

            // 流放者山脉 (type 17)
            var exile = LocalExileEntryRules.Read(assets, 100000381u, now);
            int exileReward = CountPrefixReceipts(assets, "black-exile-reward:counter:100000381:1:" + periods.Week.ToString(CultureInfo.InvariantCulture) + ":");
            dailyUsed[17] = exile.DailyUsed;
            weeklyUsed[17] = exile.WeeklyUsed;
            rewardUsed[17] = exileReward;

            // 黑鸦之境周常 (type 19)
            var bp = LocalBlackPurgatoryEntryRules.Read(assets, now);
            int bpReward = CountPrefixReceipts(assets, "black-exile-reward:counter:100000521:1:" + periods.Week.ToString(CultureInfo.InvariantCulture) + ":");
            dailyUsed[19] = bp.DailyUsed;
            weeklyUsed[19] = bp.WeeklyUsed;
            rewardUsed[19] = bpReward;
        }

        return new Client110WeeklyDungeonCharacterRow(
            character.Name,
            weeklyUsed,
            dailyUsed,
            canEnter,
            rewardUsed);
    }

    private static int CountPrefixReceipts(LocalAssetsSnapshot assets, string prefix)
    {
        int count = 0;
        foreach (string key in assets.Receipts.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal))
                count++;
        }
        return Math.Clamp(count, 0, 99);
    }

    private sealed class RequestInfoHandler(
        ILocalGmOfflineGrantStore? offlineStore,
        IClient110AdvancedDungeonStore? advancedStore,
        Func<DateTimeOffset>? clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110WeeklyDungeonPackets.ReadRequestInfo(packet.Body);
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account is null)
            {
                await context.SendAsync(
                    PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                        Client110WeeklyDungeonPackets.RequestInfoOpcode, packet.Sequence,
                        Client110WeeklyDungeonPackets.RequestInfoSuccessAck()),
                    token);
                return new("Client110WeeklyDungeonInfoNoAccount");
            }

            var now = (clock ?? Client110DungeonModule.AdvancedDungeonClock)();
            long dayKey = LocalProgressionRules.DayKey(now);
            long weekKey = Client110AdvancedDungeonWeeklyRules.CurrentWeek(now);
            var advStore = advancedStore ?? Client110DungeonModule.AdvancedDungeonStore;
            Client110AdvancedDungeonWeeklyState? weeklyState = advStore is not null
                ? await advStore.ReadWeeklyAsync(account.Account, token)
                : null;

            var matched = ResolveCharacters(account, req.CharacterNames);
            var selectedAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var rows = new List<Client110WeeklyDungeonCharacterRow>(matched.Count);
            foreach (var character in matched)
            {
                LocalAssetsSnapshot? charAssets = null;
                if (selectedAssets is not null && selectedAssets.CharacterId == character.Id && selectedAssets.BelongsTo(account))
                {
                    charAssets = selectedAssets;
                }
                else if (offlineStore is not null && character.Level >= 100)
                {
                    try
                    {
                        var inspected = await offlineStore.InspectCharacterAsync(account.Account, character.Id, token);
                        charAssets = inspected?.Assets;
                    }
                    catch
                    {
                        // 单角色离线读取失败不影响整表返回
                    }
                }
                rows.Add(BuildCharacterRow(account, character, charAssets, weeklyState, now, dayKey, weekKey));
            }

            await context.SendAsync(
                PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                    Client110WeeklyDungeonPackets.RequestInfoOpcode, packet.Sequence,
                    Client110WeeklyDungeonPackets.RequestInfoSuccessAck()),
                token);

            byte serverGroup = req.ServerGroup == 0
                ? (byte)Client110ChannelDirectoryPackets.DefaultServerGroup
                : req.ServerGroup;
            for (int start = 0; start < rows.Count; start += Client110WeeklyDungeonPackets.MaxCharactersPerNotice)
            {
                int count = Math.Min(Client110WeeklyDungeonPackets.MaxCharactersPerNotice, rows.Count - start);
                var batch = rows.GetRange(start, count);
                await context.SendAsync(
                    PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                        Client110WeeklyDungeonPackets.InfoNoticeOpcode, packet.Sequence,
                        Client110WeeklyDungeonPackets.InfoNotice(serverGroup, batch)),
                    token);
            }

            string detail = $"sg={serverGroup}; type={req.DungeonType}; chars={rows.Count}";
            await context.RecordResultAsync("Client110WeeklyDungeonInfoSent", detail);
            return new("Client110WeeklyDungeonInfoSent", detail);
        }

        private static List<LocalCharacter> ResolveCharacters(LocalAccountSnapshot account, string[] requestedNames)
        {
            var result = new List<LocalCharacter>();
            var seen = new HashSet<ushort>();
            if (requestedNames.Length > 0)
            {
                foreach (string name in requestedNames)
                {
                    if (string.IsNullOrWhiteSpace(name))
                        continue;
                    var found = account.Characters.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal))
                        ?? account.Characters.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (found is not null && seen.Add(found.Id))
                        result.Add(found);
                }
            }
            if (result.Count == 0)
            {
                foreach (var character in account.Characters)
                {
                    if (seen.Add(character.Id))
                        result.Add(character);
                }
            }
            return result;
        }
    }

    private sealed class SetConfigHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var columns = Client110WeeklyDungeonPackets.ReadSetConfig(packet.Body);
            var effect = await context.Session.SubmitAsync(new LocalAdventureWeeklyDungeonConfigCommand(columns), token);
            if (effect.Outcome is not LocalAdventureOutcome outcome)
                throw new ProtocolException("Unexpected weekly dungeon config owner result");
            string status = outcome.Error == 0 ? "Client110WeeklyDungeonConfigSaved" : "Client110WeeklyDungeonConfigRejected";
            string detail = $"cols={string.Join(',', columns)}";
            await context.RecordResultAsync(status, detail);
            return new(status, detail);
        }
    }
}

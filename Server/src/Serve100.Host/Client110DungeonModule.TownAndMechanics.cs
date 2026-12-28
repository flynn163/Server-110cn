using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110DungeonModule
{
    // -------------------------------------------------------------------------
    // 6. Post-Return Town Recovery Barrier (C35 / C623 / C36 / C1418 + lazy town action guard)
    // -------------------------------------------------------------------------

    internal static async ValueTask EnsureTownRecoveryConfirmedAsync(
        RouteContext context,
        ushort sequence,
        ILocalQuestCatalog? quests,
        CancellationToken token,
        string triggerLabel = "Real C35",
        bool unlockSpecialChannelQuests = false)
    {
        var snapshot = context.Session.Snapshot;
        var account = snapshot.Get<LocalAccountSnapshot>();
        var recovery = snapshot.Get<LocalTownRecovery>();
        if (account is null || recovery is null || !recovery.Current(account))
            return;

        var confirmation = await context.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand(), token);
        if (confirmation.Outcome is not LocalTownRecoveryOutcome { Restored: true, Assets: { } assets } outcome)
            return;

        if (recovery.SelectorOnly)
        {
            await SendNoticeAsync(context, 120, sequence, LocalEntryPackets.TownScene(), token);
            await context.RecordResultAsync("Client110TownSelectorRestored", $"{triggerLabel} confirmed; selector cleared");
            return;
        }

        var character = outcome.Account.Selected!;
        var actor = ResolveReturnedActor(character, context);
        var ctx110 = WithBridgeFlag(context);

        var notices = new List<(ushort Opcode, byte[] Body)>
        {
            (2, LocalActorProjection.Mode0(ctx110, actor)),
            (2, LocalActorProjection.Mode1(ctx110, actor))
        };
        // Mode1 resets worn slots, but leaves the ordinary bag intact. The
        // return request has already projected its committed asset changes.
        notices.AddRange(Client110AssetsSkillsModule.BuildOrdinaryBagChangePackets110(
            snapshot.Get<LocalAssetsSnapshot>(), assets));
        notices.AddRange(Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(character, assets));
        notices.Add((53, LocalEntryPackets.AccountWallet(assets.Cera)));
        bool crystalActive = LocalPremiumRules.Remaining(assets.Premium, LocalPremiumRules.Crystal, DateTimeOffset.UtcNow) > 0;
        if (crystalActive)
        {
            notices.Add((Client110MallGiftPackets.CrystalContractNoticeOpcode,
                LocalCrystalContractPackets.Selection(character.Gameplay.CrystalContractSelection)));
        }
        if (quests is not null)
        {
            if(!LocalQuestNpcProjection.SuppressedQuests(character).IsEmpty)
                notices.Add((Client110QuestPackets.ActiveQuestsOpcode,Client110QuestPackets.ActiveQuests([])));
            notices.Add((Client110QuestPackets.ActiveQuestsOpcode, BuildActiveQuestsN561(character, assets, quests, inDungeon: false)));
            if (character.Level > 0 && character.Gameplay.Initialized)
            {
                var available = Client110QuestsCommerceModule.BuildAvailableQuestIds(character, quests, assets, context.PreparedQuestTicket);
                notices.Add((Client110QuestPackets.AvailableQuestsOpcode, Client110QuestPackets.AvailableQuests(character.Level, available)));
            }
            notices.Add((Client110QuestPackets.ClearedQuestsOpcode, BuildClearedQuestsN342(character, unlockSpecialChannelQuests, quests)));
        }
        notices.Add((120, LocalEntryPackets.TownScene()));

        foreach (var notice in notices)
            await SendNoticeAsync(context, notice.Opcode, sequence, notice.Body, token);
        Client110MallGiftModule.RecordCrystalProjected(context.Session, outcome.Account, character.Id, crystalActive, inTown: true);
        await context.RecordResultAsync("Client110TownStateRestored", $"{triggerLabel} confirmed; 110CN actor/bag/quests restored");
        // 副本内升级/通关（含组队/高级本/团本）退出回城后补发一次 N2176，确保客户端实时弹出成就红点。
        await Client110AchievementModule.TryProjectAsync(context, sequence, token);
    }

    private sealed class TownRecoveryHandler(IFrameHandler inner, ILocalQuestCatalog? quests, bool unlockSpecialChannelQuests = false) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var before = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var result = await inner.HandleAsync(packet, context, token);
            if (result.Outcome is "LocalEntryTownAreaReplay" or "LocalEntryRoomReturnReplay")
            {
                if (quests is not null)
                {
                    await Client110QuestNpcProjection.SceneChangedAsync(context,before,packet.Sequence,quests,unlockSpecialChannelQuests,token);
                    await Client110QuestTownArrival.ProjectAsync(context, before, packet.Sequence, quests, token);
                }
                return result;
            }

            if (result.Outcome is not ("LocalEntryPositionSaved" or "LocalEntryMotionSaved"
                or "LocalEntryTownAreaChanged" or "LocalEntryRoomReturned"
                or "LocalEntryTownBoundaryMovementIgnored" or "LocalEntryLobbyMovementIgnored"
                or "LocalEntryOculusMovementObserved"
                or "LocalEntrySpecialLobbyMovement" or "LocalEntrySpecialLobbyArrival" or "LocalEntryRaidMovementObserved"))
                return result;

            string trigger = packet.Opcode == 35 ? "Real C35" : $"Town op={packet.Opcode}";
            await EnsureTownRecoveryConfirmedAsync(context, packet.Sequence, quests, token, trigger, unlockSpecialChannelQuests);
            if (quests is not null && result.Outcome is "LocalEntryPositionSaved" or "LocalEntryMotionSaved"
                or "LocalEntryTownAreaChanged" or "LocalEntryRoomReturned")
            {
                await Client110QuestNpcProjection.SceneChangedAsync(context,before,packet.Sequence,quests,unlockSpecialChannelQuests,token);
                await Client110QuestTownArrival.ProjectAsync(context, before, packet.Sequence, quests, token);
            }
            return result;
        }
    }

    // -------------------------------------------------------------------------
    // 7. Special Reward Counters & 110CN N12(+4B) Remaining Announcement (P1-5)
    // -------------------------------------------------------------------------

    private sealed class SpecialRewardEntryWrapper(IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var result = await inner.HandleAsync(packet, context, token);
            await ProjectSpecialRewardEntryAsync(packet, context, result, token);
            return result;
        }
    }

    // 110CN 高级地下城默认次数沿用 PVF（仅在无持久化 Store 的纯单测环境下作为静态回退）。
    // 生产运行中由 IClient110AdvancedDungeonStore 按周四 06:00 周窗口实时读取 MySQL 扣减结果投影到 N537 / N1734。
    // 客户端在 0x14184C06F/0x14184C8DC 读 N537 (g_DungeonMgr+0xfee8)，在 0x140A92236/0x140A92876 读 N1734 (全量覆盖表)。
    internal static IClient110AdvancedDungeonStore? AdvancedDungeonStore { get; set; }
    internal static Func<DateTimeOffset> AdvancedDungeonClock { get; set; } = static () => DateTimeOffset.UtcNow;

    internal static readonly (uint DungeonId, byte DailyRemaining, byte WeeklyRemaining, byte RewardRemaining)[] Client110AdvancedDungeonCounts =
    [
        (100003322u, 3, 3, 1), // 盖波加 F1 入场计数行
        (100003325u, 3, 3, 1), // 盖波加 F4 奖励计数行
        (100002627u, 6, 6, 6), // 毁坏的寂静城
        (400001561u, 6, 6, 6), // 机械七战神实验室
        (100003315u, 6, 6, 6), // 贵族机要：暮色
        (400001978u, 2, 2, 2), // 贵族机要（原版 4 人棋盘）
        (100003312u, 2, 2, 2), // 白云溪谷（与索利达里斯共享每周 2 次）
        (100003318u, 2, 2, 2), // 索利达里斯（与白云溪谷共享每周 2 次）
        (100003392u, 99, 99, 99), // 未知之林（与隐秘之林共享每周 99 次）
        (100003393u, 99, 99, 99)  // 隐秘之林
    ];

    private static bool IsClient110AdvancedCountDungeon(uint dungeon)
        => Client110AdvancedDungeonWeeklyRules.ResolveBucket(dungeon) != 0;

    internal static async ValueTask ProjectSpecialRewards110Async(
        RouteContext context,
        ushort sequence,
        CancellationToken token,
        uint announcement = 0,
        bool afterRoomLoad = false,
        IClient110AdvancedDungeonStore? advancedStoreOverride = null,
        DateTimeOffset? nowOverride = null)
    {
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account is not { Selected.Gameplay.Initialized: true }
            || !LocalEntryRules.Owns(account, context.Session.Id)
            || context.Session.Snapshot.Get<LocalChannelState>()?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel)
        {
            return;
        }

        if (account.Adventure.StormWrathWeek is not null)
            await ProjectStormWrathWeeklyAsync(account, context, sequence, token);

        var advStore = advancedStoreOverride ?? AdvancedDungeonStore;
        var now = nowOverride ?? AdvancedDungeonClock();
        long currentWeek = Client110AdvancedDungeonWeeklyRules.CurrentWeek(now);
        Client110AdvancedDungeonWeeklyState? weeklyState = null;
        if (advStore is not null && !string.IsNullOrWhiteSpace(account.Account))
        {
            try { weeklyState = await advStore.ReadWeeklyAsync(account.Account, token); }
            catch { weeklyState = null; }
        }
        var advancedCounts = Client110AdvancedDungeonWeeklyRules.ProjectAllCounts(
            weeklyState, currentWeek, account.Selected.Id);

        SessionResult effect;
        try
        {
            effect = await context.Session.SubmitAsync(
                new LocalDungeonSpecialRewardCountCommand { AfterRoomLoad = afterRoomLoad },
                token);
        }
        catch (NotSupportedException)
        {
            return;
        }
        if (effect.Outcome is not LocalDungeonSpecialRewardCountOutcome count)
            return;

        if (count.UnlimitedExileEntry)
        {
            await SendNoticeAsync(context, LocalExilePackets.CountersOpcode, sequence,
                LocalExilePackets.Counters(0, 0, 0), token);
        }

        // N537 (6B @ 0x3fd3ac0, 100% compatible)
        var sentN537 = new HashSet<uint>();
        foreach (var black in count.BlackPurgatoryRows)
        {
            if (IsClient110AdvancedCountDungeon(black.Dungeon)) continue;
            sentN537.Add(black.Dungeon);
            await SendNoticeAsync(context, LocalEvildomWarPackets.CountersOpcode, sequence,
                LocalEvildomWarPackets.Counters(black.Dungeon, black.DailyRemaining, black.WeeklyRemaining), token);
        }
        foreach (var adv in advancedCounts)
        {
            if (!sentN537.Add(adv.DungeonId))
                continue;
            await SendNoticeAsync(context, LocalEvildomWarPackets.CountersOpcode, sequence,
                LocalEvildomWarPackets.Counters(adv.DungeonId, adv.DailyRemaining, adv.WeeklyRemaining), token);
        }

        // N1734 (1 + 5*n B @ 0x1b35520, 全量覆盖整张表，必须合并 110 级高级地下城、盖波加与未知之森条目后一次下发)
        var rows = count.Rows.AddRange(count.OculusRows).AddRange(count.UnlimitedRewardRows);
        var seenN1734 = new HashSet<uint>();
        var remainingPairs = new List<(uint Dungeon, byte Remaining)>(
            rows.Length + count.BlackPurgatoryRows.Length + advancedCounts.Length);
        foreach (var row in rows)
        {
            if (!IsClient110AdvancedCountDungeon(row.Dungeon) && seenN1734.Add(row.Dungeon))
                remainingPairs.Add((row.Dungeon, row.Remaining));
        }
        foreach (var black in count.BlackPurgatoryRows)
        {
            if (!IsClient110AdvancedCountDungeon(black.Dungeon) && seenN1734.Add(black.Dungeon))
                remainingPairs.Add((black.Dungeon, black.RewardRemaining));
        }
        foreach (var adv in advancedCounts)
        {
            if (seenN1734.Add(adv.DungeonId))
                remainingPairs.Add((adv.DungeonId, adv.RewardRemaining));
        }
        if (remainingPairs.Count > 0)
        {
            await SendNoticeAsync(context, LocalDungeonSpecialRewardPackets.CountNotification, sequence,
                Client110DungeonPackets.SpecialRewardRemainingN1734(remainingPairs), token);
        }

        if (count.OculusEntryCounts is { } oculusEntry)
        {
            await SendNoticeAsync(context, LocalOculusPackets.CountersOpcode, sequence,
                LocalOculusModule.EntryCounters(oculusEntry), token);
        }

        if (count.Rows.Length > 0)
        {
            string summary = string.Join(", ", count.Rows.Select(row => $"{row.Dungeon}:{row.Remaining}/{row.Limit}"));
            await context.RecordResultAsync("Client110DungeonSpecialRewardCount",
                $"Day={count.Day}; Counts={summary}");
        }

        // N12 (@ 0x4008bb0): MUST use 110CN +4B tail SpecialRemainingMessageN12, NEVER legacy 100-cap N12.
        uint messageDungeon = LocalOculusRewardRules.Supported(announcement)
            ? announcement
            : LocalDungeonSpecialRewardRules.Supported(announcement)
                ? LocalDungeonSpecialRewardRules.CounterDungeon(announcement)
                : 0;
        if (messageDungeon != 0 && rows.SingleOrDefault(row => row.Dungeon == messageDungeon) is { } current)
        {
            await SendNoticeAsync(context, LocalDungeonSpecialRewardPackets.MessageNotification, sequence,
                Client110DungeonPackets.SpecialRemainingMessageN12(current.Dungeon, current.Remaining), token);
        }
    }

    internal static ValueTask ProjectStormWrathWeeklyAsync(
        LocalAccountSnapshot account, RouteContext context, ushort sequence, CancellationToken token)
    {
        var week = account.Adventure.StormWrathWeek;
        if (week is null)
            return ValueTask.CompletedTask;

        var rows = new List<(ushort Id, byte[] Name, bool Cleared)>();
        if (week.Week >= LocalOculusEntryRules.Periods(DateTimeOffset.UtcNow).Week)
        {
            foreach (ushort id in week.Bound)
            {
                var character = account.Characters.FirstOrDefault(character => character.Id == id);
                byte[] name = LocalEntryPackets.EncodeCharacterName(character?.Name ?? $"#{id}");
                if (name.Length >= 29)
                    name = LocalEntryPackets.EncodeCharacterName($"#{id}");
                rows.Add((id, name, week.Cleared.Contains(id)));
            }
        }
        return SendNoticeAsync(context, Client110DungeonPackets.StormWrathWeeklyNoticeOpcode,
            sequence, Client110DungeonPackets.StormWrathWeeklyInfo(rows), token);
    }

    // -------------------------------------------------------------------------
    // 8. In-Dungeon Equipment Durability Loss (C48 -> 188B N14(list=3), P0-4)
    // -------------------------------------------------------------------------

    private sealed class DurabilityHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            byte slot = ReadDurabilitySlot(packet.Body);
            var result = await context.Session.SubmitAsync(new LocalEquipmentDurabilityCommand(packet.Sequence, slot), token);
            var outcome = result.Outcome as LocalEquipmentDurabilityOutcome
                ?? throw new ProtocolException("110CN durability owner omitted result");
            if (outcome.Result == LocalEquipmentDurabilityStatus.LeaseLost)
                throw new ProtocolException("110CN durability owner is retired");

            if (outcome.Result == LocalEquipmentDurabilityStatus.Applied)
            {
                var rows = outcome.Assets ?? throw new ProtocolException("110CN durability omitted committed equipment");
                if (slot == LocalEquipmentDurabilityRules.CharmWearSlot)
                {
                    var charm = LocalEquipmentDurabilityRules.FindQuickSlotCharm(rows)
                        ?? throw new ProtocolException("110CN durability omitted committed quick-slot charm");
                    await SendNoticeAsync(context, 14, packet.Sequence,
                        Client110AssetsPackets.OrdinaryBagDelta(0, [LocalAssetsModule.ItemView(charm)]), token);
                }
                else
                {
                    var wornRow = LocalItemRules.All(rows).Single(item => item.Location == 3 && item.Slot == slot);
                    await SendNoticeAsync(context, 14, packet.Sequence,
                        Client110AssetsPackets.OrdinaryBagDelta(3, [LocalAssetsModule.ItemView(wornRow)]), token);
                }
            }

            await context.RecordResultAsync("Client110EquipmentDurability" + outcome.Result, JsonSerializer.Serialize(new
            {
                slot,
                outcome.Reason,
                Revision = outcome.Assets?.Revision
            }));
            return new("LocalEquipmentDurability" + outcome.Result, outcome.Reason);
        }

        private static byte ReadDurabilitySlot(ReadOnlySpan<byte> body)
        {
            // Native 110CN C48 writes 1B U8(wearSlot); slot 48%14=6 has BlockSize=8 so un-trimmed wire frames are 8B zero-padded.
            if (body.Length == 1)
                return body[0];
            if (body.Length == 8 && body.Slice(1).IndexOfAnyExcept((byte)0) < 0)
                return body[0];
            throw new ProtocolException("110CN durability report (C48) must contain one actor equipment slot byte");
        }
    }

    // -------------------------------------------------------------------------
    // 9. Automatic Repair (8B/7B) & NPC Equipment Repair (C23 -> 10B ACK23 + 188B N13/N14, P0-5)
    // -------------------------------------------------------------------------

    private sealed class RepairHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (IsAutomaticRepairBody(packet.Body))
                return await HandleAutomaticRepairAsync(packet, context, token);
            return await HandleOrdinaryRepairAsync(packet, context, token);
        }

        private static bool IsAutomaticRepairBody(ReadOnlySpan<byte> body)
            => body.SequenceEqual(AutomaticRepairBody8) || body.SequenceEqual(AutomaticRepairBody7);

        private static async ValueTask<RouteResult> HandleAutomaticRepairAsync(
            WirePacket packet,
            RouteContext context,
            CancellationToken token)
        {
            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var result = await context.Session.SubmitAsync(new LocalAutomaticRepairCommand(packet.Sequence), token);
            var outcome = result.Outcome as LocalAutomaticRepairOutcome
                ?? throw new ProtocolException("110CN automatic repair owner omitted its result");
            if (outcome.Result == LocalAutomaticRepairStatus.LeaseLost)
                throw new ProtocolException("110CN automatic repair owner retired");

            bool accepted = outcome.Result is LocalAutomaticRepairStatus.Repaired
                or LocalAutomaticRepairStatus.Unchanged
                or LocalAutomaticRepairStatus.Replay;

            if (accepted)
            {
                var assets = outcome.Assets ?? throw new ProtocolException("110CN automatic repair omitted committed assets");
                LocalAssetsRules.Validate(assets, outcome.Account);
                await SendReplyAsync(context, 23, packet.Sequence,
                    LocalEquipmentRepairPackets.Repaired(checked((uint)assets.Gold), 0, ushort.MaxValue), token);
                await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(
                    context, packet.Sequence, beforeAssets, assets, token);
                await SendNoticeAsync(context, 14, packet.Sequence,
                    Client110AssetsPackets.OrdinaryWornDelta(BuildWornViews(assets)), token);
            }
            else
            {
                await SendReplyAsync(context, 23, packet.Sequence, LocalCommercePackets.Rejected(0), token);
            }

            await context.RecordResultAsync("Client110AutomaticRepair" + outcome.Result, JsonSerializer.Serialize(new
            {
                outcome.Reason,
                BodyLength = packet.Body.Length,
                Revision = outcome.Assets?.Revision
            }));
            return new("LocalAutomaticRepair" + outcome.Result, outcome.Reason);
        }

        private static async ValueTask<RouteResult> HandleOrdinaryRepairAsync(
            WirePacket packet,
            RouteContext context,
            CancellationToken token)
        {
            LocalEquipmentRepairRequest repair;
            try
            {
                repair = LocalEquipmentRepairPackets.Read(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendReplyAsync(context, 23, packet.Sequence, LocalCommercePackets.Rejected(0), token);
                await context.RecordResultAsync("Client110EquipmentRepairRejected", ex.Message);
                return new("LocalCommerceRejected", ex.Message);
            }

            var command = new LocalEquipmentRepairCommand(
                packet.Sequence, repair.List, repair.Slot, repair.Npc, repair.Mode, repair.Quick);
            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var result = await context.Session.SubmitAsync(command, token);
            var outcome = result.Outcome as LocalCommerceOutcome
                ?? throw new ProtocolException("110CN equipment repair owner omitted its result");
            if (outcome.Result == LocalCommerceStatus.LeaseLost)
                throw new ProtocolException("110CN equipment repair owner retired");

            if (outcome.Result is LocalCommerceStatus.Rejected or LocalCommerceStatus.PersistenceFailure)
            {
                await SendReplyAsync(context, 23, packet.Sequence, LocalCommercePackets.Rejected(0), token);
                await context.RecordResultAsync("Client110EquipmentRepair" + outcome.Result, JsonSerializer.Serialize(new
                {
                    repair.List,
                    repair.Slot,
                    repair.Mode,
                    repair.Quick,
                    outcome.Reason
                }));
                return new("LocalCommerce" + outcome.Result, outcome.Reason);
            }

            var assets = outcome.Assets ?? throw new ProtocolException("110CN equipment repair omitted committed assets");
            await SendReplyAsync(context, 23, packet.Sequence,
                LocalEquipmentRepairPackets.Repaired(checked((uint)assets.Gold), repair.List, repair.Slot), token);
            await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(
                context, packet.Sequence, beforeAssets, assets, token);
            await SendNoticeAsync(context, 14, packet.Sequence,
                Client110AssetsPackets.OrdinaryWornDelta(BuildWornViews(assets)), token);

            await context.RecordResultAsync("Client110EquipmentRepair" + outcome.Result, JsonSerializer.Serialize(new
            {
                repair.List,
                repair.Slot,
                repair.Mode,
                repair.Quick,
                Gold = assets.Gold,
                Revision = assets.Revision
            }));
            return new("LocalCommerce" + outcome.Result, outcome.Reason);
        }
    }

    // -------------------------------------------------------------------------
    // 10. Character Services: Slot 3 Seven-Buff & Slot 4 Free HP/MP Recovery (C897 76B/80B -> 77B / 4B ACK897, P1-7)
    // -------------------------------------------------------------------------

    private sealed class HpMpRecoveryHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!TryNormalizeServiceReport76(packet.Body, out var normalized))
            {
                await SendReplyAsync(context, 897, packet.Sequence, LocalSevenBuffPackets.Unsupported(), token);
                await context.RecordResultAsync("Client110HpMpRecoveryUnsupported", $"len={packet.Body.Length}");
                return new("LocalCharacterServiceUnsupported", "Unsupported 110CN C897 length");
            }

            bool isSevenBuff;
            try
            {
                isSevenBuff = LocalSevenBuffPackets.ReadKnownReport(normalized);
            }
            catch (ProtocolException ex)
            {
                await SendReplyAsync(context, 897, packet.Sequence, LocalSevenBuffPackets.Unsupported(), token);
                await context.RecordResultAsync("Client110HpMpRecoveryUnsupported", ex.Message);
                return new("LocalCharacterServiceUnsupported", ex.Message);
            }

            if (isSevenBuff)
            {
                var buffResult = await context.Session.SubmitAsync(new LocalSevenBuffCommand(), token);
                var buffOutcome = buffResult.Outcome as LocalSevenBuffOutcome
                    ?? throw new ProtocolException("110CN seven-buff owner omitted its outcome");
                if (buffOutcome.Result == LocalSevenBuffStatus.LeaseLost)
                    throw new ProtocolException("110CN seven-buff owner retired");

                if (buffOutcome.Account.Selected is { } character)
                {
                    byte[] snapshot77 = LocalCharacterServiceModule.Packet(
                        buffOutcome.Account.Premium.Services,
                        character.Gameplay.CharacterServices,
                        DateTimeOffset.UtcNow,
                        LocalHpMpRecoveryReceipt.Used(
                            buffOutcome.Account,
                            context.Session.Snapshot.Get<LocalDungeonState>(),
                            context.Session.Snapshot.Get<LocalHpMpRecoveryReceipt>()));
                    await SendReplyAsync(context, 897, packet.Sequence, snapshot77, token);
                    Client110MallGiftModule.RecordCharacterServicesSnapshot(context.Session, buffOutcome.Account, character.Id, snapshot77);
                }

                await context.RecordResultAsync("Client110SevenBuff" + buffOutcome.Result, JsonSerializer.Serialize(new
                {
                    buffOutcome.Reason,
                    Revision = buffOutcome.Assets?.Revision
                }));
                return new("LocalSevenBuff" + buffOutcome.Result, buffOutcome.Reason);
            }

            if (!LocalHpMpRecoveryPackets.IsOrdinaryReport(normalized))
            {
                await SendReplyAsync(context, 897, packet.Sequence, LocalSevenBuffPackets.Unsupported(), token);
                await context.RecordResultAsync("Client110HpMpRecoveryUnsupported", "Non-HP/MP service report");
                return new("LocalCharacterServiceUnsupported", "Unsupported character service slot on 110CN");
            }

            var result = await context.Session.SubmitAsync(new LocalHpMpRecoveryCommand { AllowCleared = true }, token);
            var outcome = result.Outcome as LocalHpMpRecoveryOutcome
                ?? throw new ProtocolException("110CN HP/MP recovery owner omitted its outcome");
            if (outcome.Result == LocalHpMpRecoveryStatus.LeaseLost)
                throw new ProtocolException("110CN HP/MP recovery owner retired");

            if (outcome.Result is LocalHpMpRecoveryStatus.Recovered or LocalHpMpRecoveryStatus.Replay)
            {
                byte[] snapshot77 = LocalCharacterServiceModule.Packet(
                    outcome.Account.Premium.Services,
                    outcome.Account.Selected!.Gameplay.CharacterServices,
                    DateTimeOffset.UtcNow,
                    LocalHpMpRecoveryReceipt.Used(
                        outcome.Account,
                        context.Session.Snapshot.Get<LocalDungeonState>(),
                        context.Session.Snapshot.Get<LocalHpMpRecoveryReceipt>()));
                await SendReplyAsync(context, 897, packet.Sequence, snapshot77, token);
                Client110MallGiftModule.RecordCharacterServicesSnapshot(context.Session, outcome.Account, outcome.Account.Selected.Id, snapshot77);
            }
            else if (outcome.Result == LocalHpMpRecoveryStatus.Rejected
                && outcome.Reason == "No ordinary dungeon owner"
                && outcome.Account.Selected is { } lateCharacter
                && outcome.Account.Premium.Services.Slot4 > DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            {
                // 退图/再次挑战瞬间到达的在途 C897：契约有效时回传当前 77B 快照静默同步，避免返回 Unsupported 诱发客户端重试。
                byte[] snapshot77 = LocalCharacterServiceModule.Packet(
                    outcome.Account.Premium.Services,
                    lateCharacter.Gameplay.CharacterServices,
                    DateTimeOffset.UtcNow,
                    0);
                await SendReplyAsync(context, 897, packet.Sequence, snapshot77, token);
                Client110MallGiftModule.RecordCharacterServicesSnapshot(context.Session, outcome.Account, lateCharacter.Id, snapshot77);
                await context.RecordResultAsync("Client110HpMpRecoveryLateIgnored", JsonSerializer.Serialize(new
                {
                    outcome.Reason,
                    Revision = outcome.Assets?.Revision
                }));
                return new("LocalHpMpRecoveryLateIgnored", outcome.Reason);
            }
            else
            {
                await SendReplyAsync(context, 897, packet.Sequence, LocalSevenBuffPackets.Unsupported(), token);
            }

            await context.RecordResultAsync("Client110HpMpRecovery" + outcome.Result, JsonSerializer.Serialize(new
            {
                outcome.Reason,
                Revision = outcome.Assets?.Revision
            }));
            return new("LocalHpMpRecovery" + outcome.Result, outcome.Reason);
        }

        private static bool TryNormalizeServiceReport76(ReadOnlySpan<byte> body, out ReadOnlySpan<byte> normalized)
        {
            // Native 110CN C897 is 76B; slot 897%14=1 has BlockSize=8 so un-trimmed wire frames are 80B zero-padded.
            if (body.Length == 76)
            {
                normalized = body;
                return true;
            }
            if (body.Length == 80 && body.Slice(76).IndexOfAnyExcept((byte)0) < 0)
            {
                normalized = body.Slice(0, 76);
                return true;
            }
            normalized = default;
            return false;
        }
    }


    // -------------------------------------------------------------------------
    // 12. Tier 1 Special Dungeon: Abaddon Tower (Gate=100, C1701/1702/1703, N1722/1723/1724)
    // -------------------------------------------------------------------------

    private sealed class AbaddonMechanicsHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            SessionCommand command;
            if (packet.Opcode == 1703)
            {
                byte[] body18 = NormalizeAbaddonHpBody18(packet.Body);
                var hp = LocalAbaddonMechanicsPackets.ReadHp(body18);
                command = new LocalAbaddonHpCommand(hp.Kind, hp.Actor, hp.Monster, hp.Hp, body18.ToImmutableArray());
            }
            else
            {
                LocalEntryPackets.ReadEmptyRequest(packet.Body);
                command = packet.Opcode == 1701
                    ? new LocalAbaddonTimerCommand()
                    : new LocalAbaddonTimeoutCommand();
            }

            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalAbaddonMechanicsOutcome
                ?? throw new ProtocolException("110CN Abaddon clock has no current owner");
            await context.RecordResultAsync("Client110Abaddon" + outcome.Status,
                $"run={outcome.Run.RunId}; opcode={packet.Opcode}; reason={outcome.Reason}");
            return new("LocalAbaddon" + outcome.Status, outcome.Reason);
        }

        private static byte[] NormalizeAbaddonHpBody18(ReadOnlySpan<byte> body)
        {
            // Native 110CN C1703 is 18B; slot 1703%14=9 has BlockSize=16 so un-trimmed wire frames are 32B zero-padded.
            if (body.Length == 18)
                return body.ToArray();
            if (body.Length == 32 && body.Slice(18).IndexOfAnyExcept((byte)0) < 0)
                return body.Slice(0, 18).ToArray();
            throw new ProtocolException("110CN Abaddon HP report (C1703) must contain 18 bytes");
        }
    }

    private static async ValueTask SendAbaddonView110Async(
        RouteContext context,
        ushort sequence,
        CancellationToken token)
    {
        var result = await context.Session.SubmitAsync(new LocalAbaddonViewCommand(), token);
        if (result.Outcome is not LocalAbaddonViewOutcome view)
            throw new ProtocolException("110CN Abaddon account view is absent");

        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var rows = view.Characters
            .Select(row => new LocalAbaddonWireCharacter(
                account.Characters.Single(c => c.Id == row.Character).StorageSlot,
                row.Name,
                row.Floors,
                row.Registered,
                row.Charged,
                row.Rewarded))
            .ToArray();
        // Verified 110CN: N1722 @ 0x1ced000 & N1772 @ 0x1ced1d0 both match 100-cap layouts.
        await SendNoticeAsync(context, 1722, sequence, LocalAbaddonPackets.First(rows), token);
        await SendNoticeAsync(context, 1772, sequence, LocalAbaddonPackets.Second(rows), token);
    }

    private static async ValueTask ProjectAbaddonMail110Async(
        LocalAccountSnapshot account,
        long mailId,
        RouteContext context,
        ushort sequence,
        CancellationToken token)
    {
        if (mailId == 0)
            return;
        var mail = account.Selected!.Gameplay.Mailbox.Mails.Single(m => m.MailId == mailId);
        if (mail.Attachments.IsEmpty || mail.Attachments.Any(a => a.Claimed || a.Asset.InstanceId == Guid.Empty))
            throw new ProtocolException("110CN Abaddon mail projection lacks its actual committed attachment");

        foreach (var attachment in mail.Attachments)
        {
            await SendNoticeAsync(context, 1723, sequence,
                LocalAbaddonMechanicsPackets.Mailed(attachment.Asset.Template.TemplateId, attachment.Asset.Count), token);
        }

        try
        {
            var alarmEffect = await context.Session.SubmitAsync(new LocalMailAlarmCommand(), token);
            if (alarmEffect.Outcome is LocalMailAlarmOutcome { Plan: { } plan })
            {
                if (plan.Count is { } count)
                    await SendNoticeAsync(context, 99, sequence, LocalMailPackets.AlarmCount(count), token);
                await context.Session.SubmitAsync(new LocalMailAlarmSentCommand(plan), token);
            }
        }
        catch (NotSupportedException)
        {
            // Minimal test harness without LocalMailboxPresentationExecutor.
        }
    }
}

using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// 2026-12-09 110CN 组队副本四大线上缺陷专项回归测试：
/// 1) LocalPartyDungeonGuardExecutor 放行无副作用只读/状态包（C1709 等）与 110CN 特殊频道（如 ch88 盖波加）消耗品，其余写命令返回类型化拒绝（绝不抛 LocalSharedDungeonCommandRejectedException 狂弹 N488）；
/// 2) 110CN 组队共享副本 C43 拾取通过 ResolvePickupCommand110 将 16 位 SceneSlot 逆映射回 32 位真实 ObjectKey，陈旧槽位静默回错误码 21（而非误报 4）；
/// 3) 三人 110CN 组队副本内队长退队（C13）与踢人（C14）严格保留原稳定槽位不压缩，并按原子顺序下发 N10 -> N9(kind=2, 29+14*n B) -> N26，绝不重发 N9(kind=0) 或 N11；
/// 4) 共享副本非 personal 事件仅部分成员有资产变更时自动补齐其余成员只读基线提交（不再抛 Shared guild event omitted a participant write 断线），且 C45 透传 18B RoomExtension、仅发起者收 ACK45。
/// </summary>
internal static partial class Client110PartyDungeonFixesTests
{
    private static readonly string HashA = new('A', 64);

    private static readonly string[] StatKeys =
    [
        "hp_max", "mp_max", "strength", "vitality", "intelligence", "spirit",
        "fire_resistance", "water_resistance", "dark_resistance", "light_resistance",
        "inventory_limit", "hp_regen_speed", "mp_regen_speed", "move_speed",
        "attack_speed", "cast_speed", "hit_recovery", "jump_power", "weight"
    ];

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN party clear projects progress once to each member on concurrent death reports", ProjectSharedClearOnce);
        yield return ("110CN B16 party queued C37 cannot count toward the next room", () => QueuedRoomRequest(37, false));
        yield return ("110CN B16 party queued C37 cannot release the next room for a waiting leader", () => QueuedRoomRequest(37, true));
        yield return ("110CN B16 party queued C191 cannot change the next room scene", () => QueuedRoomRequest(191, false));
        yield return ("110CN B16 party same-room C37 stays valid when another player finishes loading", SameRoomCompletion);
        yield return ("110CN B56 party queued dungeon C14 cannot acquire permission from a later promotion", () => QueuedDungeonKick(true));
        yield return ("110CN B56 party queued dungeon C14 survives an unrelated departure", () => QueuedDungeonKick(false));
        yield return ("110CN B56 party town C14 behind the dungeon gate cannot kick a replacement", () => QueuedTownRemoval(true, false));
        yield return ("110CN B56 party town C13 behind the dungeon gate cannot undo readmission", () => QueuedTownRemoval(false, false));
        yield return ("110CN B56 party town C14 behind the dungeon gate survives a rename", () => QueuedTownRemoval(true, true));
        yield return ("110CN B56 party queued C11 approval cannot admit a repeat applicant", () => QueuedApplicationAnswer(true, true));
        yield return ("110CN B56 party queued C11 refusal cannot consume a repeat application", () => QueuedApplicationAnswer(false, true));
        yield return ("110CN B56 party queued C11 approval survives an identical C10 replay", () => QueuedApplicationAnswer(true, false));
        yield return ("110CN B61 party queued C121 cannot transfer leadership to a replacement", () => QueuedLeadership(HandoffChange.Replaced));
        yield return ("110CN B61 party queued C121 cannot target a member who rejoined the same slot", () => QueuedLeadership(HandoffChange.Rejoined));
        yield return ("110CN B61 party queued C121 cannot borrow a later promotion", () => QueuedLeadership(HandoffChange.Promoted));
        yield return ("110CN B61 party unchanged C121 updates all peers and invalidates the old leader's invitation", () => QueuedLeadership(HandoffChange.None));
        yield return ("110CN B66 party queued C10 cannot recruit through a later promotion", () => QueuedInvite(InviteChange.Promoted));
        yield return ("110CN B66 party queued C10 application cannot switch approvers", () => QueuedInvite(InviteChange.Transferred));
        yield return ("110CN B66 party queued C10 application cannot follow a readmitted member", () => QueuedInvite(InviteChange.Readmitted));
        yield return ("110CN B66 party queued C10 application still reaches the original leader after renaming", () => QueuedInvite(InviteChange.Renamed));
        yield return ("110CN B75 party queued C12 cannot borrow a later promotion", () => QueuedSettings(SettingsChange.Promoted));
        yield return ("110CN B75 party queued C12 update cannot recreate a party after leaving", () => QueuedSettings(SettingsChange.Left));
        yield return ("110CN B75 party queued C12 update cannot modify a replacement party", () => QueuedSettings(SettingsChange.Recreated));
        yield return ("110CN B75 party queued C12 create cannot modify a party formed by invitation", () => QueuedSettings(SettingsChange.InvitationAccepted));
        yield return ("110CN B75 party queued C12 update survives another member leaving", () => QueuedSettings(SettingsChange.PeerLeft));
        yield return ("110CN B80 party queued C166 drops N153 after the requester leaves", () => QueuedRealtime(RealtimeChange.Left));
        yield return ("110CN B80 party queued C166 drops N153 after same-slot readmission", () => QueuedRealtime(RealtimeChange.Readmitted));
        yield return ("110CN B80 party queued C166 drops N153 when the requester reselects", () => QueuedRealtime(RealtimeChange.RequesterReselected));
        yield return ("110CN B80 party queued C166 drops N153 when another member reselects", () => QueuedRealtime(RealtimeChange.PeerReselected));
        yield return ("110CN B80 party queued C166 retains both rows after a rename", () => QueuedRealtime(RealtimeChange.Renamed));
        yield return ("110CN PartyGuard whitelists C1709/read-only commands, allows ch88 special-channel consumables, and returns typed refusals without N488 throws",
            GuardWhitelistsBenignCommandsAndAllowsClient110SpecialChannelConsumables);
        yield return ("110CN Shared dungeon C43 pickup maps 16-bit SceneSlot to 32-bit ObjectKey and silently rejects stale slots with error 21",
            SharedDungeon110C43PickupResolvesSceneSlotAndSilentlyRejectsStaleSlot);
        yield return ("110CN Three-player in-dungeon leave (C13) and kick (C14) preserve stable slots and emit N10 -> N9(kind=2) -> N26 without N9(kind=0)/N11",
            ThreePlayerInDungeonLeaveAndKickPreserveStableSlotsWithN10N9Kind2N26);
        yield return ("110CN Shared guild event fills read-only baseline for unchanged peers and C45 forwards 18B RoomExtension with requester-only ACK45",
            SharedGuildEventReadOnlyBaselineCommitAndC45ExtensionRequesterOnlyAck);
        yield return ("110CN Shared party settlement derives distinct deterministic card-draw seeds per member without altering solo runs",
            SharedPartyCardDrawSeedDerivesDistinctSeedsPerMemberWithoutChangingSolo);
        foreach (var extra in Batch20261210Cases())
            yield return extra;
    }

    // -------------------------------------------------------------------------
    // Case 1: Guard 白名单、110CN 特殊频道判定、全量类型化拒绝（杜绝 N488 弹窗刷屏）
    // -------------------------------------------------------------------------

    private static async Task GuardWhitelistsBenignCommandsAndAllowsClient110SpecialChannelConsumables()
    {
        var passed = new List<Type>();
        var inner = new RecordingExecutor(passed);
        var guard = new LocalPartyDungeonGuardExecutor(inner);
        await using var session = new GameSession(16, guard);

        var ch = new LocalCharacter(1, 0, "GuardHero", 0, 110, 0, 0,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty),
            100, 100, 100, 100, 0, 0, HashA, 0);
        var account = new LocalAccountSnapshot("guard-acc", session.Id, 1, LocalEntryPhase.TownReady, [ch], ch, 1, true);
        var assets = new LocalAssetsSnapshot(session.Id, 1, 1, 1, []);
        var room = new LocalDungeonRoom(0, 0, 100008821u, []);
        var def = new LocalDungeonDefinition(100003322u, 110, 0, 0, 0, room) { Rooms = [room] };
        var sharedRun = new LocalDungeonState(session.Id, account.Epoch, ch.Id, LocalDungeonPhase.Ready, 100, [def.Id], def, 123)
        {
            RunId = Guid.NewGuid(),
            Room = room,
            SharedPartyGeneration = Guid.NewGuid(),
            PartyMemberCount = 2,
            Client110SpecialLobbyEntry = true
        };
        var specialChannel = new LocalChannelState(LocalChannelKind.Town, true) { SpecialChannelId = 88 };

        await session.SubmitAsync(new SeedStates([account, assets, sharedRun, specialChannel]));

        // 1) 白名单无副作用/只读命令 + 110CN 特殊频道（ch88 盖波加）副本喝药，全部应透传到 inner
        SessionCommand[] allowed =
        [
            new LocalCommunityStatusCommand(1, 0, true),
            new LocalTownRecoveryConfirmedCommand(),
            new LocalInventoryExpiryCommand(),
            new LocalClient110ItemLockExpireCommand(1_700_000_000L),
            new LocalClient110BagSortLockCommand(0, 1, true),
            new LocalClient110FriendCommand(LocalClient110FriendAction.List, 1),
            new LocalAdventureRequest(LocalAdventureOperation.Profile, LocalAdventureDirectory.Empty),
            new LocalAdventureRequest(LocalAdventureOperation.Candidates, LocalAdventureDirectory.Empty),
            new LocalPotionUseCommand(1, 0, 0, 0, 2600001u)
        ];

        passed.Clear();
        foreach (var cmd in allowed)
        {
            var result = await session.SubmitAsync(cmd);
            Check.Equal("Ok", result.Outcome?.Status);
        }
        Check.Equal(allowed.Length, passed.Count);

        // 2) 非白名单写命令必须返回类型化拒绝，绝不可抛 LocalSharedDungeonCommandRejectedException
        SessionCommand[] typedRefusals =
        [
            new LocalBattlePassMissionClaimAllCommand(),
            new LocalClient110FriendCommand(LocalClient110FriendAction.Add, 1, "Other"),
            new LocalAdventureRequest(LocalAdventureOperation.CheckName, LocalAdventureDirectory.Empty, Name: "NewTeam"),
            new LocalPlayerMailRecipientCommand(2, "Other"),
            new LocalClient110AccountFlagUpgradeCommand(1, 0, 3),
            new LocalClient110BakalWeaponEffectCommand(4, 0, 1, 2),
            new LocalClient110EquipmentSpecificitySaveCommand(5, 1, 1, 10, 0, 0, 0, 0, 0),
            new LocalRestoreTownVitalsCommand(),
            new LocalClient110ItemLockCommand(0, 1, LocalItemLockOperation.Lock, 1_700_000_000L),
            new LocalRaidBiddingClaimNextCommand(),
            new LocalRaidBiddingBidCommand(0, 100_000, 1),
            new LocalAuraEmblemMoveCommand(1, 65, 490713676u, 2, 401590288u, 3, 401590238u)
        ];

        passed.Clear();
        foreach (var cmd in typedRefusals)
        {
            var result = await session.SubmitAsync(cmd);
            Check.True(result.Outcome is not null && result.Outcome.Status != "Ok",
                $"Command {cmd.GetType().Name} must return typed guard refusal");
        }
        Check.Equal(0, passed.Count);
    }

    // -------------------------------------------------------------------------
    // Case 2: 110CN 组队共享副本 C43 拾取（SceneSlot -> 32位 ObjectKey）及陈旧槽位静默 21
    // -------------------------------------------------------------------------

    private static async Task SharedDungeon110C43PickupResolvesSceneSlotAndSilentlyRejectsStaleSlot()
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(playerCount: 2, withGuaranteedDrop: true);
        await f.EnterAndLoadFirstRoomAsync();

        // 击杀 0 号房怪物，通过真实 LocalDungeonCombatExecutor 产出 GroundDrops（含 32位 ObjectKey + 16位 SceneSlot）
        var runBeforeKill = f.Coordinator.For(f.Leader)!.Run;
        ushort mobActor = LocalDungeonNavigation.ActorBase(runBeforeKill);
        var killRes = await f.Coordinator.ExecuteAsync(f.Leader, LocalGuildPartyDungeonTests.Death(mobActor, f.Leader.Character));
        Check.True(killRes.Accepted, killRes.Reason ?? "Monster kill rejected");

        var liveRun = f.Players[0].Session.Snapshot.Get<LocalDungeonState>()!;
        Check.True(liveRun.GroundDrops.Count > 0, "Monster kill must produce at least one ground drop");
        var drop = liveRun.GroundDrops.Values.First();
        Check.True(drop.Reward.Template is not null, "Guaranteed drop must have item template");
        Check.True(drop.ObjectKey > ushort.MaxValue || drop.ObjectKey != drop.SceneSlot,
            "32-bit ObjectKey should be distinct from 16-bit SceneSlot");

        // 通过真实 LocalGuildDungeonModule.Client110SharedCombatRoutes 发送 110CN 格式的 C43（4B 内为 16位 SceneSlot）
        var guildModule = new LocalGuildDungeonModule(
            f.Coordinator, new LocalGuildPartyDungeonTests.Store(f.Core.Store),
            new LocalGuildPartyDungeonTests.Catalog(), new LocalGuildPartyDungeonTests.Quests());
        var routes = new RouteRegistry(guildModule.Client110SharedCombatRoutes(
            [new KeyValuePair<RouteKey, IFrameHandler>(
                new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, 43),
                new StubInnerHandler())]));
        Check.True(routes.TryGet(new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, 43), out var c43Handler));

        byte[] BuildC43(ushort sceneSlot)
        {
            byte[] body = new byte[20];
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), sceneSlot);
            return body;
        }

        // 2a) 有效 SceneSlot 拾取 -> 逆映射真实 ObjectKey 入包，收 ACK43([1]) + N39(SceneSlot) + N14
        f.ClearFrames();
        var pickupRes = await c43Handler!.HandleAsync(ClientPacket(43, BuildC43(drop.SceneSlot), seq: 301), f.Contexts[0], CancellationToken.None);
        Check.True(pickupRes.Outcome.Contains("Accepted", StringComparison.Ordinal) || pickupRes.Outcome.Contains("Picked", StringComparison.Ordinal),
            $"Unexpected pickup outcome: {pickupRes.Outcome}");

        var ack43Ok = f.Sent[0].Single(p => p.Class == 1 && p.Opcode == 43);
        Check.Bytes([1], ack43Ok.Body);
        var n39 = f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 39);
        Check.Equal(drop.SceneSlot, BinaryPrimitives.ReadUInt16LittleEndian(n39.Body.AsSpan(0, 2)));
        Check.True(f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 14), "Pickup must project N14 inventory update");

        var afterAssets = f.Players[0].Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.True(afterAssets.Items.Any(item => item.Template.TemplateId == drop.Reward.Template!.TemplateId),
            "Picked item must exist in player inventory");

        // 2b) 重复拾取同一已消失 SceneSlot -> 静默返回错误码 21（而非 4 堆叠上限弹窗）
        f.ClearFrames();
        var staleRes = await c43Handler.HandleAsync(ClientPacket(43, BuildC43(drop.SceneSlot), seq: 302), f.Contexts[0], CancellationToken.None);
        Check.True(staleRes.Outcome.Contains("Rejected", StringComparison.Ordinal));
        var ack43Stale = f.Sent[0].Single(p => p.Class == 1 && p.Opcode == 43);
        Check.Bytes([0, 21, 0], ack43Stale.Body);
    }

    // -------------------------------------------------------------------------
    // Case 3: 三人 110CN 副本内退队（C13 队长离队换房主）与踢人（C14）保留原槽位 + N10->N9(kind=2)->N26
    // -------------------------------------------------------------------------

    private static async Task ThreePlayerInDungeonLeaveAndKickPreserveStableSlotsWithN10N9Kind2N26()
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(playerCount: 3, withGuaranteedDrop: false);
        await f.EnterAndLoadFirstRoomAsync();

        var initialRoster = f.Core.World.For(f.Leader)!;
        Check.Equal(3, initialRoster.Members.Length);
        Check.Equal((byte)0, initialRoster.Members[0].Slot);
        Check.Equal((byte)1, initialRoster.Members[1].Slot);
        Check.Equal((byte)2, initialRoster.Members[2].Slot);

        // 3a) 原队长 P0(slot 0) 在副本战斗态发 C13 退队
        f.ClearFrames();
        var leaveRes = await f.SendAsync(0, 13, new byte[4], seq: 401);
        Check.Equal("LocalPartyDungeonMemberDeparted", leaveRes.Outcome);

        var rosterAfterLeave = f.Core.World.For(f.Players[1].Identity)!;
        Check.Equal(2, rosterAfterLeave.Members.Length);
        Check.Equal(f.Players[1].Session.Id, rosterAfterLeave.Leader);
        // 关键验证：剩余队友严格保持原稳定槽位 1 和 2（绝不压缩为 0, 1）
        Check.Equal((byte)1, rosterAfterLeave.Members[0].Slot);
        Check.Equal((byte)2, rosterAfterLeave.Members[1].Slot);

        foreach (int survivor in new[] { 1, 2 })
        {
            AssertActiveDungeonUpdateSequence110(
                f.Sent[survivor],
                expectedLeftSlot: 0,
                expectedWalkoutReason: 0,
                expectedLeaderSlot: 1,
                expectedRemainingSlots: [1, 2]);
        }

        // 3b) 新队长 P1(slot 1) 在副本内发 C14 踢出 P2(slot 2)
        f.ClearFrames();
        var kickRes = await f.SendAsync(1, 14, [2], seq: 402);
        Check.Equal("LocalPartyDungeonMemberDeparted", kickRes.Outcome);

        var rosterAfterKick = f.Core.World.For(f.Players[1].Identity)!;
        Check.Equal(1, rosterAfterKick.Members.Length);
        Check.Equal((byte)1, rosterAfterKick.Members[0].Slot);

        AssertActiveDungeonUpdateSequence110(
            f.Sent[1],
            expectedLeftSlot: 2,
            expectedWalkoutReason: 1,
            expectedLeaderSlot: 1,
            expectedRemainingSlots: [1]);
        // 确认踢人时不会重复发第二次 N26
        Check.Equal(1, f.Sent[1].Count(p => p.Class == 0 && p.Opcode == 26));
    }

    private static void AssertActiveDungeonUpdateSequence110(
        List<WirePacket> frames,
        byte expectedLeftSlot,
        byte expectedWalkoutReason,
        byte expectedLeaderSlot,
        byte[] expectedRemainingSlots)
    {
        int n10Idx = frames.FindIndex(p => p.Class == 0 && p.Opcode == Client110PartyPackets.WalkoutNoticeOpcode);
        int n9Idx = frames.FindIndex(p => p.Class == 0 && p.Opcode == 9 && p.Body.Length >= 10 && p.Body[9] == 2);
        int n26Idx = frames.FindIndex(p => p.Class == 0 && p.Opcode == 26);

        Check.True(n10Idx >= 0, "Missing N10 walkout notice");
        Check.True(n9Idx > n10Idx, "N9(kind=2) must arrive strictly after N10");
        Check.True(n26Idx > n9Idx, "N26 host update must arrive strictly after N9(kind=2)");

        // 严禁在副本中发 N9(kind=0) FullSync 或 N11 端点重置
        Check.True(!frames.Any(p => p.Class == 0 && p.Opcode == 9 && (p.Body.Length < 10 || p.Body[9] != 2)),
            "Must never emit N9(kind=0) FullSync in active dungeon");
        Check.True(!frames.Any(p => p.Class == 0 && p.Opcode == 11),
            "Must never emit N11 endpoint reset in active dungeon");

        // N10 = 2B [leftSlot, reason]
        Check.Bytes([expectedLeftSlot, expectedWalkoutReason], frames[n10Idx].Body);

        // N9(kind=2) 精确长度 = 29 + 14 * n + 4 * n（成员疲劳数组）；+12 为 memberCount，成员从 +13 起每条 14B，尾部 16B+4*n 中 +2 为 leaderSlot
        byte[] n9 = frames[n9Idx].Body;
        Check.Equal(29 + 18 * expectedRemainingSlots.Length, n9.Length);
        Check.Equal((byte)2, n9[9]);
        Check.Equal((byte)expectedRemainingSlots.Length, n9[12]);
        for (int i = 0; i < expectedRemainingSlots.Length; i++)
        {
            Check.Equal(expectedRemainingSlots[i], n9[13 + i * 14]);
        }
        int postOffset = 13 + 14 * expectedRemainingSlots.Length;
        Check.Equal(expectedLeaderSlot, n9[postOffset + 2]);

        // N26 房主槽位匹配
        Check.Equal(expectedLeaderSlot, frames[n26Idx].Body[0]);
    }

    // -------------------------------------------------------------------------
    // Case 4: 共享事件只读基线自动补齐（不抛 InvalidDataException）+ C45 18B 透传 & 仅发起者 ACK45
    // -------------------------------------------------------------------------

    private static async Task SharedGuildEventReadOnlyBaselineCommitAndC45ExtensionRequesterOnlyAck()
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(
            playerCount: 2,
            withGuaranteedDrop: false,
            wrapPlanner: (inner, assets) => new SingleMemberPlanCombatExecutor(inner, assets));
        await f.EnterAndLoadFirstRoomAsync();

        // 4a) 击杀怪物时，仅 Leader 调用 PrepareGameplayChangeAsync 产生 capture.Plan，队友 Plan == null；
        // 修复前 LocalPartyDungeonCoordinator.Guild.cs 会直接抛 InvalidDataException("Shared guild event omitted a participant write") 踢断连接！
        // 修复后应自动为队友补齐只读基线并原子提交成功。
        var runBeforeKill = f.Coordinator.For(f.Leader)!.Run;
        ushort mobActor = LocalDungeonNavigation.ActorBase(runBeforeKill);
        var killRes = await f.Coordinator.ExecuteAsync(f.Leader, LocalGuildPartyDungeonTests.Death(mobActor, f.Leader.Character));
        Check.True(killRes.Accepted, killRes.Reason ?? "Single-member-plan shared guild event must succeed with read-only baseline");
        Check.True(f.Players.All(p => p.Session.Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(mobActor)));

        // 4b) 110CN 共享 C45 携带自定义 18B RoomExtension：双方 N29 均原样透传该 18B，且仅发起者 P0 收到 ACK45（P1 绝无虚假 ACK45）
        byte[] customExt = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18];
        byte[] c45 = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
        c45[0] = 1; // target X = 1
        c45[1] = 0; // target Y = 0
        customExt.CopyTo(c45.AsSpan(100, 18));

        f.ClearFrames();
        var moveRes = await f.SendAsync(0, 45, c45, seq: 501);
        Check.Equal("LocalPartyDungeonRoomStarted", moveRes.Outcome);

        foreach (int i in new[] { 0, 1 })
        {
            var n29 = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 29).Body;
            Check.Equal((byte)1, n29[0]);
            Check.Equal((byte)0, n29[1]);
            Check.Bytes(customExt, n29.AsSpan(13, 18).ToArray());
        }
        Check.Equal(1, f.Sent[0].Count(p => p.Class == 1 && p.Opcode == 45));
        Check.Equal(0, f.Sent[1].Count(p => p.Class == 1 && p.Opcode == 45));
    }

    private static async Task QueuedRoomRequest(ushort opcode, bool leaderLoaded)
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(2, false);
        await f.EnterAndLoadFirstRoomAsync();
        var before = f.Coordinator.For(f.Leader)!;
        ushort actor = LocalDungeonNavigation.ActorBase(before.Run);
        var killed = await f.Coordinator.ExecuteAsync(f.Leader, LocalGuildPartyDungeonTests.Death(actor, f.Leader.Character));
        Check.True(killed.Accepted, killed.Reason ?? "The first room must be clear");
        var gate = LocalSessionProjectionGate.ForParty(before.Roster.Generation);
        await gate.WaitAsync();
        Task<RouteResult> delayed;
        try
        {
            // The leader owns the projection gate while the follower's previous-room packet arrives.
            delayed = f.SendAsync(1, opcode, opcode == 37 ? new byte[8] : new byte[] { 1, 3 }, 601).AsTask();
            Check.True(!delayed.IsCompleted);
            var moved = await f.Coordinator.ExecuteAsync(f.Leader, new LocalDungeonMoveCommand(1, 0));
            Check.True(moved.Accepted, moved.Reason ?? "The party must enter the second room");
            if (leaderLoaded)
                Check.True((await f.Coordinator.ExecuteAsync(f.Leader, new LocalDungeonLoadedCommand())).Accepted);
        }
        finally { gate.Release(); }
        await delayed.WaitAsync(TimeSpan.FromSeconds(5));
        var next = f.Coordinator.For(f.Leader)!;
        Check.Equal(before.Run.RunId, next.Run.RunId);
        Check.Equal(before.RoomGeneration + 1, next.RoomGeneration);
        Check.Equal(LocalDungeonPhase.Loading, next.Run.Phase);
        Check.Equal(leaderLoaded ? 1 : 0, next.Loaded.Count);
        Check.True(!next.Loaded.Contains(f.Players[1].Session.Id));
        Check.True(f.Sent.All(frames => frames.All(packet => packet.Opcode is not (170 or 37))));
        if (opcode == 191)
        {
            await f.SendAsync(1, 191, [1, 3], 602);
            Check.True(f.Sent.All(frames => frames.Count(packet => packet.Opcode == 170) == 1));
        }
        if (!leaderLoaded)
            await f.SendAsync(0, 37, new byte[8], 603);
        Check.Equal(LocalDungeonPhase.Loading, f.Coordinator.For(f.Leader)!.Run.Phase);
        await f.SendAsync(1, 37, new byte[8], 604);
        Check.Equal(LocalDungeonPhase.Ready, f.Coordinator.For(f.Leader)!.Run.Phase);
    }

    private enum HandoffChange { None, Replaced, Rejoined, Promoted }

    private static async Task QueuedLeadership(HandoffChange change)
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(4, false);
        var world = f.Core.World;
        bool promoted = change == HandoffChange.Promoted;
        int actor = promoted ? 1 : 0;
        byte target = promoted ? (byte)2 : (byte)1;
        var candidate = f.Players[3].Identity;
        Check.True((await world.LeaveAsync(candidate)).Accepted);
        if (!promoted) Check.True((await world.LeaveAsync(f.Players[2].Identity)).Accepted);
        var endpoint = new PacketWriter().U8(1).Raw([127, 0, 0, 1]).Raw([127, 0, 0, 1])
            .U8(0x27).U8(0x10).U32(1500).Block("mac110test12"u8).Bytes();
        for (int i = 0; i < 3; i++) await f.SendAsync(i, 2, endpoint, (ushort)(760 + i));
        f.ClearFrames();
        var requester = f.Players[actor].Identity;
        var original = world.For(requester)!;
        var gate = LocalSessionProjectionGate.ForParty(original.Generation);
        await gate.WaitAsync();
        Task<RouteResult> pending;
        LocalPartyRoster current;
        LocalPartyInvitation invitation;
        try
        {
            pending = f.SendAsync(actor, LocalPartyPeerPackets.TransferLeaderOpcode, [target], 764).AsTask();
            Check.False(pending.IsCompleted);
            if (promoted)
                Check.True((await world.LeaveAsync(f.Leader)).Accepted);
            else if (change is HandoffChange.Replaced or HandoffChange.Rejoined)
            {
                Check.True((await world.LeaveAsync(f.Players[1].Identity)).Accepted);
                var joining = f.Players[change == HandoffChange.Replaced ? 2 : 1].Identity;
                Check.True((await world.InviteAsync(requester, joining, 1)).Accepted);
                Check.True((await world.AnswerAsync(joining, requester.Character, true)).Accepted);
                Check.Equal(joining, world.For(requester)!.Members.Single(m => m.Slot == target).Identity);
            }
            current = world.For(requester)!;
            Check.Equal(original.Generation, current.Generation);
            Check.Equal(requester.Session.Id, current.Leader);
            // A real transfer retires the leader's pending invitations, but a stale one must not.
            invitation = (await world.InviteAsync(requester, candidate, 2)).Invitation!;
            Check.True(world.Pending(invitation));
        }
        finally { gate.Release(); }
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        if (change != HandoffChange.None)
        {
            Check.Equal("LocalPartyRejected", result.Outcome);
            Check.True(ReferenceEquals(current, world.For(requester)) && world.Pending(invitation));
            Check.True(f.Sent[actor].Single() is { Class: 0, Opcode: 488 });
            Check.True(f.Sent.Where((_, i) => i != actor).All(list => list.Count == 0));
            return;
        }
        Check.Equal("LocalPartyLeaderTransferred", result.Outcome);
        Check.Equal(f.Players[1].Session.Id, world.For(requester)!.Leader);
        Check.False(world.Pending(invitation));
        foreach (int i in new[] { 0, 1 })
        {
            Check.Equal(1, f.Sent[i].Count(p => p.Class == 0 && p.Opcode == 9));
            Check.Bytes([target], f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 26).Body);
        }
    }

    private enum RealtimeChange { Left, Readmitted, RequesterReselected, PeerReselected, Renamed }

    private static async Task QueuedRealtime(RealtimeChange change)
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(2, false);
        var world = f.Core.World;
        var leader = f.Leader;
        var peer = f.Players[1].Identity;
        var party = world.For(leader)!;
        var source = f.Contexts[0];
        bool queued = false;
        async ValueTask Deliver(byte[] raw, Func<bool>? guard, CancellationToken token)
        {
            Check.False(queued);
            queued = true;
            Check.True(guard?.Invoke() ?? true);
            if (change == RealtimeChange.Left)
                Check.True((await world.LeaveAsync(leader)).Accepted);
            else if (change == RealtimeChange.Readmitted)
            {
                Check.True((await world.LeaveAsync(peer)).Accepted);
                Check.True((await world.RejoinAsync(peer, party.Id, party.Generation, 1)).Accepted);
            }
            else if (change == RealtimeChange.Renamed)
                Check.True((await world.SetAsync(leader, party.Settings with { TitleBytes = [65] })).Accepted);
            else
            {
                var player = f.Players[change == RealtimeChange.RequesterReselected ? 0 : 1];
                var channel = player.Session.Snapshot.Get<LocalChannelState>()!;
                await player.Publish(channel with { SelectionGeneration = channel.SelectionGeneration + 1 });
            }
            if (guard is not null && !guard()) throw new LocalPlayerProjectionStaleException();
            await source.SendAsync(raw, token);
        }
        var context = source with { SendAsync = (raw, token) => Deliver(raw, null, token), SendCompletedAsync = Deliver };
        var result = await f.Module.HandleAsync(ClientPacket(166, [], 790), null, context, CancellationToken.None);
        Check.True(queued);
        Check.Equal(0, f.Sent[1].Count);
        if (change != RealtimeChange.Renamed)
        {
            Check.Equal(0, f.Sent[0].Count);
            Check.Equal("Client110PartyRealtimeStale", result.Outcome);
            return;
        }
        Check.Equal("Client110PartyRealtimeProjected", result.Outcome);
        var notice = f.Sent[0].Single();
        Check.True(notice is { Class: 0, Opcode: 153, Sequence: 0 });
        Check.Bytes([2, 1, 0, 100, 0, 0, 0, 2, 0, 100, 0, 0, 0], notice.Body);
    }

    private enum SettingsChange { Promoted, Left, Recreated, InvitationAccepted, PeerLeft }

    private static async Task QueuedSettings(SettingsChange change)
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(2, false);
        var world = f.Core.World;
        int actor = change == SettingsChange.Promoted ? 1 : 0;
        var sender = f.Players[actor].Identity;
        var peer = f.Players[1 - actor].Identity;
        if (change == SettingsChange.InvitationAccepted)
        {
            Check.True((await world.LeaveAsync(sender)).Accepted);
            Check.True((await world.LeaveAsync(peer)).Accepted);
            Check.True((await world.InviteAsync(sender, peer, 1)).Accepted);
        }
        var body = new PacketWriter().U8(0).U8(0).Block("New"u8).U8(4).U32(0).U8(0)
            .U16(0).U8(0).U8(0).U16(0).U8(0).U32(uint.MaxValue).Bytes();
        var gate = world.For(sender) is { } party ? LocalSessionProjectionGate.ForParty(party.Generation)
            : LocalSessionProjectionGate.For(sender.Session);
        Check.True(await gate.WaitAsync(TimeSpan.FromSeconds(5)));
        Task<RouteResult> pending;
        LocalPartyRoster? current;
        try
        {
            pending = f.SendAsync(actor, 12, body, 780).AsTask();
            Check.False(pending.IsCompleted);
            if (change == SettingsChange.InvitationAccepted)
                Check.True((await world.AnswerAsync(peer, sender.Character, true)).Accepted);
            else if (change is SettingsChange.Left or SettingsChange.Recreated)
            {
                Check.True((await world.LeaveAsync(sender)).Accepted);
                if (change == SettingsChange.Recreated)
                    Check.True((await world.SetAsync(sender, LocalPartyPreferences.Default)).Accepted);
            }
            else
                Check.True((await world.LeaveAsync(peer)).Accepted);
            current = world.For(sender);
            if (change == SettingsChange.Left) Check.True(current is null);
            else Check.Equal(sender.Session.Id, current!.Leader);
        }
        finally { gate.Release(); }
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        if (change != SettingsChange.PeerLeft)
        {
            Check.Equal("LocalPartyRejected", result.Outcome);
            Check.True(ReferenceEquals(current, world.For(sender)));
            Check.Bytes([0, 0, 0], f.Sent[actor].Single(p => p is { Class: 1, Opcode: 12, Sequence: 780 }).Body);
            Check.False(f.Sent.SelectMany(frames => frames).Any(p => p is { Class: 0, Opcode: 9 }));
            f.ClearFrames();
            result = await f.SendAsync(actor, 12, body, 781);
        }
        Check.Equal(current is null ? "LocalPartyCreated" : "LocalPartyUpdated", result.Outcome);
        Check.Bytes([1], f.Sent[actor].Single(p => p is { Class: 1, Opcode: 12 }).Body);
        var updated = world.For(sender)!;
        Check.True(updated.Settings.TitleBytes.AsSpan().SequenceEqual("New"u8));
        if (current is not null) Check.Equal(current.Generation, updated.Generation);
    }

    private enum InviteChange { Promoted, Transferred, Readmitted, Renamed }

    private static async Task QueuedInvite(InviteChange change)
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(3, false);
        var world = f.Core.World;
        Check.True((await world.LeaveAsync(f.Players[2].Identity)).Accepted);
        var endpoint = new PacketWriter().U8(1).Raw([127, 0, 0, 1]).Raw([127, 0, 0, 1])
            .U8(0x27).U8(0x10).U32(1500).Block("mac110test12"u8).Bytes();
        for (int i = 0; i < 3; i++) await f.SendAsync(i, 2, endpoint, (ushort)(770 + i));
        f.ClearFrames();
        var before = world.For(f.Leader)!;
        var member = before.Members.Single(m => m.Identity == f.Players[1].Identity);
        bool recruiting = change == InviteChange.Promoted;
        int sender = recruiting ? 1 : 2;
        var target = f.Players[recruiting ? 2 : 1].Identity;
        var body = new PacketWriter(13).U16(target.Character).U8(0).U32(123).U16(0).U32(0).Bytes();
        // The dungeon host serializes a solo applicant on the session and a teammate on the party.
        var gate = recruiting ? LocalSessionProjectionGate.ForParty(before.Generation)
            : LocalSessionProjectionGate.For(f.Players[sender].Session);
        Check.True(await gate.WaitAsync(TimeSpan.FromSeconds(5)));
        Task<RouteResult> pending;
        try
        {
            pending = f.SendAsync(sender, 10, body, 773).AsTask();
            Check.False(pending.IsCompleted);
            if (change == InviteChange.Renamed)
                Check.True((await world.SetAsync(f.Leader, before.Settings with { TitleBytes = [65] })).Accepted);
            else if (change == InviteChange.Readmitted)
            {
                Check.True((await world.LeaveAsync(member.Identity)).Accepted);
                Check.True((await world.RejoinAsync(member.Identity, before.Id, before.Generation, member.Slot)).Accepted);
            }
            else
                Check.True((await world.TransferLeaderAsync(f.Leader, before, member)).Accepted);
        }
        finally { gate.Release(); }
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        if (change != InviteChange.Renamed)
        {
            Check.Equal("LocalPartyRejected", result.Outcome);
            Check.Bytes([0, 0, 0, 0], f.Sent[sender].Single(p => p is { Class: 1, Opcode: 10, Sequence: 773 }).Body);
            Check.True(f.Players.All(p => world.InvitationFor(p.Session) is null));
            Check.False(f.Sent.SelectMany(frames => frames).Any(p => p is { Class: 0, Opcode: 7 }));
            f.ClearFrames();
            result = await f.SendAsync(sender, 10, body, 774);
        }
        Check.Equal("LocalPartyInvited", result.Outcome);
        int recipient = change switch { InviteChange.Promoted => 2, InviteChange.Transferred => 1, _ => 0 };
        var invitation = world.InvitationFor(f.Players[recipient].Session)!;
        Check.Equal(f.Players[sender].Identity, invitation.Inviter);
        Check.Equal(f.Players[recipient].Identity, invitation.Invitee);
        Check.Bytes([1], f.Sent[sender].Single(p => p is { Class: 1, Opcode: 10 }).Body);
        Check.Equal(1, f.Sent.SelectMany(frames => frames).Count(p => p is { Class: 0, Opcode: 7 }));
        Check.True(f.Sent[recipient].Any(p => p is { Class: 0, Opcode: 7 }));
    }

    private static async Task QueuedApplicationAnswer(bool accept, bool replace)
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(2, false);
        var world = f.Core.World;
        var applicant = f.Players[1].Identity;
        Check.True((await world.LeaveAsync(applicant)).Accepted);
        var endpoint = new PacketWriter().U8(1).Raw([127, 0, 0, 1]).Raw([127, 0, 0, 1])
            .U8(0x27).U8(0x10).U32(1500).Block("mac110test12"u8).Bytes();
        await f.SendAsync(0, 2, endpoint, 751);
        await f.SendAsync(1, 2, endpoint, 752);
        var application = new PacketWriter(13).U16(f.Leader.Character).U8(0).U32(123).U16(0).U32(0).Bytes();
        Check.Equal("LocalPartyInvited", (await f.SendAsync(1, 10, application, 753)).Outcome);
        var original = world.InvitationFor(f.Leader.Session)!;
        var yes = new PacketWriter(7).U16(applicant.Character).U8(0).U32(0).Bytes();
        var no = new PacketWriter(9).U16(applicant.Character).U8(0).U32(0).U16(0x85).Bytes();
        var gate = LocalSessionProjectionGate.ForParty(world.For(f.Leader)!.Generation);
        await gate.WaitAsync();
        Task<RouteResult> pending;
        LocalPartyInvitation current;
        try
        {
            pending = f.SendAsync(0, 11, accept ? yes : no, 754).AsTask();
            Check.False(pending.IsCompleted);
            if (replace)
            {
                // Forming a separate party cancels the old application. Leaving permits another C10.
                Check.True((await world.SetAsync(applicant, LocalPartyPreferences.Default)).Accepted);
                Check.False(world.Pending(original));
                Check.True((await world.LeaveAsync(applicant)).Accepted);
            }
            var second = await f.SendAsync(1, 10, application, 755).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Check.Equal(replace ? "LocalPartyInvited" : "LocalPartyReplay", second.Outcome);
            current = world.InvitationFor(f.Leader.Session)!;
            Check.Equal(!replace, ReferenceEquals(original, current));
            f.ClearFrames();
        }
        finally { gate.Release(); }
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Check.Equal(replace ? "LocalPartyRejected" : "LocalPartyJoined", result.Outcome);
        Check.Bytes(LocalPartyPeerPackets.AnswerReply(!replace, applicant.Character, 0),
            f.Sent[0].Single(p => p is { Class: 1, Opcode: 11, Sequence: 754 }).Body);
        if (replace)
        {
            Check.True(world.Pending(current) && world.For(applicant) is null);
            Check.True(!f.Sent[1].Any(p => p.Class == 0 && p.Opcode is 8 or 9));
            Check.Equal("LocalPartyJoined", (await f.SendAsync(0, 11, yes, 756)).Outcome);
        }
        Check.Equal(2, world.For(f.Leader)!.Members.Length);
    }

    private static async Task QueuedDungeonKick(bool promoted)
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(3, false);
        await f.EnterAndLoadFirstRoomAsync();
        var before = f.Coordinator.For(f.Leader)!;
        int actor = promoted ? 1 : 0;
        var requester = f.Players[actor].Identity;
        var victim = f.Players[2].Identity;
        var gate = LocalSessionProjectionGate.ForParty(before.Roster.Generation);
        await gate.WaitAsync();
        Task<RouteResult> pending;
        try
        {
            pending = f.SendAsync(actor, 14, [2], 731).AsTask();
            Check.False(pending.IsCompleted);
            // A departure already holding the projection gate commits before the kick is handled.
            var left = await f.Coordinator.LeaveOrdinaryAsync(f.Players[1 - actor].Identity, null, default);
            Check.True(left.Accepted, left.Reason ?? "The earlier departure must succeed");
            Check.Equal(requester.Session.Id, f.Coordinator.For(requester)!.Roster.Leader);
        }
        finally { gate.Release(); }
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Check.Equal(promoted ? "LocalPartyDungeonRejected" : "LocalPartyDungeonMemberDeparted", result.Outcome);
        Check.Bytes(LocalPartyPeerPackets.KickReply(!promoted),
            f.Sent[actor].Single(p => p is { Class: 1, Opcode: 14, Sequence: 731 }).Body);
        Check.Equal(promoted, f.Coordinator.For(victim) is not null);
        Check.Equal(promoted, f.Core.World.For(victim) is not null);
        if (promoted)
        {
            Check.Equal(LocalDungeonPhase.Ready, f.Players[2].Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.True(f.Sent.All(list => !list.Any(p => p.Class == 0 && p.Opcode == Client110PartyPackets.WalkoutNoticeOpcode)));
        }
    }

    private static async Task QueuedTownRemoval(bool kick, bool rename)
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(3, false);
        var world = f.Core.World;
        var other = f.Players[1].Identity;
        var replacement = f.Players[2].Identity;
        Check.True((await world.LeaveAsync(replacement)).Accepted);
        var before = world.For(f.Leader)!;
        var gate = LocalSessionProjectionGate.ForParty(before.Generation);
        await gate.WaitAsync();
        Task<RouteResult> pending;
        int actor = kick ? 0 : 1;
        ushort opcode = kick ? (ushort)14 : (ushort)13;
        try
        {
            // This shared host also gates town packets before they reach ordinary party authorization.
            pending = f.SendAsync(actor, opcode, kick ? [1] : new byte[4], 741).AsTask();
            Check.False(pending.IsCompleted);
            if (rename)
                Check.True((await world.SetAsync(f.Leader, before.Settings with { TitleBytes = [65] })).Accepted);
            else
            {
                Check.True((await world.LeaveAsync(other)).Accepted);
                var joining = kick ? replacement : other;
                Check.True((await world.InviteAsync(f.Leader, joining, 0)).Accepted);
                var after = (await world.AnswerAsync(joining, f.Leader.Character, true)).Roster!;
                Check.Equal(before.Generation, after.Generation);
                Check.Equal((byte)1, after.Members.Single(m => m.Identity == joining).Slot);
            }
        }
        finally { gate.Release(); }
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Check.Equal(rename ? "LocalPartyKicked" : "LocalPartyRejected", result.Outcome);
        var ack = f.Sent[actor].Single(p => p.Class == 1 && p.Opcode == opcode && p.Sequence == 741);
        Check.Bytes(kick ? LocalPartyPeerPackets.KickReply(rename) : LocalPartyPackets.LeaveReply(false), ack.Body);
        Check.Equal(rename ? 1 : 2, world.For(f.Leader)!.Members.Length);
        if (!rename) Check.Equal(before.Generation, world.For(kick ? replacement : other)!.Generation);
    }

    private static async Task SameRoomCompletion()
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(2, false);
        Check.Equal("LocalPartyDungeonSelectorOpened", (await f.SendAsync(0, 15, new byte[4], 701)).Outcome);
        var entered = await f.Coordinator.ExecuteAsync(f.Leader, new LocalDungeonEnterCommand(42, true, 0));
        Check.True(entered.Accepted, entered.Reason ?? "The party must enter its first room");
        var gate = LocalSessionProjectionGate.ForParty(f.Coordinator.For(f.Leader)!.Roster.Generation);
        await gate.WaitAsync();
        Task<RouteResult> delayed;
        try
        {
            delayed = f.SendAsync(1, 37, new byte[8], 702).AsTask();
            Check.True(!delayed.IsCompleted);
            Check.True((await f.Coordinator.ExecuteAsync(f.Leader, new LocalDungeonLoadedCommand())).Accepted);
        }
        finally { gate.Release(); }
        await delayed.WaitAsync(TimeSpan.FromSeconds(5));
        var current = f.Coordinator.For(f.Leader)!;
        Check.Equal(LocalDungeonPhase.Ready, current.Run.Phase);
        Check.Equal(2, current.Loaded.Count);
        Check.Equal(1, f.Sent[1].Count(p => p.Class == 1 && p.Opcode == 37 && p.Sequence == 702));
    }

    private static Task SharedPartyCardDrawSeedDerivesDistinctSeedsPerMemberWithoutChangingSolo()
    {
        var room = new LocalDungeonRoom(0, 0, 15u, []);
        var def = new LocalDungeonDefinition(15u, 22, 0, 0, 0, room) { Rooms = [room] };
        var runId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var soloRun = new LocalDungeonState(Guid.NewGuid(), 1, 10, LocalDungeonPhase.Ready, 100, [def.Id], def, 77777u)
        {
            RunId = runId,
            Room = room
        };

        // 单人副本保持原 Seed 不变，确保既有单人确定性零回归
        Check.Equal(77777u, LocalDungeonSettlementExecutor.CardDrawRun(soloRun, 10).Seed);
        Check.Equal(77777u, LocalDungeonSettlementExecutor.CardDrawRun(soloRun, 20).Seed);

        // 组队共享副本：同局同基础 Seed 下，不同队员派生互不相同且稳定可重放的抽卡种子
        var sharedRun = soloRun with
        {
            SharedPartyGeneration = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
            PartyMemberCount = 2
        };
        uint seedChar1 = LocalDungeonSettlementExecutor.CardDrawRun(sharedRun, 10).Seed;
        uint seedChar2 = LocalDungeonSettlementExecutor.CardDrawRun(sharedRun, 20).Seed;
        uint seedChar3 = LocalDungeonSettlementExecutor.CardDrawRun(sharedRun, 30).Seed;
        Check.True(seedChar1 != 0 && seedChar2 != 0 && seedChar3 != 0, "Derived party card seeds must be non-zero");
        Check.True(seedChar1 != seedChar2 && seedChar1 != seedChar3 && seedChar2 != seedChar3,
            "Party members in the same run must receive distinct card-draw seeds");
        Check.Equal(seedChar1, LocalDungeonSettlementExecutor.CardDrawRun(sharedRun, 10).Seed);

        // 不同局（RunId 不同）对同一角色派生不同种子
        var nextRun = sharedRun with { RunId = Guid.Parse("66666666-7777-8888-9999-aaaaaaaaaaaa") };
        Check.True(seedChar1 != LocalDungeonSettlementExecutor.CardDrawRun(nextRun, 10).Seed,
            "Different party runs must derive distinct member card-draw seeds");

        // 仅携带 PartyCombatMembers 时同样识别为多人共享局
        var combatPartyRun = soloRun with
        {
            PartyCombatMembers = [10, 20]
        };
        Check.Equal(seedChar1, LocalDungeonSettlementExecutor.CardDrawRun(combatPartyRun, 10).Seed);
        Check.Equal(seedChar2, LocalDungeonSettlementExecutor.CardDrawRun(combatPartyRun, 20).Seed);
        return Task.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static WirePacket ClientPacket(ushort opcode, byte[] body, ushort seq)
        => new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, []);

    private static LocalItemAsset MakeWornWeapon(ushort slot = 12) => new(
        Guid.NewGuid(),
        new LocalItemTemplate(100200u, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 1, ushort.MaxValue, HashA)
        {
            WeaponQualification = LocalWeaponQualification.None
        },
        1,
        3,
        slot,
        new LocalItemAttributes(55555, 35),
        ImmutableArray.Create(new byte[119]),
        []);

    private sealed record SeedStates(ImmutableArray<IModuleState> States) : SessionCommand;

    private sealed class RecordingExecutor(List<Type> recorded) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is SeedStates seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.States)));
            recorded.Add(command.GetType());
            return ValueTask.FromResult(new CommandEffect("RecordedInner", new OkOutcome()));
        }

        private sealed record SeedOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
        {
            public string Status => "Seeded";
        }

        private sealed record OkOutcome : IModuleOutcome
        {
            public string Status => "Ok";
            public ImmutableArray<IModuleState> StateChanges => [];
        }
    }

    private sealed class StubInnerHandler : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            => ValueTask.FromResult(new RouteResult("StubInner", null));
    }

    private sealed class GuaranteedDropCatalog : ILocalDungeonDropCatalog
    {
        private static readonly LocalItemTemplate MaterialTemplate =
            new(2600001u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, HashA);

        public string Hash => HashA;

        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run, ushort actor, LocalDungeonMonster monster)
            => [new(0, MaterialTemplate)];
    }

    /// <summary>
    /// 模拟仅 1 名成员有资产写 Plan、另一名成员无写 Plan 的共享战斗事件，
    /// 验证 LocalPartyDungeonCoordinator.Guild.cs 会自动为无变更成员补齐只读基线提交而不抛断线异常。
    /// </summary>
    private sealed class SingleMemberPlanCombatExecutor(ICommandExecutor inner, ILocalAssetsStore assetsStore) : ICommandExecutor
    {
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            var effect = await inner.ExecuteAsync(command, context, token);
            if (command is LocalDungeonDeathCommand death
                && effect.Outcome is LocalDungeonCombatOutcome { Result: LocalDungeonCombatStatus.Accepted } combat
                && combat.Account.Selected?.Id == death.ReportedOwnerKey
                && effect.Prepared is null)
            {
                var currentAssets = await assetsStore.ReadAssetsAsync(combat.Account, token);
                using var _ = await assetsStore.PrepareGameplayChangeAsync(
                    combat.Account, currentAssets, combat.Account.Selected!, currentAssets, token);
            }
            return effect;
        }
    }

    private static async Task ProjectSharedClearOnce()
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(playerCount: 2, withGuaranteedDrop: false);
        await f.EnterAndLoadFirstRoomAsync();
        var first = LocalDungeonNavigation.ActorBase(f.Coordinator.For(f.Leader)!.Run);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader, LocalGuildPartyDungeonTests.Death(first, f.Leader.Character))).Accepted);
        var move = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
        move[0] = 1;
        Check.Equal("LocalPartyDungeonRoomStarted", (await f.SendAsync(0, 45, move, 900)).Outcome);
        await f.SendAsync(0, 37, new byte[8], 901);
        await f.SendAsync(1, 37, new byte[8], 902);

        var run = f.Coordinator.For(f.Leader)!.Run;
        var boss = LocalDungeonNavigation.ActorBase(run);
        var body = LocalGuildPartyDungeonTests.Death(boss, f.Players[1].Identity.Character).CompleteBody.ToArray();
        var command = ClientPacket(39, body, 903);
        Check.True(BuildSharedCombatRoutes110(f).TryGet(command.Key, out var inner));
        var seen = new System.Collections.Concurrent.ConcurrentBag<(Guid Id, ushort Sequence)>();
        var handler = new Client110DungeonClearHandler(inner!, (context, sequence, cleared, _, _) =>
        {
            Check.True(cleared.DungeonCleared && cleared.RunId == run.RunId);
            seen.Add((context.Session.Id, sequence));
            return ValueTask.CompletedTask;
        });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task<RouteResult> Send(int member, ushort seq) =>
            f.Module.HandleAsync(command with { Sequence = seq }, handler, f.Contexts[member], deadline.Token).AsTask();
        var results = await Task.WhenAll(Send(1, 903), Send(0, 904));
        Check.True(results.Any(result => result.Outcome == "LocalOrdinaryPartyAccepted"));
        await Send(0, 905);
        Check.Equal(2, seen.Count);
        Check.True(f.Players.All(p => seen.Count(item => item.Id == p.Session.Id) == 1));
        Check.Equal(1, seen.Count(item => item.Sequence == 0));
        Check.Equal(1, seen.Count(item => item.Sequence is 903 or 904));
    }

    private sealed class MultiPartyDungeonFixture : IAsyncDisposable
    {
        public LocalPartyDungeonCoordinatorTests.Fixture Core { get; }
        public LocalPartyDungeonCoordinator Coordinator { get; }
        public LocalPartyDungeonHost Host { get; }
        public LocalPartyModule Module { get; }
        public List<LocalPartyDungeonCoordinatorTests.Player> Players => Core.Players;
        public LocalPartyIdentity Leader => Core.Leader;
        public List<RouteContext> Contexts { get; } = [];
        public List<WirePacket>[] Sent { get; }

        private MultiPartyDungeonFixture(
            LocalPartyDungeonCoordinatorTests.Fixture core,
            LocalPartyDungeonCoordinator coordinator,
            int playerCount)
        {
            Core = core;
            Coordinator = coordinator;
            Host = new LocalPartyDungeonHost(core.World, coordinator);
            Module = new LocalPartyModule(core.World, Host);
            Sent = Enumerable.Range(0, playerCount).Select(_ => new List<WirePacket>()).ToArray();
        }

        public static async Task<MultiPartyDungeonFixture> CreateAsync(
            int playerCount,
            bool withGuaranteedDrop,
            Func<ICommandExecutor, ILocalAssetsStore, ICommandExecutor>? wrapPlanner = null, bool nativeMaterials=false)
        {
            var core = await LocalPartyDungeonCoordinatorTests.Fixture.Create(
                playerCount,
                channel: 19,
                decorate: (store, inner) => new PartySessionExecutor(store, inner));
            var fullStats = new LocalCharacterStats(
                StatKeys.ToImmutableDictionary(key => key, key => key is "hp_max" or "mp_max" ? 100L : 1L));
            foreach (var player in core.Players)
            {
                var weapon = MakeWornWeapon(slot: 12);
                var beforeAssets = core.Store.Accounts[player.Account.Account].Assets;
                var nextAssets = LocalItemRules.WithItems(beforeAssets, [weapon]) with { Revision = beforeAssets.Revision + 1 };
                var nextChar = player.Account.Selected! with { Stats = fullStats };
                var nextAccount = LocalAssetsRules.ProposedGameplayAccount(player.Account, beforeAssets, nextChar, nextAssets);
                LocalAssetsRules.Validate(nextAssets, nextAccount);
                core.Store.Accounts[nextAccount.Account] = new(nextAccount, nextAssets);
                await player.Publish(nextAccount, nextAssets);
            }

            var rooms = core.Catalog.Definition.Rooms
                .Select(r => r with { Monsters = r.Monsters.Select(m => m with { BlocksRoom = true }).ToImmutableArray() })
                .ToImmutableArray();
            core.Catalog.Definition = core.Catalog.Definition with { ResourceHash = HashA, Start = rooms[0], Rooms = rooms };
            Func<uint,LocalItemTemplate?>? materialItems=null;
            if(nativeMaterials)
            {
                rooms=rooms.Select(r=>r with {LostLandObjectDrops=[new(68001,[0,0],0)]}).ToImmutableArray();
                core.Catalog.Definition=core.Catalog.Definition with {Start=rooms[0],Rooms=rooms,NativeSpecialObjectMaterials=true,
                    LostLandItemTables=[new(0,[new(3341,10000)])],LostLandDropHash=new('B',64)};
                materialItems=id=>id==3341?NativeSpecialMaterialTests.Stone:null;
            }

            var quests = new LocalGuildPartyDungeonTests.Quests();
            ILocalDungeonDropCatalog drops = withGuaranteedDrop
                ? new GuaranteedDropCatalog()
                : new LocalGuildPartyDungeonTests.Drops();

            ICommandExecutor Planner(ILocalAssetsStore assets, ILocalGuildDungeonStore guild)
            {
                ICommandExecutor executor = new LocalDungeonExecutor(
                    core.Store, new LocalPartyDungeonCoordinatorTests.Towns(), core.Catalog,
                    new FoundationExecutor(), assets, quests, clientDelegatedCombat: true,itemTemplates:materialItems);
                executor = new LocalDungeonCombatExecutor(
                    assets, quests,
                    new LocalGuildPartyDungeonTests.Progression(),
                    new LocalGuildPartyDungeonTests.Experience(),
                    executor, enabled: true,
                    drops,
                    enableServerQuestDropRolls: false, nativeDropOnly: true);
                if (wrapPlanner is not null)
                    executor = wrapPlanner(executor, assets);
                executor = new LocalDungeonPickupExecutor(assets, executor);
                executor = new LocalRevivalExecutor(assets, executor);
                return new LocalDungeonSettlementExecutor(core.Store, assets, executor);
            }

            var coordinator = new LocalPartyDungeonCoordinator(
                core.World, core.Store, core.Store, core.Store,
                new LocalPartyDungeonCoordinatorTests.Towns(), core.Catalog, quests,
                peerReady: _ => true,
                timeProvider: core.Clock,
                guildEventPlannerFactory: Planner,specialMaterialItems:materialItems);

            var f = new MultiPartyDungeonFixture(core, coordinator, playerCount);
            for (int i = 0; i < playerCount; i++)
            {
                int idx = i;
                f.Contexts.Add(new RouteContext(
                    core.Players[idx].Session,
                    (raw, _) =>
                    {
                        f.Sent[idx].Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                        return ValueTask.CompletedTask;
                    },
                    (_, _) => ValueTask.CompletedTask)
                {
                    ChannelId = 19,
                    Client110Bridge = true,
                    NativeChannelInformation = true,
                    NativePartyNotices = true,
                    NativePeerKey = checked((uint)(3001 + idx)),
                    OnlinePeers = () => f.Contexts,
                    TrySendBatch = (frames, guard) =>
                    {
                        if (!guard()) return false;
                        foreach (var raw in frames)
                            f.Sent[idx].Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                        return true;
                    }
                });
            }
            return f;
        }

        public async Task EnterAndLoadFirstRoomAsync()
        {
            Check.Equal("LocalPartyDungeonSelectorOpened", (await SendAsync(0, 15, new byte[4], seq: 10)).Outcome);
            byte[] enterBody = new PacketWriter(21)
                .U32(42u).U8(0).U16(0).U8(0).U8(0).U16(ushort.MaxValue)
                .U32(0).U8(0).U32(0).U8(0)
                .Bytes();
            Check.Equal("LocalPartyDungeonEntryStarted", (await SendAsync(0, 16, enterBody, seq: 11)).Outcome);
            for (int i = 0; i < Players.Count; i++)
                await SendAsync(i, 37, new byte[8], seq: (ushort)(20 + i));
            Check.True(Players.All(p => p.Session.Snapshot.Get<LocalDungeonState>()!.Phase == LocalDungeonPhase.Ready));
            ClearFrames();
        }

        public ValueTask<RouteResult> SendAsync(int playerIndex, ushort opcode, byte[] body, ushort seq)
            => Module.HandleAsync(ClientPacket(opcode, body, seq), null, Contexts[playerIndex], CancellationToken.None);

        public void ClearFrames()
        {
            foreach (var list in Sent)
                list.Clear();
        }

        public async ValueTask DisposeAsync()
        {
            try { await Host.DisposeAsync(); }
            finally { await Core.DisposeAsync(); }
        }
    }
}

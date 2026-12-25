using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class Client110PartyDungeonFixesTests
{
    private static IEnumerable<(string, Func<Task>)> Batch20261210Cases()
    {
        yield return ("110CN Party 2026-12-10 P0-1/P0-2/P1-4: dead-leader C45 room move, delayed post-death C39 clear, peer coin revival C41, and N39 gold party slot",
            DeadLeaderMoveDelayedPostDeathKillPeerCoinRevivalAndGoldPickupSlot);
        yield return ("110CN Party 2026-12-10 P0-3/P0-4: 2-player advanced semi-raid departure retains PartyState/recalculates C1991 vote, and clear-card boost never leaks across teams",
            AdvancedSemiRaidDepartureRetainsPartyStateRecalculatesVoteAndIsolatesBoost);
        yield return ("110CN Party 2026-12-10 P1-1/P2-1: multi-seat N35/ACK70/ACK71 real-time card broadcast, non-leader C72(1,2) solo leave, and 0-fatigue C72(1,0) smooth town fallback",
            MultiSeatCardsRealTimeBroadcastNonLeaderSoloExitAndZeroFatigueFallback);
        yield return ("110CN Party 2026-12-10 P1-2: 45s loading barrier timeout evicts only slow unloaded member and releases N30 for loaded survivors",
            LoadingTimeoutEvictsOnlySlowMemberAndReleasesLoadedSurvivors);
        yield return ("110CN Party 2026-12-10 P1-3: town SendRoster emits N26, application to non-leader redirects to leader, and cross-area gear change unicasts 110CN Mode0",
            TownRosterEmitsN26NonLeaderApplicationRedirectsAndCrossAreaGearSyncsMode0);
        yield return ("110CN Party 2026-12-10 P1-5: C166->N153 live HP% poll and N1662(13B)->C1646(4B)->ACK1646(1B/7B) mid-dungeon disconnect rejoin + clear",
            () => RealtimeC166AndDisconnectedMidDungeonRejoinFullLifecycle(DisconnectState.Current));
        yield return ("Native special material C1646 rejoin restores member own slots and advances next room allocator",
            () => RealtimeC166AndDisconnectedMidDungeonRejoinFullLifecycle(DisconnectState.Current,true));
        yield return ("110CN Party disconnect rejoin excludes a retired owner after same-character reselection",
            () => RealtimeC166AndDisconnectedMidDungeonRejoinFullLifecycle(DisconnectState.Reselected));
        yield return ("110CN Party disconnect rejoin excludes an obsolete account epoch",
            () => RealtimeC166AndDisconnectedMidDungeonRejoinFullLifecycle(DisconnectState.ChangedEpoch));
        yield return ("110CN Party disconnect rejoin expires a queued offer on reselection and permits a fresh offer",
            () => RealtimeC166AndDisconnectedMidDungeonRejoinFullLifecycle(DisconnectState.ReselectedAfterOffer));
        yield return ("110CN Party disconnect rejoin retry restores a queued offer dropped while full",
            () => TownRejoinRetry(RejoinRetry.QueuedWhileFull));
        yield return ("110CN Party disconnect rejoin retry preserves eligibility after a full-party rejection",
            () => TownRejoinRetry(RejoinRetry.FullAtReply));
        yield return ("110CN Party disconnect rejoin retry ignores a stale party key without consuming the current ticket",
            () => TownRejoinRetry(RejoinRetry.WrongParty));
        yield return ("110CN Party disconnect rejoin retry preserves the original offer after a wrong-channel request",
            () => TownRejoinRetry(RejoinRetry.WrongChannel));
        yield return ("110CN Party disconnect rejoin retry releases a refused projection for the next move",
            () => TownRejoinRetry(RejoinRetry.QueueRefused));
        yield return ("110CN Party disconnect rejoin retry rejects an old selection reply and allows the next offer",
            () => TownRejoinRetry(RejoinRetry.OldSelection));
        yield return ("110CN B85 party rejoin rejects an old selection retry after the team was full",
            () => TownRejoinRetry(RejoinRetry.ReselectedAfterFull));
        yield return ("110CN B85 party rejoin rejects an old selection retry after an endpoint failure",
            () => TownRejoinRetry(RejoinRetry.ReselectedAfterEndpoint));
        yield return ("110CN B85 party rejoin keeps the original selection across authorization before the first offer",
            () => TownRejoinRetry(RejoinRetry.QueuedBeforeOffer));
        yield return ("110CN B85 party rejoin allows an immediate retry from the same selection once a slot opens",
            () => TownRejoinRetry(RejoinRetry.DirectRetryAfterFull));
        yield return ("110CN B90 party early rejoin error 23 delays the first prompt until C2",
            () => TownRejoinRetry(RejoinRetry.EndpointBeforeOffer));
        yield return ("110CN B90 party direct retry error 23 waits for C2 after a full-team refusal",
            () => TownRejoinRetry(RejoinRetry.EndpointAfterFull));
        yield return ("110CN B90 party queued rejoin retry drops when the recipient registration becomes stale",
            () => TownRejoinRetry(RejoinRetry.RecipientEndpointLost));
        yield return ("110CN B90 party queued rejoin retry drops when a teammate registration becomes stale",
            () => TownRejoinRetry(RejoinRetry.PeerEndpointLost));
        yield return ("110CN B90 party queued rejoin retry survives a valid C2 port change",
            () => TownRejoinRetry(RejoinRetry.EndpointRefreshed));
        yield return ("110CN B36 party queued rejoin dropped while recipient selects a dungeon retries without roster changes",
            () => TownRejoinRetry(RejoinRetry.QueuedRecipientSelecting));
        yield return ("110CN B36 party queued rejoin checks the leader again before writing and retries after loading",
            () => TownRejoinRetry(RejoinRetry.QueuedLeaderLoading));
        yield return ("110CN B36 party delivered rejoin stays delivered when the leader enters and leaves selection",
            () => TownRejoinRetry(RejoinRetry.DeliveredBeforeSelect));
        yield return ("110CN B41 party delayed kick ACK preserves a later disconnect from another team",
            () => TownRejoinRetry(RejoinRetry.LateKick));
        yield return ("110CN B41 party failed delayed kick ACK cannot erase a later rejoin ticket",
            () => TownRejoinRetry(RejoinRetry.LateKickFailure));
        yield return ("110CN B41 party disconnect after a real kick has no ticket without readmission",
            () => TownRejoinRetry(RejoinRetry.KickBeforeClose));
        yield return ("110CN B41 party voluntary leave after login clears the previous login's rejoin ticket",
            () => TownRejoinRetry(RejoinRetry.LeaveAfterLogin));
        yield return ("110CN B41 party old connection cleanup cannot overwrite the next login's disconnect ticket",
            () => TownRejoinRetry(RejoinRetry.LateClose));
        yield return ("110CN B14 party reoffers town rejoin once the missing endpoint is restored",
            () => TownRejoinRetry(RejoinRetry.Endpoint));
        yield return ("110CN B14 party reoffers after the original team returns from a different dungeon",
            () => TownRejoinRetry(RejoinRetry.Busy));
        yield return ("110CN B14 party town rejoin cannot enter a teammate's active selector",
            () => TownRejoinRetry(RejoinRetry.Selector));
        yield return ("110CN B14 party topology owner blocks a late town rejoin during dungeon loading",
            () => TownRejoinRetry(RejoinRetry.LoadingRace));
        yield return ("110CN B14 party committed town rejoin reaches other players after ACK failure",
            () => TownRejoinRetry(RejoinRetry.AckFailure));
        yield return ("110CN B14 party committed dungeon rejoin reaches other players after ACK failure",
            () => RealtimeC166AndDisconnectedMidDungeonRejoinFullLifecycle(DisconnectState.AckFailure));
        yield return ("110CN Elvenmere LifecycleWrapper never re-acquires LocalSessionProjectionGate over already-serialized C15/C34/C36/C37/C39/C40/C46/C117 routes",
            ElvenmereLifecycleWrapperNeverDeadlocksSerializedInnerRoutes);
    }

    private static async Task ElvenmereLifecycleWrapperNeverDeadlocksSerializedInnerRoutes()
    {
        var store = new LocalPartyDungeonCoordinatorTests.MemoryStore();
        var p0 = await LocalPartyDungeonCoordinatorTests.Player.Create(1, store, channel: 19);
        try
        {
            var sent = new List<WirePacket>();
            var ctx = new RouteContext(
                p0.Session,
                (raw, _) =>
                {
                    sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = 19,
                Client110Bridge = true
            };

            ushort[] wrappedOpcodes = [15, 34, 36, 37, 39, 40, 46, 117];
            var innerSerialized = LocalSessionProjectionGate.Serialize(new StubInnerHandler());
            var baseRoutes = wrappedOpcodes.Select(op => new KeyValuePair<RouteKey, IFrameHandler>(
                new(TransportKind.Game, PacketDirection.ClientToServer, 1, op),
                innerSerialized));
            var routes = Client110ElvenmereModule.Routes(baseRoutes).ToDictionary(r => r.Key, r => r.Value);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            foreach (ushort op in wrappedOpcodes)
            {
                var res = await routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, op)]
                    .HandleAsync(ClientPacket(op, new byte[45], seq: op), ctx, cts.Token);
                Check.Equal("StubInner", res.Outcome);
            }
        }
        finally
        {
            await p0.Session.DisposeAsync();
        }
    }

    // -------------------------------------------------------------------------
    // Case 5: P0-1 倒地队长 C45 切房 + P0-2 阵亡瞬间延迟 C39 入账 + P1-4 帮队友复活 C41 & 金币拾取槽位
    // -------------------------------------------------------------------------

    private static async Task DeadLeaderMoveDelayedPostDeathKillPeerCoinRevivalAndGoldPickupSlot()
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(playerCount: 2, withGuaranteedDrop: false);
        for (int i = 0; i < 2; i++)
        {
            var p = f.Players[i];
            var beforeAssets = f.Core.Store.Accounts[p.Account.Account].Assets;
            var withCoins = beforeAssets with { Coin = 5, Revision = beforeAssets.Revision + 1 };
            var nextAcc = LocalAssetsRules.ProposedGameplayAccount(p.Account, beforeAssets, p.Account.Selected!, withCoins);
            f.Core.Store.Accounts[nextAcc.Account] = new(nextAcc, withCoins);
            await p.Publish(nextAcc, withCoins);
        }

        var combatRoutes = BuildSharedCombatRoutes110(f);
        await f.EnterAndLoadFirstRoomAsync();

        // 1) P0-2: 队员 P1 先阵亡 (C40)，紧接着上报其脱手技能延迟击杀房间阻塞怪 (C39) -> 必须合法入账清房
        byte[] c40P1 = new PacketWriter(6).U16(100).U16(100).U16(f.Players[1].Identity.Character).Bytes();
        var p1DieRes = await SendThroughFullStackAsync(f, combatRoutes, 1, 40, c40P1, seq: 601);
        Check.True(p1DieRes.Outcome.Contains("Dead", StringComparison.Ordinal), p1DieRes.Outcome);
        Check.True(f.Players[1].Session.Snapshot.Get<LocalDungeonState>()!.Death is not null);

        var runRoom0 = f.Coordinator.For(f.Leader)!.Run;
        ushort room0Mob = LocalDungeonNavigation.ActorBase(runRoom0);
        var delayedKill = LocalGuildPartyDungeonTests.Death(room0Mob, f.Players[1].Identity.Character);
        var killRes = await f.Coordinator.ExecuteAsync(f.Players[1].Identity, delayedKill);
        Check.True(killRes.Accepted, killRes.Reason ?? "Post-death in-flight C39 must not be rejected while party is alive");
        Check.True(f.Players[0].Session.Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains(room0Mob));

        // 2) P1-4a: 存活队长 P0 帮倒地队员 P1 使用复活币 (C41 target = P1.Character)
        f.ClearFrames();
        byte[] c41Assist = new PacketWriter(2).U16(f.Players[1].Identity.Character).Bytes();
        var assistRes = await SendThroughFullStackAsync(f, combatRoutes, 0, 41, c41Assist, seq: 602);
        Check.True(assistRes.Outcome.Contains("Revived", StringComparison.Ordinal), assistRes.Outcome);

        Check.Equal(4, f.Players[0].Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);
        Check.Equal(5, f.Players[1].Session.Snapshot.Get<LocalAssetsSnapshot>()!.Coin);
        Check.True(f.Players[1].Session.Snapshot.Get<LocalDungeonState>()!.Death is null);
        Check.Equal(100u, f.Players[1].Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Hp);

        var ack41 = f.Sent[0].Single(p => p.Class == 1 && p.Opcode == 41).Body;
        Check.Equal((byte)1, ack41[0]);
        Check.Equal(f.Players[1].Identity.Character, BinaryPrimitives.ReadUInt16LittleEndian(ack41.AsSpan(1, 2)));
        Check.True(f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 32
            && BinaryPrimitives.ReadUInt16LittleEndian(p.Body.AsSpan(0, 2)) == f.Players[1].Identity.Character));
        Check.True(f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 32
            && BinaryPrimitives.ReadUInt16LittleEndian(p.Body.AsSpan(0, 2)) == f.Players[1].Identity.Character));

        // 3) P0-1: 队长 P0 阵亡倒地，P1 存活 -> 倒地的 P2P Host 队长 P0 发送 118B C45 切进 (1,0) 房间必须成功放行！
        byte[] c40P0 = new PacketWriter(6).U16(120).U16(120).U16(f.Players[0].Identity.Character).Bytes();
        await SendThroughFullStackAsync(f, combatRoutes, 0, 40, c40P0, seq: 603);
        Check.True(f.Players[0].Session.Snapshot.Get<LocalDungeonState>()!.Death is not null);

        f.ClearFrames();
        byte[] c45 = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
        c45[0] = 1;
        c45[1] = 0;
        var moveRes = await f.SendAsync(0, 45, c45, seq: 604);
        Check.Equal("LocalPartyDungeonRoomStarted", moveRes.Outcome);
        Check.Equal((byte)1, f.Players[0].Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);
        Check.Equal((byte)1, f.Players[1].Session.Snapshot.Get<LocalDungeonState>()!.Room!.X);

        // 4) P1-4b: 组队金币拾取 N39 精确写入拾取者真实 PartySlot (slot = 2)
        var goldWireDrop = new LocalDungeonWireDrop(1001u, 1, 0u, 777u, IsGold: true);
        byte[] n39Slot2 = LocalDungeonDropPackets.PickupResult(goldWireDrop, picker: 55, destinationSlot: 0, pickerPartySlot: 2);
        Check.Equal(55, n39Slot2.Length);
        Check.Equal((byte)0, n39Slot2[6]);
        Check.Equal((byte)0, n39Slot2[11]);
        Check.Equal((byte)1, n39Slot2[16]);
        Check.Equal(777u, BinaryPrimitives.ReadUInt32LittleEndian(n39Slot2.AsSpan(17, 4)));
    }

    // -------------------------------------------------------------------------
    // Case 6: P0-3 2人高级本减员保留 PartyStates & 自动重算未决 C1991 投票 + P0-4 翻牌加成跨队伍不串台
    // -------------------------------------------------------------------------

    private static async Task AdvancedSemiRaidDepartureRetainsPartyStateRecalculatesVoteAndIsolatesBoost()
    {
        var world = new LocalPartyWorld();
        var store = new LocalPartyDungeonCoordinatorTests.MemoryStore();
        var p0 = await LocalPartyDungeonCoordinatorTests.Player.Create(1, store, channel: 19, decorate: inner => new PartySessionExecutor(store, inner));
        var p1 = await LocalPartyDungeonCoordinatorTests.Player.Create(2, store, channel: 19, decorate: inner => new PartySessionExecutor(store, inner));
        var p2 = await LocalPartyDungeonCoordinatorTests.Player.Create(3, store, channel: 19, decorate: inner => new PartySessionExecutor(store, inner));
        var p3 = await LocalPartyDungeonCoordinatorTests.Player.Create(4, store, channel: 19, decorate: inner => new PartySessionExecutor(store, inner));

        try
        {
            Check.True((await world.InviteAsync(p0.Identity, p1.Identity, 1)).Accepted);
            Check.True((await world.AnswerAsync(p1.Identity, p0.Identity.Character, true)).Accepted);
            Check.True((await world.InviteAsync(p2.Identity, p3.Identity, 2)).Accepted);
            Check.True((await world.AnswerAsync(p3.Identity, p2.Identity.Character, true)).Accepted);

            var partyA = world.For(p0.Identity)!;
            var partyB = world.For(p2.Identity)!;
            Check.True(partyA.Generation != partyB.Generation);

            uint enhancedMeisterTicketId = Client110EndgameEntryCostHelper.MeisterOptionalTickets[0];
            var enhancedTemplate = new LocalItemTemplate(enhancedMeisterTicketId,
                LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, HashA);
            var fullStatsWithFame = new LocalCharacterStats(
                StatKeys.ToImmutableDictionary(key => key, key => key is "hp_max" or "mp_max" ? 100L : 1L).SetItem("fame", 60000L));

            var players = new[] { p0, p1, p2, p3 };
            var sent = Enumerable.Range(0, 4).Select(_ => new List<WirePacket>()).ToArray();
            var contexts = new List<RouteContext>();
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                var ch = players[idx].Account.Selected! with { Town = 140, Area = 2, Level = 110, Stats = fullStatsWithFame };
                var beforeAssets = store.Accounts[players[idx].Account.Account].Assets;
                var nextAssets = LocalAssetMutations.PlanGrant(players[idx].Account, beforeAssets,
                    new LocalAssetGrant(enhancedTemplate, 5, new LocalItemAttributes(0, 0)));
                nextAssets = LocalItemRules.WithItems(nextAssets, LocalItemRules.All(nextAssets)
                    .Select(item => item.InstanceId == Guid.Empty ? item with { InstanceId = Guid.NewGuid() } : item))
                    with { Revision = beforeAssets.Revision + 1 };
                var nextAcc = LocalAssetsRules.ProposedGameplayAccount(players[idx].Account, beforeAssets, ch, nextAssets);
                store.Accounts[nextAcc.Account] = new(nextAcc, nextAssets);
                await players[idx].Publish(nextAcc, nextAssets);

                contexts.Add(new RouteContext(
                    players[idx].Session,
                    (raw, _) =>
                    {
                        sent[idx].Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                        return ValueTask.CompletedTask;
                    },
                    (_, _) => ValueTask.CompletedTask)
                {
                    ChannelId = 19,
                    Client110Bridge = true,
                    NativeChannelInformation = true,
                    NativePartyNotices = true,
                    NativePeerKey = checked((uint)(5001 + idx)),
                    OnlinePeers = () => contexts,
                    TrySendBatch = (frames, guard) =>
                    {
                        if (!guard()) return false;
                        foreach (var raw in frames)
                            sent[idx].Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                        return true;
                    }
                });
            }

            var innerPass = new StubInnerHandler();
            var advRoutes = Client110AdvancedDungeonModule.Routes(
                new ushort[] { 12, 13, 14, 15, 16, 35, 36, 39, 42, 45, 46, 72, 117, 120, 143 }
                    .Select(op => new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), innerPass)),
                clock: () => new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero),
                parties: world, partyDungeons: new LocalPartyDungeonCoordinator(world, store, store, store,
                    new LocalPartyDungeonCoordinatorTests.Towns(), new LocalPartyDungeonCoordinatorTests.DungeonCatalog()))
                .ToDictionary(r => r.Key, r => r.Value);

            // 1) 队伍 A 队长 p0 发起机械七战神 Start (C1986, 消耗强化券) -> 再发起 2 人 C1991 投票 (p0 已赞成，p1 未投)
            await advRoutes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1986)]
                .HandleAsync(ClientPacket(1986, [], 701), contexts[0], CancellationToken.None);
            Check.True(sent[0].Any(f => f.Class == 0 && f.Opcode == Client110AdvancedDungeonPackets.MeisterInfoNoticeOpcode));

            byte[] c1991Agree = new PacketWriter(5).U8(1).U32(0).Bytes();
            await advRoutes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1991)]
                .HandleAsync(ClientPacket(1991, c1991Agree, 702), contexts[0], CancellationToken.None);
            var pendingN2183 = sent[0].Single(f => f.Class == 0 && f.Opcode == Client110AdvancedDungeonPackets.SemiRaidVoteResultNoticeOpcode).Body;
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(pendingN2183.AsSpan(0, 4))); // 0 = 投票进行中（等待 p1 投票）

            // 2) P0-3 验证：p1 尚未投 C1991 时直接离队 -> NotifyPartyRosterChangedAsync 自动重算投票通过，并保留 1 人幸存者的 PartyStates！
            for (int i = 0; i < 4; i++) sent[i].Clear();
            Check.True((await world.LeaveAsync(p1.Identity)).Accepted);
            await Client110AdvancedDungeonModule.NotifyPartyRosterChangedAsync(partyA, contexts[0], CancellationToken.None);

            var n2183 = sent[0].Single(f => f.Class == 0 && f.Opcode == Client110AdvancedDungeonPackets.SemiRaidVoteResultNoticeOpcode).Body;
            Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n2183.AsSpan(0, 4))); // 1 = 全员赞成通过，不再悬停卡死

            // 3) P0-4 跨队伍隔离验证：队伍 B 的 p2 绝不会读到/偷吞队伍 A 的强化券状态；队伍 A 剩 1 人的幸存者 p0 依然保持 PartyStates 绑定！
            var ctxB = Client110AdvancedDungeonModule.ResolveClearCardContext(p2.Identity.Character, Client110AdvancedDungeonModule.MeisterPhase2DungeonId, partyB.Generation);
            Check.True(!ctxB.UsedEnhancedTicket, "Team B must never read Team A's enhanced ticket context");
            var ctxA = Client110AdvancedDungeonModule.ResolveClearCardContext(p0.Identity.Character, Client110AdvancedDungeonModule.MeisterPhase2DungeonId, partyA.Generation);
            Check.True(ctxA.UsedEnhancedTicket, "Team A survivor (Members.Length==1) must retain its enhanced ticket PartyState");
        }
        finally
        {
            await p3.Session.DisposeAsync();
            await p2.Session.DisposeAsync();
            await p1.Session.DisposeAsync();
            await p0.Session.DisposeAsync();
            await world.DisposeAsync();
        }
    }

    // -------------------------------------------------------------------------
    // Case 7: P1-1 & P2-1 组队结算 8 席翻牌实时互见 + 非队长 C72(1,2) 单退不拽全队 + 0 疲劳自动平滑降级返城
    // -------------------------------------------------------------------------

    private static async Task MultiSeatCardsRealTimeBroadcastNonLeaderSoloExitAndZeroFatigueFallback()
    {
        // Part A: 多席 N35 / ACK70 / ACK71 实时广播 + 非队长 C72(1,0) 拒绝 & C72(1,2) 单退不拽队长
        await using (var f = await MultiPartyDungeonFixture.CreateAsync(playerCount: 2, withGuaranteedDrop: false))
        {
            var combatRoutes = BuildSharedCombatRoutes110(f);
            await ClearTwoRoomOrdinaryDungeonToSettlementAsync(f, combatRoutes);

            foreach (int i in new[] { 0, 1 })
            {
                var n35 = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 35).Body;
                int offset = 159;
                byte slot0Count = n35[offset];
                Check.True(slot0Count >= 1, "Multi-seat N35 must populate Slot 0 free card");
                offset += 1 + 29 * slot0Count;
                byte slot1Count = n35[offset];
                Check.True(slot1Count >= 1, "Multi-seat N35 must populate Slot 1 teammate free card");
                offset += 1 + 29 * slot1Count;
                for (int emptySlot = 2; emptySlot < 8; emptySlot++)
                {
                    Check.Equal((byte)0, n35[offset]);
                    offset += 1;
                }
            }

            f.ClearFrames();
            await SendThroughFullStackAsync(f, combatRoutes, 0, 70, [], seq: 810);
            await SendThroughFullStackAsync(f, combatRoutes, 1, 70, [], seq: 811);
            var ack70 = f.Sent[0].Single(p => p.Class == 1 && p.Opcode == 70).Body;
            Check.Equal(17, ack70.Length);
            Check.Equal((byte)1, ack70[0]);
            Check.True(BinaryPrimitives.ReadUInt16LittleEndian(ack70.AsSpan(1, 2)) != ushort.MaxValue);
            Check.True(BinaryPrimitives.ReadUInt16LittleEndian(ack70.AsSpan(3, 2)) != ushort.MaxValue);
            Check.Equal(ushort.MaxValue, BinaryPrimitives.ReadUInt16LittleEndian(ack70.AsSpan(5, 2)));

            // P1 (Slot 1) 发 C71 翻开免费牌 -> P1 收 ACK71，且在结算页的队长 P0 同步收到广播 ACK71(seq=0, slot1.freeOwner==1)！
            f.ClearFrames();
            await SendThroughFullStackAsync(f, combatRoutes, 1, 71, [0, 1], seq: 812);
            var p1Ack71 = f.Sent[1].Single(p => p.Class == 1 && p.Opcode == 71).Body;
            var p0BroadcastAck71 = f.Sent[0].Single(p => p.Class == 1 && p.Opcode == 71);
            Check.Equal((ushort)0, p0BroadcastAck71.Sequence);
            Check.Equal((byte)0xFF, p1Ack71[1]);
            Check.Equal((byte)1, p1Ack71[5]);
            Check.Equal((byte)0xFF, p0BroadcastAck71.Body[1]);
            Check.Equal((byte)1, p0BroadcastAck71.Body[5]);

            // 非队长 P1 发 C72(1, 0) 再次挑战 -> 被拒回 ExitRejected110(0)
            f.ClearFrames();
            var nonLeaderRetry = await SendThroughFullStackAsync(f, combatRoutes, 1, 72, [1, 0, 1], seq: 813);
            Check.Equal("LocalPartyDungeonExitDenied", nonLeaderRetry.Outcome);
            var ack72Rej = f.Sent[1].Single(p => p.Class == 1 && p.Opcode == 72).Body;
            Check.Equal((byte)0, ack72Rej[0]);

            // 非队长 P1 发 C72(1, 2) 返回城镇 -> 仅 P1 单独退队回城，队长 P0 依然留在结算界面并收 N10->N9(kind=2)->N26！
            f.ClearFrames();
            var nonLeaderReturn = await SendThroughFullStackAsync(f, combatRoutes, 1, 72, [1, 2, 1], seq: 814);
            Check.Equal("LocalPartyDungeonMemberDeparted", nonLeaderReturn.Outcome);
            Check.Equal(LocalDungeonPhase.Idle, f.Players[1].Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.True(f.Core.World.For(f.Players[1].Identity) is null);
            Check.True(f.Sent[1].Any(p => p.Class == 1 && p.Opcode == 72 && p.Body[0] == 1));
            Check.True(f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 24));

            Check.Equal(LocalDungeonPhase.Ready, f.Players[0].Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            AssertActiveDungeonUpdateSequence110(f.Sent[0], expectedLeftSlot: 1, expectedWalkoutReason: 0, expectedLeaderSlot: 0, expectedRemainingSlots: [0]);
        }

        // Part B: 队友 P1 仅剩最后 1 点疲劳（进图消耗 1 点后正好为 0 疲劳）-> 队长收到的 N261 交集降级为 [1] (FatigueUnavailable)，且队长强发 C72(1, 0) 自动降级全队返城
        await using (var f2 = await MultiPartyDungeonFixture.CreateAsync(playerCount: 2, withGuaranteedDrop: false))
        {
            var p1 = f2.Players[1];
            var p1Assets = f2.Core.Store.Accounts[p1.Account.Account].Assets;
            var p1CharLowFat = p1.Account.Selected! with
            {
                Gameplay = p1.Account.Selected.Gameplay with
                {
                    Progression = p1.Account.Selected.Gameplay.Progression with
                    {
                        Fatigue = 2,
                        FatigueDay = LocalProgressionRules.DayKey(DateTimeOffset.UtcNow)
                    }
                }
            };
            var p1AccLowFat = LocalAssetsRules.ProposedGameplayAccount(p1.Account, p1Assets, p1CharLowFat, p1Assets with { Revision = p1Assets.Revision + 1 });
            f2.Core.Store.Accounts[p1AccLowFat.Account] = new(p1AccLowFat, p1Assets with { Revision = p1Assets.Revision + 1 });
            await p1.Publish(p1AccLowFat, p1Assets with { Revision = p1Assets.Revision + 1 });

            var combatRoutes2 = BuildSharedCombatRoutes110(f2);
            await ClearTwoRoomOrdinaryDungeonToSettlementAsync(f2, combatRoutes2);
            Check.Equal((ushort)0, f2.Players[1].Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Progression.Fatigue);

            f2.ClearFrames();
            await SendThroughFullStackAsync(f2, combatRoutes2, 0, 70, [], seq: 820);
            var n261Leader = f2.Sent[0].Single(p => p.Class == 0 && p.Opcode == 261).Body;
            Check.Bytes([1], n261Leader);

            f2.ClearFrames();
            var retryFallback = await SendThroughFullStackAsync(f2, combatRoutes2, 0, 72, [1, 0, 1], seq: 821);
            Check.True(retryFallback.Outcome.Contains("Exited", StringComparison.Ordinal), retryFallback.Outcome);
            Check.Equal(LocalDungeonPhase.Idle, f2.Players[0].Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.Equal(LocalDungeonPhase.Idle, f2.Players[1].Session.Snapshot.Get<LocalDungeonState>()!.Phase);
            Check.Bytes([1, 1, 2], f2.Sent[0].Single(p => p.Class == 1 && p.Opcode == 72).Body);
            Check.True(f2.Sent[0].Any(p => p.Class == 0 && p.Opcode == 488));
        }
    }

    // -------------------------------------------------------------------------
    // Case 8: P1-2 进图加载栅栏 45s 超时仅踢除未发 C37 的慢队员，放行已加载玩家进 Ready
    // -------------------------------------------------------------------------

    private static async Task LoadingTimeoutEvictsOnlySlowMemberAndReleasesLoadedSurvivors()
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(playerCount: 2, withGuaranteedDrop: false);
        Check.Equal("LocalPartyDungeonSelectorOpened", (await f.SendAsync(0, 15, new byte[4], seq: 901)).Outcome);
        byte[] enterBody = new PacketWriter(21)
            .U32(42u).U8(0).U16(0).U8(0).U8(0).U16(ushort.MaxValue)
            .U32(0).U8(0).U32(0).U8(0)
            .Bytes();
        Check.Equal("LocalPartyDungeonEntryStarted", (await f.SendAsync(0, 16, enterBody, seq: 902)).Outcome);

        await f.SendAsync(0, 37, new byte[8], seq: 903);
        var cohortBefore = f.Coordinator.For(f.Leader)!;
        Check.Equal(LocalDungeonPhase.Loading, cohortBefore.Run.Phase);
        Check.Equal(1, cohortBefore.Loaded.Count);

        f.Core.Clock.Advance(TimeSpan.FromSeconds(46));
        var expireRes = await f.Coordinator.ExpireAsync(cohortBefore.Run.RunId, cohortBefore.RoomGeneration);
        Check.True(expireRes.Accepted);
        Check.Equal("LoadingSlowMemberEvicted", expireRes.Status);

        Check.True(f.Core.World.For(f.Players[1].Identity) is null);
        Check.Equal(LocalDungeonPhase.Idle, f.Players[1].Session.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.Equal(1, f.Core.World.For(f.Players[0].Identity)!.Members.Length);
        Check.Equal(LocalDungeonPhase.Ready, f.Players[0].Session.Snapshot.Get<LocalDungeonState>()!.Phase);
        Check.True(expireRes.Members.Any(m => m.Identity == f.Players[0].Identity && m.Outcome is LocalDungeonOutcome { Result: LocalDungeonStatus.Loaded }));
    }

    // -------------------------------------------------------------------------
    // Case 9: P1-3 城镇 SendRoster 补 N26 + 点击非队长申请入队自动转交队长 + 异区换装单播 Mode0
    // -------------------------------------------------------------------------

    private static async Task TownRosterEmitsN26NonLeaderApplicationRedirectsAndCrossAreaGearSyncsMode0()
    {
        await using var f = await MultiPartyDungeonFixture.CreateAsync(playerCount: 2, withGuaranteedDrop: false);

        byte[] c2Body = new PacketWriter(31).U8(1).Raw([127, 0, 0, 1]).Raw([127, 0, 0, 1]).U8(0x27).U8(0x10).U32(1500).Block("mac110test12"u8).Bytes();
        await f.Module.HandleAsync(ClientPacket(2, c2Body, 1000), null, f.Contexts[0], CancellationToken.None);
        await f.Module.HandleAsync(ClientPacket(2, c2Body, 1001), null, f.Contexts[1], CancellationToken.None);

        // 1) 队长移交到 Slot 1 (C121 [1]) -> SendRoster 必须包含 N26([1])
        f.ClearFrames();
        var transferRes = await f.SendAsync(0, LocalPartyPeerPackets.TransferLeaderOpcode, [1], seq: 1002);
        Check.Equal("LocalPartyLeaderTransferred", transferRes.Outcome);
        foreach (int i in new[] { 0, 1 })
        {
            var n26 = f.Sent[i].Single(p => p.Class == 0 && p.Opcode == 26);
            Check.Bytes([1], n26.Body);
        }

        // 2) 新增未组队玩家 P2：右键点击【非队长队员 P0 (slot 0)】发送 C10 入队申请 -> 自动重定向给当前在线队长 P1 (slot 1)！
        var p2 = await LocalPartyDungeonCoordinatorTests.Player.Create(
            3, f.Core.Store, channel: 19,
            decorate: inner => new PartySessionExecutor(f.Core.Store, inner));
        try
        {
            var p2FullStats = new LocalCharacterStats(
                StatKeys.ToImmutableDictionary(key => key, key => key is "hp_max" or "mp_max" ? 100L : 1L));
            var p2Weapon = MakeWornWeapon(slot: 12);
            var p2BeforeAssets = f.Core.Store.Accounts[p2.Account.Account].Assets;
            var p2NextAssets = LocalItemRules.WithItems(p2BeforeAssets, [p2Weapon]) with { Revision = p2BeforeAssets.Revision + 1 };
            var p2NextAcc = LocalAssetsRules.ProposedGameplayAccount(p2.Account, p2BeforeAssets, p2.Account.Selected! with { Stats = p2FullStats }, p2NextAssets);
            f.Core.Store.Accounts[p2NextAcc.Account] = new(p2NextAcc, p2NextAssets);
            await p2.Publish(p2NextAcc, p2NextAssets);
            var sentP2 = new List<WirePacket>();
            var ctxP2 = new RouteContext(
                p2.Session,
                (raw, _) =>
                {
                    sentP2.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = 19,
                Client110Bridge = true,
                NativeChannelInformation = true,
                NativePartyNotices = true,
                NativePeerKey = 3099u,
                OnlinePeers = () => f.Contexts,
                TrySendBatch = (frames, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var raw in frames)
                        sentP2.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };
            f.Contexts.Add(ctxP2);
            await f.Module.HandleAsync(ClientPacket(2, c2Body, 1004), null, ctxP2, CancellationToken.None);

            f.ClearFrames();
            sentP2.Clear();
            byte[] applyToNonLeader = new PacketWriter(13).U16(f.Players[0].Identity.Character).U8(0).U32(0x1234u).U16(0).U32(0).Bytes();
            var applyRes = await f.Module.HandleAsync(ClientPacket(10, applyToNonLeader, 1005), null, ctxP2, CancellationToken.None);
            Check.Equal("LocalPartyInvited", applyRes.Outcome);

            var n7ToLeader = f.Sent[1].Single(p => p.Class == 0 && p.Opcode == 7).Body;
            Check.Equal(19, n7ToLeader.Length);
            Check.Equal(p2.Identity.Character, BinaryPrimitives.ReadUInt16LittleEndian(n7ToLeader.AsSpan(0, 2)));

            byte[] acceptP2 = new PacketWriter(7).U16(p2.Identity.Character).U8(0).U32(0).Bytes();
            var joinRes = await f.SendAsync(1, 11, acceptP2, seq: 1006);
            Check.Equal("LocalPartyJoined", joinRes.Outcome);
            Check.Equal(3, f.Core.World.For(f.Players[1].Identity)!.Members.Length);

            // 3) 异区域换装同步 Mode0：P0 在赛丽亚房间 (Town 38 Area 1，与 Area 0 的 P1 异区域) 更换武器 -> P1 收到 P0 的最新 110CN Mode0！
            var p0InSeria = f.Players[0].Account.Selected! with { Town = 38, Area = 1 };
            var p0Assets0 = f.Core.Store.Accounts[f.Players[0].Account.Account].Assets;
            var p0AccSeria = LocalAssetsRules.ProposedGameplayAccount(f.Players[0].Account, p0Assets0, p0InSeria, p0Assets0 with { Revision = p0Assets0.Revision + 1 });
            f.Core.Store.Accounts[p0AccSeria.Account] = new(p0AccSeria, p0Assets0 with { Revision = p0Assets0.Revision + 1 });
            await f.Players[0].Publish(p0AccSeria, p0Assets0 with { Revision = p0Assets0.Revision + 1 });

            f.ClearFrames();
            var equipChangeHandler = new GearChangeStubHandler(f.Players[0], f.Core.Store, newWeaponId: 100999u);
            await f.Module.HandleAsync(ClientPacket(18, [0], 1007), equipChangeHandler, f.Contexts[0], CancellationToken.None);
            Check.True(f.Sent[1].Any(p => p.Class == 0 && p.Opcode == 2 && p.Body[0] == 0),
                "Cross-area teammate must receive updated 110CN Mode0 when teammate changes equipment in Seria room");
        }
        finally
        {
            await p2.Session.DisposeAsync();
        }
    }

    // -------------------------------------------------------------------------
    // Case 10: P1-5 C166->N153 实时血量轮询 + 副本中途掉线重登 N1662(13B)->C1646(4B)->ACK1646(1B/7B) 无损归队通关
    // -------------------------------------------------------------------------

    private enum RejoinRetry { QueuedWhileFull, FullAtReply, WrongParty, WrongChannel, QueueRefused, OldSelection,
        Endpoint, Busy, Selector, LoadingRace, AckFailure, QueuedRecipientSelecting, QueuedLeaderLoading, DeliveredBeforeSelect,
        LateKick, LateKickFailure, KickBeforeClose, LeaveAfterLogin, LateClose,
        ReselectedAfterFull, ReselectedAfterEndpoint, QueuedBeforeOffer, DirectRetryAfterFull,
        EndpointBeforeOffer, EndpointAfterFull, RecipientEndpointLost, PeerEndpointLost, EndpointRefreshed }

    private static async Task TownRejoinRetry(RejoinRetry scenario)
    {
        bool delayedKick = scenario is RejoinRetry.LateKick or RejoinRetry.LateKickFailure;
        bool twoTeams = delayedKick || scenario == RejoinRetry.LateClose;
        await using var f = await MultiPartyDungeonFixture.CreateAsync(playerCount: twoTeams ? 3 : 2, withGuaranteedDrop: false);
        var world = f.Core.World;
        var party = world.For(f.Leader)!;
        var guest = f.Players[1];
        async Task Disconnect()
        {
            guest.Session.Cancel();
            await guest.Session.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            await f.Module.ClosedAsync(f.Contexts[1], default);
        }
        if (twoTeams)
        {
            var otherLeader = f.Players[2].Identity;
            Check.True((await world.LeaveAsync(otherLeader)).Accepted);
            Check.True((await world.LeaveAsync(guest.Identity)).Accepted);
            Check.True((await world.InviteAsync(otherLeader, guest.Identity, 1)).Accepted);
            var former = (await world.AnswerAsync(guest.Identity, otherLeader.Character, true)).Roster!;
            Check.True(former.Generation != party.Generation);
        }
        if (scenario == RejoinRetry.LateClose)
        {
            guest.Session.Cancel();
            await guest.Session.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            var gate = LocalSessionProjectionGate.For(guest.Session);
            await gate.WaitAsync();
            var oldClose = f.Module.ClosedAsync(f.Contexts[1], default);
            try
            {
                // The old close captured its roster but is waiting for the dungeon projection gate.
                Check.True(!oldClose.IsCompleted);
                await using var replacement = new GameSession(32, new PartySessionExecutor(f.Core.Store, new LocalPartyDungeonCoordinatorTests.Publisher()));
                var newer = new LocalPartyDungeonCoordinatorTests.Player(replacement, channel: 19);
                var priorStore = f.Core.Store.Accounts[guest.Account.Account];
                var nextLogin = priorStore.Account with { OwnerGuid = replacement.Id, Epoch = priorStore.Account.Epoch + 1 };
                var nextAssets = priorStore.Assets with { Owner = replacement.Id, Epoch = nextLogin.Epoch };
                f.Core.Store.Accounts[nextLogin.Account] = new(nextLogin, nextAssets);
                await newer.Publish(nextLogin, nextAssets, LocalDungeonState.Empty,
                    new LocalChannelState(LocalChannelKind.Town, true) { SelectionGeneration = 2 });
                Check.True((await world.InviteAsync(f.Leader, newer.Identity, 2)).Accepted);
                Check.True((await world.AnswerAsync(newer.Identity, f.Leader.Character, true)).Accepted);
                replacement.Cancel();
                await replacement.Completion.WaitAsync(TimeSpan.FromSeconds(5));
                await f.Module.ClosedAsync(f.Contexts[1] with { Session = replacement }, default);
            }
            finally { gate.Release(); }
            await oldClose.WaitAsync(TimeSpan.FromSeconds(5));
        }
        else if (delayedKick)
        {
            var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var paused = f.Contexts[2] with
            {
                SendAsync = async (raw, _) =>
                {
                    var ack = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
                    Check.True(ack is { Class: 1, Opcode: 14 });
                    Check.Bytes([1], ack.Body);
                    sending.TrySetResult();
                    await resume.Task;
                    if (scenario == RejoinRetry.LateKickFailure) throw new IOException("Delayed ACK14 failed");
                }
            };
            var kick = f.Module.HandleAsync(ClientPacket(14, [1], 491), null, paused, default).AsTask();
            try
            {
                await sending.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Check.True(world.For(guest.Identity) is null);
                Check.True((await world.InviteAsync(f.Leader, guest.Identity, 2)).Accepted);
                var readmitted = (await world.AnswerAsync(guest.Identity, f.Leader.Character, true)).Roster!;
                Check.Equal(party.Generation, readmitted.Generation);
                await Disconnect();
            }
            finally { resume.TrySetResult(); }
            if (scenario == RejoinRetry.LateKickFailure) await Check.ThrowsAsync<IOException>(() => kick);
            else Check.Equal("LocalPartyKicked", (await kick).Outcome);
        }
        else
        {
            if (scenario == RejoinRetry.KickBeforeClose)
                Check.Equal("LocalPartyKicked", (await f.SendAsync(0, 14, [1], 491)).Outcome);
            await Disconnect();
        }
        Check.Equal(1, world.For(f.Leader)!.Members.Length);

        await using var session = new GameSession(32, new PartySessionExecutor(f.Core.Store, new LocalPartyDungeonCoordinatorTests.Publisher()));
        var player = new LocalPartyDungeonCoordinatorTests.Player(session, channel: 19);
        var stored = f.Core.Store.Accounts[guest.Account.Account];
        var account = stored.Account with { OwnerGuid = session.Id, Epoch = stored.Account.Epoch + 1 };
        var assets = stored.Assets with { Owner = session.Id, Epoch = account.Epoch };
        f.Core.Store.Accounts[account.Account] = new(account, assets);
        await player.Publish(account, assets, LocalDungeonState.Empty,
            new LocalChannelState(LocalChannelKind.Town, true) { SelectionGeneration = 2 });

        var offers = new List<(Func<bool> Current, Action? Sent)>();
        bool refuse = scenario == RejoinRetry.QueueRefused;
        var original = f.Contexts[1];
        bool Queue(IReadOnlyList<byte[]> frames, Func<bool> guard, Action? sent)
        {
            if (frames.Count != 0 && PacketCodec.Decode(frames[0], TransportKind.Game, PacketDirection.ServerToClient)
                is { Class: 0, Opcode: Client110PartyPackets.DisconnInfoNoticeOpcode } offer)
            {
                Check.Equal(1, frames.Count);
                Check.Equal((uint)party.Id, BinaryPrimitives.ReadUInt32LittleEndian(offer.Body));
                if (!guard()) return false;
                if (refuse)
                {
                    refuse = false;
                    return false;
                }
                offers.Add((guard, sent));
                return true;
            }
            if (!original.TrySendBatch!(frames, guard)) return false;
            sent?.Invoke();
            return true;
        }
        var context = original with
        {
            Session = session, NativePeerKey = 4099,
            TrySendBatch = (frames, guard) => Queue(frames, guard, null),
            TrySendProjection = (frames, guard, sent) => Queue(frames, guard, sent)
        };
        f.Contexts[1] = context;
        byte[] endpoint = new PacketWriter().U8(1).Raw([127, 0, 0, 1]).Raw([127, 0, 0, 1])
            .U8(0x27).U8(0x10).U32(1500).Block("townrejoin"u8).Bytes();
        ushort seq = 500;
        await f.SendAsync(0, 2, endpoint, ++seq);
        bool delayedRegistration = scenario is RejoinRetry.EndpointAfterFull or RejoinRetry.RecipientEndpointLost
            or RejoinRetry.PeerEndpointLost or RejoinRetry.EndpointRefreshed;
        if (!delayedRegistration && scenario != RejoinRetry.EndpointBeforeOffer)
            await f.SendAsync(1, 2, endpoint, ++seq);
        ValueTask<RouteResult> Move() => f.Module.HandleAsync(ClientPacket(35, new byte[7], ++seq), new StubInnerHandler(), context, default);
        async Task Reply(RouteContext source, uint key, ushort error)
        {
            f.ClearFrames();
            var request = ClientPacket(Client110PartyPackets.RejoinPartyOpcode, new PacketWriter(4).U32(key).Bytes(), ++seq);
            var result = await f.Module.HandleAsync(request, null, source, default);
            Check.Equal(error == 0 ? "Client110PartyRejoinedInTown" : "Client110PartyRejoinRejected", result.Outcome);
            Check.Bytes(error == 0 ? Client110PartyPackets.RejoinPartyAccepted110() : Client110PartyPackets.RejoinPartyRejected110(error, key),
                f.Sent[1].Single(p => p.Class == 1 && p.Opcode == Client110PartyPackets.RejoinPartyOpcode).Body);
        }

        if (scenario == RejoinRetry.EndpointBeforeOffer)
        {
            await Reply(context, party.Id, 23);
            await Move();
            Check.Equal(0, offers.Count);
            await f.SendAsync(1, 2, endpoint, ++seq);
        }
        if (scenario == RejoinRetry.QueuedBeforeOffer)
        {
            // Reselection is queued ahead of C1646 authorization, but the request arrives under the old selection.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Task pending;
            await using (await session.ReserveAsync(deadline.Token))
            {
                var channel = session.Snapshot.Get<LocalChannelState>()!;
                var reselect = player.Publish(channel with { SelectionGeneration = channel.SelectionGeneration + 1 });
                var confirm = Reply(context, party.Id, 20);
                Check.False(confirm.IsCompleted);
                pending = Task.WhenAll(reselect, confirm);
            }
            await pending.WaitAsync(deadline.Token);
            Check.True(world.For(player.Identity) is null);
        }
        if (scenario is RejoinRetry.KickBeforeClose or RejoinRetry.LeaveAfterLogin)
        {
            if (scenario == RejoinRetry.LeaveAfterLogin)
            {
                Check.True((await world.InviteAsync(f.Leader, player.Identity, 3)).Accepted);
                Check.True((await world.AnswerAsync(player.Identity, f.Leader.Character, true)).Accepted);
                Check.Equal("LocalPartyLeft", (await f.SendAsync(1, 13, [0, 0, 0, 0], ++seq)).Outcome);
            }
            await Move();
            Check.Equal(0, offers.Count);
            await Reply(context, party.Id, 20);
            Check.True(world.For(player.Identity) is null);
            return;
        }
        await Move();
        if (scenario == RejoinRetry.QueueRefused) Check.Equal(0, offers.Count);
        await Move();
        var first = offers.Single();
        Check.True(first.Current());
        if (scenario is RejoinRetry.QueuedRecipientSelecting or RejoinRetry.QueuedLeaderLoading or RejoinRetry.DeliveredBeforeSelect)
        {
            bool alreadySent = scenario == RejoinRetry.DeliveredBeforeSelect;
            if (alreadySent) first.Sent!.Invoke();
            var busy = scenario == RejoinRetry.QueuedRecipientSelecting ? player : f.Players[0];
            var roster = world.For(f.Leader)!;
            await busy.Publish(LocalDungeonState.Empty with
            {
                Owner = busy.Session.Id, Epoch = busy.Account.Epoch, CharacterId = busy.Identity.Character,
                Phase = scenario == RejoinRetry.QueuedLeaderLoading ? LocalDungeonPhase.Loading : LocalDungeonPhase.Selecting
            });
            // TCP rechecks an enqueued frame just before writing. A failed check gets no callback.
            if (!alreadySent) Check.False(first.Current());
            if (busy != player) await Move();
            Check.Equal(1, offers.Count);
            await busy.Publish(LocalDungeonState.Empty);
            Check.True(ReferenceEquals(roster, world.For(f.Leader)));
            await Move();
            await Move();
            Check.Equal(alreadySent ? 1 : 2, offers.Count);
            if (!alreadySent)
            {
                Check.False(first.Current());
                Check.True(offers[1].Current());
                offers[1].Sent!.Invoke();
            }
        }
        else if (scenario != RejoinRetry.QueuedWhileFull) first.Sent?.Invoke();
        if (scenario == RejoinRetry.AckFailure)
        {
            f.ClearFrames();
            var broken = context with { SendAsync = (_, _) => throw new IOException("ACK1646 interrupted") };
            await Check.ThrowsAsync<IOException>(() => Reply(broken, party.Id, 0));
            Check.Equal(2, world.For(f.Leader)!.Members.Length);
            Check.True(f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 11));
            Check.Equal(1, f.Sent[0].Count(p => p.Class == 0 && p.Opcode == 9));
            Check.False(first.Current());
            return;
        }
        if (delayedRegistration)
        {
            if (scenario == RejoinRetry.EndpointAfterFull)
            {
                Check.True((await world.SetAsync(f.Leader, party.Settings with { Capacity = 1 })).Accepted);
                await Reply(context, party.Id, 7);
                Check.True((await world.SetAsync(f.Leader, party.Settings with { Capacity = 2 })).Accepted);
            }
            await Reply(context, party.Id, 23);
            await Move();
            Check.Equal(1, offers.Count);
            await f.SendAsync(1, 2, endpoint, ++seq);
            await Move();
            Check.Equal(2, offers.Count);
            var retry = offers[1];
            Check.True(retry.Current());
            if (scenario is RejoinRetry.RecipientEndpointLost or RejoinRetry.PeerEndpointLost)
            {
                int index = scenario == RejoinRetry.RecipientEndpointLost ? 1 : 0;
                var member = index == 1 ? player : f.Players[0];
                var registration = member.Session.Snapshot.Get<LocalPartyPeerState>()!;
                await member.Publish(registration with { Epoch = registration.Epoch + 1 });
                Check.False(retry.Current());
                await Move();
                Check.Equal(2, offers.Count);
                await f.SendAsync(index, 2, endpoint, ++seq);
                await Move();
                Check.Equal(3, offers.Count);
                Check.False(retry.Current());
            }
            else if (scenario == RejoinRetry.EndpointRefreshed)
            {
                endpoint[10]++; // Network port 10000 -> 10001, same owner and epoch.
                Check.Equal("LocalPartyPeerRegistered", (await f.SendAsync(1, 2, endpoint, ++seq)).Outcome);
            }
            Check.True(offers[^1].Current());
            offers[^1].Sent!.Invoke();
        }
        else if (scenario is RejoinRetry.Endpoint or RejoinRetry.Busy or RejoinRetry.Selector or RejoinRetry.LoadingRace)
        {
            var leader = f.Players[0];
            var prior = f.Contexts[0];
            if (scenario == RejoinRetry.Endpoint)
                f.Contexts[0] = prior with { NativePeerKey = 0 };
            else
                await leader.Publish(LocalDungeonState.Empty with
                {
                    Owner = leader.Session.Id, Epoch = leader.Account.Epoch, CharacterId = leader.Identity.Character,
                    Phase = scenario == RejoinRetry.Selector ? LocalDungeonPhase.Selecting : LocalDungeonPhase.Loading
                });
            if (scenario == RejoinRetry.LoadingRace)
            {
                // Last line of defense if the party's dungeon starts after the host's precheck.
                Check.False((await world.RejoinAsync(player.Identity, party.Id, party.Generation, 1)).Accepted);
                Check.Equal(1, world.For(f.Leader)!.Members.Length);
                await leader.Publish(LocalDungeonState.Empty);
                await Reply(context, party.Id, 0);
                return;
            }
            await Reply(context, party.Id, scenario == RejoinRetry.Endpoint ? (ushort)23 : (ushort)21);
            await Move();
            Check.Equal(1, offers.Count);
            f.Contexts[0] = prior;
            await leader.Publish(LocalDungeonState.Empty);
            await Move();
            await Move();
            Check.Equal(2, offers.Count);
            Check.False(first.Current());
            Check.True(offers[1].Current());
            offers[1].Sent?.Invoke();
        }
        else if (scenario is RejoinRetry.OldSelection or RejoinRetry.ReselectedAfterFull
            or RejoinRetry.ReselectedAfterEndpoint or RejoinRetry.DirectRetryAfterFull)
        {
            if (scenario is RejoinRetry.ReselectedAfterFull or RejoinRetry.DirectRetryAfterFull)
            {
                Check.True((await world.SetAsync(f.Leader, party.Settings with { Capacity = 1 })).Accepted);
                await Reply(context, party.Id, 7);
                Check.True((await world.SetAsync(f.Leader, party.Settings with { Capacity = 2 })).Accepted);
            }
            else if (scenario == RejoinRetry.ReselectedAfterEndpoint)
            {
                var prior = f.Contexts[0];
                f.Contexts[0] = prior with { NativePeerKey = 0 };
                await Reply(context, party.Id, 23);
                f.Contexts[0] = prior;
            }
            // No new C35 or N1662 between the refusal and this retry.
            if (scenario == RejoinRetry.DirectRetryAfterFull)
            {
                await Reply(context, party.Id, 0);
                Check.Equal(party.Generation, world.For(player.Identity)!.Generation);
                Check.Equal(1, offers.Count);
                return;
            }
            var channel = session.Snapshot.Get<LocalChannelState>()!;
            await player.Publish(channel with { SelectionGeneration = channel.SelectionGeneration + 1 });
            Check.False(first.Current());
            await Reply(context, party.Id, 20);
            Check.True(world.For(player.Identity) is null);
            await Move();
            Check.Equal(2, offers.Count);
            Check.True(offers[1].Current());
            offers[1].Sent?.Invoke();
        }
        else if (scenario is RejoinRetry.QueuedWhileFull or RejoinRetry.FullAtReply)
        {
            Check.True((await world.SetAsync(f.Leader, party.Settings with { Capacity = 1 })).Accepted);
            if (scenario == RejoinRetry.QueuedWhileFull) Check.False(first.Current());
            else await Reply(context, party.Id, 7);
            await Move();
            Check.Equal(1, offers.Count);
            Check.True((await world.SetAsync(f.Leader, party.Settings with { Capacity = 2 })).Accepted);
            await Move();
            await Move();
            Check.Equal(2, offers.Count);
            Check.False(first.Current());
            Check.True(offers[1].Current());
            offers[1].Sent?.Invoke();
        }
        else if (scenario is RejoinRetry.WrongParty or RejoinRetry.WrongChannel)
        {
            if (scenario == RejoinRetry.WrongParty) await Reply(context, (uint)party.Id + 1, 20);
            else await Reply(context with { ChannelId = 20 }, party.Id, 20);
            await Move();
            Check.Equal(1, offers.Count);
        }
        // A completed offer must not be repeated on ordinary roster settings changes.
        int delivered = offers.Count;
        Check.True((await world.SetAsync(f.Leader, party.Settings with { Capacity = 3 })).Accepted);
        await Move();
        Check.Equal(delivered, offers.Count);
        Check.Equal(1, world.For(f.Leader)!.Members.Length);
        await Reply(context, party.Id, 0);
        var rejoined = world.For(player.Identity)!;
        Check.Equal(party.Generation, rejoined.Generation);
        Check.Equal((byte)1, rejoined.Members.Single(m => m.Identity.Session == session).Slot);
        Check.True(offers.All(offer => !offer.Current()));
    }

    private enum DisconnectState { Current, Reselected, ChangedEpoch, ReselectedAfterOffer, AckFailure }

    private static async Task RealtimeC166AndDisconnectedMidDungeonRejoinFullLifecycle(DisconnectState state,bool nativeMaterials=false)
    {
        byte[] material = Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength)
            .Select(i => (byte)((i * 17 + 3) & 0xFF)).ToArray();
        using (var crypto = new Client110PacketCrypto(material))
        {
            byte[] wire166 = Client110PacketCodec.EncodeGameC2S(1, Client110PartyPackets.RealtimeInfoCallOpcode, 1, [], crypto);
            var dec166 = Client110PacketCodec.DecodeGameC2S(wire166, crypto);
            Check.Equal(0, dec166.Body.Length);

            byte[] c1646Logical = [0x11, 0x22, 0x33, 0x44];
            byte[] wire1646 = Client110PacketCodec.EncodeGameC2S(1, Client110PartyPackets.RejoinPartyOpcode, 2, c1646Logical, crypto);
            var dec1646 = Client110PacketCodec.DecodeGameC2S(wire1646, crypto);
            Check.Bytes(c1646Logical, dec1646.Body);
            Check.Equal(0x44332211u, Client110PartyPackets.ReadRejoinParty110(dec1646.Body));
        }
        Check.Bytes([1], Client110PartyPackets.RejoinPartyAccepted110());
        byte[] rej7 = Client110PartyPackets.RejoinPartyRejected110(20, 777u);
        Check.Equal(7, rej7.Length);
        Check.Equal((byte)0, rej7[0]);
        Check.Equal((ushort)20, BinaryPrimitives.ReadUInt16LittleEndian(rej7.AsSpan(1, 2)));
        Check.Equal(777u, BinaryPrimitives.ReadUInt32LittleEndian(rej7.AsSpan(3, 4)));

        await using var f = await MultiPartyDungeonFixture.CreateAsync(playerCount: 2, withGuaranteedDrop: false,nativeMaterials:nativeMaterials);
        byte[] c2Body = new PacketWriter(31).U8(1).Raw([127, 0, 0, 1]).Raw([127, 0, 0, 1]).U8(0x27).U8(0x10).U32(1500).Block("mac110rejoin"u8).Bytes();
        await f.Module.HandleAsync(ClientPacket(2, c2Body, 1101), null, f.Contexts[0], CancellationToken.None);
        await f.Module.HandleAsync(ClientPacket(2, c2Body, 1102), null, f.Contexts[1], CancellationToken.None);

        var combatRoutes = BuildSharedCombatRoutes110(f);
        await f.EnterAndLoadFirstRoomAsync();

        var origParty = f.Core.World.For(f.Leader)!;
        ushort partyId = origParty.Id;
        Guid origRunId = f.Players[0].Session.Snapshot.Get<LocalDungeonState>()!.RunId;
        LocalDungeonState? personalBefore=null;
        if(nativeMaterials)
        {
            var guestRun=f.Players[1].Session.Snapshot.Get<LocalDungeonState>()!;
            Check.Equal(2,guestRun.GroundDrops.Count);
            // Model prior personally allocated scene slots (e.g. native monster loot).
            // Material identities remain source-bound; only the local slot namespace differs.
            personalBefore=guestRun with {NextGroundSlot=guestRun.NextGroundSlot+7,
                GroundDrops=guestRun.GroundDrops.ToImmutableDictionary(p=>p.Key,p=>p.Value with {SceneSlot=(ushort)(p.Value.SceneSlot+7)})};
            await f.Players[1].Publish(personalBefore);
            Check.True(personalBefore.NextGroundSlot>f.Players[0].Session.Snapshot.Get<LocalDungeonState>()!.NextGroundSlot);
        }

        // C166 实时血量轮询：将 P1 扣血到 45/100，P0 发送 C166 -> 收到 N153 包含 P0=100%, P1=45%！
        var p1SnapAcc = f.Players[1].Session.Snapshot.Get<LocalAccountSnapshot>()!;
        var p1SnapAssets = f.Players[1].Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var p1HalfHpChar = p1SnapAcc.Selected! with
        {
            Gameplay = p1SnapAcc.Selected.Gameplay with
            {
                Progression = p1SnapAcc.Selected.Gameplay.Progression with { Hp = 45 }
            }
        };
        await f.Players[1].Publish(p1SnapAcc with { Selected = p1HalfHpChar, Characters = [p1HalfHpChar] }, p1SnapAssets);

        f.ClearFrames();
        var c166Res = await f.SendAsync(0, Client110PartyPackets.RealtimeInfoCallOpcode, [], seq: 1103);
        Check.Equal("Client110PartyRealtimeProjected", c166Res.Outcome);
        var n153 = f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 153).Body;
        Check.Equal(1 + 6 * 2, n153.Length);
        Check.Equal((byte)100, n153[3]);
        Check.Equal((byte)45, n153[9]);

        // TcpServer cancels and joins the session before invoking party cleanup.
        f.ClearFrames();
        var guest = f.Players[1];
        var originalIdentity = guest.Identity;
        Check.True(f.Core.World.ForDisconnectedSession(guest.Session, 19) is null);
        if (state == DisconnectState.Reselected)
        {
            var selection = guest.Session.Snapshot.Get<LocalChannelState>()!;
            await guest.Publish(selection with { SelectionGeneration = selection.SelectionGeneration + 1 });
        }
        if (state == DisconnectState.ChangedEpoch)
            await guest.Publish(guest.Account with { Epoch = guest.Account.Epoch + 1 });
        guest.Session.Cancel();
        await guest.Session.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Check.False(originalIdentity.IsCurrent(false));
        Check.True(f.Core.World.For(originalIdentity) is null);
        Check.True(f.Core.World.ForDisconnectedSession(guest.Session, 20) is null);
        await f.Module.ClosedAsync(f.Contexts[1], CancellationToken.None);
        Check.True(f.Core.World.ForDisconnectedSession(guest.Session, 19) is null);
        Check.Equal(1, f.Core.World.For(f.Leader)!.Members.Length);

        // P1 使用新会话 (Epoch + 1) 重登进城，发 C2 + C35 -> 单播收到 13B N1662（老队友 P0 不收 N1662）
        var reconnectedExecutor = new PartySessionExecutor(f.Core.Store, new LocalPartyDungeonCoordinatorTests.Publisher());
        await using var reconnectedSession = new GameSession(32, reconnectedExecutor);
        var reconnectedPlayer = new LocalPartyDungeonCoordinatorTests.Player(reconnectedSession, channel: 19);
        var storedP1 = f.Core.Store.Accounts[f.Players[1].Account.Account];
        long newEpoch = storedP1.Account.Epoch + 1;
        var reconnectedChar = storedP1.Account.Selected! with
        {
            State = 0,
            Gameplay = storedP1.Account.Selected.Gameplay with
            {
                Progression = storedP1.Account.Selected.Gameplay.Progression with { Hp = 100, Mp = 100 }
            }
        };
        var reconnectedAcc = storedP1.Account with
        {
            OwnerGuid = reconnectedSession.Id,
            Epoch = newEpoch,
            Phase = LocalEntryPhase.TownReady,
            Characters = [reconnectedChar],
            Selected = reconnectedChar
        };
        var reconnectedAssets = storedP1.Assets with { Owner = reconnectedSession.Id, Epoch = newEpoch };
        f.Core.Store.Accounts[reconnectedAcc.Account] = new(reconnectedAcc, reconnectedAssets);
        await reconnectedPlayer.Publish(
            reconnectedAcc,
            reconnectedAssets,
            LocalDungeonState.Empty,
            new LocalChannelState(LocalChannelKind.Town, true) { SelectionGeneration = 2 },
            new LocalDungeonActorSpace(reconnectedSession.Id, 6000));

        var reconnectedSent = new List<WirePacket>();
        Func<bool>? offerCurrent = null;
        var reconnectedCtx = new RouteContext(
            reconnectedSession,
            (raw, _) =>
            {
                reconnectedSent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = 19,
            Client110Bridge = true,
            NativeChannelInformation = true,
            NativePartyNotices = true,
            NativePeerKey = 4099u,
            OnlinePeers = () => f.Contexts,
            TrySendBatch = (frames, guard) =>
            {
                if (!guard()) return false;
                foreach (var raw in frames)
                {
                    var frame = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
                    if (frame is { Class: 0, Opcode: Client110PartyPackets.DisconnInfoNoticeOpcode }) offerCurrent = guard;
                    reconnectedSent.Add(frame);
                }
                return true;
            }
        };
        f.Contexts[1] = reconnectedCtx;
        f.Sent[1] = reconnectedSent;

        await f.Module.HandleAsync(ClientPacket(2, c2Body, 1104), null, reconnectedCtx, CancellationToken.None);
        f.ClearFrames();
        await f.Module.HandleAsync(ClientPacket(35, new byte[7], 1105), new StubInnerHandler(), reconnectedCtx, CancellationToken.None);

        byte[] c1646Ok = new PacketWriter(4).U32(partyId).Bytes();
        if (state is DisconnectState.Reselected or DisconnectState.ChangedEpoch)
        {
            Check.False(reconnectedSent.Any(p => p.Class == 0 && p.Opcode == Client110PartyPackets.DisconnInfoNoticeOpcode));
            var rejected = await f.Module.HandleAsync(ClientPacket(Client110PartyPackets.RejoinPartyOpcode, c1646Ok, 1106),
                null, reconnectedCtx, CancellationToken.None);
            Check.Equal("Client110PartyRejoinRejected", rejected.Outcome);
            Check.Bytes(Client110PartyPackets.RejoinPartyRejected110(20, partyId),
                reconnectedSent.Single(p => p.Class == 1 && p.Opcode == Client110PartyPackets.RejoinPartyOpcode).Body);
            Check.Equal(1, f.Core.World.For(f.Leader)!.Members.Length);
            return;
        }
        Check.True(reconnectedSent.Any(p => p.Class == 0 && p.Opcode == Client110PartyPackets.DisconnInfoNoticeOpcode),
            "A retired member must receive the original party rejoin offer after reconnecting");
        var n1662 = reconnectedSent.Single(p => p.Class == 0 && p.Opcode == Client110PartyPackets.DisconnInfoNoticeOpcode).Body;
        Check.Equal(13, n1662.Length);
        Check.Equal((uint)partyId, BinaryPrimitives.ReadUInt32LittleEndian(n1662.AsSpan(0, 4)));
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(n1662.AsSpan(9, 4)));
        Check.True(!f.Sent[0].Any(p => p.Class == 0 && p.Opcode == Client110PartyPackets.DisconnInfoNoticeOpcode));
        Check.True(offerCurrent?.Invoke() == true);
        if (state == DisconnectState.ReselectedAfterOffer)
        {
            var firstOffer = offerCurrent!;
            var channel = reconnectedSession.Snapshot.Get<LocalChannelState>()!;
            await reconnectedPlayer.Publish(channel with { SelectionGeneration = channel.SelectionGeneration + 1 });
            Check.False(firstOffer());
            f.ClearFrames();
            await f.Module.HandleAsync(ClientPacket(35, new byte[7], 1106), new StubInnerHandler(), reconnectedCtx, CancellationToken.None);
            await f.Module.HandleAsync(ClientPacket(35, new byte[7], 1107), new StubInnerHandler(), reconnectedCtx, CancellationToken.None);
            Check.Equal(1, reconnectedSent.Count(p => p.Class == 0 && p.Opcode == Client110PartyPackets.DisconnInfoNoticeOpcode));
            Check.True(offerCurrent?.Invoke() == true);
            Check.False(firstOffer());
            return;
        }

        f.ClearFrames();
        if (state == DisconnectState.AckFailure)
        {
            var broken = reconnectedCtx with { SendAsync = (_, _) => throw new IOException("ACK1646 interrupted") };
            await Check.ThrowsAsync<IOException>(() => f.Module.HandleAsync(
                ClientPacket(Client110PartyPackets.RejoinPartyOpcode, c1646Ok, 1106), null, broken, default).AsTask());
            Check.Equal(2, f.Core.World.For(f.Leader)!.Members.Length);
            Check.Equal(origRunId, reconnectedSession.Snapshot.Get<LocalDungeonState>()!.RunId);
            var sync = f.Sent[0].Single(p => p.Class == 0 && p.Opcode == 9);
            Check.Equal((byte)2, sync.Body[9]);
            return;
        }
        var rejoinRes = await f.Module.HandleAsync(ClientPacket(Client110PartyPackets.RejoinPartyOpcode, c1646Ok, 1106), null, reconnectedCtx, CancellationToken.None);
        Check.Equal("Client110PartyRejoinedInDungeon", rejoinRes.Outcome);
        Check.True(offerCurrent?.Invoke() == false);

        Check.Bytes([1], reconnectedSent.Single(p => p.Class == 1 && p.Opcode == Client110PartyPackets.RejoinPartyOpcode).Body);
        Check.True(reconnectedSent.Any(p => p.Class == 0 && p.Opcode == 27 && p.Body.Length == 44));
        Check.True(reconnectedSent.Any(p => p.Class == 0 && p.Opcode == 28));
        Check.True(reconnectedSent.Any(p => p.Class == 0 && p.Opcode == 29));

        Check.True(f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 9 && p.Body.Length >= 10 && p.Body[9] == 2));
        Check.True(!f.Sent[0].Any(p => p.Class == 0 && p.Opcode == 9 && (p.Body.Length < 10 || p.Body[9] != 2)));

        var rejoinedRoster = f.Core.World.For(f.Leader)!;
        Check.Equal(2, rejoinedRoster.Members.Length);
        Check.Equal((byte)1, rejoinedRoster.Members.Single(m => m.Identity.Session == reconnectedSession).Slot);
        var rejoinedRun = reconnectedSession.Snapshot.Get<LocalDungeonState>()!;
        Check.Equal(origRunId, rejoinedRun.RunId);
        Check.True(rejoinedRun.ReceiptOwner != Guid.Empty, "Rejoined run must preserve original ReceiptOwner for clear settlement");
        if(nativeMaterials)
        {
            Check.Equal(personalBefore!.NextGroundSlot,rejoinedRun.NextGroundSlot);
            Check.True(personalBefore.LostLandBoxesPlanned.SetEquals(rejoinedRun.LostLandBoxesPlanned));
            Check.True(personalBefore.GroundDrops.SequenceEqual(rejoinedRun.GroundDrops));
            foreach(var drop in rejoinedRun.GroundDrops.Values)
                LocalNativeSpecialObjectDrops.ValidatePublished(rejoinedRun,rejoinedRun.Room!,drop);
        }

        // 重连者发 C37 -> 收到 ACK37([1]) + N30 解锁栅栏
        f.ClearFrames();
        await f.Module.HandleAsync(ClientPacket(37, new byte[8], 1107), null, reconnectedCtx, CancellationToken.None);
        Check.True(reconnectedSent.Any(p => p.Class == 1 && p.Opcode == 37));
        Check.True(reconnectedSent.Any(p => p.Class == 0 && p.Opcode == 30));

        // 归队后再次重复发 C1646 -> 票据已消费，返回严格 7B 失败 ACK1646
        f.ClearFrames();
        var dupRejoin = await f.Module.HandleAsync(ClientPacket(Client110PartyPackets.RejoinPartyOpcode, c1646Ok, 1108), null, reconnectedCtx, CancellationToken.None);
        Check.Equal("Client110PartyRejoinRejected", dupRejoin.Outcome);
        var ack1646Fail = reconnectedSent.Single(p => p.Class == 1 && p.Opcode == Client110PartyPackets.RejoinPartyOpcode).Body;
        Check.Equal(7, ack1646Fail.Length);
        Check.Equal((byte)0, ack1646Fail[0]);
        Check.Equal((uint)partyId, BinaryPrimitives.ReadUInt32LittleEndian(ack1646Fail.AsSpan(3, 4)));

        // 重连归队后全队继续杀怪切 Boss 房通关并完成 C46 结算（验证跨新会话/新 Epoch 入场收据 100% 校验通过）
        var room0 = f.Coordinator.For(f.Leader)!.Run;
        ushort mob0 = LocalDungeonNavigation.ActorBase(room0);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader, LocalGuildPartyDungeonTests.Death(mob0, f.Leader.Character))).Accepted);

        byte[] moveBoss = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
        moveBoss[0] = 1;
        moveBoss[1] = 0;
        Check.Equal("LocalPartyDungeonRoomStarted", (await f.SendAsync(0, 45, moveBoss, seq: 1109)).Outcome);
        await f.SendAsync(0, 37, new byte[8], seq: 1110);
        await f.Module.HandleAsync(ClientPacket(37, new byte[8], 1111), null, reconnectedCtx, CancellationToken.None);

        if(nativeMaterials)
        {
            var next=reconnectedSession.Snapshot.Get<LocalDungeonState>()!;
            Check.True(next.NextGroundSlot>personalBefore!.NextGroundSlot);
            var newlySealed=next.GroundDrops.Values.Where(d=>d.RoomX==next.Room!.X&&d.RoomY==next.Room.Y).ToArray();
            Check.Equal(2,newlySealed.Length);
            Check.True(newlySealed.All(d=>d.SceneSlot>=personalBefore.NextGroundSlot));
            foreach(var drop in newlySealed)LocalNativeSpecialObjectDrops.ValidatePublished(next,next.Room!,drop);
        }
        var bossRun = f.Coordinator.For(f.Leader)!.Run;
        ushort bossActor = LocalDungeonNavigation.ActorBase(bossRun);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader, LocalGuildPartyDungeonTests.Death(bossActor, f.Leader.Character))).Accepted);

        byte[] c117 = new byte[39];
        BinaryPrimitives.WriteUInt16LittleEndian(c117, f.Leader.Character);
        BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(2), bossActor);
        await SendThroughFullStackAsync(f, combatRoutes, 0, 117, c117, seq: 1112);

        f.ClearFrames();
        byte[] c46 = new byte[42];
        c46[10] = 5;
        var clearRes = await SendThroughFullStackAsync(f, combatRoutes, 0, 46, c46, seq: 1113);
        Check.True(clearRes.Outcome.Contains("Completed", StringComparison.Ordinal), clearRes.Outcome);
        Check.True(reconnectedSent.Any(p => p.Class == 0 && p.Opcode == 35));
    }

    // -------------------------------------------------------------------------
    // Shared Helpers for Batch 2026-12-10
    // -------------------------------------------------------------------------

    private sealed class PartySessionExecutor(ILocalEntryStore store, ICommandExecutor inner) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command switch
            {
                LocalPartyAuthorityCommand authority => LocalPartyAuthority.ExecuteAsync(store, authority, context, token),
                LocalPartyPeerRegisterCommand peer => LocalPartyPeerRegistration.ExecuteAsync(store, peer, context, token),
                LocalSpecialLobbyTeleportCommand teleport => ValueTask.FromResult(LocalSpecialChannelRules.Teleport(
                    context.Snapshot.Get<LocalAccountSnapshot>()!, context.Snapshot.Get<LocalChannelState>()!, teleport)),
                LocalDungeonSpecialRewardCountCommand => ValueTask.FromResult(
                    new CommandEffect("LocalDungeonSpecialRewardCount", new LocalDungeonSpecialRewardCountOutcome(20261210, 0, 0))),
                LocalEndgameAdmissionCommand endgame => ExecuteEndgameStub(endgame, context),
                _ => inner.ExecuteAsync(command, context, token)
            };

        private static ValueTask<CommandEffect> ExecuteEndgameStub(LocalEndgameAdmissionCommand endgame, CommandContext context)
        {
            var acc = context.Snapshot.Get<LocalAccountSnapshot>()!;
            var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
            uint consumed = 0u;
            var candidates = !endgame.PriorityTicketIds.IsDefaultOrEmpty
                ? endgame.PriorityTicketIds
                : endgame.OptionalTicketIds;
            if (!candidates.IsDefaultOrEmpty)
            {
                foreach (uint tid in candidates)
                {
                    if (assets.Items.Any(it => it.Template.TemplateId == tid && it.Count > 0))
                    {
                        consumed = tid;
                        break;
                    }
                }
            }
            return ValueTask.FromResult(new CommandEffect(
                "LocalCommerce",
                new LocalCommerceOutcome(LocalCommerceStatus.EndgameAdmitted, acc, assets, Apply: true) { ConsumedTicketId = consumed }));
        }
    }

    private static RouteRegistry BuildSharedCombatRoutes110(MultiPartyDungeonFixture f)
    {
        var guildModule = new LocalGuildDungeonModule(
            f.Coordinator,
            new LocalGuildPartyDungeonTests.Store(f.Core.Store),
            new LocalGuildPartyDungeonTests.Catalog(),
            new LocalGuildPartyDungeonTests.Quests());
        var innerStub = new StubInnerHandler();
        var baseRoutes = new ushort[] { 39, 40, 41, 43, 46, 69, 70, 71, 72, 117, 1426 }
            .Select(op => new KeyValuePair<RouteKey, IFrameHandler>(
                new(TransportKind.Game, PacketDirection.ClientToServer, 1, op),
                innerStub));
        return new RouteRegistry(guildModule.Client110SharedCombatRoutes(baseRoutes));
    }

    private static ValueTask<RouteResult> SendThroughFullStackAsync(
        MultiPartyDungeonFixture f,
        RouteRegistry combatRoutes,
        int playerIndex,
        ushort opcode,
        byte[] body,
        ushort seq)
    {
        var pkt = ClientPacket(opcode, body, seq);
        combatRoutes.TryGet(pkt.Key, out var inner);
        return f.Module.HandleAsync(pkt, inner, f.Contexts[playerIndex], CancellationToken.None);
    }

    private static async Task ClearTwoRoomOrdinaryDungeonToSettlementAsync(MultiPartyDungeonFixture f, RouteRegistry combatRoutes)
    {
        await f.EnterAndLoadFirstRoomAsync();
        var run0 = f.Coordinator.For(f.Leader)!.Run;
        ushort mob0 = LocalDungeonNavigation.ActorBase(run0);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader, LocalGuildPartyDungeonTests.Death(mob0, f.Leader.Character))).Accepted);

        byte[] c45 = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
        c45[0] = 1;
        c45[1] = 0;
        Check.Equal("LocalPartyDungeonRoomStarted", (await f.SendAsync(0, 45, c45, seq: 801)).Outcome);
        await f.SendAsync(0, 37, new byte[8], seq: 802);
        await f.SendAsync(1, 37, new byte[8], seq: 803);

        var runBoss = f.Coordinator.For(f.Leader)!.Run;
        ushort boss = LocalDungeonNavigation.ActorBase(runBoss);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader, LocalGuildPartyDungeonTests.Death(boss, f.Leader.Character))).Accepted);
        Check.True(f.Players.All(p => p.Session.Snapshot.Get<LocalDungeonState>()!.DungeonCleared));

        byte[] c117 = new byte[39];
        BinaryPrimitives.WriteUInt16LittleEndian(c117, f.Leader.Character);
        BinaryPrimitives.WriteUInt16LittleEndian(c117.AsSpan(2), boss);
        await SendThroughFullStackAsync(f, combatRoutes, 0, 117, c117, seq: 804);

        f.ClearFrames();
        byte[] c46 = new byte[42];
        c46[10] = 5;
        var res46 = await SendThroughFullStackAsync(f, combatRoutes, 0, 46, c46, seq: 805);
        Check.True(res46.Outcome.Contains("Completed", StringComparison.Ordinal), res46.Outcome);
    }

    private sealed class GearChangeStubHandler(
        LocalPartyDungeonCoordinatorTests.Player player,
        LocalPartyDungeonCoordinatorTests.MemoryStore store,
        uint newWeaponId) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var newWeapon = new LocalItemAsset(
                Guid.NewGuid(),
                new LocalItemTemplate(newWeaponId, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 1, ushort.MaxValue, HashA)
                {
                    WeaponQualification = LocalWeaponQualification.None
                },
                1, 3, 12,
                new LocalItemAttributes(77777, 35),
                ImmutableArray.Create(new byte[119]),
                []);
            var beforeAssets = store.Accounts[player.Account.Account].Assets;
            var nextAssets = LocalItemRules.WithItems(beforeAssets, [newWeapon]) with { Revision = beforeAssets.Revision + 1 };
            var nextAcc = LocalAssetsRules.ProposedGameplayAccount(player.Account, beforeAssets, player.Account.Selected!, nextAssets);
            store.Accounts[nextAcc.Account] = new(nextAcc, nextAssets);
            await player.Publish(nextAcc, nextAssets);
            return new("StubGearChanged", null);
        }
    }
}

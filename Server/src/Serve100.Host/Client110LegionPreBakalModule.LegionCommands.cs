using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110LegionPreBakalModule
{
    // -------------------------------------------------------------------------
    // Dedicated Legion Handlers (C2042 / C2043 / C2044 / C2045 / C2046 / C2079 / C2058)
    // -------------------------------------------------------------------------

    private sealed partial class LegionCommandHandler(RuntimeState runtime) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (!TryGetCharacter(context, out var account, out var character))
            {
                await SendAckFrameAsync(context, packet.Opcode, packet.Sequence,
                    Client110LegionPreBakalPackets.WrapClass1AckFailure(4), token);
                return new("Client110LegionNoCharacter");
            }

            int channelType = ResolveActiveChannelType(context);
            var scope = ResolvePartyScope(runtime, context, account, character);
            var ownState = runtime.GetOrCreateState(account.Account, character.Id);

            return packet.Opcode switch
            {
                Client110LegionPreBakalPackets.LegionStartOpcode => await HandleLegionStartAsync(packet, context, channelType, scope, token),
                Client110LegionPreBakalPackets.LegionFailOpcode => await HandleLegionFailAsync(packet, context, channelType, scope, token),
                Client110LegionPreBakalPackets.LegionEnterDungeonOpcode => await HandleLegionEnterAsync(packet, context, channelType, scope, token),
                Client110LegionPreBakalPackets.LegionRewardEndOpcode => await HandleLegionRewardEndAsync(packet, context, channelType, scope, ownState, token),
                Client110LegionPreBakalPackets.IspinsOperationSelectOpcode => await HandleIspinsOperSelectAsync(packet, context, scope, token),
                Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode => await HandleCloisterOperSelectAsync(packet, context, scope, token),
                Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode => await HandleDuskyOperSelectAsync(packet, context, scope, token),
                Client110LegionPreBakalPackets.PlayerRevivePhaseChangeOpcode => await HandlePhaseReviveAsync(packet, context, scope, character, token),
                _ => throw new ProtocolException($"Unsupported 110CN legion opcode: {packet.Opcode}")
            };
        }

        private async ValueTask<RouteResult> HandleLegionStartAsync(
            WirePacket packet,
            RouteContext context,
            int channelType,
            LegionPartyScope scope,
            CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC2042(packet.Body);
            uint legionType = ResolveLegionType(req.LegionType, channelType, runtime.Catalog);
            var state = scope.AuthoritativeState;

            bool reserved;
            lock (state.SyncRoot)
            {
                uint current = legionType switch
                {
                    (uint)Client110LegionType.Ispins => state.IspinsState,
                    (uint)Client110LegionType.DimensionCloister => state.CloisterState,
                    (uint)Client110LegionType.DuskyIsland => state.DuskyState,
                    _ => LegionContentStateIdle
                };
                reserved = !state.LegionStartInFlight
                    && current is not (LegionContentStateWaitOperSelect or LegionContentStateInProgress);
                if (reserved) state.LegionStartInFlight = true;
            }
            if (!reserved)
            {
                await SendAckFrameAsync(context, packet.Opcode, packet.Sequence,
                    Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                        Client110LegionPreBakalPackets.Ack2042(LegionGateErrorCode)), token);
                return new("Client110LegionStartRejected", "Already starting");
            }
            try { return await StartReservedLegionAsync(packet, context, channelType, legionType, scope, token); }
            finally { lock (state.SyncRoot) state.LegionStartInFlight = false; }
        }

        private async ValueTask<RouteResult> StartReservedLegionAsync(WirePacket packet, RouteContext context, int channelType,
            uint legionType, LegionPartyScope scope, CancellationToken token)
        {
            var state = scope.AuthoritativeState;
            uint errCode = 0;
            if (scope.IsMultiMemberParty && !scope.IsSenderLeader)
                errCode = LegionGateErrorCode;

            string? quotaFailAnnouncement = null;
            if (errCode == 0 && (runtime.StrictGates || runtime.EnforceWeeklyQuotas))
            {
                foreach (var member in scope.OnlineMembers)
                {
                    await runtime.HydrateWeeklyUsageAsync(member.Account.Account, member.Character.Id, member.OwnState, token);
                    long fame = LocalFarmingDungeonRules.Fame(member.Character);
                    lock (member.OwnState.SyncRoot)
                    {
                        if (legionType == (uint)Client110LegionType.Ispins)
                        {
                            if (runtime.StrictGates && fame < runtime.Catalog.Ispins.OperationTiers[0].RequiredFame)
                                errCode = LegionGateErrorCode;
                            else if (runtime.EnforceWeeklyQuotas && member.OwnState.IspinsWeeklyEntryUsed >= runtime.Catalog.Ispins.WeeklyEntryLimit)
                            {
                                errCode = LegionGateErrorCode;
                                quotaFailAnnouncement = $"{member.Character.Name} 本周的失落之地：伊斯大陆入场次数已用尽（{member.OwnState.IspinsWeeklyEntryUsed}/{runtime.Catalog.Ispins.WeeklyEntryLimit}）。";
                            }
                        }
                        else if (legionType == (uint)Client110LegionType.DimensionCloister)
                        {
                            if (runtime.StrictGates && fame < runtime.Catalog.DimensionCloister.OperationTiers[0].RequiredFame)
                                errCode = LegionGateErrorCode;
                            else if (runtime.EnforceWeeklyQuotas && member.OwnState.CloisterWeeklyEntryUsed >= runtime.Catalog.DimensionCloister.WeeklyEntryLimit)
                            {
                                errCode = LegionGateErrorCode;
                                quotaFailAnnouncement = $"{member.Character.Name} 本周的大魔法师的次元回廊入场次数已用尽（{member.OwnState.CloisterWeeklyEntryUsed}/{runtime.Catalog.DimensionCloister.WeeklyEntryLimit}）。";
                            }
                        }
                        else if (legionType == (uint)Client110LegionType.DuskyIsland)
                        {
                            if (runtime.StrictGates && fame < runtime.Catalog.DuskyIsland.OperationTiers[0].RequiredFame)
                                errCode = LegionGateErrorCode;
                            else if (runtime.EnforceWeeklyQuotas && member.OwnState.DuskyWeeklyEntryUsed >= runtime.Catalog.DuskyIsland.WeeklyEntryLimit)
                            {
                                errCode = LegionGateErrorCode;
                                quotaFailAnnouncement = $"{member.Character.Name} 本周的幽暗岛入场次数已用尽（{member.OwnState.DuskyWeeklyEntryUsed}/{runtime.Catalog.DuskyIsland.WeeklyEntryLimit}）。";
                            }
                        }
                        else
                        {
                            errCode = LegionGateErrorCode;
                        }
                    }
                    if (errCode != 0)
                        break;
                }
            }

            string? fatigueFailAnnouncement = null;
            if (errCode == 0 && legionType is (uint)Client110LegionType.Ispins or (uint)Client110LegionType.DimensionCloister or (uint)Client110LegionType.DuskyIsland)
            {
                string legionName = legionType switch
                {
                    (uint)Client110LegionType.Ispins => "失落之地：伊斯大陆",
                    (uint)Client110LegionType.DimensionCloister => "大魔法师的次元回廊",
                    (uint)Client110LegionType.DuskyIsland => "幽暗岛",
                    _ => "军团地下城"
                };
                uint nextRunCounter;
                lock (state.SyncRoot)
                {
                    nextRunCounter = legionType switch
                    {
                        (uint)Client110LegionType.Ispins => state.IspinsRunCounter + 1u,
                        (uint)Client110LegionType.DimensionCloister => state.CloisterRunCounter + 1u,
                        (uint)Client110LegionType.DuskyIsland => state.DuskyRunCounter + 1u,
                        _ => 1u
                    };
                }
                var targets = new List<Client110EndgameEntryCostHelper.MemberTarget>(scope.OnlineMembers.Count);
                foreach (var member in scope.OnlineMembers)
                {
                    targets.Add(new(
                        member.Context,
                        member.Account.Account,
                        member.Character.Id,
                        member.Character.Name,
                        member.Context.Session.Id == context.Session.Id ? packet.Sequence : (ushort)0,
                        new(member.Account.Account, member.Account.OwnerGuid, member.Account.Epoch, member.Character.Id,
                            member.Context.Session.Snapshot.Get<LocalChannelState>()?.SelectionGeneration ?? 0)));
                }
                int minimumFame = !runtime.StrictGates ? 0 : legionType switch
                {
                    (uint)Client110LegionType.Ispins => runtime.Catalog.Ispins.OperationTiers[0].RequiredFame,
                    (uint)Client110LegionType.DimensionCloister => runtime.Catalog.DimensionCloister.OperationTiers[0].RequiredFame,
                    _ => runtime.Catalog.DuskyIsland.OperationTiers[0].RequiredFame
                };
                var charge = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
                    targets,
                    deliveryKeyPrefix: $"legion:{legionType}:{nextRunCounter}:{Guid.NewGuid():N}",
                    contentName: legionName,
                    fatigueCost: 30,
                    requiredTickets: default,
                    optionalTickets: default,
                    freeFatigueTickets: default,
                    missingTicketAnnouncementSuffix: null,
                    now: runtime.Clock(),
                    token: token,
                    party: scope.IsMultiMemberParty ? new(runtime.PartyDungeons, scope.Roster!, null, minimumFame) : null);
                if (!charge.Success)
                {
                    errCode = LegionGateErrorCode;
                    fatigueFailAnnouncement = charge.FailureAnnouncement;
                }
            }

            uint startOperDeadlineUnix = 0;
            if (errCode == 0)
            {
                lock (state.SyncRoot)
                {
                    state.ManagedEntryAttempt = Guid.Empty;
                    if (legionType == (uint)Client110LegionType.Ispins)
                    {
                        state.IspinsState = LegionContentStateWaitOperSelect;
                        state.IspinsSubState = 1;
                        state.IspinsPhaseIndex = 0;
                        state.IspinsSelectedOper = -1;
                        state.IspinsSelectedCardId = -1;
                        state.IspinsUsedReroll = 0;
                        state.IspinsOperPromptArmed = false;
                        state.IspinsOperPromptDeliveredSessions.Clear();
                        startOperDeadlineUnix = ComputeOperSelectDeadlineUnix(IspinsSelectLimitSeconds);
                        state.IspinsOperSelectDeadlineUnix = startOperDeadlineUnix;
                        state.IspinsStartedAtUtc = runtime.Clock();
                        state.IspinsRunCounter++;
                        state.ActivePartyRunToken = Guid.Empty;
                        state.RollIspinsOperCards();
                        Array.Clear(state.IspinsDragonStates);
                        state.IspinsDragonStates[0] = 1;
                    }
                    else if (legionType == (uint)Client110LegionType.DimensionCloister)
                    {
                        state.CloisterState = LegionContentStateWaitOperSelect;
                        state.CloisterSubState = 1;
                        state.CloisterPhaseIndex = 0;
                        state.CloisterSelectedOper = -1;
                        state.CloisterSelectedCardId = -1;
                        state.CloisterUsedRetry = 0;
                        state.CloisterUsedReroll = 0;
                        state.CloisterOperPromptArmed = false;
                        state.CloisterOperPromptDeliveredSessions.Clear();
                        startOperDeadlineUnix = ComputeOperSelectDeadlineUnix(CloisterSelectLimitSeconds);
                        state.CloisterOperSelectDeadlineUnix = startOperDeadlineUnix;
                        state.CloisterStartedAtUtc = runtime.Clock();
                        state.CloisterRunCounter++;
                        state.ActivePartyRunToken = Guid.Empty;
                        state.RollCloisterOperCards();
                        Array.Clear(state.CloisterBossStates);
                        short firstBoss = state.CloisterWeeklyBossOrder[0];
                        if (firstBoss is >= 0 and < 5)
                            state.CloisterBossStates[firstBoss] = 1;
                    }
                    else if (legionType == (uint)Client110LegionType.DuskyIsland)
                    {
                        state.DuskyState = LegionContentStateWaitOperSelect;
                        state.DuskySubState = 1;
                        state.DuskyPhaseIndex = 0;
                        state.DuskySelectedOper = -1;
                        state.DuskySelectedCardId = -1;
                        state.DuskyUsedRetry = 0;
                        state.DuskyUsedReroll = 0;
                        state.DuskyOperPromptArmed = false;
                        state.DuskyOperPromptDeliveredSessions.Clear();
                        startOperDeadlineUnix = ComputeOperSelectDeadlineUnix(DuskySelectLimitSeconds);
                        state.DuskyOperSelectDeadlineUnix = startOperDeadlineUnix;
                        state.DuskyStartedAtUtc = runtime.Clock();
                        state.DuskyRunCounter++;
                        state.ActivePartyRunToken = Guid.Empty;
                        state.RollDuskyOperCards(0);
                        Array.Clear(state.DuskyBossStates);
                        Array.Clear(state.DuskyStageSelectedCards);
                        state.DuskyBossStates[0] = 1;
                    }
                    else
                    {
                        errCode = LegionGateErrorCode;
                    }
                }
            }

            if (errCode == 0)
            {
                uint bucketId = legionType switch
                {
                    (uint)Client110LegionType.Ispins => Client110AdvancedDungeonWeeklyRules.IspinsBucketDungeonId,
                    (uint)Client110LegionType.DimensionCloister => Client110AdvancedDungeonWeeklyRules.CloisterBucketDungeonId,
                    (uint)Client110LegionType.DuskyIsland => Client110AdvancedDungeonWeeklyRules.DuskyIslandBucketDungeonId,
                    _ => 0u
                };
                foreach (var member in scope.OnlineMembers)
                {
                    lock (member.OwnState.SyncRoot)
                    {
                        if (legionType == (uint)Client110LegionType.Ispins)
                        {
                            if (runtime.EnforceWeeklyQuotas && member.OwnState.IspinsWeeklyEntryUsed < runtime.Catalog.Ispins.WeeklyEntryLimit)
                                member.OwnState.IspinsWeeklyEntryUsed++;
                            if (!runtime.EnforceWeeklyQuotas)
                                Array.Clear(member.OwnState.IspinsPhaseRewardUsed);
                        }
                        else if (legionType == (uint)Client110LegionType.DimensionCloister)
                        {
                            if (runtime.EnforceWeeklyQuotas && member.OwnState.CloisterWeeklyEntryUsed < runtime.Catalog.DimensionCloister.WeeklyEntryLimit)
                                member.OwnState.CloisterWeeklyEntryUsed++;
                            if (!runtime.EnforceWeeklyQuotas)
                                Array.Clear(member.OwnState.CloisterPhaseRewardUsed);
                        }
                        else if (legionType == (uint)Client110LegionType.DuskyIsland)
                        {
                            if (runtime.EnforceWeeklyQuotas && member.OwnState.DuskyWeeklyEntryUsed < runtime.Catalog.DuskyIsland.WeeklyEntryLimit)
                                member.OwnState.DuskyWeeklyEntryUsed++;
                            if (!runtime.EnforceWeeklyQuotas)
                                Array.Clear(member.OwnState.DuskyPhaseRewardUsed);
                        }
                    }
                    if (runtime.EnforceWeeklyQuotas && bucketId != 0)
                        await runtime.PersistWeeklyUsageAsync(member.Account.Account, member.Character.Id, bucketId, isRewardClear: false, token);
                }
            }

            // ACK 2042 (dl!=0 读取 4B error_code，0=成功，0x155=门槛失败弹窗)
            await SendAckFrameAsync(
                context,
                Client110LegionPreBakalPackets.LegionStartOpcode,
                packet.Sequence,
                Client110LegionPreBakalPackets.WrapClass1AckSuccess(Client110LegionPreBakalPackets.Ack2042(errCode)),
                token);
            string? rejectAnnouncement = quotaFailAnnouncement ?? fatigueFailAnnouncement;
            if (errCode != 0 && !string.IsNullOrWhiteSpace(rejectAnnouncement))
            {
                await SendNoticeFrameAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement(rejectAnnouncement), token);
            }

            if (errCode == 0)
            {
                int targetChannel = legionType switch
                {
                    (uint)Client110LegionType.Ispins => runtime.Catalog.Ispins.ChannelType,
                    (uint)Client110LegionType.DimensionCloister => runtime.Catalog.DimensionCloister.ChannelType,
                    (uint)Client110LegionType.DuskyIsland => runtime.Catalog.DuskyIsland.ChannelType,
                    _ => channelType
                };
                await BroadcastLegionPanelsAsync(scope, context, packet.Sequence, targetChannel, runtime, token);

                // 国服原版流程：C2042 开战进入 contentState=6 (WAIT_OPER_SELECT) 后，服务端立即向全队主动推送
                // Class 1 ACK 2046/2079/2142 (action=1, isLocked=0, deadline)，客户端自动弹出翻牌窗并翻开本关卡片。
                (ushort operOpcode, byte[]? operAckBody) = legionType switch
                {
                    (uint)Client110LegionType.Ispins => (
                        Client110LegionPreBakalPackets.IspinsOperationSelectOpcode,
                        Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                            Client110LegionPreBakalPackets.Ack2046(action: 1, selectedOperIndex: -1, isLocked: 0, uiTimerOrCount: startOperDeadlineUnix, field11: 0))),
                    (uint)Client110LegionType.DimensionCloister => (
                        Client110LegionPreBakalPackets.DimensionCloisterOperationSelectOpcode,
                        Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                            Client110LegionPreBakalPackets.Ack2079(action: 1, selectedOperIndex: -1, isLocked: 0, uiTimerOrCount: startOperDeadlineUnix, field11: 0))),
                    (uint)Client110LegionType.DuskyIsland => (
                        Client110LegionPreBakalPackets.DuskyIslandOperationSelectOpcode,
                        Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                            Client110LegionPreBakalPackets.Ack2142(action: 1, selectedOperIndex: -1, isLocked: 0, uiTimerOrCount: startOperDeadlineUnix, field11: 0))),
                    _ => ((ushort)0, (byte[]?)null)
                };
                if (operAckBody is not null)
                    await BroadcastAckToPartyAsync(scope, context, senderSequence: 0, operOpcode, operAckBody, token);
            }

            await context.RecordResultAsync("Client110LegionStart", $"type=0x{legionType:X}; err={errCode}; strict={runtime.StrictGates}; members={scope.OnlineMembers.Count}");
            return new(errCode == 0 ? "Client110LegionStarted" : "Client110LegionStartRejected", $"type=0x{legionType:X}; err={errCode}");
        }

        private async ValueTask<RouteResult> HandleLegionFailAsync(
            WirePacket packet,
            RouteContext context,
            int channelType,
            LegionPartyScope scope,
            CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC2043(packet.Body);
            uint legionType = ResolveLegionType(0, channelType, runtime.Catalog);

            if (scope.IsMultiMemberParty && !scope.IsSenderLeader)
            {
                await SendAckFrameAsync(
                    context,
                    Client110LegionPreBakalPackets.LegionFailOpcode,
                    packet.Sequence,
                    Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode),
                    token);
                return new("Client110LegionFailRejected", "Only party leader may abandon legion");
            }

            var state = scope.AuthoritativeState;
            lock (state.SyncRoot)
            {
                if (legionType == (uint)Client110LegionType.Ispins)
                    state.ResetIspinsRun();
                else if (legionType == (uint)Client110LegionType.DimensionCloister)
                    state.ResetCloisterRun();
                else if (legionType == (uint)Client110LegionType.DuskyIsland)
                    state.ResetDuskyRun();
            }

            await SendAckFrameAsync(
                context,
                Client110LegionPreBakalPackets.LegionFailOpcode,
                packet.Sequence,
                Client110LegionPreBakalPackets.WrapClass1AckSuccess(Client110LegionPreBakalPackets.Ack2043(result: 0, param: 0)),
                token);

            int targetChannel = legionType switch
            {
                (uint)Client110LegionType.Ispins => runtime.Catalog.Ispins.ChannelType,
                (uint)Client110LegionType.DimensionCloister => runtime.Catalog.DimensionCloister.ChannelType,
                (uint)Client110LegionType.DuskyIsland => runtime.Catalog.DuskyIsland.ChannelType,
                _ => channelType
            };
            await BroadcastLegionPanelsAsync(scope, context, packet.Sequence, targetChannel, runtime, token);

            await context.RecordResultAsync("Client110LegionFail", $"type=0x{legionType:X}; reason={req.Reason}; members={scope.OnlineMembers.Count}");
            return new("Client110LegionFailed", $"reason={req.Reason}");
        }

        private async ValueTask<RouteResult> HandleLegionEnterAsync(
            WirePacket packet,
            RouteContext context,
            int channelType,
            LegionPartyScope scope,
            CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC2044(packet.Body);
            uint legionType = ResolveLegionType(req.LegionType, channelType, runtime.Catalog);

            if (scope.IsMultiMemberParty && !scope.IsSenderLeader)
            {
                await SendAckFrameAsync(
                    context,
                    Client110LegionPreBakalPackets.LegionEnterDungeonOpcode,
                    packet.Sequence,
                    Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode),
                    token);
                return new("Client110LegionEnterRejected", "Only party leader may enter legion dungeon");
            }

            var state = scope.AuthoritativeState;
            int phase = req.PhaseIndex;
            uint targetDungeon = 0;
            ushort consumableLimit = Client110DungeonPackets.DefaultConsumableUseLimit;
            (short OperIndex, short OperParam) duskyEnteringCard = default;
            Guid attempt;
            lock (state.SyncRoot)
            {
                attempt = state.ManagedEntryAttempt == Guid.Empty ? Guid.NewGuid() : Guid.Empty;
                if (attempt != Guid.Empty)
                {
                    state.ManagedEntryAttempt = attempt;
                    switch ((Client110LegionType)legionType)
                    {
                        case Client110LegionType.Ispins:
                            // 从已确认的作战卡取值，整队共用本次进图快照。其他卡片的参数不是药品次数。
                            if (state.IspinsSelectedCardId is 7 or 9)
                            {
                                var pool = IspinsOperationPools[state.IspinsSelectedCardId == 7 ? 1 : 2];
                                consumableLimit = checked((ushort)pool.Single(card => card.OperIndex == state.IspinsSelectedCardId).OperParam);
                            }
                            phase = phase is >= 0 and < 4 ? phase : Math.Clamp(state.IspinsPhaseIndex, 0, 3);
                            if (runtime.Catalog.Ispins.TryGetDragonByIndex(phase, out var dragon))
                                targetDungeon = dragon.DungeonId;
                            break;
                        case Client110LegionType.DimensionCloister:
                            phase = phase is >= 0 and < 3 ? phase : Math.Clamp(state.CloisterPhaseIndex, 0, 2);
                            short bossIndex = state.CloisterWeeklyBossOrder[phase];
                            if (runtime.Catalog.DimensionCloister.TryGetBossByIndex(bossIndex is >= 0 and < 5 ? bossIndex : (short)phase, out var cloisterBoss))
                                targetDungeon = cloisterBoss.DungeonId;
                            break;
                        case Client110LegionType.DuskyIsland:
                            phase = phase is >= 0 and < 3 ? phase : Math.Clamp(state.DuskyPhaseIndex, 0, 2);
                            if (runtime.Catalog.DuskyIsland.TryGetBossByIndex(phase, out var duskyBoss))
                                targetDungeon = duskyBoss.DungeonId;
                            duskyEnteringCard = ResolveEnteringDuskyStageCardLocked(state, phase);
                            break;
                    }
                }
            }

            bool AttemptIsCurrent()
            {
                lock (state.SyncRoot)
                    return state.ManagedEntryAttempt == attempt;
            }

            async ValueTask<bool> PublishLeader(ManagedDungeonEntry entry)
            {
                var ack = EncodeAckFrame(Client110LegionPreBakalPackets.LegionEnterDungeonOpcode, packet.Sequence,
                    Client110LegionPreBakalPackets.WrapClass1AckSuccess(Client110LegionPreBakalPackets.Ack2044(0, legionType, phase)));
                entry.Frames.Insert(0, ack);
                return await PublishManagedEntryAsync(entry, token, batch: false);
            }

            Action<ManagedDungeonEntry>? prepareEntryFrames = legionType == (uint)Client110LegionType.DuskyIsland
                ? entry =>
                {
                    // DNF.exe 0xACF350 (OnEnterDungeon) 在收到首房 N29 时立即读取 m_activeOpers 设置 c:operation_1..k 与 c:is_unshackled；
                    // 必须在 N29 之前随进图批次前置下发投影后的最新 N2468，确保首房与切房 100% 拿到本阶段已选卡片。
                    byte[] preEntryN2468 = BuildNotice2468(
                        state,
                        runtime.Catalog,
                        projectedPhase: phase,
                        projectedPhaseCard: duskyEnteringCard,
                        entering: true);
                    entry.Frames.Add(EncodeNoticeFrame(Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode, entry.Sequence, preEntryN2468));
                }
                : null;

            string? rejection;
            try
            {
                rejection = targetDungeon == 0
                    ? "No dungeon for the requested phase or admission already in progress"
                    : await TryEnterManagedDungeonForPartyAsync(runtime, scope, context, packet.Sequence, targetDungeon,
                        AttemptIsCurrent, PublishLeader, token, BuildLegionTimerNotice(state, legionType, runtime, initialize: false),
                        prepareFrames: prepareEntryFrames, consumableLimit: consumableLimit,
                        duskyOperation: duskyEnteringCard.OperIndex);
                if (rejection is null)
                {
                    lock (state.SyncRoot)
                    {
                        if (state.ManagedEntryAttempt == attempt)
                            CommitLegionEntry(state, legionType, phase, targetDungeon, attempt, duskyEnteringCard);
                    }
                }
            }
            finally
            {
                lock (state.SyncRoot)
                {
                    if (attempt != Guid.Empty && state.ManagedEntryAttempt == attempt)
                        state.ManagedEntryAttempt = Guid.Empty;
                }
            }

            if (rejection is not null)
            {
                await SendAckFrameAsync(context, Client110LegionPreBakalPackets.LegionEnterDungeonOpcode,
                    packet.Sequence, Client110LegionPreBakalPackets.WrapClass1AckFailure((ushort)LegionGateErrorCode), token);
                await context.RecordResultAsync("Client110LegionEnterRejected", rejection);
                return new("Client110LegionEnterRejected", rejection);
            }

            if (legionType == (uint)Client110LegionType.Ispins)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                    [(Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode, BuildNotice2263(state, runtime.Catalog))], token);
            }
            else if (legionType == (uint)Client110LegionType.DimensionCloister)
            {
                await BroadcastNoticesToPartyAsync(scope, context, packet.Sequence,
                    [(Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode, BuildNotice2322(state, runtime.Catalog))], token);
            }
            // DuskyIsland 已由 prepareEntryFrames 在首房 N29 之前随入场批次向全队精确下发投影后的最新 N2468，此处不再重复补发。

            string detail = $"type=0x{legionType:X}; phase={phase}; dungeon={targetDungeon}; entered=True; members={scope.OnlineMembers.Count}";
            await context.RecordResultAsync("Client110LegionEnterDungeon", detail);
            return new("Client110LegionEnterAccepted", detail);
        }

        private void CommitLegionEntry(
            CharacterContentState state,
            uint legionType,
            int phase,
            uint targetDungeon,
            Guid attempt,
            (short OperIndex, short OperParam) duskyEnteringCard = default)
        {
            state.ActivePartyRunToken = attempt;
            switch ((Client110LegionType)legionType)
            {
                case Client110LegionType.Ispins:
                    state.IspinsState = LegionContentStateInProgress;
                    state.IspinsOperPromptArmed = false;
                    state.IspinsOperSelectDeadlineUnix = 0;
                    state.IspinsOperPromptDeliveredSessions.Clear();
                    state.IspinsPhaseIndex = phase;
                    state.IspinsDragonStates[phase] = 1;
                    state.IspinsActiveDungeonId = targetDungeon;
                    state.IspinsStartedAtUtc ??= runtime.Clock();
                    break;
                case Client110LegionType.DimensionCloister:
                    state.CloisterState = LegionContentStateInProgress;
                    state.CloisterOperPromptArmed = false;
                    state.CloisterOperSelectDeadlineUnix = 0;
                    state.CloisterOperPromptDeliveredSessions.Clear();
                    state.CloisterPhaseIndex = phase;
                    int boss = state.CloisterWeeklyBossOrder[phase];
                    state.CloisterBossStates[boss is >= 0 and < 5 ? boss : phase] = 1;
                    state.CloisterActiveDungeonId = targetDungeon;
                    state.CloisterStartedAtUtc ??= runtime.Clock();
                    break;
                case Client110LegionType.DuskyIsland:
                    state.DuskyState = LegionContentStateInProgress;
                    state.DuskyOperPromptArmed = false;
                    state.DuskyOperSelectDeadlineUnix = 0;
                    state.DuskyOperPromptDeliveredSessions.Clear();
                    state.DuskyPhaseIndex = phase;
                    state.DuskyBossStates[phase] = 1;
                    state.DuskyActiveDungeonId = targetDungeon;
                    state.DuskyStartedAtUtc ??= runtime.Clock();
                    if (duskyEnteringCard.OperIndex > 0)
                        state.DuskyStageSelectedCards[phase] = duskyEnteringCard;
                    for (int k = phase + 1; k < 3; k++)
                    {
                        if (state.DuskyBossStates[k] < 2)
                            state.DuskyStageSelectedCards[k] = default;
                    }
                    break;
            }
        }

        private static (short OperIndex, short OperParam) ResolveEnteringDuskyStageCardLocked(CharacterContentState state, int phase)
        {
            int safePhase = Math.Clamp(phase, 0, 2);
            if (state.DuskySelectedCardId > 0)
            {
                short tier = state.DuskySelectedOper >= 0
                    ? state.DuskySelectedOper
                    : ResolveDuskyOperTier(state.DuskySelectedCardId, state.DuskyOperCards);
                return (state.DuskySelectedCardId, ResolveDuskyOperParam(state.DuskySelectedCardId, tier, state.DuskyOperCards));
            }
            if (state.DuskyStageSelectedCards[safePhase].OperIndex > 0)
                return state.DuskyStageSelectedCards[safePhase];
            int fallbackSlot = Math.Clamp((int)state.DuskySelectedOper, 0, state.DuskyOperCards.Length - 1);
            return state.DuskyOperCards[fallbackSlot];
        }

        private async ValueTask<RouteResult> HandleLegionRewardEndAsync(
            WirePacket packet,
            RouteContext context,
            int channelType,
            LegionPartyScope scope,
            CharacterContentState ownState,
            CancellationToken token)
        {
            var req = Client110LegionPreBakalPackets.ReadC2045(packet.Body);
            uint legionType = ResolveLegionType(req.LegionType, channelType, runtime.Catalog);
            var state = scope.AuthoritativeState;
            bool inDungeonNow = IsInManagedDungeon(context, runtime.Catalog, out uint activeDungeonId);

            int resolvedPhase;
            short resolvedCloisterBossIdx = -1;
            lock (state.SyncRoot)
            {
                if (legionType == (uint)Client110LegionType.Ispins)
                {
                    // 110CN 实机在 C39 击杀推进 N2263 phaseIndex 后 10s 才发 C2045，
                    // 客户端携带的 req.PhaseIndex 为推进后的下一阶段（如打完第 3 龙发 phase=3）。
                    // 必须优先按当前/最近激活的真实副本 ID 锁定刚通关的阶段，避免提前把未击杀的下一条龙标为已通关。
                    uint dungeonId = inDungeonNow ? activeDungeonId : state.IspinsActiveDungeonId;
                    resolvedPhase = dungeonId != 0 && runtime.Catalog.Ispins.TryGetDragonByDungeon(dungeonId, out var dragon)
                        ? dragon.DragonIndex
                        : (req.PhaseIndex is >= 0 and < 4 ? req.PhaseIndex : Math.Clamp(state.IspinsPhaseIndex, 0, 3));

                    state.IspinsPhaseRewardUsed[resolvedPhase] = 1;
                    state.IspinsDragonStates[resolvedPhase] = 2;
                    if (state.IspinsDragonStates.All(s => s >= 2))
                    {
                        if (!inDungeonNow)
                            state.ResetIspinsRun();
                        else
                        {
                            state.IspinsState = LegionContentStateFinished;
                            state.IspinsSubState = 0;
                            state.IspinsOperPromptArmed = false;
                            state.IspinsOperSelectDeadlineUnix = 0;
                            state.IspinsOperPromptDeliveredSessions.Clear();
                        }
                    }
                }
                else if (legionType == (uint)Client110LegionType.DimensionCloister)
                {
                    uint dungeonId = inDungeonNow ? activeDungeonId : state.CloisterActiveDungeonId;
                    if (dungeonId != 0 && runtime.Catalog.DimensionCloister.TryGetBossByDungeon(dungeonId, out var boss))
                    {
                        resolvedCloisterBossIdx = (short)boss.BossIndex;
                        resolvedPhase = Math.Clamp(state.CloisterPhaseIndex, 0, 2);
                        for (int i = 0; i < 3; i++)
                        {
                            if (state.CloisterWeeklyBossOrder[i] == boss.BossIndex)
                            {
                                resolvedPhase = i;
                                break;
                            }
                        }
                    }
                    else
                    {
                        resolvedPhase = req.PhaseIndex is >= 0 and < 3 ? req.PhaseIndex : Math.Clamp(state.CloisterPhaseIndex, 0, 2);
                        resolvedCloisterBossIdx = state.CloisterWeeklyBossOrder[resolvedPhase];
                        if (resolvedCloisterBossIdx is < 0 or >= 5)
                            resolvedCloisterBossIdx = (short)resolvedPhase;
                    }

                    state.CloisterPhaseRewardUsed[resolvedPhase] = 1;
                    if (resolvedCloisterBossIdx is >= 0 and < 5)
                        state.CloisterBossStates[resolvedCloisterBossIdx] = 2;
                    if (state.AreAllCloisterBossesCleared())
                    {
                        if (!inDungeonNow)
                            state.ResetCloisterRun();
                        else
                        {
                            state.CloisterState = LegionContentStateFinished;
                            state.CloisterSubState = 0;
                            state.CloisterOperPromptArmed = false;
                            state.CloisterOperSelectDeadlineUnix = 0;
                            state.CloisterOperPromptDeliveredSessions.Clear();
                        }
                    }
                }
                else if (legionType == (uint)Client110LegionType.DuskyIsland)
                {
                    uint dungeonId = inDungeonNow ? activeDungeonId : state.DuskyActiveDungeonId;
                    resolvedPhase = dungeonId != 0 && runtime.Catalog.DuskyIsland.TryGetBossByDungeon(dungeonId, out var boss)
                        ? boss.BossIndex
                        : (req.PhaseIndex is >= 0 and < 3 ? req.PhaseIndex : Math.Clamp(state.DuskyPhaseIndex, 0, 2));

                    state.DuskyPhaseRewardUsed[resolvedPhase] = 1;
                    state.DuskyBossStates[resolvedPhase] = 2;
                    if (state.DuskyBossStates.All(s => s >= 2))
                    {
                        if (!inDungeonNow)
                            state.ResetDuskyRun();
                        else
                        {
                            state.DuskyState = LegionContentStateFinished;
                            state.DuskySubState = 0;
                            state.DuskyOperPromptArmed = false;
                            state.DuskyOperSelectDeadlineUnix = 0;
                            state.DuskyOperPromptDeliveredSessions.Clear();
                        }
                    }
                }
                else
                {
                    resolvedPhase = req.PhaseIndex;
                }
            }

            lock (ownState.SyncRoot)
            {
                if (legionType == (uint)Client110LegionType.Ispins && resolvedPhase is >= 0 and < 4)
                    ownState.IspinsPhaseRewardUsed[resolvedPhase] = 1;
                else if (legionType == (uint)Client110LegionType.DimensionCloister && resolvedPhase is >= 0 and < 3)
                    ownState.CloisterPhaseRewardUsed[resolvedPhase] = 1;
                else if (legionType == (uint)Client110LegionType.DuskyIsland && resolvedPhase is >= 0 and < 3)
                    ownState.DuskyPhaseRewardUsed[resolvedPhase] = 1;
            }

            await SendAckFrameAsync(
                context,
                Client110LegionPreBakalPackets.LegionRewardEndOpcode,
                packet.Sequence,
                Client110LegionPreBakalPackets.WrapClass1AckSuccess(
                    Client110LegionPreBakalPackets.Ack2045(0, legionType, req.PhaseIndex, req.BossId)),
                token);

            await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.LegionEntryCharacInfoNoticeOpcode,
                packet.Sequence, BuildNotice2262(ownState, runtime.Catalog, runtime.StrictGates, state), token);

            if (legionType == (uint)Client110LegionType.Ispins)
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.IspinsInfoNoticeOpcode, packet.Sequence, BuildNotice2263(state, runtime.Catalog), token);
            else if (legionType == (uint)Client110LegionType.DimensionCloister)
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DimensionCloisterInfoNoticeOpcode, packet.Sequence, BuildNotice2322(state, runtime.Catalog), token);
            else if (legionType == (uint)Client110LegionType.DuskyIsland)
                await SendNoticeFrameAsync(context, Client110LegionPreBakalPackets.DuskyIslandInfoNoticeOpcode, packet.Sequence, BuildNotice2468(state, runtime.Catalog), token);

            await FlushPendingRewardsIfReadyAsync(context, packet.Sequence, ownState, runtime, token);
            await context.RecordResultAsync("Client110LegionRewardEnd", $"type=0x{legionType:X}; phase={req.PhaseIndex}; boss={req.BossId}");
            return new("Client110LegionRewardEnded", $"type=0x{legionType:X}; phase={req.PhaseIndex}");
        }

        private static async ValueTask<RouteResult> HandlePhaseReviveAsync(
            WirePacket packet,
            RouteContext context,
            LegionPartyScope scope,
            LocalCharacter character,
            CancellationToken token)
        {
            Client110LegionPreBakalPackets.ReadC2058(packet.Body);
            bool stateCleared = false;
            bool emitReviveNotice = false;
            try
            {
                var effect = await context.Session.SubmitAsync(new LocalPhaseRevivalCommand(character.Id), token);
                // LocalRevivalStatus.Replay 表示角色本来就存活（run.Death == null），绝不能下发 N32 否则客户端会清空自身 Buff。
                stateCleared = effect.Outcome is LocalRevivalOutcome { Result: LocalRevivalStatus.Revived };
                emitReviveNotice = stateCleared;
            }
            catch (NotSupportedException)
            {
                // 轻量协议测试夹具未挂载 LocalRevivalExecutor 时仍安全发 N32。
                emitReviveNotice = true;
            }

            // 仅对确实阵亡并被阶段复活的角色下发 N32；存活角色绝不发 N32，避免客户端重置清空自身 Buff。
            if (emitReviveNotice)
            {
                byte[] n32 = LocalRevivalPackets.State(character.Id, alive: true);
                await SendNoticeFrameAsync(context, 32, packet.Sequence, n32, token);
                BroadcastLifeStateToPartyPeers(scope, context, n32);
            }
            await context.RecordResultAsync("Client110LegionPhaseRevive", $"character={character.Id}; cleared={stateCleared}; sentN32={emitReviveNotice}");
            return new("Client110LegionPhaseRevived", $"cleared={stateCleared}; sentN32={emitReviveNotice}");
        }
    }
}

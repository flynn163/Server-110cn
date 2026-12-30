using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110BakalRaidModule
{
    public sealed partial class Client110BakalRaidCoordinator
    {
        private readonly object _gate = new();
        private readonly object _prepareLock = new();
        private readonly Client110BakalRaidOptions _options;
        private readonly TimeProvider _clock;
        private readonly ILocalItemTemplates? _itemTemplates;
        private readonly Action<IEnumerable<uint>>? _prepareItems;
        private readonly Func<RouteContext, Client110LegionRewardGrant, CancellationToken, ValueTask<bool>>? _rewardGranter;
        private readonly ImmutableArray<Client110BakalDungeonSpec> _dungeons;
        private readonly Dictionary<uint, Client110BakalDungeonSpec> _dungeonsById;
        private readonly Dictionary<uint, Client110BakalDungeonSpec> _dungeonsByLocation;
        private readonly ImmutableArray<uint> _rewardPool;
        private readonly Client110LegionEquipmentRewardPool _equipmentRewards;
        private readonly LocalPartyWorld? _parties;

        private readonly Dictionary<uint, BakalRaidInstance> _raidsByWireId = [];
        private readonly Dictionary<Guid, uint> _sessionToRaidId = [];
        private readonly Dictionary<(string Account, ushort CharacterId), Queue<Client110LegionRewardGrant>> _pendingRewards = [];
        private readonly HashSet<string> _enqueuedDeliveryKeys = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Account, ushort CharacterId), (long Week, byte EntryUsed, byte RewardUsed)> _weeklyUsage = [];
        private ushort _nextRaidIndex = 1;

        private bool EnforceWeeklyQuotas => _options.StrictGates || _options.EnforceWeeklyQuotas;

        private long CurrentBakalWeek() => Client110AdvancedDungeonWeeklyRules.CurrentWeek(_clock.GetUtcNow());

        private async ValueTask<bool> HasBakalWeeklyEntryRemainingAsync(
            string account, ushort characterId, CancellationToken token)
        {
            if (!EnforceWeeklyQuotas || string.IsNullOrWhiteSpace(account) || characterId == 0)
                return true;
            long week = CurrentBakalWeek();
            byte used = 0;
            if (_options.WeeklyStore is { } store)
            {
                try
                {
                    var state = await store.ReadWeeklyAsync(account, token);
                    var persisted = Client110AdvancedDungeonWeeklyRules.ReadUsage(
                        state, week, characterId, Client110AdvancedDungeonWeeklyRules.BakalRaidBucketDungeonId);
                    used = persisted.EntryUsed;
                    lock (_gate)
                    {
                        var key = (account, characterId);
                        if (_weeklyUsage.TryGetValue(key, out var mem) && mem.Week == week)
                        {
                            used = Math.Max(used, mem.EntryUsed);
                            _weeklyUsage[key] = (week, used, Math.Max(persisted.RewardUsed, mem.RewardUsed));
                        }
                        else
                        {
                            _weeklyUsage[key] = (week, persisted.EntryUsed, persisted.RewardUsed);
                        }
                    }
                }
                catch
                {
                    lock (_gate)
                    {
                        if (_weeklyUsage.TryGetValue((account, characterId), out var mem) && mem.Week == week)
                            used = mem.EntryUsed;
                    }
                }
            }
            else
            {
                lock (_gate)
                {
                    if (_weeklyUsage.TryGetValue((account, characterId), out var mem) && mem.Week == week)
                        used = mem.EntryUsed;
                }
            }

            Client110AdvancedDungeonWeeklyRules.TryGetSpec(
                Client110AdvancedDungeonWeeklyRules.BakalRaidBucketDungeonId, out var spec);
            byte limit = spec.WeeklyEntryMax > 0 ? spec.WeeklyEntryMax : (byte)3;
            return used < limit;
        }

        private async ValueTask RecordBakalWeeklyEntriesAsync(
            IReadOnlyList<(string Account, ushort CharacterId)> members, CancellationToken token)
        {
            if (!EnforceWeeklyQuotas || members.Count == 0)
                return;
            long week = CurrentBakalWeek();
            Client110AdvancedDungeonWeeklyRules.TryGetSpec(
                Client110AdvancedDungeonWeeklyRules.BakalRaidBucketDungeonId, out var spec);
            byte limit = spec.WeeklyEntryMax > 0 ? spec.WeeklyEntryMax : (byte)3;
            foreach (var (account, charId) in members)
            {
                if (string.IsNullOrWhiteSpace(account) || charId == 0)
                    continue;
                lock (_gate)
                {
                    var key = (account, charId);
                    var cur = _weeklyUsage.TryGetValue(key, out var mem) && mem.Week == week
                        ? mem
                        : (Week: week, EntryUsed: (byte)0, RewardUsed: (byte)0);
                    byte nextEntry = cur.EntryUsed < limit ? (byte)(cur.EntryUsed + 1) : limit;
                    _weeklyUsage[key] = (week, nextEntry, cur.RewardUsed);
                }
                if (_options.WeeklyStore is { } store)
                {
                    try
                    {
                        await store.MutateWeeklyAsync(
                            account,
                            prev => Client110AdvancedDungeonWeeklyRules.RecordEntry(
                                prev, week, charId, Client110AdvancedDungeonWeeklyRules.BakalRaidBucketDungeonId),
                            token);
                    }
                    catch
                    {
                        // 持久化写入异常不阻断当前帧流程
                    }
                }
            }
        }

        private bool TryConsumeBakalWeeklyRewardLocked(string account, ushort characterId)
        {
            if (!EnforceWeeklyQuotas || string.IsNullOrWhiteSpace(account) || characterId == 0)
                return true;
            long week = CurrentBakalWeek();
            Client110AdvancedDungeonWeeklyRules.TryGetSpec(
                Client110AdvancedDungeonWeeklyRules.BakalRaidBucketDungeonId, out var spec);
            byte rewardLimit = spec.WeeklyRewardMax > 0 ? spec.WeeklyRewardMax : (byte)1;
            var key = (account, characterId);
            var cur = _weeklyUsage.TryGetValue(key, out var mem) && mem.Week == week
                ? mem
                : (Week: week, EntryUsed: (byte)0, RewardUsed: (byte)0);
            if (cur.RewardUsed >= rewardLimit)
                return false;
            byte nextReward = (byte)(cur.RewardUsed + 1);
            byte nextEntry = Math.Max(cur.EntryUsed, nextReward);
            _weeklyUsage[key] = (week, nextEntry, nextReward);
            if (_options.WeeklyStore is { } store)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await store.MutateWeeklyAsync(
                            account,
                            prev => Client110AdvancedDungeonWeeklyRules.RecordClearReward(
                                prev, week, characterId, Client110AdvancedDungeonWeeklyRules.BakalRaidBucketDungeonId),
                            CancellationToken.None);
                    }
                    catch
                    {
                        // 忽略后台持久化瞬时异常
                    }
                });
            }
            return true;
        }

        public Client110BakalRaidCoordinator(
            Client110BakalRaidOptions? options = null,
            ILocalItemTemplates? itemTemplates = null,
            Action<IEnumerable<uint>>? prepareItems = null,
            Func<RouteContext, Client110LegionRewardGrant, CancellationToken, ValueTask<bool>>? rewardGranter = null,
            LocalPartyWorld? parties = null)
        {
            _options = options ?? new Client110BakalRaidOptions();
            _clock = _options.Clock ?? TimeProvider.System;
            _itemTemplates = itemTemplates ?? _options.ItemTemplates;
            _prepareItems = prepareItems ?? _options.PrepareItems;
            _rewardGranter = rewardGranter ?? _options.RewardGranter;
            _parties = parties;
            _dungeons = (_options.CustomDungeons is { Count: > 0 } custom ? custom : DefaultDungeons).ToImmutableArray();
            _dungeonsById = _dungeons.ToDictionary(d => d.DungeonId);
            _dungeonsByLocation = _dungeons.GroupBy(d => d.MapLocationId).ToDictionary(g => g.Key, g => g.First());
            _rewardPool = (_options.CustomRewardPool is { Count: > 0 } customPool ? customPool : DefaultRewardPool).ToImmutableArray();
            _equipmentRewards = _options.EquipmentRewards ?? Client110LegionEquipmentRewardPool.Default;
        }

        public Client110BakalRaidOptions Options => _options;
        public IReadOnlyList<Client110BakalDungeonSpec> Dungeons => _dungeons;
        public IReadOnlyList<uint> RewardPool => _rewardPool;

        public bool IsRaid8LobbyChannel(int channelId)
            => channelId == _options.ChannelId || channelId == LocalChannelCatalog.PreBakalId;

        public bool IsBakalContext(RouteContext context, byte? requestedRaidType, bool includePreBakalLobby = false)
        {
            if (requestedRaidType == Client110BakalRaidPackets.RaidType)
                return true;
            if (context.ChannelId == _options.ChannelId)
                return true;
            if (includePreBakalLobby && context.ChannelId == LocalChannelCatalog.PreBakalId)
                return true;

            lock (_gate)
            {
                if (_sessionToRaidId.ContainsKey(context.Session.Id))
                    return true;
            }

            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account?.Selected is { } character && character.Town == _options.TownId)
                return true;

            var channel = context.Session.Snapshot.Get<LocalChannelState>();
            if (channel?.Position is { } point && point.Town == _options.TownId)
                return true;

            return false;
        }

        // ---------------------------------------------------------------------
        // 1. 等待区：建团(C656) / 改团(C662) / 分队(C661) / 搜索(C825) / 刷新(C2120) / 退团(C657)
        // ---------------------------------------------------------------------

        private uint DetachFromClearedRaidLocked(Guid sessionId)
        {
            if (_sessionToRaidId.TryGetValue(sessionId, out uint existingWireId)
                && _raidsByWireId.TryGetValue(existingWireId, out var existingRaid)
                && existingRaid.StateRaw == RaidStateCleared)
            {
                byte oldPartyIdx = existingRaid.FindMember(sessionId)?.PartyIndex ?? 0;
                existingRaid.Members.RemoveAll(m => m.SessionId == sessionId);
                _sessionToRaidId.Remove(sessionId);
                if (existingRaid.Members.Count == 0)
                {
                    existingRaid.StopWaveLoop();
                    _raidsByWireId.Remove(existingWireId);
                }
                else if (oldPartyIdx is >= 1 and <= 3)
                {
                    existingRaid.ReindexPartySlots(oldPartyIdx);
                }

                if (existingRaid.CardCompletion is not null && existingRaid.Members.Count > 0)
                    return existingWireId;
            }
            return 0;
        }

        public async ValueTask<RouteResult> HandleCreateAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadCreate110(packet.Body);
            if (TryGetSelectedCharacter(context) is not { } character)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.AckRejected(1), token);
                return new("BakalRaidCreateRejected", "No selected character");
            }

            if (req.RaidType != Client110BakalRaidPackets.RaidType)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.AckRejected(2), token);
                return new("BakalRaidCreateRejected", $"Unexpected raidType={req.RaidType}");
            }

            if (_options.StrictGates && !PassesStrictEntryGate(character, context))
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.AckRejected(3), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement("巴卡尔攻坚战需要达到 110 级并位于巴卡尔等待区。"), token);
                return new("BakalRaidCreateRejected", "Strict gate check failed");
            }

            string leaderAccount = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Account
                ?? LocalAccountSnapshot.LocalAccount;
            if (!await HasBakalWeeklyEntryRemainingAsync(leaderAccount, character.Id, token))
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.AckRejected(3), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement($"{character.Name} 本周的巴卡尔攻坚战入场次数已用尽。"), token);
                return new("BakalRaidCreateRejected", "Weekly entry limit exhausted");
            }

            uint wireRaidId;
            uint departedCompletionRaidId;
            byte[] n578Created;
            byte[] n577List;
            byte[] n585Costs;
            List<RouteContext> channelPeers;

            lock (_gate)
            {
                departedCompletionRaidId = DetachFromClearedRaidLocked(context.Session.Id);

                if (_sessionToRaidId.ContainsKey(context.Session.Id))
                {
                    // 已在团内时先拒绝重复建团
                    wireRaidId = 0;
                    n578Created = [];
                    n577List = [];
                    n585Costs = [];
                    channelPeers = [];
                }
                else
                {
                    ushort index = _nextRaidIndex++;
                    if (_nextRaidIndex == 0) _nextRaidIndex = 1;
                    byte ch = SafeChannelByte(context.ChannelId);
                    byte serverGroup = context.Client110Bridge
                        ? (byte)Client110ChannelDirectoryPackets.DefaultServerGroup
                        : (byte)0;
                    wireRaidId = LocalRaidPackets.ComposeId(index, ch, serverGroup);

                    bool isHard = req.IsBakalHard;
                    byte[] title = req.TitleBytes.Length > 0
                        ? req.TitleBytes
                        : LocalEntryPackets.EncodeCharacterName(isHard ? "巴卡尔困难攻坚队" : "巴卡尔普通攻坚队");

                    string accountName = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Account
                        ?? LocalAccountSnapshot.LocalAccount;
                    // 严格对齐 100 级团本逻辑：建团后团长处于待编队区 (PartyIndex=0)，由编队界面分配红/黄/绿小队，开团后才组成游戏内小队。
                    var leader = new BakalMemberRecord(
                        context.Session.Id,
                        accountName,
                        character.Id,
                        character.Name,
                        LocalEntryPackets.EncodeCharacterName(character.Name),
                        checked((sbyte)character.Job),
                        character.Gameplay.Progression.GrowType,
                        character.Level,
                        partyIndex: 0,
                        partySlot: 0,
                        serverGroup: serverGroup);

                    var raid = new BakalRaidInstance(
                        wireRaidId,
                        title,
                        isHard,
                        req.SingleRaw,
                        req.RecruitRolesRaw == 0 ? (byte)7 : req.RecruitRolesRaw,
                        leader,
                        _dungeons,
                        _clock.GetUtcNow().ToUnixTimeSeconds(),
                        _options.MonsterBuffCatalog);

                    _raidsByWireId[wireRaidId] = raid;
                    _sessionToRaidId[context.Session.Id] = wireRaidId;

                    var meta = BuildMetadata110(raid);
                    var members = BuildMembers110(raid);
                    n578Created = Client110BakalRaidPackets.RaidChanged110Created(meta, members);
                    n577List = Client110BakalRaidPackets.RaidList110(BuildAllListRowsLocked());
                    n585Costs = BuildCostNoticeBodyLocked(raid, context);
                    channelPeers = CollectOtherBakalChannelPeers(context);
                }
            }

            await TryOpenAuctionAfterCardsAsync(departedCompletionRaidId, context, token);
            if (wireRaidId == 0)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.AckRejected(4), token);
                return new("BakalRaidCreateRejected", "Session already in a Bakal raid");
            }

            // 严格遵循原生下发顺序：N578(Created) -> ACK656 -> N577(List) -> N585(Costs)；招募期不提前下发 N9 小队。
            await SendNoticeAsync(context, Client110BakalRaidPackets.RaidChangedNoticeOpcode, packet.Sequence, n578Created, token);
            await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack656CreateAccepted(wireRaidId), token);
            await SendNoticeAsync(context, Client110BakalRaidPackets.RaidListNoticeOpcode, packet.Sequence, n577List, token);
            await SendNoticeAsync(context, Client110BakalRaidPackets.CostInfoNoticeOpcode, packet.Sequence, n585Costs, token);

            BroadcastNoticeToPeers(channelPeers, Client110BakalRaidPackets.RaidListNoticeOpcode, n577List);
            await context.RecordResultAsync("Client110BakalRaidCreated",
                JsonSerializer.Serialize(new { WireRaidId = wireRaidId, IsHard = req.IsBakalHard, LeaderUid = character.Id }));
            return new("Client110BakalRaidCreated", $"raidId={wireRaidId}; hard={req.IsBakalHard}");
        }

        // ---------------------------------------------------------------------
        // 1.1 申请/邀请入团(C10 kind=10) / 同意与拒绝(C11 kind=10) / 开团自动组队(C12, C11 kind=0, C13) / 查询目标团(C883) / C2 P2P 联动
        // ---------------------------------------------------------------------

        public async ValueTask<RouteResult> HandleRecruitApplyAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = LocalRaidRecruitPackets.ReadApply110(packet.Body);
            if (TryGetSelectedCharacter(context) is not { } caller)
            {
                await SendAckAsync(context, packet, LocalRaidRecruitPackets.ApplyRejected(1), token);
                return new("Client110BakalApplyRejected", "No selected character");
            }

            if (_options.StrictGates && !PassesStrictEntryGate(caller, context))
            {
                await SendAckAsync(context, packet, LocalRaidRecruitPackets.ApplyRejected(2), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement("巴卡尔攻坚战需要达到 110 级并位于巴卡尔等待区。"), token);
                return new("Client110BakalApplyRejected", "Strict gate check failed");
            }

            // 对齐 100 级 LocalRaidRecruiting.Apply：发送者已是团长时转为“邀请无团玩家入团”，否则为“无团玩家申请入团”。
            bool isInvite = false;
            Guid recipientSessionId = Guid.Empty;
            ushort pendingKeyUid = 0;
            uint targetWireRaidId = 0;
            string? rejectReason = null;

            RouteContext? inviteePeer = null;
            LocalCharacter? inviteeChar = null;
            bool callerInRaid;
            uint callerCompletionRaidId;
            uint inviteeCompletionRaidId = 0;
            lock (_gate)
            {
                callerCompletionRaidId = DetachFromClearedRaidLocked(context.Session.Id);
                callerInRaid = _sessionToRaidId.ContainsKey(context.Session.Id);
            }

            if (callerInRaid)
            {
                isInvite = true;
                if (req.TargetLeaderUid == 0 || req.TargetLeaderUid == caller.Id)
                {
                    rejectReason = "Cannot invite self or invalid target UID";
                }
                else
                {
                    var matches = (context.OnlinePeers?.Invoke() ?? [])
                        .Where(p => p.Session != context.Session
                            && p.ChannelId == context.ChannelId
                            && p.Session.Snapshot.Active
                            && p.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id == req.TargetLeaderUid)
                        .Take(2)
                        .ToArray();
                    if (matches.Length != 1 || TryGetSelectedCharacter(matches[0]) is not { } foundChar)
                    {
                        rejectReason = $"Invited target uid={req.TargetLeaderUid} is not uniquely online in this channel";
                    }
                    else if (_options.StrictGates && !PassesStrictEntryGate(foundChar, matches[0]))
                    {
                        rejectReason = "Invited target does not meet Bakal strict entry gate";
                    }
                    else
                    {
                        inviteePeer = matches[0];
                        inviteeChar = foundChar;
                    }
                }
            }

            lock (_gate)
            {
                if (inviteePeer is not null)
                    inviteeCompletionRaidId = DetachFromClearedRaidLocked(inviteePeer.Session.Id);
                if (rejectReason is null && isInvite)
                {
                    if (!TryFindSessionRaidLocked(context.Session.Id, out var raid)
                        || raid.LeaderSessionId != context.Session.Id
                        || raid.StateRaw != RaidStateRecruiting)
                    {
                        rejectReason = "Only the current recruiting Bakal raid leader may invite";
                    }
                    else if (raid.Members.Count >= MaxRaidMembers)
                    {
                        rejectReason = "Target Bakal raid is full";
                    }
                    else if (inviteePeer is null || inviteeChar is null || _sessionToRaidId.ContainsKey(inviteePeer.Session.Id))
                    {
                        rejectReason = "Invited player already belongs to a Bakal raid";
                    }
                    else
                    {
                        byte serverGroup = inviteePeer.Client110Bridge
                            ? (byte)Client110ChannelDirectoryPackets.DefaultServerGroup
                            : (byte)0;
                        string accountName = inviteePeer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Account
                            ?? LocalAccountSnapshot.LocalAccount;
                        raid.PendingApplicants[inviteeChar.Id] = new BakalPendingApplicant(
                            inviteePeer.Session.Id,
                            accountName,
                            inviteeChar.Id,
                            inviteeChar.Name,
                            LocalEntryPackets.EncodeCharacterName(inviteeChar.Name),
                            checked((sbyte)inviteeChar.Job),
                            inviteeChar.Gameplay.Progression.GrowType,
                            inviteeChar.Level,
                            serverGroup,
                            IsInvite: true);
                        recipientSessionId = inviteePeer.Session.Id;
                        pendingKeyUid = inviteeChar.Id;
                        targetWireRaidId = raid.WireRaidId;
                    }
                }
                else if (rejectReason is null)
                {
                    if (_sessionToRaidId.ContainsKey(context.Session.Id))
                    {
                        rejectReason = "Applicant already in a Bakal raid";
                    }
                    else
                    {
                        var raid = _raidsByWireId.Values.FirstOrDefault(r =>
                            r.StateRaw == RaidStateRecruiting
                            && r.FindMember(r.LeaderSessionId)?.CharacterId == req.TargetLeaderUid);
                        if (raid is null)
                        {
                            rejectReason = $"Target leader uid={req.TargetLeaderUid} has no recruiting Bakal raid";
                        }
                        else if (raid.Members.Count >= MaxRaidMembers)
                        {
                            rejectReason = "Target Bakal raid is full";
                        }
                        else
                        {
                            byte serverGroup = context.Client110Bridge
                                ? (byte)Client110ChannelDirectoryPackets.DefaultServerGroup
                                : (byte)0;
                            string accountName = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Account
                                ?? LocalAccountSnapshot.LocalAccount;
                            raid.PendingApplicants[caller.Id] = new BakalPendingApplicant(
                                context.Session.Id,
                                accountName,
                                caller.Id,
                                caller.Name,
                                LocalEntryPackets.EncodeCharacterName(caller.Name),
                                checked((sbyte)caller.Job),
                                caller.Gameplay.Progression.GrowType,
                                caller.Level,
                                serverGroup,
                                IsInvite: false)
                            {
                                RecruitmentIdentity = LocalPartyModule.CaptureScope(context.Session, context.ChannelId)
                            };
                            recipientSessionId = raid.LeaderSessionId;
                            pendingKeyUid = caller.Id;
                            targetWireRaidId = raid.WireRaidId;
                        }
                    }
                }
            }

            await TryOpenAuctionAfterCardsAsync(callerCompletionRaidId, context, token);
            await TryOpenAuctionAfterCardsAsync(inviteeCompletionRaidId, context, token);

            if (rejectReason is not null)
            {
                await SendAckAsync(context, packet, LocalRaidRecruitPackets.ApplyRejected(0), token);
                return new("Client110BakalApplyRejected", rejectReason);
            }

            var recipientPeer = isInvite ? inviteePeer : context.OnlinePeer(recipientSessionId);
            if (recipientPeer is null || !recipientPeer.Session.Snapshot.Active || recipientPeer.TrySendBatch is not { } enqueue)
            {
                lock (_gate)
                {
                    if (_raidsByWireId.TryGetValue(targetWireRaidId, out var r))
                        r.PendingApplicants.Remove(pendingKeyUid);
                }
                await SendAckAsync(context, packet, LocalRaidRecruitPackets.ApplyRejected(0), token);
                return new("Client110BakalApplyRejected", isInvite ? "Invited target is offline" : "Target raid leader is offline");
            }

            byte channelByte = SafeChannelByte(recipientPeer.ChannelId);
            var sourceView = LocalEntryModule.View(caller);
            var actorFrames = BuildRecruitActorFrames(recipientPeer, context, caller, channelByte);
            uint fame32 = req.AuxiliaryRaw32 != 0
                ? req.AuxiliaryRaw32
                : LocalActorProjection.ResolveClient110Fame(
                    context.Session.Snapshot.Get<LocalAccountSnapshot>(),
                    caller,
                    context.Session.Snapshot.Get<LocalAssetsSnapshot>());
            var notifyView = new LocalRaidRecruitNotificationView(
                caller.Id,
                LocalRaidRecruitPackets.RecruitKindRaw,
                req.SummaryRaw,
                req.AuxiliaryRaw,
                sourceView.Stats[84],
                0,
                OzmaTail: null,
                AuxiliaryRawC32: fame32);
            byte[] n7Body = recipientPeer.Client110Bridge
                ? LocalRaidRecruitPackets.Requested110(channelByte, notifyView)
                : LocalRaidRecruitPackets.Requested(67, notifyView);
            byte[] n7Frame = EncodeNotice(LocalRaidRecruitPackets.RequestedOpcode, 0, n7Body);

            var outbound = new List<byte[]>(actorFrames.Count + 1);
            outbound.AddRange(actorFrames);
            outbound.Add(n7Frame);
            enqueue(outbound, () => recipientPeer.Session.Snapshot.Active);
            await SendAckAsync(context, packet, LocalRaidRecruitPackets.ApplyAccepted(), token);
            return new(isInvite ? "Client110BakalInvited" : "Client110BakalApplied",
                $"raidId={targetWireRaidId}; caller={caller.Id}; target={req.TargetLeaderUid}");
        }

        private static List<byte[]> BuildRecruitActorFrames(
            RouteContext recipient,
            RouteContext source,
            LocalCharacter sourceCharacter,
            byte channelByte,
            bool includePeerMode1 = false)
        {
            var projected = sourceCharacter;
            if (source.Session.Snapshot.Get<LocalChannelState>() is { Position: { } lobbyPos })
            {
                projected = sourceCharacter with
                {
                    Town = lobbyPos.Town,
                    Area = lobbyPos.Area,
                    X = lobbyPos.X,
                    Y = lobbyPos.Y,
                    Direction = lobbyPos.Direction
                };
            }

            var view = LocalEntryModule.View(projected);
            if (recipient.Client110Bridge)
            {
                // 严格遵守 110CN 协议铁律（party_roster_p2p_publish_and_battle_n9_prohibition）：
                // 城镇/招募/营地安全态严禁附发 PeerMode1，仅在进图 N27 之前由进图引擎显式发送 PeerMode1。
                if (!includePeerMode1)
                {
                    return
                    [
                        EncodeNotice(
                            LocalEntryPackets.RosterOpcode,
                            0,
                            LocalActorProjection.Client110Mode0(recipient, source.Session.Snapshot, view))
                    ];
                }
                return
                [
                    EncodeNotice(
                        LocalEntryPackets.RosterOpcode,
                        0,
                        LocalActorProjection.Client110Mode0(recipient, source.Session.Snapshot, view)),
                    EncodeNotice(
                        LocalEntryPackets.RosterOpcode,
                        0,
                        LocalActorProjection.Client110PeerMode1(recipient, source.Session.Snapshot, source.Session.Id, view))
                ];
            }

            var legacyView = view with
            {
                ServerGroup = 0,
                Channel = channelByte
            };
            return [EncodeNotice(LocalEntryPackets.RosterOpcode, 0, LocalEntryPackets.Mode0(legacyView))];
        }

        private void ClearPendingEntriesForSessionLocked(Guid sessionId)
        {
            foreach (var raid in _raidsByWireId.Values)
            {
                List<ushort>? keysToRemove = null;
                foreach (var kv in raid.PendingApplicants)
                {
                    if (kv.Value.SessionId == sessionId)
                        (keysToRemove ??= []).Add(kv.Key);
                }
                if (keysToRemove is not null)
                {
                    for (int i = 0; i < keysToRemove.Count; i++)
                        raid.PendingApplicants.Remove(keysToRemove[i]);
                }
            }
        }

        public async ValueTask<RouteResult> HandleRecruitReplyAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = LocalRaidRecruitPackets.ReadReply110(packet.Body);
            if (TryGetSelectedCharacter(context) is not { } caller)
            {
                await SendAckAsync(context, packet, LocalRaidRecruitPackets.ReplyRejected(0), token);
                return new("Client110BakalApproveRejected", "No selected character");
            }

            BakalPendingApplicant? joined = null;
            bool callerWasLeader = false;
            bool declined = false;
            Guid declinedNotifySessionId = Guid.Empty;
            byte[]? n578CreatedForNew = null;
            byte[]? n578Members = null;
            byte[]? n577List = null;
            byte[]? n585Costs = null;
            List<Guid> existingMembers = [];
            List<RouteContext> channelPeers = [];
            string? rejectReason = null;

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var ownRaid))
                {
                    callerWasLeader = true;
                    if (ownRaid.LeaderSessionId != context.Session.Id)
                    {
                        rejectReason = "Only the Bakal raid leader may approve applicants";
                    }
                    else if (ownRaid.StateRaw != RaidStateRecruiting)
                    {
                        rejectReason = "Bakal raid is no longer recruiting";
                    }
                    else if (!ownRaid.PendingApplicants.TryGetValue(req.TargetUid, out var candidate) || candidate.IsInvite)
                    {
                        rejectReason = $"No pending Bakal applicant uid={req.TargetUid}";
                    }
                    else if (!req.Accepted)
                    {
                        ownRaid.PendingApplicants.Remove(req.TargetUid);
                        declined = true;
                        declinedNotifySessionId = candidate.SessionId;
                    }
                    else if (_sessionToRaidId.ContainsKey(candidate.SessionId))
                    {
                        ownRaid.PendingApplicants.Remove(req.TargetUid);
                        rejectReason = "Applicant already joined another raid";
                    }
                    else if (context.OnlinePeer(candidate.SessionId) is not { } applicantPeer || !applicantPeer.Session.Snapshot.Active)
                    {
                        ownRaid.PendingApplicants.Remove(req.TargetUid);
                        rejectReason = "Applicant is no longer online";
                    }
                    else if (ownRaid.Members.Count >= MaxRaidMembers)
                    {
                        rejectReason = "Bakal raid is full (12 members max)";
                    }
                    else
                    {
                        ownRaid.PendingApplicants.Remove(req.TargetUid);
                        existingMembers = ownRaid.Members.Select(m => m.SessionId).ToList();

                        // 严格对齐 100 级逻辑：新成员入团后处于待编队区 (PartyIndex=0)，不提前发 N9 小队。
                        var record = new BakalMemberRecord(
                            candidate.SessionId,
                            candidate.Account,
                            candidate.CharacterId,
                            candidate.Name,
                            candidate.NameBytes,
                            candidate.Job,
                            candidate.GrowType,
                            candidate.Level,
                            partyIndex: 0,
                            partySlot: 0,
                            candidate.ServerGroup);
                        ownRaid.Members.Add(record);
                        _sessionToRaidId[candidate.SessionId] = ownRaid.WireRaidId;
                        ClearPendingEntriesForSessionLocked(candidate.SessionId);
                        joined = candidate;

                        var meta = BuildMetadata110(ownRaid);
                        var members = BuildMembers110(ownRaid);
                        n578CreatedForNew = Client110BakalRaidPackets.RaidChanged110Created(meta, members);
                        n578Members = Client110BakalRaidPackets.RaidChanged110Members(ownRaid.WireRaidId, members);
                        n577List = Client110BakalRaidPackets.RaidList110(BuildAllListRowsLocked());
                        n585Costs = BuildCostNoticeBodyLocked(ownRaid, context);
                        channelPeers = CollectOtherBakalChannelPeers(context);
                    }
                }
                else
                {
                    // 被邀请人回应团长的邀请 (IsInvite == true)
                    var targetRaid = _raidsByWireId.Values.FirstOrDefault(r =>
                        r.StateRaw == RaidStateRecruiting
                        && r.FindMember(r.LeaderSessionId)?.CharacterId == req.TargetUid
                        && r.PendingApplicants.TryGetValue(caller.Id, out var pending)
                        && pending.IsInvite
                        && pending.SessionId == context.Session.Id);

                    if (targetRaid is null || !targetRaid.PendingApplicants.TryGetValue(caller.Id, out var invite))
                    {
                        rejectReason = $"No pending Bakal invitation from leader uid={req.TargetUid}";
                    }
                    else if (!req.Accepted)
                    {
                        targetRaid.PendingApplicants.Remove(caller.Id);
                        declined = true;
                        declinedNotifySessionId = targetRaid.LeaderSessionId;
                    }
                    else if (targetRaid.Members.Count >= MaxRaidMembers)
                    {
                        targetRaid.PendingApplicants.Remove(caller.Id);
                        rejectReason = "Bakal raid is full (12 members max)";
                    }
                    else
                    {
                        targetRaid.PendingApplicants.Remove(caller.Id);
                        existingMembers = targetRaid.Members.Select(m => m.SessionId).ToList();

                        var record = new BakalMemberRecord(
                            invite.SessionId,
                            invite.Account,
                            invite.CharacterId,
                            invite.Name,
                            invite.NameBytes,
                            invite.Job,
                            invite.GrowType,
                            invite.Level,
                            partyIndex: 0,
                            partySlot: 0,
                            invite.ServerGroup);
                        targetRaid.Members.Add(record);
                        _sessionToRaidId[invite.SessionId] = targetRaid.WireRaidId;
                        ClearPendingEntriesForSessionLocked(invite.SessionId);
                        joined = invite;

                        var meta = BuildMetadata110(targetRaid);
                        var members = BuildMembers110(targetRaid);
                        n578CreatedForNew = Client110BakalRaidPackets.RaidChanged110Created(meta, members);
                        n578Members = Client110BakalRaidPackets.RaidChanged110Members(targetRaid.WireRaidId, members);
                        n577List = Client110BakalRaidPackets.RaidList110(BuildAllListRowsLocked());
                        n585Costs = BuildCostNoticeBodyLocked(targetRaid, context);
                        channelPeers = CollectOtherBakalChannelPeers(context);
                    }
                }
            }

            if (declined)
            {
                await SendAckAsync(context, packet, LocalRaidRecruitPackets.ReplyAccepted(req.TargetUid), token);
                if (context.OnlinePeer(declinedNotifySessionId) is { TrySendBatch: { } enqueueDecline } peer && peer.Session.Snapshot.Active)
                {
                    enqueueDecline(
                        [EncodeNotice(8, 0, LocalRaidRecruitPackets.Declined(caller.Id, 0))],
                        () => peer.Session.Snapshot.Active);
                }
                return new(callerWasLeader ? "Client110BakalApplicantDeclined" : "Client110BakalInviteDeclined",
                    $"target={req.TargetUid}");
            }

            if (rejectReason is not null || joined is null || n578CreatedForNew is null || n578Members is null || n577List is null || n585Costs is null)
            {
                await SendAckAsync(context, packet, LocalRaidRecruitPackets.ReplyRejected(0), token);
                return new("Client110BakalApproveRejected", rejectReason);
            }

            await SendAckAsync(context, packet, LocalRaidRecruitPackets.ReplyAccepted(req.TargetUid), token);

            if (callerWasLeader)
            {
                var newPeer = context.OnlinePeer(joined.SessionId);
                var newPeerChar = newPeer is not null && newPeer.Session.Snapshot.Active ? TryGetSelectedCharacter(newPeer) : null;

                if (newPeer is not null && newPeerChar is not null)
                {
                    foreach (var frame in BuildRecruitActorFrames(context, newPeer, newPeerChar, SafeChannelByte(context.ChannelId)))
                        await context.SendAsync(frame, token);
                }
                await SendNoticeAsync(context, Client110BakalRaidPackets.RaidChangedNoticeOpcode, packet.Sequence, n578Members, token);
                await SendNoticeAsync(context, Client110BakalRaidPackets.CostInfoNoticeOpcode, packet.Sequence, n585Costs, token);
                await SendNoticeAsync(context, Client110BakalRaidPackets.RaidListNoticeOpcode, packet.Sequence, n577List, token);

                // 新入团成员收到原团员投影 + 完整团元数据 + 费用表 + 频道列表
                if (newPeer is { TrySendBatch: { } enqueueNew } && newPeer.Session.Snapshot.Active)
                {
                    byte newChannelByte = SafeChannelByte(newPeer.ChannelId);
                    var framesForNew = new List<byte[]>(existingMembers.Count * 2 + 3);
                    for (int i = 0; i < existingMembers.Count; i++)
                    {
                        var existingPeer = existingMembers[i] == context.Session.Id ? context : context.OnlinePeer(existingMembers[i]);
                        if (existingPeer is not null && existingPeer.Session.Snapshot.Active && TryGetSelectedCharacter(existingPeer) is { } existingChar)
                            framesForNew.AddRange(BuildRecruitActorFrames(newPeer, existingPeer, existingChar, newChannelByte));
                    }
                    framesForNew.Add(EncodeNotice(Client110BakalRaidPackets.RaidChangedNoticeOpcode, 0, n578CreatedForNew));
                    framesForNew.Add(EncodeNotice(Client110BakalRaidPackets.CostInfoNoticeOpcode, 0, n585Costs));
                    framesForNew.Add(EncodeNotice(Client110BakalRaidPackets.RaidListNoticeOpcode, 0, n577List));
                    enqueueNew(framesForNew, () => newPeer.Session.Snapshot.Active);
                }

                // 其余老团员收到新团员投影 + 成员变更 + 最新全团门票表
                for (int i = 0; i < existingMembers.Count; i++)
                {
                    Guid sid = existingMembers[i];
                    if (sid == context.Session.Id)
                        continue;
                    var existingPeer = context.OnlinePeer(sid);
                    if (existingPeer?.TrySendBatch is not { } enqueueExisting || !existingPeer.Session.Snapshot.Active)
                        continue;
                    var framesForExisting = new List<byte[]>(4);
                    if (newPeer is not null && newPeerChar is not null)
                        framesForExisting.AddRange(BuildRecruitActorFrames(existingPeer, newPeer, newPeerChar, SafeChannelByte(existingPeer.ChannelId)));
                    framesForExisting.Add(EncodeNotice(Client110BakalRaidPackets.RaidChangedNoticeOpcode, 0, n578Members));
                    framesForExisting.Add(EncodeNotice(Client110BakalRaidPackets.CostInfoNoticeOpcode, 0, n585Costs));
                    enqueueExisting(framesForExisting, () => existingPeer.Session.Snapshot.Active);
                }

                channelPeers.RemoveAll(p => p.Session.Id == joined.SessionId);
            }
            else
            {
                // 被邀请人自己接受入团：先收原团员投影，再收完整团元数据 + 费用表 + 列表
                byte selfChannelByte = SafeChannelByte(context.ChannelId);
                for (int i = 0; i < existingMembers.Count; i++)
                {
                    var existingPeer = context.OnlinePeer(existingMembers[i]);
                    if (existingPeer is not null && existingPeer.Session.Snapshot.Active && TryGetSelectedCharacter(existingPeer) is { } existingChar)
                    {
                        foreach (var frame in BuildRecruitActorFrames(context, existingPeer, existingChar, selfChannelByte))
                            await context.SendAsync(frame, token);
                    }
                }
                await SendNoticeAsync(context, Client110BakalRaidPackets.RaidChangedNoticeOpcode, packet.Sequence, n578CreatedForNew, token);
                await SendNoticeAsync(context, Client110BakalRaidPackets.CostInfoNoticeOpcode, packet.Sequence, n585Costs, token);
                await SendNoticeAsync(context, Client110BakalRaidPackets.RaidListNoticeOpcode, packet.Sequence, n577List, token);

                // 原团员（含团长）收新团员投影 + 成员变更 + 最新全团门票表 + 列表刷新
                for (int i = 0; i < existingMembers.Count; i++)
                {
                    Guid sid = existingMembers[i];
                    if (sid == context.Session.Id)
                        continue;
                    var existingPeer = context.OnlinePeer(sid);
                    if (existingPeer?.TrySendBatch is not { } enqueueExisting || !existingPeer.Session.Snapshot.Active)
                        continue;
                    var framesForExisting = new List<byte[]>(5);
                    framesForExisting.AddRange(BuildRecruitActorFrames(existingPeer, context, caller, SafeChannelByte(existingPeer.ChannelId)));
                    framesForExisting.Add(EncodeNotice(Client110BakalRaidPackets.RaidChangedNoticeOpcode, 0, n578Members));
                    framesForExisting.Add(EncodeNotice(Client110BakalRaidPackets.CostInfoNoticeOpcode, 0, n585Costs));
                    framesForExisting.Add(EncodeNotice(Client110BakalRaidPackets.RaidListNoticeOpcode, 0, n577List));
                    enqueueExisting(framesForExisting, () => existingPeer.Session.Snapshot.Active);
                }

                channelPeers.RemoveAll(p => existingMembers.Contains(p.Session.Id));
            }

            BroadcastNoticeToPeers(channelPeers, Client110BakalRaidPackets.RaidListNoticeOpcode, n577List);
            return new(callerWasLeader ? "Client110BakalApproved" : "Client110BakalInviteAccepted",
                $"member={joined.CharacterId}; party=0");
        }

        /// <summary>承接巴卡尔开团下发 N581 后 1 人分队客户端自动发出的 C12，幂等确认并保持分队投影。</summary>
        public async ValueTask<RouteResult> HandleAutoPartyCreateAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            _ = context.Client110Bridge
                ? Client110PartyPackets.ReadCreate110(packet.Body)
                : LocalPartyCreatePackets.Read(packet.Body);

            BakalPartyProjectionSnapshot? snap = null;
            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStatePreparing or RaidStateRunning or RaidStateStandbyVote
                    && raid.FindMember(context.Session.Id) is { PartyIndex: >= 1 and <= 3 } member)
                {
                    snap = CapturePartyProjectionLocked(raid, member.PartyIndex);
                }
            }

            if (snap is null)
            {
                await SendAckAsync(context, packet, LocalOculusPackets.CommandRejected(), token);
                return new("Client110BakalAutoPartyCreateRejected");
            }

            await SendAckAsync(context, packet, LocalOculusPackets.CommandAccepted(), token);
            await PublishPartyRosterIfSafeAsync(snap, context, onlinePeers: null, packet.Sequence, token);
            return new("Client110BakalAutoPartyCreated", $"party={snap.PartyIndex}");
        }

        /// <summary>承接巴卡尔开团下发 N581 后 2~4 人分队队员自动发出的 C11(kind=0)，幂等确认不走普通 LocalPartyWorld。</summary>
        public async ValueTask<RouteResult> HandleAutoPartyConfirmAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = LocalPartyPeerPackets.ReadAnswer(packet.Body);
            bool valid = false;
            lock (_gate)
            {
                if (req.Accepted
                    && TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStatePreparing or RaidStateRunning or RaidStateStandbyVote
                    && raid.FindMember(context.Session.Id) is { PartyIndex: >= 1 and <= 3 } member
                    && raid.Members.Any(m => m.PartyIndex == member.PartyIndex && m.CharacterId == req.Target && m.SessionId != context.Session.Id))
                {
                    valid = true;
                }
            }

            await SendAckAsync(context, packet, LocalPartyPeerPackets.AnswerReply(valid, req.Target, 0), token);
            return new(valid ? "Client110BakalAutoPartyConfirmed" : "Client110BakalAutoPartyConfirmRejected",
                $"target={req.Target}");
        }

        /// <summary>承接巴卡尔频道内 C13 离队请求：招募期允许退出分队回待编队，攻坚进行中或结算期保护不拆分小队。</summary>
        public async ValueTask<RouteResult> HandlePartyLeaveAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            _ = LocalPartyPackets.ReadLeave(packet.Body);
            byte[]? n578Members = null;
            List<Guid> memberSessions = [];
            string? rejectReason = null;

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.FindMember(context.Session.Id) is { } member)
                {
                    if (raid.StateRaw != RaidStateRecruiting)
                    {
                        rejectReason = raid.StateRaw == RaidStateCleared
                            ? "攻坚已通关，如需离开请退出攻坚队。"
                            : "攻坚进行中无法退出小队，如需离开请退出攻坚队。";
                    }
                    else if (member.PartyIndex is >= 1 and <= 3)
                    {
                        byte oldParty = member.PartyIndex;
                        member.PartyIndex = 0;
                        member.PartySlot = 0;
                        raid.ReindexPartySlots(oldParty);
                        n578Members = Client110BakalRaidPackets.RaidChanged110Members(raid.WireRaidId, BuildMembers110(raid));
                        memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                    }
                }
            }

            if (rejectReason is not null)
            {
                await SendAckAsync(context, packet, LocalPartyPackets.LeaveReply(false), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement(rejectReason), token);
                return new("Client110BakalPartyLeaveRejected");
            }

            await SendAckAsync(context, packet, LocalPartyPackets.LeaveReply(true), token);
            if (n578Members is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.RaidChangedNoticeOpcode, packet.Sequence, n578Members, token);
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.RaidChangedNoticeOpcode, n578Members);
            }
            return new("Client110BakalPartyLeft");
        }

        /// <summary>
        /// 承接巴卡尔频道内 C121 委任小队长请求：
        /// 仅当前小队长可将队长权移交给同队另一名在线成员的稳定物理槽位 0..3；
        /// 营地安全态下发 N9 + N26；副本战斗中按“战斗禁 N9”铁律仅补发 N26(newLeaderSlot) 完成 P2P Host 无缝切换。
        /// </summary>
        public async ValueTask<RouteResult> HandlePartyTransferLeaderAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            byte targetSlot = LocalPartyPeerPackets.ReadLeaderSlot(packet.Body);
            BakalPartyProjectionSnapshot? updatedSnap = null;
            string? rejectReason = null;
            string? newLeaderName = null;

            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    || raid.FindMember(context.Session.Id) is not { PartyIndex: >= 1 and <= 3 } caller)
                {
                    rejectReason = "当前未加入巴卡尔攻坚小队，无法委任队长。";
                }
                else if (!raid.IsPartyLeader(caller))
                {
                    rejectReason = "仅当前小队长可移交队长权限。";
                }
                else if (targetSlot >= MaxPartyMembers || targetSlot == caller.PartySlot)
                {
                    rejectReason = "请选择同小队的另一名成员移交队长权限。";
                }
                else
                {
                    var targetMember = raid.Members.FirstOrDefault(
                        m => m.PartyIndex == caller.PartyIndex && m.PartySlot == targetSlot);
                    if (targetMember is null)
                    {
                        rejectReason = "目标槽位没有可移交权限的同小队在线成员。";
                    }
                    else
                    {
                        var party = raid.Parties[caller.PartyIndex - 1];
                        party.LeaderSlot = targetMember.PartySlot;
                        party.BumpRosterVersion();
                        newLeaderName = targetMember.Name;
                        updatedSnap = CapturePartyProjectionLocked(raid, caller.PartyIndex);
                    }
                }
            }

            if (updatedSnap is null)
            {
                if (rejectReason is not null)
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement(rejectReason), token);
                return new("Client110BakalPartyLeaderTransferRejected", rejectReason);
            }

            await PublishPartyRosterIfSafeAsync(
                updatedSnap, context, onlinePeers: null, packet.Sequence, token,
                emitHostTransferIfInDungeon: true);
            string noticeText = $"小队长已移交给「{newLeaderName}」。";
            byte[] noticeBody = LocalServerNoticePackets.Announcement(noticeText);
            await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence, noticeBody, token);
            BroadcastNoticeToMembers(context, updatedSnap.Members.Select(m => m.SessionId).ToArray(), LocalServerNoticePackets.Opcode, noticeBody);
            return new("Client110BakalPartyLeaderTransferred", $"party={updatedSnap.PartyIndex}; leaderSlot={updatedSnap.LeaderSlot}");
        }

        /// <summary>
        /// 承接巴卡尔频道内 C14 小队踢人请求：攻坚队内统一由团长在攻坚队面板执行踢人（C661 action=5），
        /// 明确回复 3B ACK14 拒绝并提示，防止穿透到空 LocalPartyWorld。
        /// </summary>
        public async ValueTask<RouteResult> HandlePartyKickAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            _ = LocalPartyPeerPackets.ReadKick(packet.Body);
            await SendAckAsync(context, packet, LocalPartyPeerPackets.KickReply(false, 1), token);
            await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                LocalServerNoticePackets.Announcement("巴卡尔攻坚战内请由团长在攻坚队管理面板中移除成员。"), token);
            return new("Client110BakalPartyKickRejected", "Use raid manager C661 to kick members");
        }

        /// <summary>
        /// 巴卡尔频道内拦截普通散队组队邀请（C10 kind=0），明确回 4B ACK10 拒绝并提示，避免客户端漏收 ACK10 锁死组队请求。
        /// </summary>
        public async ValueTask<RouteResult> HandleOrdinaryPartyApplyRejectedAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            byte kind = packet.Body.Length >= 3 ? packet.Body[2] : (byte)0;
            byte[] rejectAck = new PacketWriter(4).U8(0).U16(1).U8(kind).Bytes();
            await SendAckAsync(context, packet, rejectAck, token);
            await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                LocalServerNoticePackets.Announcement("巴卡尔频道请通过攻坚队招募与分队界面组队。"), token);
            return new("Client110BakalOrdinaryPartyBlocked", $"kind={kind}");
        }

        public async ValueTask<RouteResult> HandleTargetInfoAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = LocalRaidRecruitPackets.ReadTargetInfo(packet.Body);
            byte[] reply;
            string status;

            lock (_gate)
            {
                var found = _raidsByWireId.Values.FirstOrDefault(r => r.FindMemberByUid(req.TargetUid) is not null);
                if (found is null)
                {
                    reply = LocalRaidRecruitPackets.TargetInfoAccepted(0, 0, 0);
                    status = "Client110BakalTargetInfoNone";
                }
                else
                {
                    ushort leaderUid = found.FindMember(found.LeaderSessionId)?.CharacterId ?? found.Members[0].CharacterId;
                    reply = LocalRaidRecruitPackets.TargetInfoAccepted(found.WireRaidId, leaderUid, checked((byte)found.Members.Count));
                    status = "Client110BakalTargetInfoFound";
                }
            }

            await SendAckAsync(context, packet, reply, token);
            return new(status, $"target={req.TargetUid}");
        }

        /// <summary>当团员完成 C2 P2P 端点注册后，若已开团且已分队且全队均不在活跃副本内，则刷新其所在巴卡尔小队的 N11 -> N9 -> N11 -> N26。</summary>
        public async ValueTask OnPeerRegisteredAsync(RouteContext context, CancellationToken token)
        {
            BakalPartyProjectionSnapshot? snap = null;
            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStatePreparing or RaidStateRunning or RaidStateStandbyVote
                    && raid.FindMember(context.Session.Id) is { PartyIndex: >= 1 and <= 3 } member)
                {
                    snap = CapturePartyProjectionLocked(raid, member.PartyIndex);
                }
            }

            if (snap is not null)
                await PublishPartyRosterIfSafeAsync(snap, context, onlinePeers: null, sequence: 0, token);
        }

        public async ValueTask<RouteResult> HandleUpdateAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadUpdate110(packet.Body);
            byte[]? n578Meta = null;
            byte[]? n577List = null;
            List<Guid> memberSessions = [];

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.LeaderSessionId == context.Session.Id
                    && raid.StateRaw == RaidStateRecruiting)
                {
                    if (req.TitleBytes.Length > 0)
                        raid.TitleBytes = req.TitleBytes;
                    raid.RecruitRolesRaw = req.OptionRaw == 0 ? (byte)7 : req.OptionRaw;
                    raid.IsHard = req.IsBakalHard;

                    n578Meta = Client110BakalRaidPackets.RaidChanged110Metadata(BuildMetadata110(raid));
                    n577List = Client110BakalRaidPackets.RaidList110(BuildAllListRowsLocked());
                    memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                }
            }

            if (n578Meta is null || n577List is null)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.AckRejected(1), token);
                return new("Client110BakalRaidUpdateRejected");
            }

            await SendAckAsync(context, packet, Client110BakalRaidPackets.AckAccepted(), token);
            await SendNoticeAsync(context, Client110BakalRaidPackets.RaidChangedNoticeOpcode, packet.Sequence, n578Meta, token);
            await SendNoticeAsync(context, Client110BakalRaidPackets.RaidListNoticeOpcode, packet.Sequence, n577List, token);

            BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.RaidChangedNoticeOpcode, n578Meta);
            BroadcastNoticeToPeers(CollectOtherBakalChannelPeers(context), Client110BakalRaidPackets.RaidListNoticeOpcode, n577List);
            return new("Client110BakalRaidUpdated");
        }

        public async ValueTask<RouteResult> HandleManagerAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadManager(packet.Body);
            byte[]? n578Members = null;
            byte[]? n578Meta = null;
            byte[]? n585Costs = null;
            byte[]? n577List = null;
            byte[]? emptyPartyN2293 = null;
            byte[]? updatedN571 = null;
            byte[]? kickedN578Removed = null;
            Guid? kickedSessionId = null;
            uint kickedCompletionRaidId = 0;
            ushort kickedPartyWireId = 0;
            bool kickedDuringActiveRaid = false;
            bool kickedPartyLeaderChanged = false;
            BakalPartyProjectionSnapshot? oldPartySnap = null;
            BakalPartyProjectionSnapshot? newPartySnap = null;
            List<Guid> memberSessions = [];
            List<RouteContext> channelPeers = [];
            string? rejectMessage = null;

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.LeaderSessionId == context.Session.Id)
                {
                    var target = raid.Members.FirstOrDefault(m => m.CharacterId == req.MemberUidRaw)
                        ?? raid.Members.FirstOrDefault(m => m.SessionId == context.Session.Id);

                    if (target is not null)
                    {
                        byte oldParty = target.PartyIndex;
                        bool emitLivePartyUpdates = raid.StateRaw is RaidStateRunning or RaidStateStandbyVote;
                        bool mutated = true;
                        switch (req.ActionRaw)
                        {
                            // 0/1/2/3: 分队分配（0=移回待编队, 1=红队, 2=黄队, 3=绿队；兼容 Action=2 的 11..34 编码）
                            case 0 or 1 or 2 or 3:
                            {
                                byte? parsedParty = req.ValueRaw switch
                                {
                                    0 => (byte)0,
                                    1 or 2 or 3 => (byte)req.ValueRaw,
                                    _ when req.ActionRaw == 2 && req.ValueRaw / 10 is >= 1 and <= 3 && req.ValueRaw % 10 is >= 1 and <= 4
                                        => (byte)(req.ValueRaw / 10),
                                    _ => null
                                };
                                if (parsedParty is not byte party)
                                {
                                    mutated = false;
                                    rejectMessage = "无效的小队编号。";
                                }
                                else if (emitLivePartyUpdates && party == 0)
                                {
                                    mutated = false;
                                    rejectMessage = "攻坚进行中无法将成员移回待编队。";
                                }
                                else if (emitLivePartyUpdates
                                    && ((oldParty is >= 1 and <= 3 && raid.Parties[oldParty - 1].ActiveDungeonId != 0)
                                        || (party is >= 1 and <= 3 && raid.Parties[party - 1].ActiveDungeonId != 0)))
                                {
                                    mutated = false;
                                    rejectMessage = "当前或目标小队正在副本作战，暂无法调整编队。";
                                }
                                else if (party != 0 && party != oldParty && raid.CountMembersInParty(party) >= MaxPartyMembers)
                                {
                                    mutated = false;
                                    rejectMessage = "目标小队已满 4 人，请选择其他小队。";
                                }
                                else if (party != oldParty)
                                {
                                    target.PartyIndex = party;
                                    target.PartySlot = party == 0 ? (byte)0 : raid.AllocatePartySlot(party, nowUnixSec: _clock.GetUtcNow().ToUnixTimeSeconds());
                                    if (oldParty is >= 1 and <= 3)
                                        raid.ReindexPartySlots(oldParty);
                                    if (party is >= 1 and <= 3)
                                        raid.ReindexPartySlots(party);
                                    if (emitLivePartyUpdates)
                                    {
                                        if (oldParty is >= 1 and <= 3)
                                            oldPartySnap = CapturePartyProjectionLocked(raid, oldParty);
                                        if (party is >= 1 and <= 3)
                                            newPartySnap = CapturePartyProjectionLocked(raid, party);
                                    }
                                }
                                break;
                            }
                            // 委任团长
                            case 4 when target.CharacterId != 0:
                                raid.LeaderSessionId = target.SessionId;
                                n578Meta = Client110BakalRaidPackets.RaidChanged110Metadata(BuildMetadata110(raid));
                                n577List = Client110BakalRaidPackets.RaidList110(BuildAllListRowsLocked());
                                channelPeers = CollectOtherBakalChannelPeers(context);
                                break;
                            // 踢出成员（不可踢出自己）
                            case 5 when target.SessionId != context.Session.Id:
                                kickedSessionId = target.SessionId;
                                kickedDuringActiveRaid = emitLivePartyUpdates;
                                kickedPartyLeaderChanged = emitLivePartyUpdates && oldParty is >= 1 and <= 3
                                    && raid.Parties[oldParty - 1].LeaderSlot == target.PartySlot;
                                kickedPartyWireId = emitLivePartyUpdates && oldParty is >= 1 and <= 3
                                    ? raid.Parties[oldParty - 1].WirePartyId
                                    : (ushort)0;
                                kickedN578Removed = Client110BakalRaidPackets.RaidChanged110Removed(raid.WireRaidId);
                                raid.Members.Remove(target);
                                if (raid.CardCompletion is not null)
                                    kickedCompletionRaidId = raid.WireRaidId;
                                raid.DisconnectedSlots.Remove((target.Account, target.CharacterId));
                                _sessionToRaidId.Remove(target.SessionId);
                                if (oldParty is >= 1 and <= 3)
                                {
                                    raid.ReindexPartySlots(oldParty);
                                    if (emitLivePartyUpdates)
                                    {
                                        bool hadActiveDungeon = raid.Parties[oldParty - 1].ActiveDungeonId != 0;
                                        if (raid.CountMembersInParty(oldParty) == 0
                                            || (hadActiveDungeon && HasAllOnlineMembersExplicitlyIdleInDungeon(raid, oldParty, context, onlinePeers: null)))
                                        {
                                            raid.Parties[oldParty - 1].ActiveDungeonId = 0;
                                            raid.Parties[oldParty - 1].ActiveRunId = Guid.Empty;
                                            raid.Parties[oldParty - 1].RoomGeneration = 0;
                                            raid.Parties[oldParty - 1].CurrentLocation = Client110BakalRaidPackets.MainBaseLocationId;
                                            emptyPartyN2293 = BuildPartyInfoN2293(raid);
                                        }
                                        if (hadActiveDungeon)
                                            updatedN571 = BuildParticipationN571(raid);
                                        oldPartySnap = CapturePartyProjectionLocked(raid, oldParty);
                                    }
                                }
                                n577List = Client110BakalRaidPackets.RaidList110(BuildAllListRowsLocked());
                                channelPeers = CollectOtherBakalChannelPeers(context);
                                break;
                            case 5:
                                mutated = false;
                                rejectMessage = "无法踢出团长本人。";
                                break;
                            default:
                                if (req.ValueRaw <= 3)
                                {
                                    byte party = (byte)req.ValueRaw;
                                    if (emitLivePartyUpdates && party == 0)
                                    {
                                        mutated = false;
                                        rejectMessage = "攻坚进行中无法将成员移回待编队。";
                                    }
                                    else if (emitLivePartyUpdates
                                        && ((oldParty is >= 1 and <= 3 && raid.Parties[oldParty - 1].ActiveDungeonId != 0)
                                            || (party is >= 1 and <= 3 && raid.Parties[party - 1].ActiveDungeonId != 0)))
                                    {
                                        mutated = false;
                                        rejectMessage = "当前或目标小队正在副本作战，暂无法调整编队。";
                                    }
                                    else if (party != 0 && party != oldParty && raid.CountMembersInParty(party) >= MaxPartyMembers)
                                    {
                                        mutated = false;
                                        rejectMessage = "目标小队已满 4 人，请选择其他小队。";
                                    }
                                    else if (party != oldParty)
                                    {
                                        target.PartyIndex = party;
                                        target.PartySlot = party == 0 ? (byte)0 : raid.AllocatePartySlot(party, nowUnixSec: _clock.GetUtcNow().ToUnixTimeSeconds());
                                        if (oldParty is >= 1 and <= 3)
                                            raid.ReindexPartySlots(oldParty);
                                        if (party is >= 1 and <= 3)
                                            raid.ReindexPartySlots(party);
                                        if (emitLivePartyUpdates)
                                        {
                                            if (oldParty is >= 1 and <= 3)
                                                oldPartySnap = CapturePartyProjectionLocked(raid, oldParty);
                                            if (party is >= 1 and <= 3)
                                                newPartySnap = CapturePartyProjectionLocked(raid, party);
                                        }
                                    }
                                }
                                break;
                        }

                        if (mutated)
                        {
                            n578Members = Client110BakalRaidPackets.RaidChanged110Members(raid.WireRaidId, BuildMembers110(raid));
                            n585Costs = BuildCostNoticeBodyLocked(raid, context);
                            memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                        }
                    }
                }
            }

            if (n578Members is null)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.AckRejected(1), token);
                if (rejectMessage is not null)
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement(rejectMessage), token);
                return new("Client110BakalManagerRejected", rejectMessage);
            }

            await SendAckAsync(context, packet, Client110BakalRaidPackets.AckAccepted(), token);
            if (n578Meta is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.RaidChangedNoticeOpcode, packet.Sequence, n578Meta, token);
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.RaidChangedNoticeOpcode, n578Meta);
            }
            await SendNoticeAsync(context, Client110BakalRaidPackets.RaidChangedNoticeOpcode, packet.Sequence, n578Members, token);
            BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.RaidChangedNoticeOpcode, n578Members);
            if (n585Costs is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.CostInfoNoticeOpcode, packet.Sequence, n585Costs, token);
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.CostInfoNoticeOpcode, n585Costs);
            }

            if (kickedSessionId is { } kickedSid && kickedN578Removed is not null)
            {
                if (context.OnlinePeer(kickedSid) is { TrySendBatch: { } enqueueKicked } kickedPeer && kickedPeer.Session.Snapshot.Active)
                {
                    if (kickedDuringActiveRaid)
                        await ReturnPeerActiveDungeonIfAnyAsync(kickedPeer, token);
                    var kickedFrames = new List<byte[]>(3)
                    {
                        EncodeNotice(Client110BakalRaidPackets.RaidChangedNoticeOpcode, 0, kickedN578Removed)
                    };
                    if (kickedPartyWireId != 0)
                        kickedFrames.Add(BuildPartyRemoveFrame(kickedPartyWireId, SafeChannelByte(_options.ChannelId), kickedPeer.Client110Bridge));
                    if (kickedDuringActiveRaid)
                        kickedFrames.Add(EncodeNotice(Client110BakalRaidPackets.ForceCleanupNoticeOpcode, 0, Client110BakalRaidPackets.ForceCleanupN2353()));
                    enqueueKicked(kickedFrames, () => kickedPeer.Session.Snapshot.Active);
                    if (kickedDuringActiveRaid)
                        await TeleportPeerToCampAsync(kickedPeer, Client110BakalRaidPackets.WaitingAreaId, token);
                }
            }

            if (emptyPartyN2293 is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.PartyInfoNoticeOpcode, packet.Sequence, emptyPartyN2293, token);
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.PartyInfoNoticeOpcode, emptyPartyN2293);
            }
            if (updatedN571 is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.ParticipationNoticeOpcode, packet.Sequence, updatedN571, token);
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.ParticipationNoticeOpcode, updatedN571);
            }

            if (n577List is not null)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.RaidListNoticeOpcode, packet.Sequence, n577List, token);
                BroadcastNoticeToPeers(channelPeers, Client110BakalRaidPackets.RaidListNoticeOpcode, n577List);
            }

            if (oldPartySnap is not null)
                await PublishPartyRosterIfSafeAsync(oldPartySnap, context, onlinePeers: null, packet.Sequence, token,
                    emitHostTransferIfInDungeon: kickedPartyLeaderChanged);
            if (newPartySnap is not null)
                await PublishPartyRosterIfSafeAsync(newPartySnap, context, onlinePeers: null, packet.Sequence, token);

            await TryOpenAuctionAfterCardsAsync(kickedCompletionRaidId, context, token);
            return new("Client110BakalManagerUpdated", $"action={req.ActionRaw}; member={req.MemberUidRaw}; val={req.ValueRaw}");
        }

        private sealed record RecruitmentPreview(LocalPartyIdentity Identity, BakalRaidInstance Raid);

        private readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameSession, RecruitmentPreview> _recruitmentPreviews = new();

        private bool IsRecruitmentScene(RouteContext context)
            => context.Client110Bridge && context.ChannelId == _options.ChannelId
                && context.Session.Snapshot.Get<LocalChannelState>() is
                    { Kind: LocalChannelKind.SpecialLobby, Ready: true, PendingPlacement: false, Position: { Area: 0 or 1 } point }
                && point.Town == _options.TownId
                && context.Session.Snapshot.Get<LocalDungeonState>() is not { Phase: not LocalDungeonPhase.Idle };

        private async ValueTask<LocalPartyIdentity?> AuthorizeRecruitmentPreviewAsync(RouteContext context, CancellationToken token)
        {
            if (!IsRecruitmentScene(context)) return null;
            var result = await context.Session.SubmitAsync(new LocalPartyAuthorityCommand(), token);
            return result.Outcome is LocalPartyAuthorityOutcome { Accepted: true } && IsRecruitmentScene(context)
                ? LocalPartyModule.CaptureScope(context.Session, context.ChannelId)
                : null;
        }

        private async ValueTask CaptureRecruitmentPreviewAsync(RouteContext context, uint raidId, CancellationToken token)
        {
            var identity = await AuthorizeRecruitmentPreviewAsync(context, token);
            lock (_gate)
            {
                _recruitmentPreviews.Remove(context.Session);
                if (identity is not null && identity.IsCurrent() && !TryFindSessionRaidLocked(context.Session.Id, out _)
                    && _raidsByWireId.GetValueOrDefault(raidId) is { StateRaw: RaidStateRecruiting } raid && raid.Members.Count > 0)
                    _recruitmentPreviews.Add(context.Session, new(identity, raid));
            }
        }

        internal bool CanPreviewRecruitmentApplicant(RouteContext viewer, RouteContext target,
            LocalPartyIdentity leader, LocalPartyIdentity applicant)
        {
            if (!IsRecruitmentScene(viewer) || !IsRecruitmentScene(target)) return false;
            lock (_gate)
            {
                return leader.IsCurrent() && applicant.IsCurrent()
                    && TryFindSessionRaidLocked(viewer.Session.Id, out var raid)
                    && raid.StateRaw == RaidStateRecruiting && raid.LeaderSessionId == viewer.Session.Id
                    && raid.FindMember(viewer.Session.Id) is {} leaderMember
                    && leaderMember.CharacterId == leader.Character && leaderMember.Account == leader.Account
                    && raid.PendingApplicants.TryGetValue(applicant.Character, out var pending)
                    && !pending.IsInvite && pending.RecruitmentIdentity == applicant
                    && !TryFindSessionRaidLocked(target.Session.Id, out _);
            }
        }

        public async ValueTask<RouteResult> HandleEntryCostAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            byte requestKind = Client110BakalRaidPackets.ReadEntryCost(packet.Body);
            byte[]? n585Costs = null;
            List<Guid> memberSessions = [];

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid))
                {
                    n585Costs = BuildCostNoticeBodyLocked(raid, context);
                    memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                }
            }

            if (n585Costs is null && requestKind == 0
                && await AuthorizeRecruitmentPreviewAsync(context, token) is {} viewer)
            {
                RecruitmentPreview? selectedPreview;
                bool PreviewCurrent(RecruitmentPreview? candidate)
                    => candidate is not null && candidate.Identity == viewer
                        && _recruitmentPreviews.TryGetValue(context.Session, out var current) && current == candidate
                        && ReferenceEquals(_raidsByWireId.GetValueOrDefault(candidate.Raid.WireRaidId), candidate.Raid)
                        && candidate.Raid.StateRaw == RaidStateRecruiting && candidate.Raid.Members.Count > 0;
                bool CanSend()
                {
                    lock (_gate)
                        return viewer.IsCurrent() && IsRecruitmentScene(context)
                            && !TryFindSessionRaidLocked(context.Session.Id, out _)
                            && (n585Costs is null || PreviewCurrent(selectedPreview));
                }

                lock (_gate)
                {
                    _recruitmentPreviews.TryGetValue(context.Session, out selectedPreview);
                    if (viewer.IsCurrent() && !TryFindSessionRaidLocked(context.Session.Id, out _)
                        && PreviewCurrent(selectedPreview))
                        n585Costs = Client110BakalRaidPackets.Costs(BuildCostRows(selectedPreview!.Raid, context));
                    else
                        _recruitmentPreviews.Remove(context.Session);
                }

                if (context.TrySendBatch is {} enqueue)
                {
                    byte[] ack = EncodeAck(packet.Opcode, packet.Sequence, Client110BakalRaidPackets.AckAccepted());
                    byte[][] batch = n585Costs is null ? [ack]
                        : [ack, EncodeNotice(Client110BakalRaidPackets.CostInfoNoticeOpcode, packet.Sequence, n585Costs)];
                    if (!enqueue(batch, CanSend))
                        return new("Client110BakalCostsPreviewUnavailable");
                }
                else if (CanSend())
                {
                    await SendAckAsync(context, packet, Client110BakalRaidPackets.AckAccepted(), token);
                    if (n585Costs is not null && CanSend())
                        await SendNoticeAsync(context, Client110BakalRaidPackets.CostInfoNoticeOpcode, packet.Sequence, n585Costs, token);
                }
                return new("Client110BakalCostsPreview", $"kind={requestKind}");
            }

            if (n585Costs is null)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.AckRejected(1), token);
                return new("Client110BakalCostsRejected", $"kind={requestKind}");
            }

            await SendAckAsync(context, packet, Client110BakalRaidPackets.AckAccepted(), token);
            await SendNoticeAsync(context, Client110BakalRaidPackets.CostInfoNoticeOpcode, packet.Sequence, n585Costs, token);
            BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.CostInfoNoticeOpcode, n585Costs);
            return new("Client110BakalCosts", $"kind={requestKind}");
        }

        public async ValueTask<RouteResult> HandleSearchAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var query = Client110BakalRaidPackets.ReadSearch(packet.Body);
            if (query.Kind == 1)
            {
                await SendNoticeAsync(context, Client110BakalRaidPackets.WaitingListNoticeOpcode, packet.Sequence,
                    Client110BakalRaidPackets.WaitingList(), token);
                return new("Client110BakalWaitingList");
            }

            Client110RaidListRow[] matches;
            lock (_gate)
            {
                var all = BuildAllListRowsLocked();
                matches = all
                    .Where(row => (query.Roles == 0 || query.Roles == 7 || (row.Metadata.Flags.RecruitRolesRaw & query.Roles) != 0)
                        && (query.Title.Length == 0 || row.Metadata.TitleBytes.AsSpan().IndexOf(query.Title) >= 0))
                    .ToArray();

                Array.Sort(matches, (left, right) =>
                {
                    int order = query.SortRaw switch
                    {
                        3 => left.Metadata.TitleBytes.AsSpan().SequenceCompareTo(right.Metadata.TitleBytes),
                        5 => left.ListRaw110.CompareTo(right.ListRaw110),
                        6 => left.Metadata.Flags.HardRaw.CompareTo(right.Metadata.Flags.HardRaw),
                        _ => 0
                    };
                    if (order != 0) return query.DirectionRaw == 0 ? order : -order;
                    return left.Metadata.Id.CompareTo(right.Metadata.Id);
                });
            }

            int offset = (int)Math.Min((uint)matches.Length, query.Offset);
            var page = matches.AsSpan(offset, Math.Min(33, matches.Length - offset)).ToArray();
            await SendNoticeAsync(context, Client110BakalRaidPackets.SearchResultsNoticeOpcode, packet.Sequence,
                Client110BakalRaidPackets.SearchResult110(checked((uint)matches.Length), page), token);
            return new("Client110BakalSearch", $"total={matches.Length}");
        }

        public async ValueTask<RouteResult> HandleRefreshQueryAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadRefreshQuery(packet.Body);
            byte[] n577List;
            byte[]? ownN578 = null;
            byte[]? ownN571 = null;
            byte[]? ownN585 = null;
            List<Guid> memberSessions = [];

            lock (_gate)
            {
                n577List = Client110BakalRaidPackets.RaidList110(BuildAllListRowsLocked());
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid))
                {
                    ownN578 = Client110BakalRaidPackets.RaidChanged110Created(BuildMetadata110(raid), BuildMembers110(raid));
                    if (raid.StateRaw == RaidStateRunning)
                        ownN571 = BuildParticipationN571(raid);
                    ownN585 = BuildCostNoticeBodyLocked(raid, context);
                    memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                }
            }

            if (memberSessions.Count >= 2)
                await SyncRaidMembersMode0Async(context, onlinePeers: null, memberSessions, [context.Session.Id], packet.Sequence, token);

            await SendNoticeAsync(context, Client110BakalRaidPackets.RaidListNoticeOpcode, packet.Sequence, n577List, token);
            if (ownN578 is not null)
                await SendNoticeAsync(context, Client110BakalRaidPackets.RaidChangedNoticeOpcode, packet.Sequence, ownN578, token);
            if (ownN571 is not null)
                await SendNoticeAsync(context, Client110BakalRaidPackets.ParticipationNoticeOpcode, packet.Sequence, ownN571, token);
            if (ownN585 is not null)
                await SendNoticeAsync(context, Client110BakalRaidPackets.CostInfoNoticeOpcode, packet.Sequence, ownN585, token);

            return new("Client110BakalRefreshed", $"flag={req.Flag}");
        }

        public async ValueTask<RouteResult> HandleWaitingAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadWaiting(packet.Body);
            await SendAckAsync(context, packet, Client110BakalRaidPackets.AckAccepted(), token);
            return new("Client110BakalWaitingAccepted", $"action={req.ActionRaw}; raidType={req.RaidType}");
        }

        public async ValueTask<RouteResult> HandleLeaveAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            ushort requestedUid = Client110BakalRaidPackets.ReadLeave(packet.Body);
            uint removedRaidId = 0;
            uint departedCompletionRaidId = 0;
            ushort leftPartyWireId = 0;
            bool disbanded = false;
            bool wasRunning = false;
            bool partyLeaderChanged = false;
            byte[]? n578ForLeaver = null;
            byte[]? n578ForRemaining = null;
            byte[]? n578LeaderMeta = null;
            byte[]? n585ForRemaining = null;
            byte[]? emptyPartyN2293 = null;
            byte[]? updatedN571 = null;
            byte[] n577List;
            BakalPartyProjectionSnapshot? remainingPartySnap = null;
            List<Guid> remainingSessions = [];
            List<(Guid SessionId, ushort PartyWireId)> disbandedPeers = [];

            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid))
                {
                    n577List = [];
                }
                else
                {
                    wasRunning = raid.StateRaw is RaidStatePreparing or RaidStateRunning or RaidStateCleared or RaidStateStandbyVote;
                    var leaver = raid.FindMember(context.Session.Id);
                    byte oldParty = leaver?.PartyIndex ?? 0;
                    leftPartyWireId = wasRunning && oldParty is >= 1 and <= 3
                        ? raid.Parties[oldParty - 1].WirePartyId
                        : (ushort)0;

                    if (raid.Members.Count <= 1)
                    {
                        raid.StopWaveLoop();
                        disbanded = true;
                        removedRaidId = raid.WireRaidId;
                        disbandedPeers = raid.Members
                            .Where(m => m.SessionId != context.Session.Id)
                            .Select(m => (m.SessionId, wasRunning && m.PartyIndex is >= 1 and <= 3 ? raid.Parties[m.PartyIndex - 1].WirePartyId : (ushort)0))
                            .ToList();
                        foreach (var m in raid.Members)
                            _sessionToRaidId.Remove(m.SessionId);
                        _raidsByWireId.Remove(raid.WireRaidId);
                        n578ForLeaver = Client110BakalRaidPackets.RaidChanged110Removed(removedRaidId);
                    }
                    else
                    {
                        bool wasLeader = raid.LeaderSessionId == context.Session.Id;
                        partyLeaderChanged = wasRunning && leaver is not null && oldParty is >= 1 and <= 3
                            && raid.Parties[oldParty - 1].LeaderSlot == leaver.PartySlot;
                        raid.Members.RemoveAll(m => m.SessionId == context.Session.Id || (requestedUid != 0 && m.CharacterId == requestedUid && m.SessionId == context.Session.Id));
                        if (leaver is not null)
                            raid.DisconnectedSlots.Remove((leaver.Account, leaver.CharacterId));
                        _sessionToRaidId.Remove(context.Session.Id);
                        if (raid.CardCompletion is not null)
                            departedCompletionRaidId = raid.WireRaidId;
                        if (oldParty is >= 1 and <= 3)
                        {
                            raid.ReindexPartySlots(oldParty);
                            if (wasRunning)
                            {
                                bool hadActiveDungeon = raid.Parties[oldParty - 1].ActiveDungeonId != 0;
                                if (raid.CountMembersInParty(oldParty) == 0
                                    || (hadActiveDungeon && HasAllOnlineMembersExplicitlyIdleInDungeon(raid, oldParty, context, onlinePeers: null)))
                                {
                                    raid.Parties[oldParty - 1].ActiveDungeonId = 0;
                                    raid.Parties[oldParty - 1].ActiveRunId = Guid.Empty;
                                    raid.Parties[oldParty - 1].RoomGeneration = 0;
                                    raid.Parties[oldParty - 1].CurrentLocation = Client110BakalRaidPackets.MainBaseLocationId;
                                    emptyPartyN2293 = BuildPartyInfoN2293(raid);
                                }
                                if (hadActiveDungeon)
                                    updatedN571 = BuildParticipationN571(raid);
                            }
                        }

                        if (wasLeader && raid.Members.Count > 0)
                        {
                            raid.LeaderSessionId = raid.Members[0].SessionId;
                            n578LeaderMeta = Client110BakalRaidPackets.RaidChanged110Metadata(BuildMetadata110(raid));
                        }

                        n578ForLeaver = Client110BakalRaidPackets.RaidChanged110Removed(raid.WireRaidId);
                        n578ForRemaining = Client110BakalRaidPackets.RaidChanged110Members(raid.WireRaidId, BuildMembers110(raid));
                        n585ForRemaining = BuildCostNoticeBodyLocked(raid, context);
                        remainingSessions = raid.Members.Select(m => m.SessionId).ToList();
                        if (wasRunning && oldParty is >= 1 and <= 3)
                            remainingPartySnap = CapturePartyProjectionLocked(raid, oldParty);
                    }
                    n577List = Client110BakalRaidPackets.RaidList110(BuildAllListRowsLocked());
                }
            }

            if (n578ForLeaver is null)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.AckRejected(1), token);
                return new("Client110BakalLeaveRejected");
            }

            byte channelByte = SafeChannelByte(_options.ChannelId);
            await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack657LeaveAccepted(0), token);
            await SendNoticeAsync(context, Client110BakalRaidPackets.RaidChangedNoticeOpcode, packet.Sequence, n578ForLeaver, token);
            if (leftPartyWireId != 0)
                await SendPartyRemoveToMemberAsync(context, onlinePeers: null, context.Session.Id, leftPartyWireId, channelByte, token);
            await SendNoticeAsync(context, Client110BakalRaidPackets.RaidListNoticeOpcode, packet.Sequence, n577List, token);

            if (wasRunning)
            {
                await ReturnActiveDungeonIfAnyAsync(context, packet.Sequence, token);
                await SendNoticeAsync(context, Client110BakalRaidPackets.ForceCleanupNoticeOpcode, packet.Sequence, Client110BakalRaidPackets.ForceCleanupN2353(), token);
                await TeleportToCampAsync(context, targetArea: 1, packet.Sequence, token);
            }

            if (disbanded)
            {
                var disbandedSids = disbandedPeers.Select(p => p.SessionId).ToList();
                BroadcastBatchToRecipients(context, disbandedSids, [(Client110BakalRaidPackets.RaidChangedNoticeOpcode, n578ForLeaver)]);
                foreach (var (sid, wirePartyId) in disbandedPeers)
                {
                    if (wirePartyId != 0)
                        await SendPartyRemoveToMemberAsync(context, onlinePeers: null, sid, wirePartyId, channelByte, token);
                }
                if (wasRunning)
                {
                    BroadcastBatchToRecipients(context, disbandedSids, [(Client110BakalRaidPackets.ForceCleanupNoticeOpcode, Client110BakalRaidPackets.ForceCleanupN2353())]);
                    foreach (Guid sid in disbandedSids)
                    {
                        var peer = context.OnlinePeer(sid);
                        if (peer is not null && peer.Session.Snapshot.Active)
                        {
                            await ReturnPeerActiveDungeonIfAnyAsync(peer, token);
                            await TeleportPeerToCampAsync(peer, targetArea: 1, token);
                        }
                    }
                }
            }
            else
            {
                var remainingNotices = new List<(ushort Opcode, byte[] Body)>(5);
                if (n578LeaderMeta is not null)
                    remainingNotices.Add((Client110BakalRaidPackets.RaidChangedNoticeOpcode, n578LeaderMeta));
                if (n578ForRemaining is not null)
                    remainingNotices.Add((Client110BakalRaidPackets.RaidChangedNoticeOpcode, n578ForRemaining));
                if (n585ForRemaining is not null)
                    remainingNotices.Add((Client110BakalRaidPackets.CostInfoNoticeOpcode, n585ForRemaining));
                if (emptyPartyN2293 is not null)
                    remainingNotices.Add((Client110BakalRaidPackets.PartyInfoNoticeOpcode, emptyPartyN2293));
                if (updatedN571 is not null)
                    remainingNotices.Add((Client110BakalRaidPackets.ParticipationNoticeOpcode, updatedN571));
                BroadcastBatchToRecipients(context, remainingSessions, remainingNotices);

                if (remainingPartySnap is not null)
                    await PublishPartyRosterIfSafeAsync(remainingPartySnap, context, onlinePeers: null, packet.Sequence, token,
                        emitHostTransferIfInDungeon: partyLeaderChanged);
            }
            BroadcastNoticeToPeers(CollectOtherBakalChannelPeers(context), Client110BakalRaidPackets.RaidListNoticeOpcode, n577List);

            await TryOpenAuctionAfterCardsAsync(departedCompletionRaidId, context, token);
            return new("Client110BakalLeft", $"disbanded={disbanded}");
        }

        /// <summary>玩家发送 C3(退出) 或 C7(返回角色选择) 时统一执行离场清理，防止同会话换角遗留僵尸团员。</summary>
        public async ValueTask HandleCharacterExitOrSwitchAsync(RouteContext context, CancellationToken token)
        {
            bool inRaid;
            lock (_gate)
            {
                inRaid = _sessionToRaidId.ContainsKey(context.Session.Id)
                    || _raidsByWireId.Values.Any(r => r.PendingApplicants.Values.Any(a => a.SessionId == context.Session.Id));
            }
            if (!inRaid)
                return;

            var peers = new List<RouteContext>();
            if (context.OnlinePeers is { } allPeers)
            {
                foreach (var p in allPeers())
                {
                    if (p.Session.Id != context.Session.Id && p.Session.Snapshot.Active)
                        peers.Add(p);
                }
            }
            await ClosedAsync(context.Session, peers, token);
        }

        /// <summary>连接断开或退选角/登出时清理该会话的巴卡尔入团申请与团员身份，支持团长自动顺延、战斗内 N26 房主接管与攻坚期 5 分钟原槽保坑重连。</summary>
        public async ValueTask ClosedAsync(GameSession session, IReadOnlyList<RouteContext> onlinePeers, CancellationToken token)
        {
            byte[]? n576Disconnected = null;
            byte[]? n578Members = null;
            byte[]? n578LeaderMeta = null;
            byte[]? n585Costs = null;
            byte[]? n577List = null;
            byte[]? emptyPartyN2293 = null;
            byte[]? updatedN571 = null;
            BakalPartyProjectionSnapshot? remainingPartySnap = null;
            List<Guid> remainingSessions = [];
            bool mutatedRaid = false;
            uint departedCompletionRaidId = 0;
            bool partyLeaderChanged = false;

            lock (_gate)
            {
                foreach (var raid in _raidsByWireId.Values)
                {
                    var staleKeys = raid.PendingApplicants
                        .Where(kv => kv.Value.SessionId == session.Id)
                        .Select(kv => kv.Key)
                        .ToList();
                    foreach (ushort key in staleKeys)
                        raid.PendingApplicants.Remove(key);
                }

                if (TryFindSessionRaidLocked(session.Id, out var ownedRaid))
                {
                    mutatedRaid = true;
                    var departed = ownedRaid.FindMember(session.Id);
                    byte oldParty = departed?.PartyIndex ?? 0;
                    byte oldSlot = departed?.PartySlot ?? 0;
                    bool wasLeader = ownedRaid.LeaderSessionId == session.Id;
                    bool wasActiveCombat = ownedRaid.StateRaw is RaidStatePreparing or RaidStateRunning or RaidStateStandbyVote;
                    partyLeaderChanged = wasActiveCombat && departed is not null && oldParty is >= 1 and <= 3
                        && ownedRaid.Parties[oldParty - 1].LeaderSlot == oldSlot;

                    ownedRaid.Members.RemoveAll(m => m.SessionId == session.Id);
                    _sessionToRaidId.Remove(session.Id);

                    long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                    bool keepSeat = departed is not null && _options.ReconnectHoldSeconds > 0
                        && (wasActiveCombat || ownedRaid.CanRestoreDisconnectedMember);
                    if (keepSeat && departed is not null)
                    {
                        ownedRaid.CleanupExpiredDisconnectedSlots(nowSec);
                        ownedRaid.DisconnectedSlots[(departed.Account, departed.CharacterId)] =
                            new BakalDisconnectedSlot(departed, nowSec + _options.ReconnectHoldSeconds, DisconnectedBeforeClear: wasActiveCombat);
                    }

                    if (ownedRaid.Members.Count == 0)
                    {
                        if (keepSeat)
                        {
                            ownedRaid.EmptySinceUnixSec = nowSec;
                            ownedRaid.Auction?.StopTimer();
                            ScheduleEmptyHoldExpiryLocked(ownedRaid);
                            if (wasActiveCombat && oldParty is >= 1 and <= 3)
                            {
                                ownedRaid.Parties[oldParty - 1].ActiveDungeonId = 0;
                                ownedRaid.Parties[oldParty - 1].ActiveRunId = Guid.Empty;
                                ownedRaid.Parties[oldParty - 1].RoomGeneration = 0;
                                ownedRaid.Parties[oldParty - 1].CurrentLocation = Client110BakalRaidPackets.MainBaseLocationId;
                                ownedRaid.Parties[oldParty - 1].BumpRosterVersion();
                            }
                        }
                        else
                        {
                            ownedRaid.StopWaveLoop();
                            _raidsByWireId.Remove(ownedRaid.WireRaidId);
                        }
                    }
                    else
                    {
                        if (oldParty is >= 1 and <= 3)
                        {
                            ownedRaid.ReindexPartySlots(oldParty);
                            if (wasActiveCombat)
                            {
                                bool hadActiveDungeon = ownedRaid.Parties[oldParty - 1].ActiveDungeonId != 0;
                                if (ownedRaid.CountMembersInParty(oldParty) == 0
                                    || (hadActiveDungeon && HasAllOnlineMembersExplicitlyIdleInDungeon(ownedRaid, oldParty, sender: null, onlinePeers)))
                                {
                                    ownedRaid.Parties[oldParty - 1].ActiveDungeonId = 0;
                                    ownedRaid.Parties[oldParty - 1].ActiveRunId = Guid.Empty;
                                    ownedRaid.Parties[oldParty - 1].RoomGeneration = 0;
                                    ownedRaid.Parties[oldParty - 1].CurrentLocation = Client110BakalRaidPackets.MainBaseLocationId;
                                    emptyPartyN2293 = BuildPartyInfoN2293(ownedRaid);
                                }
                                if (hadActiveDungeon)
                                    updatedN571 = BuildParticipationN571(ownedRaid);
                            }
                        }
                        if (wasLeader)
                        {
                            ownedRaid.LeaderSessionId = ownedRaid.Members[0].SessionId;
                            n578LeaderMeta = Client110BakalRaidPackets.RaidChanged110Metadata(BuildMetadata110(ownedRaid));
                        }
                        if (departed is not null)
                        {
                            n576Disconnected = Client110BakalRaidPackets.RaidMemberStateN576(
                                departed.CharacterId,
                                Client110BakalRaidPackets.MemberStateDisconnected);
                        }
                        n578Members = Client110BakalRaidPackets.RaidChanged110Members(ownedRaid.WireRaidId, BuildMembers110(ownedRaid));
                        n585Costs = BuildCostNoticeBodyLocked(ownedRaid, reference: null, onlinePeers);
                        remainingSessions = ownedRaid.Members.Select(m => m.SessionId).ToList();
                        if (ownedRaid.CardCompletion is not null)
                            departedCompletionRaidId = ownedRaid.WireRaidId;
                        if (wasActiveCombat && oldParty is >= 1 and <= 3)
                            remainingPartySnap = CapturePartyProjectionLocked(ownedRaid, oldParty);
                    }
                    n577List = Client110BakalRaidPackets.RaidList110(BuildAllListRowsLocked());
                }
            }

            if (!mutatedRaid)
                return;

            // DNF.exe 0x39a7f20 (N576) 实证：客户端收到 N576(uid, 0) 时须在当前 [g_RaidMgr+0x38] 成员表中查找 uid 弹掉线提示并刷新面板，
            // 因此严格先发 N576(uid, 0)，再发 N578(LeaderMeta/Members) 与 N585(Costs)。
            var memberNoticeBatch = new List<byte[]>(6);
            if (n576Disconnected is not null)
                memberNoticeBatch.Add(EncodeNotice(Client110BakalRaidPackets.MemberStateNoticeOpcode, 0, n576Disconnected));
            if (n578LeaderMeta is not null)
                memberNoticeBatch.Add(EncodeNotice(Client110BakalRaidPackets.RaidChangedNoticeOpcode, 0, n578LeaderMeta));
            if (n578Members is not null)
                memberNoticeBatch.Add(EncodeNotice(Client110BakalRaidPackets.RaidChangedNoticeOpcode, 0, n578Members));
            if (n585Costs is not null)
                memberNoticeBatch.Add(EncodeNotice(Client110BakalRaidPackets.CostInfoNoticeOpcode, 0, n585Costs));
            if (emptyPartyN2293 is not null)
                memberNoticeBatch.Add(EncodeNotice(Client110BakalRaidPackets.PartyInfoNoticeOpcode, 0, emptyPartyN2293));
            if (updatedN571 is not null)
                memberNoticeBatch.Add(EncodeNotice(Client110BakalRaidPackets.ParticipationNoticeOpcode, 0, updatedN571));

            if (memberNoticeBatch.Count > 0)
            {
                for (int i = 0; i < remainingSessions.Count; i++)
                {
                    var peer = ResolveOnlinePeer(reference: null, onlinePeers, remainingSessions[i]);
                    if (peer is not null && peer.Session.Snapshot.Active)
                        peer.TrySendBatchChunked(memberNoticeBatch, () => peer.Session.Snapshot.Active);
                }
            }

            if (n577List is not null)
            {
                byte[] listFrame = EncodeNotice(Client110BakalRaidPackets.RaidListNoticeOpcode, 0, n577List);
                for (int i = 0; i < onlinePeers.Count; i++)
                {
                    var peer = onlinePeers[i];
                    if (peer.Session.Id == session.Id
                        || peer.ChannelId != _options.ChannelId
                        || !peer.Session.Snapshot.Active
                        || peer.TrySendBatch is not { } enqueue)
                        continue;
                    enqueue([listFrame], () => peer.Session.Snapshot.Active);
                }
            }

            if (remainingPartySnap is not null)
                await PublishPartyRosterIfSafeAsync(remainingPartySnap, sender: null, onlinePeers, sequence: 0, token,
                    emitHostTransferIfInDungeon: partyLeaderChanged);

            if (departedCompletionRaidId != 0
                && onlinePeers.FirstOrDefault(peer => remainingSessions.Contains(peer.Session.Id) && peer.Session.Snapshot.Active) is { } anchor)
            {
                await TryOpenAuctionAfterCardsAsync(departedCompletionRaidId, anchor, token);
            }
        }

        private void ScheduleEmptyHoldExpiryLocked(BakalRaidInstance raid)
        {
            raid.StopEmptyHoldTimer();
            var cts = new CancellationTokenSource();
            var ct = cts.Token;
            long expiresAt = raid.EmptySinceUnixSec + _options.ReconnectHoldSeconds;
            raid.EmptyHoldCts = cts;
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        long secondsUntilExpiry = expiresAt - _clock.GetUtcNow().ToUnixTimeSeconds();
                        if (secondsUntilExpiry <= 0)
                            break;
                        await Task.Delay(TimeSpan.FromSeconds(secondsUntilExpiry), _clock, ct);
                    }
                    lock (_gate)
                    {
                        if (ReferenceEquals(raid.EmptyHoldCts, cts))
                            CleanupExpiredEmptyRaidsLocked(_clock.GetUtcNow().ToUnixTimeSeconds());
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // The raid was restored or removed.
                }
                finally
                {
                    lock (_gate)
                    {
                        if (ReferenceEquals(raid.EmptyHoldCts, cts))
                        {
                            raid.EmptyHoldCts = null;
                            cts.Dispose();
                        }
                    }
                }
            }, CancellationToken.None);
        }

        public async ValueTask<RouteResult> HandleRejoinAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            uint wireRaidId = Client110BakalRaidPackets.ReadRejoin(packet.Body);
            List<(ushort Opcode, byte[] Body)>? replayFrames = null;
            List<Guid> allMembers = [];

            lock (_gate)
            {
                if (_raidsByWireId.TryGetValue(wireRaidId, out var raid)
                    && raid.Members.Any(m => m.SessionId == context.Session.Id))
                {
                    allMembers = raid.Members.Select(m => m.SessionId).ToList();
                    replayFrames = BuildActiveSnapshotNoticesLocked(raid, context.Session.Id, context);
                }
            }

            if (replayFrames is not null)
            {
                StartInvaderWaveLoop(wireRaidId, context);
                try
                {
                    await SendAckAsync(context, packet, Client110BakalRaidPackets.AckAccepted(), token);
                    // 严格先补发全团在线成员 N2 Mode0（不限是否在副本中），再发 N578 + 完整快照 + N585
                    await SyncRaidMembersMode0Async(context, onlinePeers: null, allMembers, [context.Session.Id], packet.Sequence, token);
                    foreach (var (opcode, body) in replayFrames)
                        await SendNoticeAsync(context, opcode, packet.Sequence, body, token);
                    await ReplayPendingClearResultIfReadyAsync(context, packet.Sequence, token, skipEndingMovie: true);
                    await ReplayAuctionIfOpenAsync(wireRaidId, context, packet.Sequence, token);
                }
                finally
                {
                    StartAuctionTimerLoop(wireRaidId, context);
                }
                return new("Client110BakalRejoined", $"raidId={wireRaidId}; restored=False");
            }

            uint? restoredRaidId = await TryRestoreDisconnectedMemberAsync(
                wireRaidId, packet.Sequence, context, acknowledgeRejoinPacket: packet, token);
            if (restoredRaidId is uint id)
                return new("Client110BakalRejoined", $"raidId={id}; restored=True");

            await SendAckAsync(context, packet, Client110BakalRaidPackets.AckRejected(3), token);
            return new("Client110BakalRejoinRejected", $"raidId={wireRaidId}");
        }

        private async ValueTask<uint?> TryRestoreDisconnectedMemberAsync(
            uint requestedWireRaidId,
            ushort sequence,
            RouteContext context,
            WirePacket? acknowledgeRejoinPacket,
            CancellationToken token)
        {
            var character = TryGetSelectedCharacter(context);
            if (character is null)
                return null;

            string accountName = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Account
                ?? LocalAccountSnapshot.LocalAccount;

            List<(ushort Opcode, byte[] Body)>? replayFrames = null;
            byte[]? n578MembersBroadcast = null;
            byte[]? n585CostsBroadcast = null;
            byte[]? n577ListBroadcast = null;
            BakalPartyProjectionSnapshot? restoredPartySnap = null;
            List<Guid> otherMembers = [];
            uint resolvedRaidId = 0;

            lock (_gate)
            {
                if (_sessionToRaidId.ContainsKey(context.Session.Id))
                    return null;

                long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                CleanupExpiredEmptyRaidsLocked(nowSec);
                var slotKey = (accountName, character.Id);
                BakalRaidInstance? targetRaid = null;
                BakalDisconnectedSlot? heldSlot = null;

                if (requestedWireRaidId != 0)
                {
                    if (_raidsByWireId.TryGetValue(requestedWireRaidId, out var specified)
                        && specified.CanRestoreDisconnectedMember)
                    {
                        specified.CleanupExpiredDisconnectedSlots(nowSec);
                        if (specified.DisconnectedSlots.TryGetValue(slotKey, out var slot))
                        {
                            targetRaid = specified;
                            heldSlot = slot;
                        }
                    }
                }
                else
                {
                    foreach (var candidate in _raidsByWireId.Values)
                    {
                        if (!candidate.CanRestoreDisconnectedMember)
                            continue;
                        candidate.CleanupExpiredDisconnectedSlots(nowSec);
                        if (candidate.DisconnectedSlots.TryGetValue(slotKey, out var slot))
                        {
                            targetRaid = candidate;
                            heldSlot = slot;
                            break;
                        }
                    }
                }

                if (targetRaid is not null && heldSlot is not null && targetRaid.Members.Count < MaxRaidMembers)
                {
                    byte restoreParty = heldSlot.PartyIndex is >= 1 and <= 3
                        && targetRaid.CountMembersInParty(heldSlot.PartyIndex) < MaxPartyMembers
                        ? heldSlot.PartyIndex
                        : (targetRaid.TryAllocateAutoParty(out byte fallbackParty) ? fallbackParty : (byte)0);

                    if (restoreParty is >= 1 and <= 3)
                    {
                        bool raidWasEmpty = targetRaid.Members.Count == 0;
                        targetRaid.DisconnectedSlots.Remove(slotKey);
                        targetRaid.EmptySinceUnixSec = 0;
                        targetRaid.StopEmptyHoldTimer();
                        byte serverGroup = context.Client110Bridge
                            ? (byte)Client110ChannelDirectoryPackets.DefaultServerGroup
                            : (byte)0;
                        otherMembers = targetRaid.Members.Select(m => m.SessionId).ToList();
                        byte? preferredSlot = restoreParty == heldSlot.PartyIndex ? heldSlot.PartySlot : null;
                        byte allocatedSlot = targetRaid.AllocatePartySlot(restoreParty, preferredSlot, nowSec);
                        var restored = heldSlot.Member with
                        {
                            SessionId = context.Session.Id,
                            Name = character.Name,
                            NameBytes = LocalEntryPackets.EncodeCharacterName(character.Name),
                            Job = checked((sbyte)character.Job),
                            GrowType = character.Gameplay.Progression.GrowType,
                            Level = character.Level,
                            PartyIndex = restoreParty,
                            PartySlot = allocatedSlot,
                            ServerGroup = serverGroup,
                            CombatStats = (ulong[])heldSlot.Member.CombatStats.Clone()
                        };
                        targetRaid.Members.Add(restored);
                        if (raidWasEmpty)
                            targetRaid.LeaderSessionId = context.Session.Id;
                        targetRaid.ReindexPartySlots(restoreParty);
                        _sessionToRaidId[context.Session.Id] = targetRaid.WireRaidId;

                        resolvedRaidId = targetRaid.WireRaidId;
                        replayFrames = BuildActiveSnapshotNoticesLocked(targetRaid, context.Session.Id, context);
                        if (targetRaid.StateRaw == RaidStateCleared)
                        {
                            Guid previousSessionId = heldSlot.Member.SessionId;
                            bool selected = targetRaid.SelectedRewardCardSessions.Remove(previousSessionId);
                            bool pendingReplay = targetRaid.PendingClearResultReplaySessions.Remove(previousSessionId);
                            targetRaid.CardCompletion?.RestoreSession(previousSessionId, restored.SessionId);
                            if (targetRaid.PendingEndingAuctionSessions.Remove(previousSessionId)
                                || targetRaid.Auction is { Closed: false, UsesEndingPresentation: true })
                                targetRaid.PendingEndingAuctionSessions.Add(restored.SessionId);
                            if (selected)
                                targetRaid.SelectedRewardCardSessions.Add(restored.SessionId);
                            else if (targetRaid.CardCompletion is null && (pendingReplay || (heldSlot.DisconnectedBeforeClear && IsRewardEligible(restored))))
                                targetRaid.PendingClearResultReplaySessions.Add(restored.SessionId);
                        }
                        n578MembersBroadcast = Client110BakalRaidPackets.RaidChanged110Members(targetRaid.WireRaidId, BuildMembers110(targetRaid));
                        n585CostsBroadcast = BuildCostNoticeBodyLocked(targetRaid, context);
                        n577ListBroadcast = Client110BakalRaidPackets.RaidList110(BuildAllListRowsLocked());
                        restoredPartySnap = CapturePartyProjectionLocked(targetRaid, restoreParty);
                    }
                }
            }

            if (replayFrames is null || resolvedRaidId == 0)
                return null;

            StartInvaderWaveLoop(resolvedRaidId, context);
            try
            {
                if (acknowledgeRejoinPacket is not null)
                    await SendAckAsync(context, acknowledgeRejoinPacket, Client110BakalRaidPackets.AckAccepted(), token);

                var allMembers = new List<Guid>(otherMembers.Count + 1) { context.Session.Id };
                allMembers.AddRange(otherMembers);

                // 1) 重连者先收全团所有在线成员（含副本战斗中队友）的 N2 Mode0，再收 N578 + N571 + N585 完整快照
                await SyncRaidMembersMode0Async(context, onlinePeers: null, allMembers, [context.Session.Id], sequence, token);
                foreach (var (opcode, body) in replayFrames)
                    await SendNoticeAsync(context, opcode, sequence, body, token);

                // 2) 全团其他在线队友（含副本战斗中队友）先收重连者的 N2 Mode0，再收 N578(Members) + N585(Costs)
                if (otherMembers.Count > 0)
                {
                    BroadcastSingleMemberMode0ToPeers(context, character, otherMembers);
                    var peerUpdates = new List<(ushort Opcode, byte[] Body)>(2);
                    if (n578MembersBroadcast is not null)
                        peerUpdates.Add((Client110BakalRaidPackets.RaidChangedNoticeOpcode, n578MembersBroadcast));
                    if (n585CostsBroadcast is not null)
                        peerUpdates.Add((Client110BakalRaidPackets.CostInfoNoticeOpcode, n585CostsBroadcast));
                    if (peerUpdates.Count > 0)
                        BroadcastBatchToRecipients(context, otherMembers, peerUpdates);
                }
                if (n577ListBroadcast is not null)
                    BroadcastNoticeToPeers(CollectOtherBakalChannelPeers(context), Client110BakalRaidPackets.RaidListNoticeOpcode, n577ListBroadcast);
                await TeleportToCampAsync(context, Client110BakalRaidPackets.MainBaseAreaId, sequence, token,
                    onTownNoticeSent: () => MarkEndingCampReturnSent(context));
                await BroadcastCampVisibilityAsync(context, allMembers, Client110BakalRaidPackets.MainBaseAreaId, sequence, token);
                bool partySynced = true;
                if (restoredPartySnap is not null)
                    partySynced = await PublishPartyRosterIfSafeAsync(restoredPartySnap, context, onlinePeers: null, sequence, token);
                if (!partySynced && restoredPartySnap is not null && HasAnyOnlineMemberInActiveDungeon(restoredPartySnap, context, onlinePeers: null))
                {
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, sequence,
                        LocalServerNoticePackets.Announcement("已恢复巴卡尔攻坚队身份；所在小队正在副本作战，待小队返回营地后将自动恢复小队连接。"), token);
                }
                await ReplayPendingClearResultIfReadyAsync(context, sequence, token, skipEndingMovie: true);
                await ReplayAuctionIfOpenAsync(resolvedRaidId, context, sequence, token);
                await TryOpenAuctionAfterCardsAsync(resolvedRaidId, context, token);
                return resolvedRaidId;
            }
            finally
            {
                StartAuctionTimerLoop(resolvedRaidId, context);
            }
        }

        private async ValueTask ReplayAuctionIfOpenAsync(uint wireRaidId, RouteContext context, ushort sequence,
            CancellationToken token, bool endingCampConfirmed = false)
        {
            List<byte[]> frames = [];
            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid) || raid.WireRaidId != wireRaidId
                    || raid.Auction is not { Closed: false } auction)
                    return;
                if (raid.PendingEndingAuctionSessions.Contains(context.Session.Id)
                    && (!endingCampConfirmed
                        || context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready }
                        || context.Session.Snapshot.Get<LocalChannelState>() is not { Ready: true, PendingPlacement: false }
                        || context.Session.Snapshot.Get<LocalAccountSnapshot>() is { } account
                            && context.Session.Snapshot.Get<LocalTownRecovery>()?.Current(account) == true))
                    return;

                frames.Add(EncodeNotice(Client110BakalRaidPackets.BiddingItemsNoticeOpcode, sequence,
                    Client110BakalRaidPackets.BiddingItems110(auction.WireItems)));
                frames.Add(EncodeNotice(Client110BakalRaidPackets.BiddingJoinStateNoticeOpcode, sequence,
                    Client110BakalRaidPackets.BiddingJoinState(raid.GetRewardParticipants(_clock.GetUtcNow().ToUnixTimeSeconds())
                        .Select(member => new LocalRaidBiddingJoinView(member.CharacterId, Eligible: IsRewardEligible(member))).ToArray())));

                if (auction.UsesEndingPresentation)
                {
                    int prefixCount = auction.CurrentLotIndex + (auction.InBreak ? 1 : 0);
                    for (int i = 0; i < prefixCount; i++)
                        AddStart(auction.Lots[i]);

                    frames.Add(EncodeNotice(Client110BakalRaidPackets.StateNoticeOpcode, sequence,
                        Client110BakalRaidPackets.State(RaidStateAuctionPresentation, 0)));
                    frames.Add(EncodeNotice(Client110BakalRaidPackets.StateNoticeOpcode, sequence,
                        Client110BakalRaidPackets.State(auction.InBreak ? RaidStateAuctionBreak : RaidStateAuctionBid, 0)));
                }

                if (!auction.InBreak && auction.CurrentLot is { Settled: false } lot)
                {
                    AddStart(lot);
                    if (lot.HighestPrice > 0)
                    {
                        frames.Add(EncodeAck(Client110BakalRaidPackets.BiddingBidOpcode, 0,
                            Client110BakalRaidPackets.Ack1901BidAccepted(new LocalRaidBiddingBidView(
                                lot.HighestBidderUid, TruncateBiddingName(lot.HighestBidderNameBytes),
                                checked((byte)auction.CurrentLotIndex), RawA: 0, RawB: 0, Price: lot.HighestPrice, Outcome: 0))));
                    }
                }

                if (context.TrySendBatch is not null
                    && context.TrySendBatchChunked(frames, () => context.Session.Snapshot.Active))
                {
                    raid.PendingEndingAuctionSessions.Remove(context.Session.Id);
                    return;
                }

                void AddStart(BakalAuctionLot lot) => frames.Add(EncodeNotice(
                    Client110BakalRaidPackets.BiddingStartNoticeOpcode, sequence,
                    Client110BakalRaidPackets.BiddingStart(new LocalRaidBiddingStartView(lot.TemplateId, 0, lot.StartPrice))));
            }

            foreach (byte[] frame in frames)
                await context.SendAsync(frame, token);
            lock (_gate)
                if (_raidsByWireId.TryGetValue(wireRaidId, out var raid))
                    raid.PendingEndingAuctionSessions.Remove(context.Session.Id);
        }

        public async ValueTask<RouteResult> HandleSymbolAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadSymbol(packet.Body);
            if (req.KeyRaw == SymbolHardOpening)
                return new("Client110BakalSymbolIgnored", "Palace opening is server controlled");
            byte[]? n570 = null;
            byte[]? dmgN2294 = null;
            bool isPartyDamageSymbol = false;
            List<Guid> memberSessions = [];

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid))
                {
                    if (ApplyPartyDamageSymbolLocked(raid, context, req.KeyRaw, req.ValueRaw, out var dmgN570, out dmgN2294))
                    {
                        isPartyDamageSymbol = true;
                        n570 = dmgN570;
                    }
                    else
                    {
                        if (req.ModeRaw == 2)
                        {
                            raid.Symbols.Remove(req.KeyRaw);
                            raid.LastPublishedSymbols.Remove(req.KeyRaw);
                            n570 = Client110BakalRaidPackets.Symbols([]);
                        }
                        else
                        {
                            raid.Symbols[req.KeyRaw] = req.ValueRaw;
                            n570 = BuildChangedSymbolsN570Locked(raid, [req.KeyRaw]);
                        }
                    }

                    memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                }
            }

            if (n570 is null)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.AckRejected(1), token);
                return new("Client110BakalSymbolRejected");
            }

            await SendAckAsync(context, packet, Client110BakalRaidPackets.AckAccepted(), token);
            await SendNoticeAsync(context, Client110BakalRaidPackets.SymbolsNoticeOpcode, packet.Sequence, n570, token);
            if (isPartyDamageSymbol)
            {
                if (dmgN2294 is not null)
                    await SendNoticeAsync(context, Client110BakalRaidPackets.MonsterInfoNoticeOpcode, packet.Sequence, dmgN2294, token);

                var notices = dmgN2294 is not null
                    ? new (ushort Opcode, byte[] Body)[]
                    {
                        (Client110BakalRaidPackets.SymbolsNoticeOpcode, n570),
                        (Client110BakalRaidPackets.MonsterInfoNoticeOpcode, dmgN2294)
                    }
                    : new (ushort Opcode, byte[] Body)[]
                    {
                        (Client110BakalRaidPackets.SymbolsNoticeOpcode, n570)
                    };
                var otherRecipients = memberSessions.Where(sid => sid != context.Session.Id).ToList();
                BroadcastBatchToRecipients(context, otherRecipients, notices);
            }
            else
            {
                BroadcastNoticeToMembers(context, memberSessions, Client110BakalRaidPackets.SymbolsNoticeOpcode, n570);
            }

            return new("Client110BakalSymbolUpdated", $"key={req.KeyRaw}; val={req.ValueRaw}; mode={req.ModeRaw}");
        }

        // ---------------------------------------------------------------------
        // 2. 开团（C658）：全套 17 图 + N2293/N2294/N2296/N2299 初始化
        // ---------------------------------------------------------------------

        public async ValueTask<RouteResult> HandleStartAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110BakalRaidPackets.ReadStart(packet.Body);
            List<(ushort Opcode, byte[] Body)>? startNotices = null;
            List<Guid> memberSessions = [];
            List<BakalPartyProjectionSnapshot> activePartySnaps = [];
            ushort rejectError = 0;
            string? rejectAnnouncement = null;

            if (EnforceWeeklyQuotas)
            {
                List<(string Account, ushort CharacterId, string Name)> quotaMembers = [];
                lock (_gate)
                {
                    if (TryFindSessionRaidLocked(context.Session.Id, out var checkRaid)
                        && checkRaid.LeaderSessionId == context.Session.Id
                        && checkRaid.StateRaw == RaidStateRecruiting)
                    {
                        foreach (var m in checkRaid.Members)
                            quotaMembers.Add((m.Account, m.CharacterId, m.Name));
                    }
                }
                foreach (var qm in quotaMembers)
                {
                    if (!await HasBakalWeeklyEntryRemainingAsync(qm.Account, qm.CharacterId, token))
                    {
                        await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack658StartRejected(4), token);
                        await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                            LocalServerNoticePackets.Announcement($"{qm.Name} 本周的巴卡尔攻坚战入场次数已用尽，无法开始攻坚。"), token);
                        return new("Client110BakalStartRejected", "err=4;weeklyLimit");
                    }
                }
            }

            uint startedWireRaidId = 0;
            BakalStartAttempt? admission = null;
            lock (_gate)
            {
                if (!TryFindSessionRaidLocked(context.Session.Id, out var raid))
                {
                    rejectError = 1;
                }
                else if (raid.LeaderSessionId != context.Session.Id)
                {
                    rejectError = 2;
                }
                else if (raid.StateRaw != RaidStateRecruiting)
                {
                    rejectError = 3;
                }
                else if (raid.PendingAdmissionId != Guid.Empty)
                {
                    rejectError = 3;
                }
                else if (_options.StrictGates && raid.Members.Count < 4)
                {
                    rejectError = 4;
                }
                else if (raid.Members.Any(m => m.PartyIndex is < 1 or > 3))
                {
                    // 严格对齐 100 级团本逻辑：全员必须先由团长分配到红(1)/黄(2)/绿(3)小队后才允许开始攻坚。
                    rejectError = 6;
                    rejectAnnouncement = "还有攻坚队成员尚未分配队伍，请先分配红/黄/绿小队后再开始攻坚。";
                }
                else
                {
                    raid.ReindexAllPartySlots();
                    bool peersReady = true;
                    for (byte p = 1; p <= 3; p++)
                    {
                        var snap = CapturePartyProjectionLocked(raid, p);
                        if (snap is null)
                            continue;
                        if (snap.Members.Length >= 2)
                        {
                            // 只读校验所有多人分队成员的在线与 C2 端点就绪状态；
                            // 绝不在此处调用 routes.Pair(...) 提前分配中继端口，待门票扣除真正开团后再由 PublishPartyRosterAsync 唯一一次分配。
                            bool anyNativeIdentify = false;
                            int onlineCount = 0;
                            for (int i = 0; i < snap.Members.Length; i++)
                            {
                                var peer = ResolveOnlinePeer(context, onlinePeers: null, snap.Members[i].SessionId);
                                if (peer is null || !peer.Session.Snapshot.Active || peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is null)
                                    continue;
                                onlineCount++;
                                if (peer.NativePeerIdentify is not null)
                                    anyNativeIdentify = true;
                            }
                            if (onlineCount < snap.Members.Length)
                            {
                                peersReady = false;
                                break;
                            }
                            if (anyNativeIdentify)
                            {
                                for (int i = 0; i < snap.Members.Length; i++)
                                {
                                    var peer = ResolveOnlinePeer(context, onlinePeers: null, snap.Members[i].SessionId)!;
                                    if (!TryResolveMemberEndpoint(peer, out _, out _))
                                    {
                                        peersReady = false;
                                        break;
                                    }
                                }
                                if (!peersReady)
                                    break;
                            }
                        }
                        activePartySnaps.Add(snap);
                    }

                    if (!peersReady)
                    {
                        rejectError = 5;
                        rejectAnnouncement = "分队成员的组队连接尚未就绪，请稍后再开始攻坚。";
                    }
                    else if (_options.EnforceEntryTicket && _options.EntryTicketItemId != 0)
                    {
                        startedWireRaidId = raid.WireRaidId;
                        var members = new List<BakalStartMember>(raid.Members.Count);
                        foreach (var member in raid.Members)
                        {
                            var peer = ResolveOnlinePeer(context, onlinePeers: null, member.SessionId);
                            var snapshot = peer?.Session.Snapshot;
                            var account = snapshot?.Get<LocalAccountSnapshot>();
                            if (peer is null || snapshot is not { Active: true }
                                || account?.Selected is not { } selected || selected.Id != member.CharacterId
                                || account.Account != member.Account || account.OwnerGuid != member.SessionId)
                            {
                                rejectError = 5;
                                rejectAnnouncement = "有攻坚队成员处于离线状态，无法扣除入场门票并开始攻坚。";
                                break;
                            }
                            var scope = new LocalCommerceOwnerScope(account.Account, account.OwnerGuid, account.Epoch,
                                selected.Id, snapshot.Get<LocalChannelState>()?.SelectionGeneration ?? 0);
                            var target = new Client110EndgameEntryCostHelper.MemberTarget(peer, member.Account,
                                member.CharacterId, selected.Name, member.SessionId == context.Session.Id ? packet.Sequence : (ushort)0, scope);
                            members.Add(new(member.PartyIndex, member.PartySlot, target));
                        }
                        if (rejectError == 0)
                        {
                            admission = new(Guid.NewGuid(), raid, context.Session.Id, raid.RunEpoch,
                                raid.Parties.Select(p => p.RosterVersion).ToArray(), members);
                            raid.PendingAdmissionId = admission.Id;
                        }
                    }
                    else
                    {
                        long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                        bool useCountdown = _options.StartCountdownSeconds > 0;
                        raid.RunEpoch++;
                        raid.ChargedTicketMembers.Clear();
                        raid.StartRaid(nowSec, _options.RaidDurationSeconds, startInPreparingState: useCountdown, maxPotionCount: _options.MaxPotionCount);
                        startedWireRaidId = raid.WireRaidId;
                        startNotices = useCountdown
                            ? BuildPrepareStartNoticesLocked(raid, _options.StartCountdownSeconds)
                            : BuildStartNoticesLocked(raid, context);
                        memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                    }
                }
            }

            if (admission is not null)
            {
                var confirmed = new List<(Client110EndgameEntryCostHelper.MemberTarget Target, LocalCommerceOutcome Outcome)>();
                bool committed = false;

                bool IsAdmissionCurrent()
                {
                    lock (_gate)
                        return !token.IsCancellationRequested && IsStartAttemptCurrentLocked(admission);
                }

                try
                {
                    var charge = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
                        admission.Members.Select(m => m.Target).ToArray(),
                        deliveryKeyPrefix: $"bakal:entry:{admission.Id:N}",
                        contentName: "机械崛起：巴卡尔攻坚战",
                        fatigueCost: 0,
                        requiredTickets: [_options.EntryTicketItemId],
                        optionalTickets: default,
                        freeFatigueTickets: default,
                        missingTicketAnnouncementSuffix: "缺少巴卡尔入场道具「不灭之火花意志」（可在超世界/巴卡尔攻坚战商店消耗 50 个金绿柱石购买礼盒开启获得）。",
                        now: _clock.GetUtcNow(),
                        token: CancellationToken.None,
                        isAdmissionCurrent: IsAdmissionCurrent,
                        deferAdmissionSync: (target, outcome) => confirmed.Add((target, outcome)));

                    lock (_gate)
                    {
                        if (token.IsCancellationRequested || !IsStartAttemptCurrentLocked(admission))
                        {
                            rejectError = 3;
                            rejectAnnouncement = "攻坚队状态已变更，请重新确认编队后开始攻坚。";
                        }
                        else if (!charge.Success)
                        {
                            rejectError = 7;
                            rejectAnnouncement = charge.FailureAnnouncement ?? "攻坚队成员缺少巴卡尔入场道具「不灭之火花意志」。";
                        }
                        else
                        {
                            var raid = admission.Raid;
                            long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                            bool useCountdown = _options.StartCountdownSeconds > 0;
                            raid.RunEpoch++;
                            raid.AdmissionId = admission.Id;
                            raid.ChargedTicketMembers.Clear();
                            raid.ChargedTicketMembers.AddRange(charge.ChargedTickets);
                            raid.StartRaid(nowSec, _options.RaidDurationSeconds, startInPreparingState: useCountdown,
                                maxPotionCount: _options.MaxPotionCount);
                            committed = true;
                            startNotices = useCountdown
                                ? BuildPrepareStartNoticesLocked(raid, _options.StartCountdownSeconds)
                                : BuildStartNoticesLocked(raid, context);
                            memberSessions = raid.Members.Select(m => m.SessionId).ToList();
                        }
                    }
                }
                finally
                {
                    lock (_gate)
                    {
                        if (!committed)
                        {
                            foreach (var (target, outcome) in confirmed)
                            {
                                if (outcome.ConsumedTicketId == 0)
                                    continue;
                                EnqueueRewardLocked(target.Account, target.CharacterId, new Client110LegionRewardGrant(
                                    DeliveryKey: $"bakal:rollback-ticket:{admission.Id:N}:{target.CharacterId}",
                                    ContentCode: "bakal-retry-ticket",
                                    MailSender: "联合军司令伊列娜",
                                    MailTitle: "巴卡尔攻坚战入场券退还",
                                    MailBody: "本次未能开启攻坚战，现已退还您的「不灭之火花意志」。",
                                    Gold: 0,
                                    Items: [(outcome.ConsumedTicketId, 1u)]));
                            }
                        }

                        admission.Raid.PendingAdmissionId = Guid.Empty;
                    }
                }

                foreach (var (target, outcome) in confirmed)
                {
                    var snapshot = target.Context.Session.Snapshot;
                    if (snapshot.Active && target.ExpectedScope!.Matches(snapshot.Get<LocalAccountSnapshot>(), snapshot.Get<LocalChannelState>()))
                    {
                        await Client110EndgameEntryCostHelper.SyncAfterAdmissionAsync(target,
                            outcome with { Assets = snapshot.Get<LocalAssetsSnapshot>() }, token, bestEffort: true);
                    }
                }

                if (!committed)
                {
                    foreach (var (target, _) in confirmed)
                    {
                        if (HasPendingRewards(target.Context))
                            await FlushPendingRewardsIfReadyAsync(target.Context, target.Sequence, token);
                    }
                }
            }

            if (startNotices is null)
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.Ack658StartRejected(rejectError), token);
                if (rejectAnnouncement is not null)
                    await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                        LocalServerNoticePackets.Announcement(rejectAnnouncement), token);
                return new("Client110BakalStartRejected", $"err={rejectError}");
            }

            if (EnforceWeeklyQuotas)
            {
                List<(string Account, ushort CharacterId)> startedMembers = [];
                lock (_gate)
                {
                    if (_raidsByWireId.TryGetValue(startedWireRaidId, out var startedRaid))
                    {
                        foreach (var m in startedRaid.Members)
                            startedMembers.Add((m.Account, m.CharacterId));
                    }
                }
                await RecordBakalWeeklyEntriesAsync(startedMembers, token);
            }

            try
            {
                await SendAckAsync(context, packet, Client110BakalRaidPackets.AckAccepted(), token);
                foreach (var (opcode, body) in startNotices)
                    await SendNoticeAsync(context, opcode, packet.Sequence, body, token);

                BroadcastBatchToMembers(context, memberSessions, startNotices);

                // 为所有有效分队刷新原生小队与 P2P 投影（先清理残留的普通 LocalPartyWorld 组队，避免小队 ID 与外层路由冲突）
                await ClearResidualOrdinaryPartiesAsync(context, memberSessions, token);
                for (int i = 0; i < activePartySnaps.Count; i++)
                    await PublishPartyRosterAsync(activePartySnaps[i], context, onlinePeers: null, packet.Sequence, token);
            }
            finally
            {
                if (_options.StartCountdownSeconds > 0)
                    ScheduleStartCountdownCompletion(startedWireRaidId, context, _options.StartCountdownSeconds);
                else
                    StartInvaderWaveLoop(startedWireRaidId, context);
            }

            if (_options.StartCountdownSeconds > 0)
            {
                // 国服两阶段开团：先在等待区播放 3 秒倒计时（State=1 + N581）并同步完成小队 P2P 握手；
                // 3 秒倒计时结束后再正式切 State=2、下发攻坚战况详情、传送全员入主营地 Area 2 并启动出兵波次。
                await context.RecordResultAsync("Client110BakalRaidPreparing",
                    $"members={memberSessions.Count}; countdown={_options.StartCountdownSeconds}");
                return new("Client110BakalRaidStarted", $"dungeons={_dungeons.Length}; countdown={_options.StartCountdownSeconds}");
            }

            // 按原生 bakal.etc [WAITING ROOM] 152 2，开团后将全员服务端坐标与客户端画面同步切入主营地 Area 2（门控 198）。
            await TeleportToCampAsync(context, Client110BakalRaidPackets.MainBaseAreaId, packet.Sequence, token);
            foreach (Guid sid in memberSessions)
            {
                if (sid == context.Session.Id)
                    continue;
                var peer = context.OnlinePeer(sid);
                if (peer is not null && peer.Session.Snapshot.Active)
                    await TeleportPeerToCampAsync(peer, Client110BakalRaidPackets.MainBaseAreaId, token);
            }
            // 开团全员进入主营地后立即互发 N2 Mode 0 + N23 (AreaState|1)，确保同营地队友立即同屏可见并可点击菜单。
            await BroadcastCampVisibilityAsync(context, memberSessions, Client110BakalRaidPackets.MainBaseAreaId, packet.Sequence, token);

            await context.RecordResultAsync("Client110BakalRaidStarted", $"members={memberSessions.Count}; dungeons={_dungeons.Length}");
            return new("Client110BakalRaidStarted", $"dungeons={_dungeons.Length}");
        }

        private bool IsStartAttemptCurrentLocked(BakalStartAttempt attempt)
        {
            var raid = attempt.Raid;
            if (!_raidsByWireId.TryGetValue(raid.WireRaidId, out var current) || !ReferenceEquals(raid, current)
                || raid.StateRaw != RaidStateRecruiting || raid.LeaderSessionId != attempt.LeaderSessionId
                || raid.PendingAdmissionId != attempt.Id || raid.RunEpoch != attempt.RunEpoch
                || raid.Members.Count != attempt.Members.Count)
                return false;

            for (int i = 0; i < raid.Parties.Length; i++)
            {
                if (raid.Parties[i].RosterVersion != attempt.PartyRosterVersions[i])
                    return false;
            }

            for (int i = 0; i < raid.Members.Count; i++)
            {
                var member = raid.Members[i];
                var captured = attempt.Members[i];
                var target = captured.Target;
                var snapshot = target.Context.Session.Snapshot;
                if (target.Context.Session.Id != member.SessionId || target.Account != member.Account
                    || target.CharacterId != member.CharacterId || captured.PartyIndex != member.PartyIndex
                    || captured.PartySlot != member.PartySlot || !snapshot.Active
                    || !target.ExpectedScope!.Matches(snapshot.Get<LocalAccountSnapshot>(), snapshot.Get<LocalChannelState>()))
                    return false;
            }
            return true;
        }

        private sealed record BakalStartMember(byte PartyIndex, byte PartySlot, Client110EndgameEntryCostHelper.MemberTarget Target);
        private sealed record BakalStartAttempt(Guid Id, BakalRaidInstance Raid, Guid LeaderSessionId, uint RunEpoch,
            long[] PartyRosterVersions, List<BakalStartMember> Members);

        private void ScheduleStartCountdownCompletion(uint wireRaidId, RouteContext referenceContext, uint countdownSeconds)
        {
            CancellationTokenSource cts;
            CancellationToken ct;
            lock (_gate)
            {
                if (!_raidsByWireId.TryGetValue(wireRaidId, out var raid) || raid.StateRaw != RaidStatePreparing)
                    return;
                if (raid.StartCountdownCts is { } oldCts)
                {
                    try { oldCts.Cancel(); } catch { }
                    try { oldCts.Dispose(); } catch { }
                }
                cts = new CancellationTokenSource();
                ct = cts.Token;
                raid.StartCountdownCts = cts;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(countdownSeconds), _clock, ct);
                    await CompleteStartCountdownAsync(wireRaidId, referenceContext, ct, cts);
                }
                catch (OperationCanceledException)
                {
                    // 团已解散或提前结束
                }
                catch
                {
                    // 后台倒计时任务异常绝不拖垮主服进程
                }
            }, CancellationToken.None);
        }

        internal async ValueTask<bool> CompleteStartCountdownAsync(
            uint wireRaidId,
            RouteContext referenceContext,
            CancellationToken token,
            CancellationTokenSource? expectedCountdown = null)
        {
            List<(ushort Opcode, byte[] Body)> combatNotices;
            List<Guid> memberSessions;

            lock (_gate)
            {
                if (!_raidsByWireId.TryGetValue(wireRaidId, out var raid) || raid.StateRaw != RaidStatePreparing
                    || (expectedCountdown is not null && !ReferenceEquals(raid.StartCountdownCts, expectedCountdown)))
                    return false;

                if (raid.StartCountdownCts is { } cts)
                {
                    raid.StartCountdownCts = null;
                    if (expectedCountdown is null)
                        cts.Cancel();
                    cts.Dispose();
                }

                long nowSec = _clock.GetUtcNow().ToUnixTimeSeconds();
                raid.PromotePreparingToRunning(nowSec);
                StartInvaderWaveLoop(wireRaidId, referenceContext);
                if (raid.Members.Count == 0)
                    return true;

                combatNotices = BuildCombatActivatedNoticesLocked(raid);
                memberSessions = raid.Members.Select(m => m.SessionId).ToList();
            }

            var frames = new byte[combatNotices.Count][];
            for (int i = 0; i < combatNotices.Count; i++)
                frames[i] = EncodeNotice(combatNotices[i].Opcode, 0, combatNotices[i].Body);

            RouteContext? anchorPeer = null;
            for (int i = 0; i < memberSessions.Count; i++)
            {
                Guid sid = memberSessions[i];
                var peer = sid == referenceContext.Session.Id ? referenceContext : referenceContext.OnlinePeer(sid);
                if (peer is null || !peer.Session.Snapshot.Active)
                    continue;
                anchorPeer ??= peer;
                if (peer.TrySendBatch is not null)
                {
                    peer.TrySendBatchChunked(frames, () => peer.Session.Snapshot.Active);
                }
                else
                {
                    for (int k = 0; k < frames.Length; k++)
                        await peer.SendAsync(frames[k], token);
                }
            }

            for (int i = 0; i < memberSessions.Count; i++)
            {
                Guid sid = memberSessions[i];
                var peer = sid == referenceContext.Session.Id ? referenceContext : referenceContext.OnlinePeer(sid);
                if (peer is null || !peer.Session.Snapshot.Active)
                    continue;
                // 已在备战房间（Town 152, Area 2）的成员无需重复传送，避免原地黑屏重载
                var pos = peer.Session.Snapshot.Get<LocalChannelState>()?.Position;
                if (pos is { Town: var curTown, Area: var curArea }
                    && curTown == _options.TownId
                    && curArea == Client110BakalRaidPackets.MainBaseAreaId)
                {
                    continue;
                }
                if (peer.TrySendBatch is not null)
                    await TeleportPeerToCampAsync(peer, Client110BakalRaidPackets.MainBaseAreaId, token);
                else
                    await TeleportToCampAsync(peer, Client110BakalRaidPackets.MainBaseAreaId, sequence: 0, token);
            }

            await BroadcastCampVisibilityAsync(anchorPeer ?? referenceContext, memberSessions, Client110BakalRaidPackets.MainBaseAreaId, sequence: 0, token);
            return true;
        }

        private async ValueTask ClearResidualOrdinaryPartiesAsync(
            RouteContext sender,
            IReadOnlyList<Guid> memberSessions,
            CancellationToken token)
        {
            if (_parties is null)
                return;

            for (int i = 0; i < memberSessions.Count; i++)
            {
                Guid sid = memberSessions[i];
                var peer = sid == sender.Session.Id ? sender : sender.OnlinePeer(sid);
                if (peer is null || !peer.Session.Snapshot.Active)
                    continue;
                var identity = LocalPartyModule.CaptureScope(peer.Session, peer.ChannelId, ready: false);
                if (identity is null)
                    continue;
                var existing = _parties.For(identity);
                if (existing is null)
                    continue;
                try
                {
                    await _parties.LeaveAsync(identity, token);
                }
                catch
                {
                    // 清理残留普通小队失败不阻断巴卡尔开团
                }
            }
        }

        /// <summary>
        /// 判断小队快照中是否存在任意在线成员正处于活跃副本（Loading 或 Ready）或退图回营切城恢复中（LocalTownRecovery）。
        /// 副本战斗中或切城黑屏恢复完成（C35）前若强行重发城镇级 N11 -> N9 -> N11 -> N26，
        /// 客户端会重建 PeerTransport 或吞掉 C2115 探测，导致 3s 超时把全队强行锁死在 :11003 TCP 中继而严重卡顿。
        /// </summary>
        private static bool HasAnyOnlineMemberInActiveDungeon(
            BakalPartyProjectionSnapshot snap,
            RouteContext? sender,
            IReadOnlyList<RouteContext>? onlinePeers)
        {
            for (int i = 0; i < snap.Members.Length; i++)
            {
                var peer = ResolveOnlinePeer(sender, onlinePeers, snap.Members[i].SessionId);
                if (peer is null || !peer.Session.Snapshot.Active)
                    continue;
                if (peer.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading or LocalDungeonPhase.Ready })
                    return true;
                if (peer.Session.Snapshot.Get<LocalAccountSnapshot>() is { } peerAccount
                    && peer.Session.Snapshot.Get<LocalTownRecovery>()?.Current(peerAccount) == true)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 仅当小队剩余在线成员全员处于营地/城镇（无人在活跃副本 Loading/Ready 中）时下发整套小队与 P2P 投影；
        /// 若仍有同队成员正在副本内作战，则严格遵守“战斗禁 N9”铁律，置 PendingRosterRefresh=true 并清空已发布签名；
        /// 当小队长在战斗中变更（emitHostTransferIfInDungeon=true）时，单独向同队在线成员补发 N26(LeaderSlot) 完成 P2P Host 无缝切换。
        /// </summary>
        private async ValueTask<bool> PublishPartyRosterIfSafeAsync(
            BakalPartyProjectionSnapshot? snap,
            RouteContext? sender,
            IReadOnlyList<RouteContext>? onlinePeers,
            ushort sequence,
            CancellationToken token,
            bool emitHostTransferIfInDungeon = false)
        {
            if (snap is null || snap.Members.IsEmpty)
                return true;

            if (HasAnyOnlineMemberInActiveDungeon(snap, sender, onlinePeers))
            {
                lock (_gate)
                {
                    if (_raidsByWireId.TryGetValue(snap.WireRaidId, out var raid)
                        && snap.PartyIndex is >= 1 and <= 3)
                    {
                        var party = raid.Parties[snap.PartyIndex - 1];
                        party.PublishedRosterSignature = null;
                        party.PendingRosterRefresh = true;
                    }
                }
                if (emitHostTransferIfInDungeon)
                    await SendPartyHostTransferAsync(snap, sender, onlinePeers, sequence, token);
                return false;
            }

            bool published = await PublishPartyRosterAsync(snap, sender, onlinePeers, sequence, token);
            if (!published)
            {
                lock (_gate)
                {
                    if (_raidsByWireId.TryGetValue(snap.WireRaidId, out var raid)
                        && snap.PartyIndex is >= 1 and <= 3)
                    {
                        raid.Parties[snap.PartyIndex - 1].PendingRosterRefresh = true;
                    }
                }
            }
            return published;
        }

        /// <summary>
        /// 检查小队剩余在线成员是否全部已明确拥有 LocalDungeonState 且均已处于 Idle（即全员已退出副本回营地）。
        /// 纯协议单测未挂载 LocalDungeonState（为 null）时返回 false，避免误清测试态 ActiveDungeonId。
        /// </summary>
        private static bool HasAllOnlineMembersExplicitlyIdleInDungeon(
            BakalRaidInstance raid,
            byte partyIndex,
            RouteContext? sender,
            IReadOnlyList<RouteContext>? onlinePeers)
        {
            bool anyOnline = false;
            for (int i = 0; i < raid.Members.Count; i++)
            {
                var member = raid.Members[i];
                if (member.PartyIndex != partyIndex)
                    continue;
                var peer = ResolveOnlinePeer(sender, onlinePeers, member.SessionId);
                if (peer is null || !peer.Session.Snapshot.Active)
                    continue;
                anyOnline = true;
                if (peer.Session.Snapshot.Get<LocalDungeonState>() is not { Phase: LocalDungeonPhase.Idle })
                    return false;
            }
            return anyOnline;
        }

        /// <summary>向不含发送者本人的目标会话列表批量广播通知（即使剩余仅 1 名成员也正常投递）。</summary>
        private static void BroadcastBatchToRecipients(
            RouteContext sender,
            IReadOnlyList<Guid> recipientSessions,
            IReadOnlyList<(ushort Opcode, byte[] Body)> notices)
        {
            if (recipientSessions.Count == 0 || notices.Count == 0)
                return;

            var frames = new byte[notices.Count][];
            for (int i = 0; i < notices.Count; i++)
                frames[i] = EncodeNotice(notices[i].Opcode, 0, notices[i].Body);

            for (int i = 0; i < recipientSessions.Count; i++)
            {
                Guid sid = recipientSessions[i];
                if (sid == sender.Session.Id)
                    continue;
                var peer = sender.OnlinePeer(sid);
                if (peer is not null && peer.Session.Snapshot.Active)
                    peer.TrySendBatchChunked(frames, () => peer.Session.Snapshot.Active);
            }
        }

        // ---------------------------------------------------------------------
        // 3. 大地图实时联动：C1634 / C2071 / C2073 / C2070 / C2069 / C2088
        // ---------------------------------------------------------------------

    }
}

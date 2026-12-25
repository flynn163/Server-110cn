using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110NoblesseCodeModule
{
    // 110CN PVF etc/dungeonetc/antievilinfo.etc [channel kind] 80 实证分难度名望线
    internal static readonly uint[] NoblesseFameByDifficulty = [16880u, 23788u, 27483u];

    internal static uint ResolveNoblesseRequiredFame(int difficulty)
        => NoblesseFameByDifficulty[Math.Clamp(difficulty, 0, NoblesseFameByDifficulty.Length - 1)];

    private static Client110NoblessePersistedState ExportPersistedStateLocked(BoardSessionState state, uint activeCharId)
    {
        var teams = ImmutableArray.CreateBuilder<Client110NoblessePersistedTeam>(10);
        for (int t = 0; t < 10; t++)
        {
            int[] members = new int[4];
            for (int s = 0; s < 4; s++)
                members[s] = state.Teams[t][s].IsValid ? state.Teams[t][s].CharacNo : -1;
            teams.Add(new Client110NoblessePersistedTeam(t, members));
        }

        var rewardSlots = ImmutableArray.CreateBuilder<Client110NoblessePersistedRewardSlot>(4);
        for (int i = 0; i < 4; i++)
            rewardSlots.Add(new Client110NoblessePersistedRewardSlot(
                state.RewardSlots[i].CharacNo,
                checked((byte)Math.Clamp(state.RewardSlots[i].RewardSlotCount, 0, byte.MaxValue))));

        var loots = ImmutableArray.CreateBuilder<Client110NoblessePersistedLoot>(state.LootItems.Count);
        foreach (var l in state.LootItems)
            loots.Add(new Client110NoblessePersistedLoot(l.ItemId, l.Count, l.Wire188));

        var areas = ImmutableArray.CreateBuilder<Client110NoblessePersistedArea>(48);
        if (state.BoardInitialized)
        {
            for (int i = 0; i < 48; i++)
            {
                var a = state.Areas[i];
                areas.Add(new Client110NoblessePersistedArea(
                    checked((uint)a.AreaIndex),
                    unchecked((uint)a.NodeType),
                    unchecked((uint)a.ContentIndex),
                    unchecked((uint)a.BossHpRate),
                    a.IsCleared,
                    a.IsVisited,
                    a.SubParam < 0 ? (byte)255 : checked((byte)Math.Clamp(a.SubParam, 0, 254))));
            }
        }

        var membersOut = ImmutableArray.CreateBuilder<Client110NoblessePersistedMember>(4);
        for (int i = 0; i < 4; i++)
        {
            var m = state.Members[i];
            membersOut.Add(new Client110NoblessePersistedMember(
                m.CharacNo,
                unchecked((uint)m.HpRate),
                m.IsDeadOrDisabled,
                unchecked((uint)m.MpRate),
                (uint)Client110NoblesseCodePackets.FullHpMpRate));
        }

        var encodedBuffs = ImmutableArray.CreateBuilder<uint>(state.Buffs.Count * 3);
        foreach (var b in state.Buffs)
        {
            encodedBuffs.Add(unchecked((uint)b.BuffType));
            encodedBuffs.Add(unchecked((uint)b.BuffValue));
            encodedBuffs.Add(unchecked((uint)b.RemainCount));
        }

        return new Client110NoblessePersistedState
        {
            ActiveCharacterId = activeCharId,
            SelectedTeamIndex = state.SelectedTeamIndex,
            Teams = teams.ToImmutable(),
            RewardSlots = rewardSlots.ToImmutable(),
            LootItems = loots.ToImmutable(),
            RoomState = checked((byte)Math.Clamp(state.RoomState, 0, 255)),
            Difficulty = state.Difficulty,
            StateTimestamp = state.StateTimestamp,
            CurrentAreaIndex = checked((uint)Math.Clamp(state.CurrentAreaIndex, 0, 47)),
            BoardInitialized = state.BoardInitialized,
            Areas = areas.ToImmutable(),
            Members = membersOut.ToImmutable(),
            Buffs = encodedBuffs.ToImmutable(),
            ActiveMemberIndex = state.ActiveMemberIndex,
            ActiveDungeonId = state.ActiveDungeonId,
            LastRunSucceeded = state.LastRunSucceeded,
            UsedEnhancedTicket = state.UsedEnhancedTicket,
            RunCounter = checked((int)state.RunCounter),
            RewardRunId = state.RewardRunId,
            RewardDeliverySequence = state.RewardDeliverySequence
        };
    }

    private static void ApplyPersistedStateLocked(BoardSessionState state, Client110NoblessePersistedState saved)
    {
        if (!saved.HasSavedData)
            return;

        state.SelectedTeamIndex = Math.Clamp(saved.SelectedTeamIndex, 0, 9);
        if (!saved.Teams.IsDefaultOrEmpty)
        {
            foreach (var t in saved.Teams)
            {
                if (t.Index is < 0 or >= 10 || t.MemberCharacNos is null)
                    continue;
                for (int s = 0; s < 4; s++)
                {
                    int cno = s < t.MemberCharacNos.Length ? t.MemberCharacNos[s] : -1;
                    state.Teams[t.Index][s] = cno >= 0
                        ? new Client110NoblesseMemberKey(DefaultServerId, 0u, cno)
                        : Client110NoblesseMemberKey.Empty;
                }
            }
        }

        state.ResetRewardSlots();
        if (!saved.RewardSlots.IsDefaultOrEmpty)
        {
            for (int i = 0; i < Math.Min(4, saved.RewardSlots.Length); i++)
            {
                var rs = saved.RewardSlots[i];
                state.RewardSlots[i] = rs.CharacNo >= 0
                    ? new Client110NoblesseRewardSlot(DefaultServerId, 0u, rs.CharacNo, rs.RewardSlotCount)
                    : Client110NoblesseRewardSlot.Empty;
            }
        }

        state.LootItems.Clear();
        if (!saved.LootItems.IsDefaultOrEmpty)
        {
            foreach (var l in saved.LootItems)
            {
                byte[] wire = l.Wire188 is { Length: 188 } ? l.Wire188 : Client110BakalRaidPackets.BuildDefaultBiddingItemCore188(l.ItemId, l.Count);
                state.LootItems.Add((l.ItemId, l.Count, wire));
            }
        }

        state.RoomState = saved.RoomState;
        state.Difficulty = Math.Clamp(saved.Difficulty, 0, 2);
        state.StateTimestamp = saved.StateTimestamp;
        state.CurrentAreaIndex = (int)Math.Min(47u, saved.CurrentAreaIndex);
        state.BoardInitialized = saved.BoardInitialized;
        state.InDungeonCombat = false;
        state.PendingTownBoardRefresh = false;
        state.ActiveMemberIndex = Math.Clamp(saved.ActiveMemberIndex, 0, 3);
        state.ActiveDungeonId = 0;
        state.LastRunSucceeded = saved.LastRunSucceeded;
        state.UsedEnhancedTicket = saved.UsedEnhancedTicket;
        state.RunCounter = (uint)Math.Max(0, saved.RunCounter);
        state.RewardRunId = saved.RewardRunId;
        state.RewardDeliverySequence = saved.RewardDeliverySequence;

        if (saved.BoardInitialized && !saved.Areas.IsDefaultOrEmpty && saved.Areas.Length == 48)
        {
            for (int i = 0; i < 48; i++)
            {
                var a = saved.Areas[i];
                state.Areas[i] = new Client110NoblesseAreaInfo(
                    AreaIndex: i,
                    NodeType: unchecked((int)a.EventType),
                    ContentIndex: unchecked((int)a.EventId),
                    IsVisited: a.HiddenFlag,
                    SubParam: a.ClearStage == 255 ? -1 : a.ClearStage,
                    IsCleared: a.IsCleared,
                    BossHpRate: unchecked((int)a.DungeonId),
                    ExpandHp0: 0,
                    ExpandHp1: 0,
                    ExpandHp2: 0);
            }
        }

        if (!saved.Members.IsDefaultOrEmpty)
        {
            for (int i = 0; i < Math.Min(4, saved.Members.Length); i++)
            {
                var m = saved.Members[i];
                state.Members[i] = m.CharacNo >= 0
                    ? new Client110NoblesseRoomMember(
                        DefaultServerId, 0u, m.CharacNo,
                        HpRate: unchecked((int)m.CurHp),
                        MpRate: unchecked((int)m.CurMp),
                        IsDeadOrDisabled: checked((byte)Math.Clamp(m.MaxHp, 0u, 1u)))
                    : Client110NoblesseRoomMember.Empty;
            }
        }

        state.Buffs.Clear();
        if (!saved.Buffs.IsDefaultOrEmpty)
        {
            for (int i = 0; i + 2 < saved.Buffs.Length; i += 3)
            {
                state.Buffs.Add(new Client110NoblesseBuffEntry(
                    unchecked((int)saved.Buffs[i]),
                    unchecked((int)saved.Buffs[i + 1]),
                    unchecked((int)saved.Buffs[i + 2])));
            }
        }
    }

    private static LocalCommerceOwnerScope? CaptureBoardOwner(RouteContext context, uint characterId)
    {
        var snapshot = context.Session.Snapshot;
        return snapshot.Active && snapshot.Get<LocalAccountSnapshot>() is { Selected: { } actor } account
            && actor.Id == characterId && LocalEntryRules.Owns(account, context.Session.Id)
            ? new(account.Account, account.OwnerGuid, account.Epoch, actor.Id,
                snapshot.Get<LocalChannelState>()?.SelectionGeneration ?? 0) : null;
    }

    private static async ValueTask HydrateNoblesseStateAsync(
        RouteContext context,
        uint characterId,
        BoardSessionState state,
        RuntimeState runtime,
        CancellationToken token)
    {
        if (runtime.AdvancedStore is not { } store)
            return;
        if (CaptureBoardOwner(context, characterId) is not { } owner)
            return;

        lock (state.SyncRoot)
        {
            if (state.HydratedFromStore && state.HydratedOwner == owner)
                return;
        }

        try
        {
            var saved = await store.ReadNoblesseAsync(owner.Account, token);
            if (owner != CaptureBoardOwner(context, characterId)
                || saved.LastRunSucceeded && saved.ActiveCharacterId != characterId)
                return;
            lock (state.SyncRoot)
            {
                if (!state.HydratedFromStore || state.HydratedOwner != owner)
                {
                    if (saved.HasSavedData)
                        ApplyPersistedStateLocked(state, saved);
                    state.HydratedFromStore = true;
                    state.HydratedOwner = owner;
                    state.PendingVictorySave = false;
                }
            }
        }
        catch (LocalEntryPersistenceException)
        {
            // Entering town is still possible, but no board edit may overwrite a failed read.
        }
    }

    private static async ValueTask PersistNoblesseStateAsync(
        RouteContext context,
        uint characterId,
        BoardSessionState state,
        RuntimeState runtime,
        CancellationToken token)
    {
        if (runtime.AdvancedStore is not { } store)
            return;
        if (CaptureBoardOwner(context, characterId) is not { } owner)
            return;

        Client110NoblessePersistedState snapshot;
        lock (state.SyncRoot)
        {
            if (state.HydratedOwner != owner) return;
            snapshot = ExportPersistedStateLocked(state, characterId);
        }
        try
        {
            var saved = await store.MutateNoblesseAsync(owner.Account, previous =>
            {
                // A late room update cannot restore a board consumed by another session.
                if (previous.RewardDeliverySequence > snapshot.RewardDeliverySequence
                    || previous.RunCounter > snapshot.RunCounter
                    || previous.RunCounter == snapshot.RunCounter && previous.RewardRunId != snapshot.RewardRunId
                    || previous.LastRunSucceeded && previous.ActiveCharacterId != characterId)
                    return previous;
                return snapshot;
            }, token);
            lock (state.SyncRoot)
            {
                if (state.HydratedOwner != owner) return;
                if (!ReferenceEquals(saved, snapshot)) state.HydratedOwner = null;
                else state.PendingVictorySave = false;
            }
        }
        catch (LocalEntryPersistenceException)
        {
            lock (state.SyncRoot)
                if (snapshot.LastRunSucceeded && state.HydratedOwner == owner)
                    state.PendingVictorySave = true;
        }
    }

    private static async ValueTask<Client110NoblesseMemberInventory> BuildMemberInventorySummaryAsync(
        string? accountName,
        int memberCharacNo,
        uint currentCharacterId,
        LocalAssetsSnapshot? currentAssets,
        RuntimeState runtime,
        CancellationToken token)
    {
        LocalAssetsSnapshot? targetAssets = null;
        if (memberCharacNo == currentCharacterId)
        {
            targetAssets = currentAssets;
        }
        else if (memberCharacNo is > 0 and <= ushort.MaxValue
            && runtime.AdvancedStore is { } store
            && !string.IsNullOrWhiteSpace(accountName))
        {
            try
            {
                targetAssets = await store.ReadAccountCharacterAssetsAsync(accountName, checked((ushort)memberCharacNo), token);
            }
            catch
            {
                targetAssets = null;
            }
        }

        if (targetAssets is not null)
        {
            // Serve100 穿戴装备槽 Location = 3（与 Client110AssetsSkillsModule.ProjectBagAsync / BuildWornRestoreAfterMode1 一致）
            var equippedViews = Client110AssetsSkillsModule.BuildBagViews(targetAssets, location: 3);
            if (equippedViews.Length > 0)
            {
                var slotFlags = ImmutableArray.CreateBuilder<(ushort SlotIndex, byte SlotState)>(equippedViews.Length);
                var rows188 = ImmutableArray.CreateBuilder<byte[]>(equippedViews.Length);
                foreach (var view in equippedViews)
                {
                    slotFlags.Add((view.Slot, 1));
                    rows188.Add(Client110AssetsPackets.ItemRow(view));
                }
                return new Client110NoblesseMemberInventory(
                    HeaderFlag: 0x11u,
                    HeaderSub: 0,
                    SlotFlags: slotFlags.MoveToImmutable(),
                    EquippedItems188: rows188.MoveToImmutable());
            }
        }
        return new Client110NoblesseMemberInventory();
    }

    /// <summary>
    /// Freeze all recipients and batches before performing the one board transaction.
    /// </summary>
    private static async ValueTask<bool> TryDeliverLootMailByRecipientAsync(
        RouteContext context,
        LocalCommerceOwnerScope owner,
        Client110NoblessePersistedState board,
        int nowUnix,
        List<(int MemberIdx, int CharacNo, uint ItemId, uint Count)> chosenLoots,
        ImmutableArray<(uint ItemId, uint Count)> clearMaterials,
        RuntimeState runtime,
        CancellationToken token)
    {
        if (runtime.ItemTemplates is not { } templates || owner != CaptureBoardOwner(context, owner.CharacterId))
            return false;
        int deliverySeq = checked(board.RewardDeliverySequence + 1);
        int difficulty = Math.Clamp(board.Difficulty, 0, 2);
        ushort currentCharacterId = owner.CharacterId;

        uint[] distinctIds = chosenLoots.Select(static x => x.ItemId)
            .Concat(clearMaterials.IsDefault ? [] : clearMaterials.Select(static x => x.ItemId))
            .Where(static id => id != 0)
            .Distinct()
            .ToArray();
        if (distinctIds.Length == 0)
            return false;

        if (runtime.PrepareItems is { } prepare)
        {
            try
            {
                lock (runtime.PrepareLock)
                    prepare(distinctIds);
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                return false;
            }
        }

        var now = DateTimeOffset.FromUnixTimeSeconds(nowUnix);
        var optionRule = ResolveNoblesseOptionLevelRule(difficulty, board.UsedEnhancedTicket);

        // 按收件角色 ID 分组：分配的战利品归各自目标角色，通关基础结算材料归主角色
        var groupedEquipments = new Dictionary<ushort, List<LocalAssetGrant>>();
        var groupedStackables = new Dictionary<ushort, Dictionary<uint, ulong>>();
        var accountSnapshot = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        bool IsAccountChar(int characNo)
            => characNo is > 0 and <= ushort.MaxValue
               && (characNo == currentCharacterId
                   || (accountSnapshot is not null && !accountSnapshot.Characters.IsDefaultOrEmpty
                       && accountSnapshot.Characters.Any(c => c.Id == characNo)));

        int eqIndex = 0;
        foreach (var (_, rawTargetCharNo, itemId, count) in chosenLoots)
        {
            if (itemId == 0 || count == 0 || templates.Get(itemId) is not { } template || !IsAccountChar(rawTargetCharNo))
                return false;
            ushort recipientId = checked((ushort)rawTargetCharNo);
            if (template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment)
            {
                if (!groupedEquipments.TryGetValue(recipientId, out var eqList))
                    groupedEquipments[recipientId] = eqList = [];
                for (uint q = 0; q < count; q++)
                {
                    int localStep = eqIndex++;
                    uint qualitySeed = DeterministicDraw($"noblesse:q:{recipientId}:{deliverySeq}:{localStep}", 0, 999_999_998u) + 1u;
                    int optionStep = 0;
                    ulong OptionRoll(ulong bound)
                    {
                        if (bound <= 1)
                            return 0;
                        int curStep = optionStep++;
                        return DeterministicDraw($"noblesse:opt:{recipientId}:{deliverySeq}:{localStep}", curStep, (uint)Math.Min(bound, uint.MaxValue)) % bound;
                    }
                    eqList.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(
                        template, 1u, now, qualitySeed, optionRule, random: OptionRoll));
                }
            }
            else
            {
                if (!groupedStackables.TryGetValue(recipientId, out var map))
                    groupedStackables[recipientId] = map = new Dictionary<uint, ulong>();
                map[itemId] = map.TryGetValue(itemId, out ulong prev) ? prev + count : count;
            }
        }

        if (!clearMaterials.IsDefaultOrEmpty)
        {
            ushort mainRecipient = currentCharacterId;
            if (!groupedStackables.TryGetValue(mainRecipient, out var map))
                groupedStackables[mainRecipient] = map = new Dictionary<uint, ulong>();
            foreach (var (itemId, count) in clearMaterials)
            {
                if (itemId == 0 || count == 0)
                    return false;
                map[itemId] = map.TryGetValue(itemId, out ulong prev) ? prev + count : count;
            }
        }

        var allRecipients = groupedEquipments.Keys.Union(groupedStackables.Keys).Order().ToArray();
        var mails = ImmutableArray.CreateBuilder<Client110NoblesseMail>();
        string diffLabel = difficulty switch { 0 => "普通", 1 => "冒险", _ => "勇士" };
        uint createdUnix = checked((uint)Math.Clamp(nowUnix, 1, int.MaxValue));

        foreach (ushort recipientId in allRecipients)
        {
            var attachments = ImmutableArray.CreateBuilder<LocalAssetGrant>();
            if (groupedEquipments.TryGetValue(recipientId, out var eqs))
                attachments.AddRange(eqs);
            if (groupedStackables.TryGetValue(recipientId, out var stacks))
            {
                foreach (var (itemId, totalCount) in stacks)
                {
                    if (templates.Get(itemId) is not { } tpl)
                        return false;
                    uint stackLimit = Math.Max(1u, tpl.StackLimit);
                    ulong remaining = totalCount;
                    while (remaining > 0)
                    {
                        uint take = (uint)Math.Min(remaining, stackLimit);
                        attachments.Add(Client110LegionPreBakalModule.BuildDirectRewardGrant(tpl, take, now));
                        remaining -= take;
                    }
                }
            }

            if (attachments.Count == 0)
                continue;

            var allAttachments = attachments.ToImmutable();
            for (int offset = 0, batch = 0; offset < allAttachments.Length; offset += 24, batch++)
            {
                int take = Math.Min(24, allAttachments.Length - offset);
                var slice = allAttachments.Slice(offset, take);
                var draft = new LocalSystemMailDraft(
                    "贵族机要",
                    "贵族机要战利品奖励",
                    $"恭喜通关贵族机要({diffLabel})，请查收战利品与通关结算材料奖励。",
                    Gold: 0,
                    slice);

                mails.Add(new(recipientId, batch, draft));
            }
        }

        var distribution = new Client110NoblesseDistribution(board, mails.ToImmutable(), createdUnix);
        if (runtime.AdvancedStore is { } store)
            return await distribution.CommitAsync(context.Session, store, owner, token);

        // A standalone route can only guarantee an atomic single-actor, single-mail operation.
        if (mails.Count != 1 || mails[0].Recipient != currentCharacterId)
            return false;
        var command = new LocalSystemMailCommand(distribution.DeliveryKey(mails[0]), mails[0].Draft, createdUnix)
            { ExpectedScope = owner };
        var effect = await context.Session.SubmitAsync(command, token);
        return effect.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.MailDelivered };
    }
}

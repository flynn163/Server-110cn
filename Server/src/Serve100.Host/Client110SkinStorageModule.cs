using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Full 110CN Skin Storage module:
/// - C507 Action=200/203 ([add skin storage]) &amp; Action=264 ([use emotion expression])
/// - C1565 / ACK1565 (select/unequip across all skin types 0..7)
/// - C1591 / ACK1591 (make weapon skin via Linus's molds)
/// - C1551 -> N1523 (send &amp; broadcast instant emoticons)
/// - C2038 / ACK2038 / N2251 (emoticon chat keyword shortcuts)
/// - C2139 / ACK2139 / N2434 (town spray use &amp; area broadcast)
/// - C254 / ACK254 (character emotion expression switching)
/// - Town-entry full sync: N1545(mode=8) -> N1546(mode=8) -> N2251 -> N1547
/// </summary>
public static class Client110SkinStorageModule
{
    private static int _spraySequenceCounter;

    internal static Dictionary<ushort, IFrameHandler> BuildCommandRoutes(IClient110SkinStorageCatalog? catalog = null)
        => new()
        {
            [Client110SkinStoragePackets.SelectSkinOpcode] = LocalSessionProjectionGate.Serialize(new SelectSkinHandler(catalog)),
            [Client110SkinStoragePackets.MakeSkinOpcode] = LocalSessionProjectionGate.Serialize(new MakeWeaponSkinHandler()),
            [Client110SkinStoragePackets.SendEmoticonOpcode] = new SendEmoticonHandler(),
            [Client110SkinStoragePackets.EmoticonShortcutOpcode] = LocalSessionProjectionGate.Serialize(new EmoticonShortcutHandler()),
            [Client110SkinStoragePackets.UseSprayOpcode] = new UseSprayHandler(),
            [Client110SkinStoragePackets.ChangeEmotionOpcode] = LocalSessionProjectionGate.Serialize(new ChangeEmotionHandler())
        };

    /// <summary>
    /// Preloads the selected character's skin storage snapshot into session state BEFORE town entry
    /// builds the initial self/peer N2 Mode 0 / Mode 1 actor projections so WeaponSkinId (+0x6f/+0x8e)
    /// and PartyFrameId (+0x3e) are present from the very first spawn frame.
    /// </summary>
    internal static async ValueTask EnsurePreloadedAsync(
        RouteContext context,
        CancellationToken token)
    {
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is not { } character)
            return;
        if (context.Session.Snapshot.Get<Client110SkinStorageSnapshot>() is { } existing
            && existing.CharacterId == character.Id)
            return;

        try
        {
            await context.Session.SubmitAsync(new Client110SkinStorageSyncCommand(), token);
        }
        catch (NotSupportedException)
        {
        }
        catch (LocalEntryLeaseException)
        {
        }
    }

    internal static async ValueTask ProjectTownEntryAsync(
        RouteContext context,
        ushort sequence,
        CancellationToken token)
    {
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is not { } character)
            return;

        var existing = context.Session.Snapshot.Get<Client110SkinStorageSnapshot>();
        bool preloaded = existing is not null && existing.CharacterId == character.Id;

        Client110SkinStorageSnapshot snap;
        if (preloaded)
        {
            snap = existing!;
        }
        else
        {
            SessionResult effect;
            try
            {
                effect = await context.Session.SubmitAsync(new Client110SkinStorageSyncCommand(), token);
            }
            catch (NotSupportedException)
            {
                return;
            }
            catch (LocalEntryLeaseException)
            {
                return;
            }

            if (effect.Outcome is not Client110SkinStorageOutcome { Error: 0 } outcome)
                return;

            snap = outcome.Snapshot;
        }

        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        // Native dependency order (0x32ba120 / 0x32b9fb0):
        // MUST send N1545 (owned cargo) BEFORE N1546 (selected list) because N1546 validates every selected ID
        // against skinCargoMap[type].
        var frames = new List<(byte Class, ushort Opcode, byte[] Body)>
        {
            (0, Client110SkinStoragePackets.SkinCargoInfoOpcode, BuildOwnedAllBody(snap, nowUnix)),
            (0, Client110SkinStoragePackets.SelectedSkinListOpcode, BuildSelectedAllBody(snap))
        };

        if (!snap.Character.EmoticonShortcuts.IsDefaultOrEmpty)
            frames.Add((0, Client110SkinStoragePackets.EmoticonShortcutNoticeOpcode,
                Client110SkinStoragePackets.EmoticonShortcutNotice(isAccount: false, ToWireShortcuts(snap.Character.EmoticonShortcuts))));
        if (!snap.Account.EmoticonShortcuts.IsDefaultOrEmpty)
            frames.Add((0, Client110SkinStoragePackets.EmoticonShortcutNoticeOpcode,
                Client110SkinStoragePackets.EmoticonShortcutNotice(isAccount: true, ToWireShortcuts(snap.Account.EmoticonShortcuts))));
        if (!snap.Character.RecentAdded.IsDefaultOrEmpty)
            frames.Add((0, Client110SkinStoragePackets.RecentAddedSkinOpcode,
                Client110SkinStoragePackets.RecentAdded(ToWireRecent(snap.Character.RecentAdded))));

        await SendAllAsync(context, sequence, frames, token);

        // Fallback when entry did not preload skin storage: refresh self + same-area peers with N2 Mode 0
        // so UserInfo+0x4f8 / UserInfo+0x50c reflect the equipped party frame / weapon skin.
        if (!preloaded
            && (snap.Character.PartyFrame != Client110SkinStorageRules.DefaultPartyFrame
                || snap.Character.WeaponSkin != 0))
        {
            await BroadcastAppearanceNowAsync(context, sequence, LocalEntryModule.View(character), token);
        }
    }

    internal static async ValueTask<RouteResult> HandleVoucherAction507Async(
        LocalQuestTicketDto dto,
        ushort sequence,
        RouteContext context,
        CancellationToken token)
    {
        var effect = await context.Session.SubmitAsync(
            new Client110SkinVoucherUseCommand(sequence, dto.Slot, dto.List, dto.Reserved, dto.Action, dto.Argument0, dto.Argument1),
            token);
        var outcome = effect.Outcome as Client110SkinStorageOutcome
            ?? throw new ProtocolException("110CN skin storage voucher owner omitted its outcome");

        var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
        if (outcome.Error == 0 && outcome.AffectedSkinType <= Client110SkinStorageRules.TypeSpray)
        {
            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            // Native 0x4577100 -> 0x32bab80 ACK507 callback immediately opens SkinStorageWindow (0x24c)
            // and highlights the newly added skin IDs. Publish N1545 + N1547 strictly BEFORE ACK507.
            bodies.Add((0, Client110SkinStoragePackets.SkinCargoInfoOpcode,
                BuildOwnedSingleBody(outcome.AffectedSkinType, outcome.Snapshot, nowUnix)));
            if (!outcome.Snapshot.Character.RecentAdded.IsDefaultOrEmpty)
            {
                bodies.Add((0, Client110SkinStoragePackets.RecentAddedSkinOpcode,
                    Client110SkinStoragePackets.RecentAdded(ToWireRecent(outcome.Snapshot.Character.RecentAdded))));
            }
        }

        bodies.Add((1, Client110FestivalItemsPackets.ItemActionOpcode,
            outcome.Error == 0
                ? LocalQuestTicketPackets.Accepted(dto)
                : LocalQuestTicketPackets.Rejected(dto)));

        if (outcome.Error == 0 && outcome.Assets is { } assets)
            bodies.Add((0, 14, Client110FestivalItemsModule.ConsumableSlotDelta188(assets, dto.Slot)));
        else if (outcome is { Error: 3, RequiresVillage: true })
            bodies.Add((0, LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(
                "请离开赛丽亚房间，到城镇后再使用这张皮肤券。")));

        await SendAllAsync(context, sequence, bodies, token);
        await context.RecordResultAsync("Client110SkinVoucher" + outcome.Status, JsonSerializer.Serialize(new
        {
            dto.Slot,
            dto.Action,
            outcome.Error,
            outcome.AffectedSkinType,
            Granted = outcome.GrantedSkins.IsDefault ? [] : outcome.GrantedSkins.ToArray(),
            outcome.Reason
        }));
        return new("Client110SkinVoucher" + outcome.Status, outcome.Reason);
    }

    // ======================== Command Handlers ========================

    private sealed class SelectSkinHandler(IClient110SkinStorageCatalog? catalog) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110SkinSelectRequest request;
            try
            {
                request = Client110SkinStoragePackets.ReadSelectSkin(packet.Body);
            }
            catch (ProtocolException error)
            {
                await SendAckAsync(context, Client110SkinStoragePackets.SelectSkinOpcode, packet.Sequence,
                    Client110SkinStoragePackets.SelectSkinRejected(3), token);
                return new("Client110SkinSelectRejected", error.Message);
            }

            _ = catalog;
            var effect = await context.Session.SubmitAsync(
                new Client110SkinSelectCommand(packet.Sequence, request.Type, request.Skins), token);
            var outcome = effect.Outcome as Client110SkinStorageOutcome
                ?? throw new ProtocolException("110CN skin select owner omitted its outcome");

            if (outcome.Error != 0)
            {
                await SendAckAsync(context, Client110SkinStoragePackets.SelectSkinOpcode, packet.Sequence,
                    Client110SkinStoragePackets.SelectSkinRejected(outcome.Error), token);
                await context.RecordResultAsync("Client110SkinSelectRejected", JsonSerializer.Serialize(new
                {
                    request.Type,
                    outcome.Error,
                    outcome.Reason
                }));
                return new("Client110SkinSelectRejected", outcome.Reason);
            }

            var applied = outcome.AppliedSkins.IsDefault ? request.Skins : outcome.AppliedSkins;

            // Native 110CN refresh order (DNF.exe 0x1443071e1 + 0x1432bb122):
            // N2 Mode 0 writes UserInfo+0x50c / TownAvatar+0xf48 but does NOT call CUser::RefreshWeaponSkin
            // (and skips TownAvatar::ChangeEquip when unequipping to 0). ACK1565 case 4 calls
            // CUser::SetWeaponSkin -> CUser::RefreshWeaponSkin -> TownAvatar::Refresh without writing
            // TownAvatar+0xf48. Therefore emit N2 Mode 0 immediately (bypassing LocalTownAppearance's
            // 400ms coalescing window) strictly BEFORE ACK1565 so both equip and unequip redraw immediately.
            if (outcome.AppearanceChanged
                && context.Session.Snapshot.Get<LocalAccountSnapshot>() is { Selected: { } character })
            {
                await BroadcastAppearanceNowAsync(context, packet.Sequence, LocalEntryModule.View(character), token);
            }

            await SendAckAsync(context, Client110SkinStoragePackets.SelectSkinOpcode, packet.Sequence,
                Client110SkinStoragePackets.SelectSkinAccepted(request.Type, applied), token);

            await context.RecordResultAsync("Client110SkinSelectApplied", JsonSerializer.Serialize(new
            {
                request.Type,
                Applied = applied.ToArray(),
                outcome.AppearanceChanged
            }));
            return new("Client110SkinSelectApplied");
        }
    }

    private sealed class MakeWeaponSkinHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110MakeSkinRequest request;
            try
            {
                request = Client110SkinStoragePackets.ReadMakeSkin(packet.Body);
            }
            catch (ProtocolException error)
            {
                await SendAckAsync(context, Client110SkinStoragePackets.MakeSkinOpcode, packet.Sequence,
                    Client110SkinStoragePackets.MakeSkinRejected(3), token);
                return new("Client110MakeWeaponSkinRejected", error.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new Client110MakeWeaponSkinCommand(packet.Sequence, request.SkinType, request.MakeMode, request.ListType, request.ItemSlot),
                token);
            var outcome = effect.Outcome as Client110SkinStorageOutcome
                ?? throw new ProtocolException("110CN make weapon skin owner omitted its outcome");

            if (outcome.Error != 0)
            {
                await SendAckAsync(context, Client110SkinStoragePackets.MakeSkinOpcode, packet.Sequence,
                    Client110SkinStoragePackets.MakeSkinRejected(outcome.Error), token);
                await context.RecordResultAsync("Client110MakeWeaponSkinRejected", JsonSerializer.Serialize(new
                {
                    request.MakeMode,
                    request.ItemSlot,
                    outcome.Error,
                    outcome.Reason
                }));
                return new("Client110MakeWeaponSkinRejected", outcome.Reason);
            }

            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (0, Client110SkinStoragePackets.SkinCargoInfoOpcode,
                    BuildOwnedSingleBody(Client110SkinStorageRules.TypeWeaponSkin, outcome.Snapshot, nowUnix)),
                (0, Client110SkinStoragePackets.RecentAddedSkinOpcode,
                    Client110SkinStoragePackets.RecentAdded(ToWireRecent(outcome.Snapshot.Character.RecentAdded))),
                (1, Client110SkinStoragePackets.MakeSkinOpcode,
                    Client110SkinStoragePackets.MakeSkinAccepted())
            };

            if (outcome.Assets is { } assets)
                bodies.Add((0, 13, Client110FestivalItemsModule.OrdinaryBagPacket188(assets)));

            await SendAllAsync(context, packet.Sequence, bodies, token);
            await context.RecordResultAsync("Client110MakeWeaponSkinApplied", JsonSerializer.Serialize(new
            {
                request.MakeMode,
                request.ItemSlot,
                Granted = outcome.GrantedSkins.IsDefault ? [] : outcome.GrantedSkins.ToArray()
            }));
            return new("Client110MakeWeaponSkinApplied");
        }
    }

    private sealed class SendEmoticonHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            uint emoticonId;
            try
            {
                emoticonId = Client110SkinStoragePackets.ReadSendEmoticon(packet.Body);
            }
            catch (ProtocolException error)
            {
                return new("Client110SendEmoticonRejected", error.Message);
            }

            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account?.Selected is not { } character || emoticonId == 0)
                return new("Client110SendEmoticonIgnored");

            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (context.Session.Snapshot.Get<Client110SkinStorageSnapshot>() is { } snap
                && snap.CharacterId == character.Id
                && !Client110SkinStorageRules.OwnsSkin(snap, Client110SkinStorageRules.TypeEmoticon, emoticonId, nowUnix))
            {
                return new("Client110SendEmoticonRejected", $"Emoticon {emoticonId} is not owned");
            }

            byte[] noticeBody = Client110SkinStoragePackets.EmoticonNotice(character.Id, emoticonId);
            await BroadcastToSceneAsync(context, Client110SkinStoragePackets.EmoticonNoticeOpcode, packet.Sequence, noticeBody, token);
            return new("Client110SendEmoticonBroadcast");
        }
    }

    private sealed class EmoticonShortcutHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110EmoticonShortcutSaveRequest request;
            try
            {
                request = Client110SkinStoragePackets.ReadEmoticonShortcutSave(packet.Body);
            }
            catch (ProtocolException error)
            {
                await SendAckAsync(context, Client110SkinStoragePackets.EmoticonShortcutOpcode, packet.Sequence,
                    Client110SkinStoragePackets.EmoticonShortcutRejected(3), token);
                return new("Client110EmoticonShortcutRejected", error.Message);
            }

            var stored = request.Entries
                .Select(e => new Client110EmoticonShortcutEntry(e.SkinId, Convert.ToBase64String(e.Keyword21)))
                .ToImmutableArray();
            var effect = await context.Session.SubmitAsync(
                new Client110EmoticonShortcutSaveCommand(packet.Sequence, stored, request.IsAccount), token);
            var outcome = effect.Outcome as Client110SkinStorageOutcome
                ?? throw new ProtocolException("110CN emoticon shortcut owner omitted its outcome");

            if (outcome.Error != 0)
            {
                await SendAckAsync(context, Client110SkinStoragePackets.EmoticonShortcutOpcode, packet.Sequence,
                    Client110SkinStoragePackets.EmoticonShortcutRejected(outcome.Error), token);
                return new("Client110EmoticonShortcutRejected", outcome.Reason);
            }

            await SendAllAsync(context, packet.Sequence,
            [
                (1, Client110SkinStoragePackets.EmoticonShortcutOpcode, Client110SkinStoragePackets.EmoticonShortcutAccepted()),
                (0, Client110SkinStoragePackets.EmoticonShortcutNoticeOpcode,
                    Client110SkinStoragePackets.EmoticonShortcutNotice(request.IsAccount, request.Entries))
            ], token);
            return new("Client110EmoticonShortcutApplied");
        }
    }

    private sealed class UseSprayHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110UseSprayRequest request;
            try
            {
                request = Client110SkinStoragePackets.ReadUseSpray(packet.Body);
            }
            catch (ProtocolException error)
            {
                await SendAckAsync(context, Client110SkinStoragePackets.UseSprayOpcode, packet.Sequence,
                    Client110SkinStoragePackets.UseSprayRejected(3), token);
                return new("Client110UseSprayRejected", error.Message);
            }

            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if (account?.Selected is not { } character)
            {
                await SendAckAsync(context, Client110SkinStoragePackets.UseSprayOpcode, packet.Sequence,
                    Client110SkinStoragePackets.UseSprayRejected(3), token);
                return new("Client110UseSprayRejected", "No active character");
            }

            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            uint sprayId = Client110SkinStorageRules.DefaultSpray;
            if (context.Session.Snapshot.Get<Client110SkinStorageSnapshot>() is { } snap && snap.CharacterId == character.Id)
            {
                sprayId = snap.Character.Spray == 0 ? Client110SkinStorageRules.DefaultSpray : snap.Character.Spray;
                if (!Client110SkinStorageRules.OwnsSkin(snap, Client110SkinStorageRules.TypeSpray, sprayId, nowUnix))
                {
                    await SendAckAsync(context, Client110SkinStoragePackets.UseSprayOpcode, packet.Sequence,
                        Client110SkinStoragePackets.UseSprayRejected(21), token);
                    return new("Client110UseSprayRejected", $"Spray {sprayId} is not owned");
                }
            }

            var point = LocalPartyModule.VisiblePoint(context.Session.Snapshot, character);
            uint seqId = unchecked((uint)Interlocked.Increment(ref _spraySequenceCounter));
            if (seqId == 0) seqId = unchecked((uint)Interlocked.Increment(ref _spraySequenceCounter));

            var entry = new Client110SprayAreaEntry(
                character.Id, sprayId, point.Town, point.Area, request.PosX, request.PosY, request.Facing, seqId);

            await SendAckAsync(context, Client110SkinStoragePackets.UseSprayOpcode, packet.Sequence,
                Client110SkinStoragePackets.UseSprayAccepted(), token);
            await BroadcastToSceneAsync(
                context,
                Client110SkinStoragePackets.SprayInAreaNoticeOpcode,
                packet.Sequence,
                Client110SkinStoragePackets.SprayInAreaNotice(mode: 1, [entry]),
                token);
            return new("Client110UseSprayApplied");
        }
    }

    private sealed class ChangeEmotionHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            ushort emotionId;
            try
            {
                emotionId = Client110SkinStoragePackets.ReadChangeEmotion(packet.Body);
            }
            catch (ProtocolException error)
            {
                await SendAckAsync(context, Client110SkinStoragePackets.ChangeEmotionOpcode, packet.Sequence,
                    Client110SkinStoragePackets.ChangeEmotionRejected(3), token);
                return new("Client110ChangeEmotionRejected", error.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new Client110ChangeEmotionCommand(packet.Sequence, emotionId), token);
            var outcome = effect.Outcome as Client110SkinStorageOutcome
                ?? throw new ProtocolException("110CN emotion owner omitted its outcome");

            await SendAckAsync(context, Client110SkinStoragePackets.ChangeEmotionOpcode, packet.Sequence,
                outcome.Error == 0
                    ? Client110SkinStoragePackets.ChangeEmotionAccepted(outcome.AppliedEmotionId)
                    : Client110SkinStoragePackets.ChangeEmotionRejected(outcome.Error),
                token);
            return new("Client110ChangeEmotion" + outcome.Status, outcome.Reason);
        }
    }

    // ======================== Wire Projection Helpers ========================

    public static byte[] BuildOwnedSingleBody(byte skinType, Client110SkinStorageSnapshot snap, long nowUnix)
        => Client110SkinStoragePackets.SkinCargoSingle(BuildTypeCargoView(skinType, snap, nowUnix));

    public static byte[] BuildOwnedAllBody(Client110SkinStorageSnapshot snap, long nowUnix)
    {
        var dict = new Dictionary<byte, Client110SkinCargoTypeView>(7);
        foreach (byte type in new byte[] { 0, 1, 2, 3, 4, 5, 7 })
            dict[type] = BuildTypeCargoView(type, snap, nowUnix);
        return Client110SkinStoragePackets.SkinCargoAll(dict);
    }

    public static byte[] BuildSelectedAllBody(Client110SkinStorageSnapshot snap)
    {
        var c = snap.Character;
        var view = new Client110SkinSelectedAllView(
            PartyFrame: c.PartyFrame == 0 ? Client110SkinStorageRules.DefaultPartyFrame : c.PartyFrame,
            PartyRequestFrame: c.PartyRequestFrame == 0 ? Client110SkinStorageRules.DefaultRequestFrame : c.PartyRequestFrame,
            CharacterInfoBg: c.CharacterInfoBg == 0 ? Client110SkinStorageRules.DefaultCharacterInfoBg : c.CharacterInfoBg,
            PartyListFrame: c.PartyListFrame == 0 ? Client110SkinStorageRules.DefaultPartyListFrame : c.PartyListFrame,
            SkillCutIns: c.SkillCutIns.IsDefaultOrEmpty ? [Client110SkinStorageRules.DefaultSkillCutIn] : c.SkillCutIns,
            DamageFont: c.DamageFont == 0 ? Client110SkinStorageRules.DefaultDamageFont : c.DamageFont,
            EmoticonSlots: c.EmoticonSlots.IsDefault ? [0, 0, 0, 0] : c.EmoticonSlots,
            WeaponSkin: c.WeaponSkin,
            BuffDamageFont: c.BuffDamageFont == 0 ? Client110SkinStorageRules.DefaultBuffDamageFont : c.BuffDamageFont,
            Spray: c.Spray == 0 ? Client110SkinStorageRules.DefaultSpray : c.Spray);
        return Client110SkinStoragePackets.SelectedAll(view);
    }

    private static Client110SkinCargoTypeView BuildTypeCargoView(byte skinType, Client110SkinStorageSnapshot snap, long nowUnix)
    {
        var charMap = new SortedDictionary<uint, uint>();
        foreach (uint defId in BuiltInDefaultsForType(skinType))
            charMap[defId] = 0;

        if (!snap.Character.Owned.IsDefaultOrEmpty)
        {
            foreach (var row in snap.Character.Owned)
            {
                if (row.SkinType == skinType && Client110SkinStorageRules.IsActive(row, nowUnix))
                {
                    uint wireExp = ClampWireExpiry(row.ExpiresAt);
                    charMap[row.SkinId] = charMap.TryGetValue(row.SkinId, out uint prev) && prev == 0 ? 0u : wireExp;
                }
            }
        }

        var accMap = new SortedDictionary<uint, uint>();
        if (!snap.Account.Owned.IsDefaultOrEmpty)
        {
            foreach (var row in snap.Account.Owned)
            {
                if (row.SkinType == skinType && Client110SkinStorageRules.IsActive(row, nowUnix))
                    accMap[row.SkinId] = ClampWireExpiry(row.ExpiresAt);
            }
        }

        return new Client110SkinCargoTypeView(
            skinType,
            charMap.Select(kv => new Client110SkinCargoWireEntry(kv.Key, kv.Value)).ToArray(),
            accMap.Select(kv => new Client110SkinCargoWireEntry(kv.Key, kv.Value)).ToArray());
    }

    private static ReadOnlySpan<uint> BuiltInDefaultsForType(byte skinType) => skinType switch
    {
        Client110SkinStorageRules.TypePartyFrame =>
        [
            Client110SkinStorageRules.DefaultPartyFrame,
            Client110SkinStorageRules.DefaultRequestFrame,
            Client110SkinStorageRules.DefaultCharacterInfoBg,
            Client110SkinStorageRules.DefaultPartyListFrame
        ],
        Client110SkinStorageRules.TypeSkillCutIn => [Client110SkinStorageRules.DefaultSkillCutIn],
        Client110SkinStorageRules.TypeDamageFont => [Client110SkinStorageRules.DefaultDamageFont],
        Client110SkinStorageRules.TypeSpray => [Client110SkinStorageRules.DefaultSpray],
        _ => []
    };

    private static uint ClampWireExpiry(long unixSeconds)
    {
        if (unixSeconds <= 0) return 0;
        return unixSeconds >= uint.MaxValue ? uint.MaxValue : (uint)unixSeconds;
    }

    private static Client110EmoticonShortcutWireEntry[] ToWireShortcuts(ImmutableArray<Client110EmoticonShortcutEntry> entries)
    {
        if (entries.IsDefaultOrEmpty) return [];
        var list = new Client110EmoticonShortcutWireEntry[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            byte[] kw;
            try { kw = Convert.FromBase64String(entries[i].KeywordBase64); }
            catch (FormatException) { kw = new byte[Client110SkinStoragePackets.EmoticonShortcutKeywordBytes]; }
            list[i] = new Client110EmoticonShortcutWireEntry(entries[i].SkinId, kw);
        }
        return list;
    }

    private static Client110RecentAddedSkinWireEntry[] ToWireRecent(ImmutableArray<Client110RecentAddedSkinEntry> entries)
    {
        if (entries.IsDefaultOrEmpty) return [];
        var list = new Client110RecentAddedSkinWireEntry[entries.Length];
        for (int i = 0; i < entries.Length; i++)
            list[i] = new Client110RecentAddedSkinWireEntry(entries[i].SkinType, entries[i].SkinId);
        return list;
    }

    // ======================== Transport & Scene Broadcast ========================

    private static ValueTask SendAckAsync(RouteContext context, ushort opcode, ushort sequence, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, sequence, body), token);

    private static async ValueTask SendAllAsync(
        RouteContext context,
        ushort sequence,
        IEnumerable<(byte Class, ushort Opcode, byte[] Body)> items,
        CancellationToken token)
    {
        foreach (var (cls, opcode, body) in items)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, cls, opcode, sequence, body), token);
    }

    private static async ValueTask BroadcastAppearanceNowAsync(
        RouteContext source,
        ushort sequence,
        LocalCharacterView view,
        CancellationToken token)
    {
        var snapshot = source.Session.Snapshot;
        await source.SendAsync(
            PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalEntryPackets.RosterOpcode, sequence,
                LocalActorProjection.Mode0(source, snapshot, view)),
            token);

        var sourceAccount = snapshot.Get<LocalAccountSnapshot>();
        if (sourceAccount?.Selected is not { } sourceChar)
            return;
        var sourcePoint = LocalPartyModule.VisiblePoint(snapshot, sourceChar);
        byte[]? peerFrame = null;

        foreach (var peer in source.OnlinePeers?.Invoke() ?? [])
        {
            if (peer.Session == source.Session || peer.ChannelId != source.ChannelId || peer.TrySendBatch is null)
                continue;
            if (peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not { } peerChar)
                continue;
            var peerPoint = LocalPartyModule.VisiblePoint(peer.Session.Snapshot, peerChar);
            if (!LocalTownVisibility.SharedArea(sourcePoint.Town, sourcePoint.Area, peerPoint.Town, peerPoint.Area))
                continue;
            peerFrame ??= PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalEntryPackets.RosterOpcode, 0,
                LocalActorProjection.Mode0(peer, snapshot, view));
            peer.TrySendBatch([peerFrame], static () => true);
        }
    }

    private static async ValueTask BroadcastToSceneAsync(
        RouteContext source,
        ushort noticeOpcode,
        ushort sequence,
        byte[] body,
        CancellationToken token)
    {
        await source.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, noticeOpcode, sequence, body), token);

        var sourceAccount = source.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (sourceAccount?.Selected is not { } sourceChar)
            return;
        var sourcePoint = LocalPartyModule.VisiblePoint(source.Session.Snapshot, sourceChar);
        byte[] peerFrame = PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, noticeOpcode, 0, body);

        foreach (var peer in source.OnlinePeers?.Invoke() ?? [])
        {
            if (peer.Session == source.Session || peer.ChannelId != source.ChannelId || peer.TrySendBatch is null)
                continue;
            if (peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not { } peerChar)
                continue;
            var peerPoint = LocalPartyModule.VisiblePoint(peer.Session.Snapshot, peerChar);
            if (!LocalTownVisibility.SharedArea(sourcePoint.Town, sourcePoint.Area, peerPoint.Town, peerPoint.Area))
                continue;
            peer.TrySendBatch([peerFrame], static () => true);
        }
    }
}

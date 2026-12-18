using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Native 110CN bridge auxiliary and gameplay-extension routes mounted exclusively when
/// <see cref="ServerOptions.Client110BridgeEnabled"/> is true. Never affects the 100-cap route graph.
/// </summary>
public static class Client110BridgeModule
{
    internal static readonly ushort[] ObservedNoReplyOpcodes =
    [
        209, 283, 284, 316, 469, 470, 495, 782, 783, 822, 863, 1289, 1462, 1465, 1718, 1837, 1838, 1839, 1840,
        1952, 2040, 2059, 2068, 2077, 2114, 2154, 2155, 2159, 2161
    ];

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        bool includeUdpReport = true,
        bool includeGuildMembersFallback = true,
        bool includeBakalCombatReport = true)
    {
        // Live-captured auxiliary handshakes/queries audited in DNF.exe-0x140000000.mapped.bin
        if (includeUdpReport)
            yield return Route(2, new StaticAckHandler("Client110UdpReport", Client110PreferencePackets.UdpReportAccepted()));
        // 110CN Cera ticket generation (C65, 0B) -> returns ACK65 err=210 (0xD2) to cleanly close web-recharge popup & unlock mall.
        yield return Route(Client110PreferencePackets.GenCeraTicketOpcode,
            new StaticAckHandler("Client110GenCeraTicketUnavailable", Client110PreferencePackets.GenCeraTicketUnavailable()));
        if (includeGuildMembersFallback)
            yield return Route(140, new StaticAckHandler("Client110GuildMembersUnavailable", Client110PreferencePackets.GuildAllMembersUnavailable()));
        // These clients wait for an ACK even when the corresponding feature is unavailable.
        yield return Route(Client110PartyPackets.ExpandingPartyUserInfoOpcode, new ExpandingPartyUserInfoHandler());
        yield return Route(1984, new StaticAckHandler("Client110PartyPromotionUnavailable", [0, 0, 0], 0));
        yield return Route(375, new StaticAckHandler("Client110FairPvpScoreUnavailable", [0, 0, 0], 8));
        yield return Route(666, new StaticAckHandler("Client110RecentFriendsEmpty", Client110PreferencePackets.RecentFriendsEmpty()));
        // 110CN query online player's channel (C798) -> returns real online channel or 3B not-found ACK798.
        yield return Route(Client110PreferencePackets.RequestUserChannelOpcode, new RequestUserChannelHandler());
        // 110CN StoryDigest completion report (C1438, 0B, one-way) -> persists StoryDigestLevel for N1370 on next town entry.
        yield return Route(Client110PreferencePackets.StoryDigestUpdateOpcode, new StoryDigestUpdateHandler());
        // 110CN auction price-history queries (0x3f6e0c0): return empty success [1, 0] cleanly.
        yield return Route(1841, new StaticAckHandler("Client110AuctionPriceHistoryEmpty", [1, 0]));
        yield return Route(1842, new StaticAckHandler("Client110AuctionPriceHistoryEmpty", [1, 0]));
        // 110CN DnfSynopsis read confirmation (C2078, 17B) -> persists ReadSynopses and pushes N2318 so client clears unread state.
        yield return Route(Client110PreferencePackets.SynopsisReadOpcode, new SynopsisReadHandler());
        // 110CN GrowthGuide weapon selection save (C2140, 2B, one-way) -> persists GrowthGuideWeaponSelection and pushes N2435.
        yield return Route(Client110PreferencePackets.GrowthGuideUiInfoCommandOpcode, new GrowthGuideUiInfoHandler());
        // 110CN DungeonAndLife tutorial confirmation (C1907, 5B) -> persists DungeonAndLifeTutorials, replies ACK1907, and pushes N2082.
        yield return Route(Client110PreferencePackets.DungeonAndLifeTutorialOpcode, new DungeonAndLifeTutorialHandler());
        // 110CN pet satiety sync/depletion report (C101, 2B, one-way) -> synchronizes satiety clock and publishes 10B N103.
        yield return Route(101, new PetSatietySyncHandler());
        // 110CN event 0xa64 (2660) ReturnSystem CN mission report (C2055, 13B stack header + 3xI32 = 25B, DNF.exe 0xcd18c0/0xccf9a0)
        // -> replies 9B ACK2055([1], U32(op), U32(missionIndex)) so the client clears its in-flight mission lock byte[entry+4].
        yield return Route(2055, new ReturnSystemChnMissionHandler());
        foreach (ushort op in ObservedNoReplyOpcodes)
        {
            if (!includeBakalCombatReport && op == Client110BakalRaidPackets.CombatReportRequestOpcode)
                continue;
            yield return Route(op, new SilentObserveHandler());
        }
    }

    private static KeyValuePair<RouteKey, IFrameHandler> Route(ushort opcode, IFrameHandler handler)
        => new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), handler);

    private sealed class StoryDigestUpdateHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Client110PreferencePackets.ReadStoryDigestUpdate(packet.Body);
            var effect = await context.Session.SubmitAsync(new LocalStoryDigestUpdateCommand(), token);
            if (effect.Outcome is not LocalGameplayOutcome outcome)
                throw new ProtocolException("Unexpected story digest owner result");
            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Story digest owner was retired");
            string resultName = "Client110StoryDigest" + outcome.Result;
            await context.RecordResultAsync(resultName, outcome.Reason);
            return new(resultName, outcome.Reason);
        }
    }

    private sealed class SynopsisReadHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            int synopsisId = Client110PreferencePackets.ReadSynopsisRead(packet.Body);
            var effect = await context.Session.SubmitAsync(new LocalSynopsisReadCommand(synopsisId), token);
            if (effect.Outcome is not LocalGameplayOutcome outcome)
                throw new ProtocolException("Unexpected synopsis owner result");
            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Synopsis owner was retired");
            if (outcome.Result is LocalGameplayStatus.ClientPreferenceSaved or LocalGameplayStatus.Unchanged)
            {
                var readIds = outcome.Account.Selected?.Gameplay.ReadSynopses ?? [synopsisId];
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                    Client110PreferencePackets.SynopsisTableInfoOpcode, packet.Sequence,
                    Client110PreferencePackets.SynopsisTableInfo(readIds)), token);
            }
            string resultName = "Client110SynopsisRead" + outcome.Result;
            await context.RecordResultAsync(resultName, outcome.Reason ?? $"id={synopsisId}");
            return new(resultName, outcome.Reason ?? $"id={synopsisId}");
        }
    }

    private sealed class GrowthGuideUiInfoHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            byte weaponSelectionPlus1 = Client110PreferencePackets.ReadGrowthGuideUiInfo(packet.Body);
            var effect = await context.Session.SubmitAsync(new LocalGrowthGuideWeaponCommand(weaponSelectionPlus1), token);
            if (effect.Outcome is not LocalGameplayOutcome outcome)
                throw new ProtocolException("Unexpected growth guide UI info owner result");
            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Growth guide UI info owner was retired");
            if (outcome.Result is LocalGameplayStatus.ClientPreferenceSaved or LocalGameplayStatus.Unchanged)
            {
                byte saved = outcome.Account.Selected?.Gameplay.GrowthGuideWeaponSelection ?? weaponSelectionPlus1;
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                    Client110PreferencePackets.GrowthGuideUiInfoNoticeOpcode, packet.Sequence,
                    Client110PreferencePackets.GrowthGuideUiInfo(saved)), token);
            }
            string resultName = "Client110GrowthGuideUiInfo" + outcome.Result;
            await context.RecordResultAsync(resultName, outcome.Reason ?? $"weapon={weaponSelectionPlus1}");
            return new(resultName, outcome.Reason ?? $"weapon={weaponSelectionPlus1}");
        }
    }

    private sealed class DungeonAndLifeTutorialHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var (tutorialId, step) = Client110PreferencePackets.ReadDungeonAndLifeTutorial(packet.Body);
            var effect = await context.Session.SubmitAsync(new LocalDungeonAndLifeTutorialCommand(tutorialId, step), token);
            if (effect.Outcome is not LocalGameplayOutcome outcome)
                throw new ProtocolException("Unexpected dungeon-and-life tutorial owner result");
            if (outcome.Result == LocalGameplayStatus.LeaseLost)
                throw new ProtocolException("Dungeon-and-life tutorial owner was retired");
            if (outcome.Result is LocalGameplayStatus.ClientPreferenceSaved or LocalGameplayStatus.Unchanged)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                    Client110PreferencePackets.DungeonAndLifeTutorialOpcode, packet.Sequence,
                    Client110PreferencePackets.DungeonAndLifeTutorialAccepted()), token);
                var tutorials = outcome.Account.Selected?.Gameplay.DungeonAndLifeTutorials
                    ?? System.Collections.Immutable.ImmutableDictionary<uint, byte>.Empty.Add(tutorialId, step == 0 ? (byte)1 : step);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                    Client110PreferencePackets.DungeonAndLifeNpcStateNoticeOpcode, packet.Sequence,
                    Client110PreferencePackets.DungeonAndLifeTutorialStates(tutorials)), token);
            }
            string resultName = "Client110DungeonAndLifeTutorial" + outcome.Result;
            await context.RecordResultAsync(resultName, outcome.Reason ?? $"id={tutorialId}; step={step}");
            return new(resultName, outcome.Reason ?? $"id={tutorialId}; step={step}");
        }
    }

    private sealed class PetSatietySyncHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var effect = await context.Session.SubmitAsync(new LocalPetClockCommand(false), token);
            if (effect.Outcome is LocalPetCareOutcome { Failed: false } outcome
                && outcome.Account.Selected is { Id: not 0 } selected)
            {
                var wornPet = selected.Gameplay.SpecialAssets.Items
                    .SingleOrDefault(x => x.Location == 3 && x.Slot == 26 && x.Pet is not null)?.Pet;
                if (wornPet is { NativeSerial: not 0, Satiety: <= 100 })
                {
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0,
                        Client110SocialPackets.PetSatietyOpcode, packet.Sequence,
                        Client110SocialPackets.PetSatiety(wornPet.NativeSerial, wornPet.Satiety, selected.Id)), token);
                }
            }
            await context.RecordResultAsync("Client110PetSatietySync", $"len={packet.Body.Length}");
            return new("Client110PetSatietySync", $"len={packet.Body.Length}");
        }
    }

    private sealed class RequestUserChannelHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110PreferencePackets.ReadRequestUserChannel(packet.Body);
            var online = context.Players?.CurrentPlayers() ?? [];
            var target = string.IsNullOrEmpty(req.CharacterName)
                ? null
                : online.FirstOrDefault(p => p.Account.Selected is { } sel
                    && string.Equals(sel.Name, req.CharacterName, StringComparison.Ordinal));
            if (target?.Account.Selected is { } selected)
            {
                byte serverGroup = req.ServerGroup == 0
                    ? (byte)Client110ChannelDirectoryPackets.DefaultServerGroup
                    : req.ServerGroup;
                byte channelGroup = (byte)Client110ChannelDirectoryPackets.DefaultServerGroup;
                byte channelNo = target.Identity.ChannelId is >= 1 and <= byte.MaxValue
                    ? (byte)target.Identity.ChannelId
                    : (byte)1;
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                    Client110PreferencePackets.RequestUserChannelOpcode, packet.Sequence,
                    Client110PreferencePackets.RequestUserChannelFound(serverGroup, selected.Name, channelGroup, channelNo)), token);
                string detail = $"name={selected.Name}; ch={channelGroup}/{channelNo}";
                await context.RecordResultAsync("Client110UserChannelFound", detail);
                return new("Client110UserChannelFound", detail);
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                Client110PreferencePackets.RequestUserChannelOpcode, packet.Sequence,
                Client110PreferencePackets.RequestUserChannelNotFound(1)), token);
            string missing = $"name={req.CharacterName}";
            await context.RecordResultAsync("Client110UserChannelNotFound", missing);
            return new("Client110UserChannelNotFound", missing);
        }
    }

    internal static RouteContext? FindOnlinePeerByName(RouteContext context, string targetName, bool preferAdventureName)
    {
        if (string.IsNullOrWhiteSpace(targetName))
            return null;
        string trimmed = targetName.Trim();
        RouteContext? secondarySameChannel = null;
        RouteContext? secondaryOtherChannel = null;
        RouteContext? primaryOtherChannel = null;
        foreach (var peer in (context.OnlinePeers?.Invoke() ?? []).Append(context).DistinctBy(p => p.Session))
        {
            var snapshot = peer.Session.Snapshot;
            if (!snapshot.Active || snapshot.Get<LocalAccountSnapshot>() is not { Selected: { Id: > 0 } selected } account)
                continue;
            bool charMatch = string.Equals(selected.Name, trimmed, StringComparison.OrdinalIgnoreCase);
            bool advMatch = !string.IsNullOrEmpty(account.Adventure.Name)
                && string.Equals(account.Adventure.Name, trimmed, StringComparison.OrdinalIgnoreCase);
            bool primary = preferAdventureName ? advMatch : charMatch;
            bool secondary = preferAdventureName ? charMatch : advMatch;
            if (primary)
            {
                if (peer.ChannelId == context.ChannelId)
                    return peer;
                primaryOtherChannel ??= peer;
            }
            else if (secondary)
            {
                if (peer.ChannelId == context.ChannelId)
                    secondarySameChannel ??= peer;
                else
                    secondaryOtherChannel ??= peer;
            }
        }
        return primaryOtherChannel ?? secondarySameChannel ?? secondaryOtherChannel;
    }

    private sealed class ExpandingPartyUserInfoHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110PartyPackets.ReadExpandingPartyUserInfo110(packet.Body);
            if (req.ActionType != Client110PartyPackets.ExpandingPartyUserInfoActionInspect
                || string.IsNullOrWhiteSpace(req.TargetName))
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                    Client110PartyPackets.ExpandingPartyUserInfoOpcode, packet.Sequence,
                    Client110PartyPackets.ExpandingPartyUserInfoRejectedAck110(0)), token);
                await context.RecordResultAsync("Client110ExpandingPartyUserInfoRejected", $"action={req.ActionType}");
                return new("Client110ExpandingPartyUserInfoRejected", $"action={req.ActionType}");
            }

            var targetPeer = FindOnlinePeerByName(context, req.TargetName, preferAdventureName: req.LookupMode == 1);
            var targetSnapshot = targetPeer?.Session.Snapshot;
            var targetSelected = targetSnapshot?.Get<LocalAccountSnapshot>()?.Selected;
            if (targetPeer is null || targetSnapshot is null || !targetSnapshot.Active || targetSelected is not { Id: > 0 })
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                    Client110PartyPackets.ExpandingPartyUserInfoOpcode, packet.Sequence,
                    Client110PartyPackets.ExpandingPartyUserInfoRejectedAck110(1)), token);
                await context.RecordResultAsync("Client110ExpandingPartyUserInfoNotFound", $"name={req.TargetName}");
                return new("Client110ExpandingPartyUserInfoNotFound", $"name={req.TargetName}");
            }

            var view = LocalEntryModule.View(targetSelected);
            byte targetChannel = targetPeer.ChannelId is >= 0 and <= byte.MaxValue
                ? (byte)targetPeer.ChannelId
                : (byte)0;
            byte[] mode0 = LocalActorProjection.Client110Mode0(context, targetSnapshot, view, targetChannel);
            byte[] mode3 = LocalActorProjection.Client110Mode3(context, targetSnapshot, targetPeer.Session.Id, view, targetChannel);
            byte[] ack = Client110PartyPackets.ExpandingPartyUserInfoInspectAck110(targetSelected.Id, mode0, mode3);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1,
                Client110PartyPackets.ExpandingPartyUserInfoOpcode, packet.Sequence, ack), token);
            string detail = $"uid={targetSelected.Id}; name={targetSelected.Name}; ch={targetChannel}";
            await context.RecordResultAsync("Client110ExpandingPartyUserInfoProjected", detail);
            return new("Client110ExpandingPartyUserInfoProjected", detail);
        }
    }

    private sealed class StaticAckHandler(string outcome, byte[] replyBody, int? requestLength = null) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (requestLength is int length && packet.Body.Length != length)
                throw new ProtocolException($"C{packet.Opcode} request must contain {length} bytes");
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, packet.Opcode, packet.Sequence, replyBody), token);
            await context.RecordResultAsync(outcome, $"opcode={packet.Opcode}; len={packet.Body.Length}");
            return new(outcome, $"opcode={packet.Opcode}");
        }
    }

    private sealed class ReturnSystemChnMissionHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            byte[] body = packet.Body;
            if (body.Length < 25 || body.Length > 32 || (body.Length > 25 && body.AsSpan(25).IndexOfAnyExcept((byte)0) >= 0))
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, 2055, packet.Sequence, [0, 1, 0]), token);
                await context.RecordResultAsync("Client110ReturnChnMissionRejected", $"len={body.Length}");
                return new("Client110ReturnChnMissionRejected", $"len={body.Length}");
            }

            uint op = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(13, 4));
            uint missionIndex = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(17, 4));
            uint count = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(21, 4));
            byte[] ack = new byte[9];
            ack[0] = 1;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(1, 4), op);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ack.AsSpan(5, 4), missionIndex);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, 2055, packet.Sequence, ack), token);
            string detail = $"op={op}; mission={missionIndex}; count={count}";
            await context.RecordResultAsync("Client110ReturnChnMissionAcknowledged", detail);
            return new("Client110ReturnChnMissionAcknowledged", detail);
        }
    }

    private sealed class SilentObserveHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            await context.RecordResultAsync("Client110AuxiliaryObserved", $"opcode={packet.Opcode}; len={packet.Body.Length}");
            return new("Client110AuxiliaryObserved", $"opcode={packet.Opcode}");
        }
    }
}

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110AdvancedDungeonModule
{
    private static async ValueTask<bool> TryChargeAdvancedEntryAsync(
        MeisterScope scope,
        RouteContext context,
        WirePacket packet,
        RuntimeState runtime,
        string contentCode,
        string contentName,
        ushort fatigueCost,
        ImmutableArray<uint> optionalTickets,
        ImmutableArray<uint> freeFatigueTickets,
        CancellationToken token)
    {
        var (success, _) = await TryChargeAdvancedEntryWithTicketsAsync(
            scope, context, packet, runtime, contentCode, contentName, fatigueCost, optionalTickets, freeFatigueTickets, token);
        return success;
    }

    private static async ValueTask<(bool Success, List<(string Account, ushort CharacterId, uint ConsumedTicketId)> ChargedTickets)> TryChargeAdvancedEntryWithTicketsAsync(
        MeisterScope scope,
        RouteContext context,
        WirePacket packet,
        RuntimeState runtime,
        string contentCode,
        string contentName,
        ushort fatigueCost,
        ImmutableArray<uint> optionalTickets,
        ImmutableArray<uint> freeFatigueTickets,
        CancellationToken token,
        ImmutableArray<uint> priorityTickets = default)
    {
        if (scope.AdmissionDungeon != 0
            && !LocalContentPhaseRules.IsDungeonAllowed(runtime.ContentPhase, 0, scope.AdmissionDungeon, 110, out string? phaseReason))
        {
            await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                BuildStartFailureAck(packet.Opcode, 4, failedPartySlot: 0), token);
            if (!string.IsNullOrWhiteSpace(phaseReason))
            {
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement(phaseReason), token);
            }
            return (false, []);
        }

        var targets = new List<Client110EndgameEntryCostHelper.MemberTarget>(scope.OnlineMembers.Count);
        foreach (var member in scope.OnlineMembers)
        {
            var acc = member.Peer.Session.Snapshot.Get<LocalAccountSnapshot>();
            string accountName = acc?.Account ?? "";
            ushort cid = acc?.Selected?.Id ?? (ushort)Math.Clamp(member.CharId, 0u, ushort.MaxValue);
            string charName = acc?.Selected?.Name ?? $"角色{cid}";
            targets.Add(new(
                member.Peer,
                accountName,
                cid,
                charName,
                member.Peer.Session.Id == context.Session.Id ? packet.Sequence : (ushort)0,
                member.Peer.Session.Id == context.Session.Id ? scope.AdmissionOwner : null));
        }

        var charge = await Client110EndgameEntryCostHelper.TryChargeMembersAsync(
            targets,
            deliveryKeyPrefix: $"adv:{contentCode}:{scope.AdmissionAttempt:N}",
            contentName: contentName,
            fatigueCost: fatigueCost,
            requiredTickets: default,
            optionalTickets: optionalTickets,
            freeFatigueTickets: freeFatigueTickets,
            missingTicketAnnouncementSuffix: null,
            now: runtime.Clock(),
            token: token,
            isAdmissionCurrent: () => IsAdvancedManagedRosterCurrent(runtime, scope, context),
            priorityTickets: priorityTickets,
            party: scope.IsMultiMemberParty
                ? new(runtime.PartyDungeons, scope.Roster!, scope.AdmissionDungeon, scope.AdmissionFame) : null);

        if (!charge.Success)
        {
            // DNF.exe 实证：全部 6 个半团本 Start(1986/2007/2083/2095/2129/2131) 失败分支均期望 23B AckSemiRaidStartFailure，
            // 未知之森期望 39B AckUnknownForestStartFailure，绝不可发 3B 通用错包。
            await SendReplyAsync(context, packet.Opcode, packet.Sequence,
                BuildStartFailureAck(packet.Opcode, 4, failedPartySlot: 0), token);
            if (!string.IsNullOrWhiteSpace(charge.FailureAnnouncement))
            {
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement(charge.FailureAnnouncement), token);
            }
            return (false, charge.ChargedTickets);
        }
        return (true, charge.ChargedTickets);
    }
}

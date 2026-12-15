using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110BakalRaidModule
{
    public sealed partial class Client110BakalRaidCoordinator
    {
        public async ValueTask<RouteResult> HandleVoteAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var req = Client110BakalRaidPackets.ReadVoteRequestOrCast(packet.Body);
            var outbound = new List<(ushort Opcode, byte[] Body)>();
            List<Guid> memberSessions = [];
            Dictionary<Guid, ushort>? abortPartyWires = null;
            bool voteAborted = false;

            lock (_gate)
            {
                if (TryFindSessionRaidLocked(context.Session.Id, out var raid)
                    && raid.StateRaw is RaidStateRunning or RaidStateStandbyVote)
                {
                    var member = raid.FindMember(context.Session.Id);
                    if (member is not null)
                    {
                        memberSessions = raid.Members.Select(m => m.SessionId).ToList();

                        if (req.VoteId == 0)
                        {
                            // 发起新投票
                            uint nextVoteId = ++raid.NextVoteId;
                            var vote = new BakalVoteSession(nextVoteId);
                            foreach (var m in raid.Members)
                                vote.MemberStates[m.CharacterId] = m.SessionId == context.Session.Id ? 1u : 0u;
                            raid.ActiveVote = vote;

                            outbound.Add((Client110BakalRaidPackets.VoteOpenNoticeOpcode,
                                Client110BakalRaidPackets.BakalVoteOpenN2351(vote.ToView(voteStatus: 0))));

                            // 单人团直接全票达成，立即结束投票并下发 N2352(status=1)
                            if (vote.IsResolved(out bool passed))
                            {
                                outbound.Add((Client110BakalRaidPackets.VoteUpdateNoticeOpcode,
                                    Client110BakalRaidPackets.BakalVoteUpdateN2352(vote.ToView(voteStatus: 1))));
                                raid.ActiveVote = null;
                                if (passed)
                                {
                                    voteAborted = true;
                                    abortPartyWires = CaptureMemberPartyWireIdsLocked(raid);
                                    AppendAbortedByVoteNoticesLocked(raid, outbound);
                                }
                            }
                        }
                        // The electorate and its denominator remain the same through disconnect/rejoin.
                        else if (raid.ActiveVote is { } active && active.VoteId == req.VoteId
                            && active.MemberStates.ContainsKey(member.CharacterId))
                        {
                            // 成员表决：1=同意(绿), 2=拒绝(红)
                            active.MemberStates[member.CharacterId] = req.ActionOrChoice == 1 ? 1u : 2u;
                            bool resolved = active.IsResolved(out bool passed);
                            outbound.Add((Client110BakalRaidPackets.VoteUpdateNoticeOpcode,
                                Client110BakalRaidPackets.BakalVoteUpdateN2352(active.ToView(voteStatus: resolved ? 1u : 0u))));

                            if (resolved)
                            {
                                raid.ActiveVote = null;
                                if (passed)
                                {
                                    voteAborted = true;
                                    abortPartyWires = CaptureMemberPartyWireIdsLocked(raid);
                                    AppendAbortedByVoteNoticesLocked(raid, outbound);
                                }
                            }
                        }
                    }
                }
            }

            foreach (var (opcode, body) in outbound)
                await SendNoticeAsync(context, opcode, packet.Sequence, body, token);
            if (outbound.Count > 0)
                BroadcastBatchToMembers(context, memberSessions, outbound);
            if (voteAborted)
            {
                await ReturnAllRaidMembersToCampAsync(
                    context,
                    memberSessions,
                    Client110BakalRaidPackets.WaitingAreaId,
                    packet.Sequence,
                    flushRewards: true,
                    token,
                    teleportAllToCamp: true,
                    sendForceCleanup: true,
                    removePartyWireIds: abortPartyWires);
            }

            return new("Client110BakalVoteProcessed", $"choice={req.ActionOrChoice}; voteId={req.VoteId}; frames={outbound.Count}");
        }

        private static Dictionary<Guid, ushort> CaptureMemberPartyWireIdsLocked(BakalRaidInstance raid)
        {
            var map = new Dictionary<Guid, ushort>(raid.Members.Count);
            foreach (var m in raid.Members)
            {
                if (m.PartyIndex is >= 1 and <= 3)
                    map[m.SessionId] = raid.Parties[m.PartyIndex - 1].WirePartyId;
            }
            return map;
        }
    }
}

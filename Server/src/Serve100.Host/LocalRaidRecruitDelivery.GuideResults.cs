using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalRaidRecruitDelivery
{
    // Keep only the already-committed display. A returning connection never gets
    // the old raid membership or a way to execute its reward transaction again.
    private sealed record GuideResult(Guid Raid,long Generation,Guid Owner,int ChannelId,byte ChannelType,
        LocalTownPoint Town,ImmutableArray<(ushort Opcode,byte[] Body)> Frames,bool Client110);

    private readonly Dictionary<(string Account,ushort Uid),GuideResult> _guideResults=[];

    private void RememberGuideResult(LocalPlayerIdentity identity,LocalRaidSharedRuntime runtime,LocalSharedRaid raid,
        byte stage,LocalRaidRewardCompletion completion,bool client110=false)
    {
        var key=(identity.Account,identity.Uid);
        lock(_gate)
            if(_guideResults.TryGetValue(key,out var prior)&&prior.Generation>=runtime.Generation)return;

        // The new client needs the finished raid's roster to resolve its reward window.
        var frames=ImmutableArray.CreateBuilder<(ushort Opcode,byte[] Body)>();
        var metadata=LocalRaidSharedFrames.Metadata(raid with {Phase=LocalRaidPhase.Running},stage,
            LocalRaidSharedFrames.RaidState(runtime).State,runtime.Mechanics.Sanity,client110:client110,participation:runtime.Participation);
        frames.Add((LocalRaidPackets.ModifyOpcode,LocalRaidPackets.Created(metadata,LocalRaidSharedProjection.Members(raid,runtime.Mechanics.Sanity,client110:client110,participation:runtime.Participation,stage:stage),client110)));
        frames.AddRange(LocalRaidSharedFrames.SettlementFrames(runtime,raid,stage,completion,client110));
        frames.Add((LocalRaidPackets.ModifyOpcode,LocalRaidPackets.Removed(LocalRaidSharedProjection.Id(raid,client110))));
        var pending=new GuideResult(raid.RaidId,runtime.Generation,identity.OwnerGuid,raid.ChannelId,raid.ChannelType,
            runtime.Reservation.Lobby.RecruitingPoint,frames.ToImmutable(),client110);
        lock(_gate)
        {
            if(_guideResults.TryGetValue(key,out var current)&&current.Generation>=runtime.Generation)return;
            if(!_guideResults.ContainsKey(key)&&_guideResults.Count>=_players.MaximumConnections)
                _guideResults.Remove(_guideResults.MinBy(pair=>pair.Value.Generation).Key);
            _guideResults[key]=pending;
        }
    }

    private void ForgetGuideResult(LocalPlayerIdentity identity,Guid raid)
    {
        var key=(identity.Account,identity.Uid);
        lock(_gate)
            if(_guideResults.TryGetValue(key,out var pending)&&pending.Raid==raid)_guideResults.Remove(key);
    }

    private async ValueTask ReplayGuideResultAsync(RouteContext context,CancellationToken token)
    {
        if(!_players.TryGet(context.Session,out var receiver)||!Ready(receiver))return;
        var id=receiver.Identity;
        GuideResult? pending;
        lock(_gate)_guideResults.TryGetValue((id.Account,id.Uid),out pending);
        if(pending is null||pending.Owner==id.OwnerGuid||pending.ChannelId!=id.ChannelId||pending.ChannelType!=id.ChannelType
            ||pending.Client110!=context.Client110Bridge)return;
        if(_recruiting.FindRaid(id) is not null){ForgetGuideResult(id,pending.Raid);return;}
        bool Current()
        {
            lock(_gate)
                if(!ReferenceEquals(_guideResults.GetValueOrDefault((id.Account,id.Uid)),pending))return false;
            return _players.TryGet(id.Session,out var actual)&&actual.Identity==id&&Ready(actual)
                &&LocalRaidLobbyRules.SameArea(actual.Channel.Position,pending.Town)
                &&actual.Snapshot.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle}
                &&_recruiting.FindRaid(id) is null;
        }
        var gate=LocalRevivalModule.ProjectionGate(id.Session);
        await gate.WaitAsync(token);
        try
        {
            if(!Current())return;
            foreach(var frame in pending.Frames)await SendAsync(id,frame.Opcode,frame.Body,0,Current,token);
            ForgetGuideResult(id,pending.Raid);
        }
        catch(LocalPlayerProjectionStaleException) { }
        finally {gate.Release();}
    }
}

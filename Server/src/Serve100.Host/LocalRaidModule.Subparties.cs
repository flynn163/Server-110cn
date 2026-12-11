using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class LocalRaidModule
{
    private sealed class ManagerHandler(LocalRaidRecruitDelivery? delivery):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalRaidPackets.ReadManager(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalRaidManageCommand(dto.ActionRaw,dto.MemberUidRaw,dto.ValueRaw,context.NativePartyNotices),token);
            var outcome=result.Outcome as LocalRaidOutcome??throw new ProtocolException("Raid manager omitted its owner result");
            await SendSubparty(outcome,context,packet.Opcode,packet.Sequence,delivery,token);
            return new("LocalRaid"+outcome.Result,outcome.Reason);
        }
    }
    private sealed class PartyHandler(IFrameHandler inner,LocalRaidRecruitDelivery? delivery):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var channel=context.Session.Snapshot.Get<LocalChannelState>();
            if(channel is null||!LocalRaidLobbyRules.TryGetType(channel.Kind,out _))return await inner.HandleAsync(packet,context,token);
            var dto=context.Client110Bridge?Client110PartyPackets.ReadCreate110(packet.Body):LocalPartyCreatePackets.Read(packet.Body);
            var command=new LocalRaidPartyCreateCommand(dto.KindRaw,dto.TitleStyle,dto.TitleBytes.ToImmutableArray(),dto.Capacity,
                dto.Dungeon,dto.Difficulty,dto.DetailRaw6,dto.DetailRaw8,dto.SemiRaidType,dto.SemiRaidMode,dto.OptionsRaw,context.NativePartyNotices)
                {RelaxedClient110Title=context.Client110Bridge};
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalRaidOutcome??throw new ProtocolException("Raid party omitted its owner result");
            await SendSubparty(outcome,context,packet.Opcode,packet.Sequence,delivery,token);
            return new("LocalRaid"+outcome.Result,outcome.Reason);
        }
    }

    private sealed class PartyLeaveHandler(IFrameHandler inner,LocalRaidRecruitDelivery delivery):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(context.Session.Snapshot.Get<LocalChannelState>() is not {} channel||!LocalRaidLobbyRules.TryGetType(channel.Kind,out _))
                return await inner.HandleAsync(packet,context,token);
            var request=LocalPartyPackets.ReadLeave(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalPartyLeaveCommand(request),token);
            var outcome=result.Outcome as LocalPartyLeaveOutcome??throw new ProtocolException("Raid party leave omitted its typed owner result");
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
                LocalPartyPackets.LeaveReply(outcome.Accepted)),token);
            if(outcome.Recruiting is not null)delivery.Publish();
            await context.RecordResultAsync("LocalRaidPartyLeave",System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Accepted,outcome.Reason,Version=outcome.Recruiting?.Version,ClientUI="NOT_OBSERVED"}));
            return new(outcome.Accepted?"LocalRaidPartyLeft":"LocalRaidPartyLeaveRejected",outcome.Reason);
        }
    }

    private static async ValueTask SendSubparty(LocalRaidOutcome outcome,RouteContext context,ushort opcode,ushort sequence,
        LocalRaidRecruitDelivery? delivery,CancellationToken token)
    {
        bool accepted=outcome.Result!=LocalRaidStatus.Rejected;
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,sequence,
            accepted?LocalRaidPackets.Accepted():LocalRaidPackets.Rejected(0)),token);
        if(!accepted)
        {
            await Notice(LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement("攻坚分队准备条件不符，请检查当前成员、编组和等候区状态。"));
        }
        else if(outcome.Recruiting is not null)
        {
            if(delivery is null)throw new ProtocolException("Shared party outcome has no real recipient delivery");
            delivery.Publish();
        }
        else
        {
            if(outcome.RemovedPartyIndex is {} removed)
                await Notice(9,context.Client110Bridge
                    ?Client110PartyPackets.Remove110(removed,(byte)Client110ChannelDirectoryPackets.DefaultServerGroup,LocalActorProjection.Channel(context))
                    :LocalPartyPackets.Remove(removed,0,LocalActorProjection.Channel(context)));
            if(outcome.Result is LocalRaidStatus.GroupChanged or LocalRaidStatus.GroupReplay)
            {
                var raid=View(outcome.Raid!,outcome.Account,context);
                await Notice(LocalRaidPackets.ModifyOpcode,LocalRaidPackets.MembersChanged(raid.Id,[raid.Leader],context.Client110Bridge));
            }
            if(outcome.Party is {Active:true} party)await Notice(9,PartyView(party,outcome.Raid!,outcome.Account,context));
        }
        await context.RecordResultAsync("LocalRaid"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
        {outcome.Reason,outcome.Raid?.RaidId,outcome.Party?.PartyId,outcome.Party?.Index,outcome.Raid?.GroupNumber,
            outcome.Raid?.PreySlotCode,outcome.RemovedPartyIndex,ClientUI="NOT_OBSERVED"}));
        ValueTask Notice(ushort id,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,id,sequence,body),token);
    }

    public static byte[] PartyView(LocalRaidSubpartyState party,LocalRaidState raid,LocalAccountSnapshot account,RouteContext context)
    {
        if(!ReferenceEquals(raid,context.Session.Snapshot.Get<LocalRaidState>())
            ||!ReferenceEquals(party,context.Session.Snapshot.Get<LocalRaidSubpartyState>())
            ||!party.Current(account,context.Session.Snapshot.Get<LocalChannelState>(),raid)||raid.Members.Length!=1
            ||raid.Members[0]!=party.CharacterId||party.CharacterId!=account.Selected?.Id)
            throw new ProtocolException("Raid party projection lacks its unchanged real member");
        byte group=context.Client110Bridge?(byte)Client110ChannelDirectoryPackets.DefaultServerGroup:(byte)0;
        var view=new LocalOculusPartySelfView(9999,party.Index,group,LocalActorProjection.Channel(context),0,party.CharacterId,
            party.DungeonIndex,party.Difficulty,0,0,0,new(0,0,0),
            new(0,0,4,0,0,0,0,0,0,0,0,0,0,0,0),new(0,0,0,0,0,0,0),new(0,0,0,0,0,0,0,0,0));
        return context.Client110Bridge
            ?Client110PartyPackets.Self110(view,party.TitleBytes.AsSpan())
            :LocalPartyPackets.Self(view,party.TitleBytes.AsSpan());
    }
}

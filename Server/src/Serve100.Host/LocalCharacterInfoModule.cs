using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalCharacterInfoModule
{
    private sealed record Identity(RouteContext Context,SessionSnapshot Snapshot,LocalAccountSnapshot Account);
    private static Identity? Capture(RouteContext context,LocalAccountSnapshot account)
    {
        var snapshot=context.Session.Snapshot;
        return ReferenceEquals(snapshot.Get<LocalAccountSnapshot>(),account)&&LocalCharacterInfoRules.Ready(snapshot)
            &&LocalEntryRules.Owns(account,context.Session.Id)?new(context,snapshot,account):null;
    }
    private static bool Current(Identity identity)
    {
        var now=identity.Context.Session.Snapshot;
        return ReferenceEquals(now.Get<LocalAccountSnapshot>(),identity.Account)&&LocalCharacterInfoRules.Ready(now)
            &&LocalEntryRules.Owns(identity.Account,identity.Context.Session.Id)
            &&ReferenceEquals(now.Get<LocalChannelState>(),identity.Snapshot.Get<LocalChannelState>())
            &&ReferenceEquals(now.Get<LocalAssetsSnapshot>(),identity.Snapshot.Get<LocalAssetsSnapshot>())
            &&ReferenceEquals(now.Get<LocalDungeonState>(),identity.Snapshot.Get<LocalDungeonState>())
            &&ReferenceEquals(now.Get<LocalTownRecovery>(),identity.Snapshot.Get<LocalTownRecovery>());
    }
    private static async ValueTask<Identity?> Authorize(RouteContext context,CancellationToken token)
    {
        var result=await context.Session.SubmitAsync(new LocalCharacterInfoCommand(),token);
        var outcome=result.Outcome as LocalEntryOutcome??throw new ProtocolException("Missing character inspection owner result");
        if(outcome.Status==LocalEntryStatus.LeaseLost)throw new LocalEntryLeaseException();
        return outcome.Status==LocalEntryStatus.CharacterInfo?Capture(context,outcome.State):null;
    }
    public static ValueTask<RouteResult> HandleAsync(RouteContext context,ushort target,CancellationToken token)
        =>ProjectAsync(context,target,null,0,token);

    internal static async ValueTask<RouteResult> ProjectAsync(RouteContext context,ushort target,LocalAdventureDirectory? directory,ushort seq,CancellationToken token,uint adventureProfileMode=0)
    {
        async ValueTask<RouteResult> Unavailable(string message)
        {
            if(directory==null)return await Reject(context,target,message,token);
            byte[] rejectBody=context.Client110Bridge
                ? (adventureProfileMode==2 ? LocalAdventurePackets.Rejected(3) : LocalAdventurePackets.ProfileEmpty110(target))
                : [0];
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalAdventurePackets.ProfileRequest,seq,rejectBody),token);
            return new("LocalAdventureProfile","Unavailable");
        }
        string operation=directory==null?"LocalCharacterInfo":"LocalAdventureProfile";
        var requester=await Authorize(context,token);
        if(requester is null)return await Unavailable("当前角色尚未就绪，暂时无法查看角色信息。");
        var matches=(context.OnlinePeers?.Invoke()??[]).Append(context).DistinctBy(peer=>peer.Session)
            .Where(peer=>peer.ChannelId==context.ChannelId&&peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id==target)
            .Take(2).ToArray();
        Identity? subject=null;
        if(matches.Length==1)
        {
            var peer=matches[0];
            if(peer.Session==context.Session)subject=requester;
            else
            {
                try{subject=await Authorize(peer,token);}
                catch(LocalEntryLeaseException){peer.Session.Cancel();}
                catch(OperationCanceledException) when(!token.IsCancellationRequested){}
            }
        }
        if(subject is null||subject.Account.Selected?.Id!=target||directory!=null&&subject.Account.Adventure.Name==null)
            return await Unavailable("目标角色不在线或尚未就绪，暂时无法查看。");
        bool Guard()=>Current(requester)&&Current(subject);
        var subjectView=LocalEntryModule.View(subject.Account.Selected);
        byte[][] frames;
        if(directory!=null&&context.Client110Bridge)
        {
            if(adventureProfileMode==2)
            {
                byte[] otherAchievementBody=await Client110AchievementModule.TryBuildOtherNoticeAsync(subject.Context,token)
                    ?? Client110AchievementPackets.OtherNotice([],[]);
                frames=
                [
                    PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalAdventurePackets.ProfileRequest,seq,
                        Client110AccountFlagModule.BuildCollection110(subject.Account,directory,ack:true,trailingData:otherAchievementBody))
                ];
            }
            else
            {
                byte[]? otherAchievementBody=await Client110AchievementModule.TryBuildOtherNoticeAsync(subject.Context,token);
                var list=new List<byte[]>(3)
                {
                    PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalAdventurePackets.ProfileNotice,seq,
                        Client110AccountFlagModule.BuildCollection110(subject.Account,directory,ack:false))
                };
                if(otherAchievementBody is not null)
                    list.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,Client110AchievementPackets.OtherNoticeOpcode,seq,otherAchievementBody));
                list.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalAdventurePackets.ProfileRequest,seq,
                    Client110AccountFlagModule.BuildProfile110(subject.Account,ack:true,mode:1,publicView:true)));
                frames=list.ToArray();
            }
        }
        else
        {
            var frame=directory==null?PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,0,
                LocalActorProjection.Mode3(context,subject.Snapshot,subject.Context.Session.Id,subjectView)):
                PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalAdventurePackets.ProfileRequest,seq,LocalAdventureModule.Profile(subject.Account,directory,true,publicView:true));
            frames=directory==null&&context.Client110Bridge&&subject.Context.Session!=context.Session
                ?[
                    PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,0,
                        LocalActorProjection.Mode0(context,subject.Snapshot,subjectView)),
                    frame
                ]
                :[frame];
        }
        if(!Guard())
        {
            if(directory!=null&&Current(requester))return await Unavailable("目标角色状态已变更，请重试。");
            return new(operation+"Stale");
        }
        if(context.SendCompletedAsync is {} send)
        {
            try
            {
                for(int i=0;i<frames.Length;i++)
                    await send(frames[i],Guard,token);
            }
            catch(LocalPlayerProjectionStaleException)
            {
                if(directory!=null&&Current(requester))return await Unavailable("目标角色状态已变更，请重试。");
                return new(operation+"Stale");
            }
        }
        else if(context.TrySendBatch is {} enqueue)
        {
            if(!enqueue(frames,Guard))
            {
                if(directory!=null&&Current(requester))return await Unavailable("目标角色状态已变更，请重试。");
                return new(operation+"Unavailable","Transport did not accept the projection");
            }
        }
        else
        {
            for(int i=0;i<frames.Length;i++)
                await context.SendAsync(frames[i],token);
        }
        string outcome=operation+"Projected";
        await context.RecordResultAsync(outcome,$"target={target}; UI=NOT_OBSERVED");
        return new(outcome);
    }
    private static async ValueTask<RouteResult> Reject(RouteContext context,ushort target,string message,CancellationToken token)
    {
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,488,0,LocalServerNoticePackets.Announcement(message)),token);
        await context.RecordResultAsync("LocalCharacterInfoUnavailable",$"target={target}; {message}");
        return new("LocalCharacterInfoUnavailable");
    }
}

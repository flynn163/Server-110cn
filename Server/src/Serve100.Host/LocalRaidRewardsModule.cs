using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Bounded delivery probe, including ordinary-channel reconnects.
/// Entitlements and claim status remain in the permanent store.</summary>
public sealed class LocalRaidRewardsModule
{
    private readonly LocalRaidRecruitDelivery delivery;
    public LocalRaidRewardsModule(LocalRaidRecruitDelivery delivery)=>this.delivery=delivery;
    private sealed class Probe {public ushort Uid;public long Epoch,Next;public bool BlockedNotified;public DateTimeOffset NextCounts;}
    private readonly ConditionalWeakTable<GameSession,Probe> _probes=new();
    private static bool CanShowClaimNotice(SessionSnapshot snapshot,LocalAccountSnapshot recipient)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();
        return account is {Phase:LocalEntryPhase.TownReady,Selected:{} character}
            &&account.OwnerGuid==recipient.OwnerGuid&&account.Epoch==recipient.Epoch&&character.Id==recipient.Selected?.Id
            &&snapshot.Get<LocalDungeonState>()?.Current(account)!=true
            &&snapshot.Get<LocalTownRecovery>()?.Current(account)!=true
            &&snapshot.Get<LocalFateState>()?.Current(account)!=true
            &&!(snapshot.Get<LocalArcadeState>() is {Closed:false} arcade&&arcade.BelongsTo(account));
    }
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer}
            ?new(route.Key,new Handler(this,route.Value)):route;
    }
    internal static string? SirocoReceipt(IEnumerable<(uint Item,uint Count)> items)
    {
        var rows=new List<string>();
        foreach(var group in items.GroupBy(i=>i.Item))
        {
            string name=group.Key switch
            {
                10344903u=>"星辰百变部件",
                10334653u=>"融合的四方龙息",
                10338508u=>"耀眼的记忆碎片",
                10336285u=>"燃烧的爆龙王印章",
                3341u=>"魔刹石",
                10316031u=>"紫英花瓣",
                10316032u=>"精巧的紫英花瓣",
                490018223u=>"绚烂水晶花瓣",
                _=>$"物品{group.Key}"
            };
            rows.Add($"{name}×{group.Sum(i=>(long)i.Count)}");
        }
        if(rows.Count==0)return null;
        string text="二阶段已领取 "+string.Join("、",rows);
        return text.Length<128?text:null;
    }

    private sealed class Handler(LocalRaidRewardsModule owner,IFrameHandler inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is not {} character||account.Phase!=LocalEntryPhase.TownReady
                ||context.Session.Snapshot.Get<LocalChannelState>() is not {Ready:true})return result;
            var probe=owner._probes.GetValue(context.Session,static _=>new());long now=Environment.TickCount64;
            if(owner.delivery.HasPendingSettlement(context.Session)){probe.Next=now;return result;}
            bool sameCharacter=probe.Uid==character.Id&&probe.Epoch==account.Epoch;
            bool refreshCounts=context.Client110Bridge&&(!sameCharacter||DateTimeOffset.UtcNow>=probe.NextCounts
                ||result.Outcome is "LocalEntryTownReady" or "LocalEntryTownEntered" or "LocalEntryRaidReady" or "LocalEntryRaidEntered");
            if(sameCharacter&&!refreshCounts&&now<probe.Next)return result;
            var gate=LocalRevivalModule.ProjectionGate(context.Session);await gate.WaitAsync(token);
            try
            {
                if(probe.Uid!=character.Id||probe.Epoch!=account.Epoch)probe.BlockedNotified=false;
                probe.Uid=character.Id;probe.Epoch=account.Epoch;
                if(owner.delivery.HasPendingSettlement(context.Session)){probe.Next=now;return result;}
                if(refreshCounts)
                {
                    var counts=await owner.delivery.ReadCountsAsync(context,account,token);
                    probe.NextCounts=counts?.NextReset??DateTimeOffset.UtcNow.AddMinutes(1);
                    if(counts is not null&&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {} current
                        &&current.OwnerGuid==account.OwnerGuid&&current.Epoch==account.Epoch&&current.Selected?.Id==character.Id)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,
                            0,Client110LegionPreBakalPackets.RaidClearCountNoticeOpcode,packet.Sequence,
                            Client110RaidCountProjection.Shared(context,current,counts)),token);
                    }
                }
                LocalRaidRewardClaimOutcome? lastClaimed=null;
                bool claimedStageReward=false,returnedTicket=false;
                List<string>? receipts=null;
                var terminal=LocalRaidRewardClaimStatus.Claimed;
                for(int step=0;step<8;step++)
                {
                    var effect=await context.Session.SubmitAsync(new LocalRaidRewardClaimNextCommand(),token);
                    var claim=effect.Outcome as LocalRaidRewardClaimOutcome??throw new ProtocolException("Missing actual raid reward claim outcome");
                    if(claim.Result==LocalRaidRewardClaimStatus.Claimed)
                    {
                        lastClaimed=claim;
                        if(context.Client110Bridge&&!claim.SirocoItems.IsDefaultOrEmpty&&SirocoReceipt(claim.SirocoItems) is {} text)
                            (receipts??=[]).Add(text);
                        if(claim.Phase==byte.MaxValue)returnedTicket=true;
                        else claimedStageReward=true;
                        probe.BlockedNotified=false;
                        await context.RecordResultAsync("RaidRewardClaimed",System.Text.Json.JsonSerializer.Serialize(new
                            {claim.RaidId,claim.Phase,Character=claim.Account.Selected!.Id,Revision=claim.Assets!.Revision,UI="NOT_OBSERVED"}));
                        continue;
                    }
                    terminal=claim.Result;
                    break;
                }
                if(lastClaimed is not null)
                {
                    if(context.Client110Bridge)
                    {
                        await Client110AssetsSkillsModule.ProjectBagAsync(context,packet.Sequence,lastClaimed.Assets!,token);
                    }
                    else
                    {
                        var bodies=LocalAssetsModule.GameplayPackets(lastClaimed.Assets!,context.CashPurchaseLimits,lastClaimed.Account.Selected,
                            context.CharacterCashPurchaseLimits,context.CashPurchasePolicies,context.CharacterCashPurchasePolicies);
                        var frames=bodies.Select(body=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,body.Opcode,packet.Sequence,body.Body)).ToArray();
                        foreach(var frame in frames)await context.SendAsync(frame,token);
                    }
                    if(CanShowClaimNotice(context.Session.Snapshot,lastClaimed.Account))
                    {
                        if(receipts is not null)
                            foreach(string text in receipts)
                                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalChatPackets.PrivateOpcode,
                                    packet.Sequence,LocalChatPackets.Private(1,0,"[系统 希洛克]",text)),token);
                        string notice=(claimedStageReward,returnedTicket) switch
                        {
                            (true,true)=>"已发放攻坚战通关奖励，并返还重试入场券。",
                            (false,true)=>"已返还攻坚战重试入场券。",
                            _=>"已发放攻坚战通关奖励。"
                        };
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                            packet.Sequence,LocalServerNoticePackets.Announcement(notice)),token);
                    }
                    owner.delivery.Publish();
                }
                if(terminal==LocalRaidRewardClaimStatus.CapacityBlocked&&!probe.BlockedNotified)
                {
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalServerNoticePackets.Opcode,
                        packet.Sequence,LocalServerNoticePackets.Announcement("团本奖励已保留，请整理背包并减轻负重后领取。")),token);
                    probe.BlockedNotified=true;
                }
                bool throttle=(terminal==LocalRaidRewardClaimStatus.None&&!owner.delivery.HasPendingSettlement(context.Session))
                    ||terminal==LocalRaidRewardClaimStatus.CapacityBlocked;
                probe.Next=throttle?checked(now+1000):now;
            }
            finally{gate.Release();}
            return result;
        }
    }
}

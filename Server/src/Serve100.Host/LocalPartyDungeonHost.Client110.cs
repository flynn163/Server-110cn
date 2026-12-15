using System.Runtime.ExceptionServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyDungeonHost
{
    private static async ValueTask SendClient110DungeonAsync(
        WirePacket packet,
        LocalDungeonOutcome outcome,
        RouteContext context,
        ushort sequence,
        bool isRequester,
        bool partyChanged,
        LocalPartyRoster? roster,
        RouteContext source,
        CancellationToken token)
    {
        var selected=outcome.Account.Selected??throw new ProtocolException("110CN shared dungeon result has no character");
        var actor=LocalDungeonFlow.ActorView(selected,outcome.Result);
        var ctx110=Client110DungeonModule.WithBridgeFlag(context);

        if(outcome.OperationHopeRemaining is {} hopeCounts&&outcome.Result!=LocalDungeonStatus.EntryStarted)
        {
            await ctx110.SendAsync(Frame(0,LocalEvildomWarPackets.CountersOpcode,sequence,
                LocalEvildomWarPackets.Counters(LocalOperationHopeLayout.Dungeon,hopeCounts.Daily,hopeCounts.Weekly)),token);
        }

        if(outcome.Result==LocalDungeonStatus.Rejected)
        {
            switch(packet.Opcode)
            {
                case 15:
                    await ctx110.SendAsync(Frame(1,15,sequence,Client110DungeonPackets.SelectRejected(4)),token);
                    break;
                case 16:
                    byte[] rejectBody=outcome.Rejection switch
                    {
                        LocalDungeonRejection.FatigueUnavailable=>Client110DungeonPackets.EnterFatigueRejected(),
                        LocalDungeonRejection.LevelTooLow=>Client110DungeonPackets.EnterLevelRejected(),
                        _=>Client110DungeonPackets.EnterRejected(4)
                    };
                    await ctx110.SendAsync(Frame(1,16,sequence,rejectBody),token);
                    break;
                case 45:
                    await ctx110.SendAsync(Frame(1,45,sequence,[0,4,0]),token);
                    break;
                case 37:
                case 191:
                    break;
                default:
                    throw new ProtocolException("110CN shared dungeon loading completion rejected: "+outcome.Reason);
            }
            return;
        }

        switch(outcome.Result)
        {
            case LocalDungeonStatus.SceneControl:
                await ctx110.SendAsync(Frame(0,170,sequence,
                    LocalDungeonPackets.SceneControl(actor.Id,outcome.SceneControlState,outcome.SceneControlKind)),token);
                break;

            case LocalDungeonStatus.SelectorAcknowledged:
                await ctx110.SendAsync(Frame(1,15,sequence,Client110DungeonPackets.SelectAccepted()),token);
                if(outcome.RequiredEntryTickets>0)
                    await ctx110.SendAsync(Frame(0,LocalServerNoticePackets.Opcode,sequence,LocalDungeonFlow.WisdomTicketNotice(outcome.RequiredEntryTickets)),token);
                break;

            case LocalDungeonStatus.SelectorOpened:
                if(roster is not null)
                {
                    // Supply 110CN Mode0 for every participant and Client110PeerMode1 for OTHER teammates only
                    // (PeerMode1 creates teammates' CDungeonCharacter & registers P2PSyncMgr before N27;
                    // NEVER emit Mode1 for self here, as 110CN Mode1 clears own 38 worn slots when count==0).
                    foreach(var entry in roster.Members)
                    {
                        var peer=Find(source,entry.Identity);
                        var character=peer?.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
                        if(peer is null||character is null)continue;
                        var view=LocalEntryModule.View(character);
                        await ctx110.SendAsync(Frame(0,2,sequence,LocalActorProjection.Client110Mode0(ctx110,peer.Session.Snapshot,view)),token);
                        if(peer.Session!=ctx110.Session)
                            await ctx110.SendAsync(Frame(0,2,sequence,LocalActorProjection.Client110PeerMode1(ctx110,peer.Session.Snapshot,peer.Session.Id,view)),token);
                    }
                }
                if(outcome.Run.Gate==LocalRubyCurse.Gate&&outcome.Assets is {} rubySelectorAssets)
                {
                    foreach(var projection in LocalRubyProjection.Packets(rubySelectorAssets,outcome.Run))
                        await ctx110.SendAsync(Frame(0,projection.Opcode,sequence,projection.Body),token);
                }
                await ctx110.SendAsync(Frame(1,15,sequence,Client110DungeonPackets.SelectAccepted()),token);
                await ctx110.SendAsync(Frame(0,36,sequence,Client110EntryPackets.Fatigue(actor)),token);
                await ctx110.SendAsync(Frame(0,5,sequence,Client110DungeonModule.BuildPermissionsN5(selected,outcome.Run.Permissions)),token);
                if(outcome.Run.Gate==LocalWatcherRules.Gate)
                    await ctx110.SendAsync(Frame(0,LocalWatcherPackets.GaugeOpcode110,sequence,LocalWatcherPackets.Gauge(LocalWatcherGaugeRules.Read(selected.Gameplay))),token);
                if(roster is not null)
                {
                    foreach(var member in roster.Members)
                        await ctx110.SendAsync(Frame(0,3,sequence,LocalDungeonPackets.State(member.Identity.Character)),token);
                    byte hostSlot=roster.Members.Single(m=>m.Identity.Session.Id==roster.Leader).Slot;
                    await ctx110.SendAsync(Frame(0,26,sequence,LocalPartyP2pPackets.Host(hostSlot,roster.Settings.Client110UnknownForest)),token);
                }
                await ctx110.SendAsync(Frame(0,27,sequence,Client110DungeonPackets.EmptyN27()),token);
                if(outcome.RequiredEntryTickets>0)
                    await ctx110.SendAsync(Frame(0,LocalServerNoticePackets.Opcode,sequence,LocalDungeonFlow.WisdomTicketNotice(outcome.RequiredEntryTickets)),token);
                break;

            case LocalDungeonStatus.EntryStarted:
                if(outcome.Run.Gate==LocalRubyCurse.Gate&&outcome.Assets is {} rubyEntryAssets)
                {
                    foreach(var projection in LocalRubyProjection.Packets(rubyEntryAssets,outcome.Run))
                        await ctx110.SendAsync(Frame(0,projection.Opcode,sequence,projection.Body),token);
                }
                // DNF.exe 0x3fc0513 -> 0x46c02c7 实证：首房加载态 N29 尾字节必须为 0xFF（null）才能一次性将全队注册进首房；
                // 运行态切房（C45 RoomStarted）再按成员物理槽位 0..3 下发。
                await Client110DungeonModule.SendEntryCoreAsync(outcome,ctx110,sequence,acknowledgeEntry:isRequester,token,
                    recipientSlot:null);
                if(roster is {Members.Length:>=2})
                {
                    foreach(var member in roster.Members)
                        await ctx110.SendAsync(Frame(0,3,sequence,LocalDungeonPackets.State(member.Identity.Character)),token);
                }
                if(outcome.Run.StormWrathWeek!=0)
                    await Client110DungeonModule.ProjectStormWrathWeeklyAsync(outcome.Account,ctx110,sequence,token);
                break;

            case LocalDungeonStatus.EntryResumed:
                await Client110DungeonModule.SendEntryCoreAsync(outcome,ctx110,sequence,acknowledgeEntry:isRequester,token,
                    recipientSlot:null);
                if(roster is {Members.Length:>=2})
                {
                    foreach(var member in roster.Members)
                        await ctx110.SendAsync(Frame(0,3,sequence,LocalDungeonPackets.State(member.Identity.Character)),token);
                }
                if(outcome.Run.StormWrathWeek!=0)
                    await Client110DungeonModule.ProjectStormWrathWeeklyAsync(outcome.Account,ctx110,sequence,token);
                break;

            case LocalDungeonStatus.EntryReplay:
                await ctx110.SendAsync(Frame(1,16,sequence,Client110DungeonPackets.EnterAccepted()),token);
                break;

            case LocalDungeonStatus.RoomStarted:
            {
                ReadOnlyMemory<byte> roomExtension=default;
                if(packet.Opcode==45&&packet.Body.Length>0)
                {
                    var move110=Client110DungeonPackets.ReadMoveRoom(packet.Body);
                    if(move110.RoomExtension.Length==Client110DungeonPackets.RoomExtensionBytes)
                        roomExtension=move110.RoomExtension.AsMemory();
                }
                await Client110DungeonModule.SendRoomAsync(outcome,ctx110,sequence,token,
                    recipientSlot:roster?.Members.FirstOrDefault(m=>m.Identity.Session.Id==ctx110.Session.Id)?.Slot,
                    roomExtension:roomExtension,
                    acknowledgeMove:isRequester);
                break;
            }

            case LocalDungeonStatus.RoomReplay:
                await ctx110.SendAsync(Frame(1,45,sequence,[1]),token);
                break;

            case LocalDungeonStatus.Loaded:
                if(isRequester&&!partyChanged)
                    await ctx110.SendAsync(Frame(1,37,sequence,[1]),token);
                await ctx110.SendAsync(Frame(0,37,sequence,LocalEntryModule.CharacterState(selected)),token);
                await ctx110.SendAsync(Frame(0,30,sequence,new byte[5]),token);
                await ctx110.SendAsync(Frame(0,120,sequence,LocalEntryPackets.TownScene()),token);
                await ctx110.SendAsync(Frame(0,36,sequence,Client110EntryPackets.Fatigue(actor)),token);
                if(outcome.Run.ReceiptOwner!=Guid.Empty&&outcome.Run.Scene is {} scene)
                {
                    ushort first=LocalDungeonNavigation.SceneActorBase(outcome.Run);
                    foreach(ushort dead in outcome.Run.DeadActors.Where(id=>id>=first&&id<first+scene.Monsters.Length).Order())
                    {
                        var roomDrops=outcome.Run.GroundDrops.Values
                            .Where(drop=>drop.MonsterActor==dead&&drop.RoomX==scene.X&&drop.RoomY==scene.Y)
                            .OrderBy(drop=>drop.SceneSlot)
                            .Select(Client110DungeonModule.WireDrop110)
                            .ToArray();
                        await ctx110.SendAsync(Frame(0,38,sequence,Client110DungeonPackets.DropsN38(dead,roomDrops,selected.Id)),token);
                    }
                    foreach(var dead in outcome.Run.DeadPassiveObjects.Where(row=>row.X==scene.X&&row.Y==scene.Y).OrderBy(row=>row.Code))
                    {
                        var passiveDrops=outcome.Run.GroundDrops.Values
                            .Where(drop=>drop.MonsterActor==dead.Code&&drop.RoomX==scene.X&&drop.RoomY==scene.Y)
                            .OrderBy(drop=>drop.SceneSlot)
                            .Select(Client110DungeonModule.WireDrop110)
                            .ToArray();
                        await ctx110.SendAsync(Frame(0,38,sequence,Client110DungeonPackets.DropsN38(checked((ushort)dead.Code),passiveDrops,selected.Id)),token);
                    }
                }
                if(outcome.Run.Gate!=LocalTutorialRules.Gate||!LocalTutorialRules.Pending(selected))
                {
                    if(roster is {Members.Length:>=2})
                    {
                        foreach(var member in roster.Members)
                        {
                            await ctx110.SendAsync(Frame(0,3,sequence,LocalDungeonPackets.State(member.Identity.Character)),token);
                            if(member.Identity.Session!=ctx110.Session
                                &&member.Identity.Session.Snapshot.Get<LocalDungeonState>() is {Death:not null} deadPeerRun
                                &&deadPeerRun.RunId==outcome.Run.RunId)
                            {
                                await ctx110.SendAsync(Frame(0,32,0,LocalRevivalPackets.State(member.Identity.Character,alive:false)),token);
                            }
                        }
                    }
                    else
                    {
                        await ctx110.SendAsync(Frame(0,3,sequence,LocalDungeonPackets.State(actor.Id)),token);
                    }
                }
                if(outcome.Run.Visited.Count==1&&LocalOperationHopeMission.Select(outcome.Run) is >0 and var hopeMission)
                    await ctx110.SendAsync(Frame(1,31,sequence,LocalQuestsPackets.Accepted(hopeMission,1)),token);
                break;

            case LocalDungeonStatus.LoadReplay:
                if(outcome.Run.Phase==LocalDungeonPhase.Ready&&outcome.Run.ReceiptOwner!=Guid.Empty)
                    goto case LocalDungeonStatus.Loaded;
                await ctx110.SendAsync(Frame(1,37,sequence,[1]),token);
                break;

            case LocalDungeonStatus.Sync:
                await ctx110.SendAsync(Frame(1,packet.Opcode,sequence,Client110EntryPackets.SyncAccepted()),token);
                break;

            case LocalDungeonStatus.LayerDeferred:
            case LocalDungeonStatus.LayerSkipped:
                break;
        }
    }

    private static async ValueTask SendClient110RevivalAsync(
        LocalRevivalOutcome outcome,
        RouteContext context,
        ushort sequence,
        ushort opcode,
        CancellationToken token,
        byte? exitOption=null,bool releaseGiveUpLock=false)
    {
        await context.RecordResultAsync("Client110Revival"+outcome.Result,
            $"run={outcome.Run.RunId}; cycle={outcome.Run.DeathCycle}; reason={outcome.Reason}");
        if(outcome.Result==LocalRevivalStatus.Rejected)
        {
            if(opcode==41)
            {
                await context.SendAsync(Frame(1,41,sequence,Client110DungeonPackets.ReviveRejected()),token);
                return;
            }
            if(opcode==72)
            {
                await context.SendAsync(Frame(1,72,sequence,Client110DungeonPackets.ExitRejected110(exitOption??2)),token);
                return;
            }
            if(opcode is 40 or 42 or 132)
                return;
            throw new ProtocolException(outcome.Reason??"110CN shared dungeon action rejected");
        }
        if(outcome.Result==LocalRevivalStatus.Ignored)return;
        if(outcome.Result==LocalRevivalStatus.Replay&&opcode==41)
        {
            await context.SendAsync(Frame(1,41,sequence,Client110DungeonPackets.ReviveRejected()),token);
            return;
        }
        var character=outcome.Account.Selected??throw new ProtocolException("110CN shared revival outcome has no character");
        switch(outcome.Result)
        {
            case LocalRevivalStatus.Dead:
                await context.SendAsync(Frame(0,32,sequence,LocalRevivalPackets.State(character.Id,alive:false)),token);
                break;

            case LocalRevivalStatus.Revived:
                if(opcode==41)
                    await context.SendAsync(Frame(1,41,sequence,Client110DungeonPackets.ReviveAccepted(character.Id)),token);
                byte[] stateBody=outcome.BlessedRevival
                    ?LocalRevivalPackets.BlessingRevived(character.Id)
                    :LocalRevivalPackets.State(character.Id,alive:true);
                await context.SendAsync(Frame(0,32,sequence,stateBody),token);
                if(outcome.Assets is {} revivedAssets)
                    await context.SendAsync(Frame(0,14,sequence,Client110DungeonPackets.ReviveCoinUpdate(checked((uint)revivedAssets.Coin))),token);
                if(outcome.Oculus is {} party)
                    await context.SendAsync(Frame(0,1771,sequence,LocalOculusModule.RunningState(party)),token);
                break;

            case LocalRevivalStatus.Returned:
                if(outcome.AbandonedHopeMission!=0)
                    await context.SendAsync(Frame(1,32,sequence,LocalQuestsPackets.Abandoned(outcome.AbandonedHopeMission)),token);
                if(opcode==41)
                    await context.SendAsync(Frame(1,41,sequence,Client110DungeonPackets.ReviveRejected()),token);
                else if(opcode==72)
                    await context.SendAsync(Frame(1,72,sequence,LocalDungeonSettlementPackets.Exit(1,exitOption??2)),token);
                var actor=LocalEntryModule.View(character);
                if(context.Session.Snapshot.Get<LocalChannelState>() is {} raidChannel&&LocalRaidLobbyRules.TryGetType(raidChannel.Kind,out _))
                {
                    if(!LocalRaidPreyReturnRecovery.TryReturnedPoint(context.Session.Id,context.Session.Snapshot,out var raidPoint))
                        throw new ProtocolException("Prey return lost its qualified current raid point");
                    actor=actor with {Town=checked((byte)raidPoint.Town),Area=checked((byte)raidPoint.Area),X=raidPoint.X,Y=raidPoint.Y,
                        Direction=raidPoint.Direction,AreaState=0};
                }
                else if(context.Session.Snapshot.Get<LocalChannelState>() is {Position:{} point} channel
                    &&(channel.Kind==LocalChannelKind.Oculus||channel.Kind==LocalChannelKind.SpecialLobby
                        &&(channel.SpecialChannelId is 69 or 72 or 73 or 88||LocalSpecialChannelRules.IsClient110(channel.SpecialChannelId))))
                {
                    actor=actor with {Town=checked((byte)point.Town),Area=checked((byte)point.Area),X=point.X,Y=point.Y,
                        Direction=point.Direction,AreaState=0};
                }
                await context.SendAsync(Frame(0,23,sequence,Client110EntryPackets.Area(actor)),token);
                await context.SendAsync(Frame(0,24,sequence,Client110EntryPackets.Town(actor)),token);
                if(releaseGiveUpLock&&opcode==42)
                    await context.SendAsync(Frame(1,42,sequence,LocalRevivalPackets.GiveUpPenaltyApplied()),token);
                if(outcome.Assets is {} returnedAssets)
                    await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(
                        context,sequence,outcome.BeforeAssets,returnedAssets,token);
                break;
        }
    }

    private static async ValueTask DrainWeiyangClient110Async(
        RouteContext context,
        CancellationToken token,
        Func<SessionCommand,ValueTask<LocalDungeonSettlementOutcome?>> submit)
    {
        var snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalDungeonState>() is not {Phase:LocalDungeonPhase.Ready,DungeonCleared:true,WeiyangEntry:not null} run
            ||snapshot.Get<LocalAccountSnapshot>() is not {} account
            ||snapshot.Get<LocalDungeonPendingConfirmationState>() is not {} pending||!pending.Current(account,run))
            return;
        if(!pending.Confirmations.IsDefaultOrEmpty)
        {
            ushort sequence=pending.Confirmations[0].Sequence;
            var confirmation=await submit(new LocalDungeonTryConfirmPendingCommand());
            if(confirmation is null)return;
            await context.RecordResultAsync("Client110WeiyangLoadedConfirmation"+confirmation.Result,confirmation.Reason);
            await Client110DungeonModule.ProjectConfirmationAsync(confirmation,context,sequence,token);
        }
        snapshot=context.Session.Snapshot;
        if(snapshot.Get<LocalDungeonPendingConfirmationState>() is not {WeiyangResult:{} report} result||!result.Current(account,run))
            return;
        var outcome=await submit(new LocalDungeonDrainWeiyangResultCommand(run.RunId));
        if(outcome is null)return;
        await context.RecordResultAsync("Client110WeiyangLoadedResult"+outcome.Result,outcome.Reason);
        if(outcome.Result==LocalDungeonSettlementStatus.ConfirmationSkipped)return;
        if(outcome.Result!=LocalDungeonSettlementStatus.WeiyangCompleted)
            throw new ProtocolException(outcome.Reason??"Deferred 110CN Weiyang result failed");
        if(!outcome.Apply)return;

        await Client110DungeonModule.ProjectWeiyangResultAsync(outcome,context,report.Sequence,token);
        LocalAssetsSnapshot? assets=outcome.Assets;
        if(assets is null&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} snapshotAssets&&snapshotAssets.BelongsTo(outcome.Account))
            assets=snapshotAssets;
        if(assets is not null)
        {
            var oddRows=assets.Items
                .Where(row=>row.Location==LocalWeiyangAssetRules.OddInventory&&!LocalWeiyangAssetRules.Worn(row))
                .OrderBy(row=>row.Slot)
                .Select(LocalWeiyangProjection.OddRow)
                .ToArray();
            if(oddRows.Length!=0)
                await context.SendAsync(Frame(0,14,report.Sequence,Client110WeiyangPackets.ItemRows(LocalWeiyangAssetRules.OddInventory,oddRows)),token);
            var compassRows=assets.Items
                .Where(row=>row.Location==LocalWeiyangAssetRules.CompassInventory)
                .OrderBy(row=>row.Slot)
                .Select(LocalWeiyangProjection.CompassRow)
                .ToArray();
            if(compassRows.Length!=0)
                await context.SendAsync(Frame(0,14,report.Sequence,Client110WeiyangPackets.ItemRows(LocalWeiyangAssetRules.CompassInventory,compassRows)),token);
        }
    }
}

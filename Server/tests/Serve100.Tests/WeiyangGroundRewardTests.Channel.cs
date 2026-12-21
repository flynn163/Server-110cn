using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class WeiyangGroundRewardTests
{
    private sealed class ChannelTowns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)
            =>town is 1 or 125 or 126&&area<=2&&x<2000&&y<600;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private sealed class PreviewStore(LocalAssetsSnapshot assets):ILocalAssetsStore
    {
        public int Writes;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(assets);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
        {Writes++;throw new InvalidOperationException("Preview must not write");}
    }
    private sealed class ChannelNoDungeons:ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>null;
    }
    private sealed class ChannelNoCharacters:ILocalCharacterTemplates
    {public LocalCharacterTemplate? Get(byte job)=>null;}
    private static async Task ChannelPreview()
    {
        var owner=Guid.NewGuid();var templates=new Templates();var dungeons=new Dungeon();
        var character=new LocalCharacter(1,0,"ChannelPreview",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),1,0,100,200,5,0,new('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100},
                Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(8718,1)}}};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.Selected,[character],character);
        var compass=new LocalItemAsset(Guid.NewGuid(),templates.Get(501)!,1,48,0,
            new(0,0){WeiyangCompass=LocalWeiyangCompassPlanner.Generate(dungeons,501,_=>0).State},ImmutableArray.Create(new byte[119]),[]);
        var assets=new LocalAssetsSnapshot(owner,1,1,0,[]){Items=[compass]};
        var store=new PreviewStore(assets);var executor=new LocalWeiyangEntryExecutor(store,new ChannelTowns(),dungeons,new Runtime(),new Odd(),templates,new FoundationExecutor(),true);
        var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(126,2,600,300,5)){SpecialChannelId=69};
        var body=ImmutableArray.Create(new byte[18]);
        async Task<LocalWeiyangDungeonOutcome> Preview(LocalChannelState value,LocalDungeonState? run=null,LocalTownRecovery? recovery=null,sbyte operation=0)
        {
            var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets)
                .Add(typeof(LocalChannelState),value).Add(typeof(LocalDungeonState),run??LocalDungeonState.Empty);
            if(recovery is not null)states=states.Add(typeof(LocalTownRecovery),recovery);
            var result=await executor.ExecuteAsync(new LocalWeiyangDungeonCommand(1,operation,0,body.SetItem(13,(byte)operation)),new(owner,new(true,0,null,states)),default);
            Check.True(result.Prepared is null);return (LocalWeiyangDungeonOutcome)result.Outcome!;
        }
        var preview=await Preview(channel);
        Check.Equal(LocalWeiyangDungeonStatus.Previewed,preview.Result);
        Check.Equal(compass.InstanceId,preview.Compass!.InstanceId);Check.Equal(account,preview.Account);
        Check.Equal(new LocalTownPoint(1,0,100,200,5),LocalTownRules.Point(preview.Account.Selected!));
        Check.Equal(LocalEntryPhase.Selected,preview.Account.Phase);Check.Equal(0,store.Writes);
        var removed=await Preview(channel,operation:1);
        Check.Equal(LocalWeiyangDungeonStatus.Cancelled,removed.Result);Check.True(!removed.Apply);
        Check.True(LocalItemRules.SameAssets(assets,removed.Assets!));Check.Equal(0,store.Writes);
        // Confirmation op2 must reach admission qualification, not return Cancelled.
        var refused=await Preview(channel with {Ready=false},operation:2);
        Check.Equal(LocalWeiyangDungeonStatus.Rejected,refused.Result);Check.Equal(0,store.Writes);
        foreach(var invalid in new[]{channel with {Ready=false},channel with {SpecialChannelId=67},channel with {PendingPlacement=true},
            channel with {Position=channel.Position! with {Area=0}},channel with {Position=channel.Position! with {Area=1}},
            channel with {Position=channel.Position! with {Town=125}},channel with {Position=null}})
            Check.Equal(LocalWeiyangDungeonStatus.Rejected,(await Preview(invalid)).Result);
        Check.Equal(LocalWeiyangDungeonStatus.Rejected,(await Preview(channel,
            new(owner,1,1,LocalDungeonPhase.Loading,246,[],null,0){RunId=Guid.NewGuid()})).Result);
        Check.Equal(LocalWeiyangDungeonStatus.Rejected,(await Preview(channel,recovery:
            new(owner,1,1,Guid.NewGuid()){WeiyangChannel=true})).Result);
    }

    private sealed class ChainWrite(LocalAccountSnapshot account,LocalAssetsSnapshot assets):IPreparedLocalAssetsWrite
    {
        public LocalAccountSnapshot ProposedAccount=>account;
        public LocalAssetsSnapshot ProposedAssets=>assets;
        public void Commit(){}
        public void Dispose(){}
    }

    private sealed class ChainEntryStore(LocalAssetsSnapshot initial):ILocalAssetsStore
    {
        public LocalAssetsSnapshot Current=initial;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(Current);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangEntryAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            LocalWeiyangAdmissionPlan plan,ILocalWeiyangDungeonCatalog dungeons,ILocalWeiyangRuntimeCatalog runtime,
            ILocalWeiyangOddCatalog odd,ILocalWeiyangAssetCatalog templates,CancellationToken token)
        {
            LocalWeiyangEntryRules.Validate(expected,before,plan,dungeons,runtime,odd,templates);
            long nextCharRev=expected.Selected!.Revision+1;
            long nextAssetsRev=before.Revision+1;
            var nextChar=plan.Character with {Revision=nextCharRev};
            var nextAcc=expected with {Selected=nextChar,Characters=[nextChar],AssetRevision=expected.AssetRevision+1};
            var nextReceipts=plan.Assets.Receipts.SetItem(plan.Receipt.Key,plan.Receipt with {Revision=nextAssetsRev});
            var nextAssets=plan.Assets with {Revision=nextAssetsRev,AccountRevision=nextAcc.AssetRevision,Receipts=nextReceipts};
            Current=nextAssets;
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new ChainWrite(nextAcc,nextAssets));
        }
    }

    private static async Task ClearedBossRoomCompassPreviewAndChainEntry()
    {
        var now=new DateTimeOffset(2026,12,5,15,30,0,TimeSpan.Zero);
        var owner=Guid.NewGuid();var templates=new Templates();var dungeons=new Dungeon();
        var character=new LocalCharacter(1,0,"WeiyangChain",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),1,0,100,200,5,0,new('A',64))
        {
            Gameplay=LocalGameplayProfile.Empty with
            {
                Initialized=true,
                Progression=LocalProgressionState.Empty with {Hp=100,Fatigue=156,FatigueDay=LocalProgressionRules.DayKey(now)},
                Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(8718,1)}
            }
        };
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.Selected,[character],character);
        LocalItemAsset MakeCompass(ushort slot)=>new(Guid.NewGuid(),templates.Get(501)!,1,48,slot,
            new(0,0){WeiyangCompass=LocalWeiyangCompassPlanner.Generate(dungeons,501,_=>0).State},ImmutableArray.Create(new byte[119]),[]);
        var compass0=MakeCompass(0);
        var assets=new LocalAssetsSnapshot(owner,1,1,0,[]){Items=[compass0]};
        var store=new ChainEntryStore(assets);
        var executor=new LocalPartyDungeonGuardExecutor(new LocalWeiyangEntryExecutor(store,new ChannelTowns(),dungeons,new Runtime(),new Odd(),templates,new FoundationExecutor(),true,random:_=>0,clock:()=>now));
        var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(126,2,600,300,5)){SpecialChannelId=69};
        var body=ImmutableArray.Create(new byte[18]);

        async Task<LocalWeiyangDungeonOutcome> SendAsync(LocalAccountSnapshot acc,LocalAssetsSnapshot curAssets,LocalChannelState ch,LocalDungeonState run,sbyte op,int slot,
            LocalWeiyangCompassPreview? preview=null,LocalDungeonSettlementState? settlement=null)
        {
            var payload=body.SetItem(13,(byte)op);
            byte[] raw=payload.ToArray();
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(14,4),slot);
            var states=ImmutableDictionary<Type,IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot),acc)
                .Add(typeof(LocalAssetsSnapshot),curAssets)
                .Add(typeof(LocalChannelState),ch)
                .Add(typeof(LocalDungeonState),run);
            if(preview is not null)states=states.Add(typeof(LocalWeiyangCompassPreview),preview);
            if(settlement is not null)states=states.Add(typeof(LocalDungeonSettlementState),settlement);
            var effect=await executor.ExecuteAsync(new LocalWeiyangDungeonCommand(1,op,slot,ImmutableArray.Create(raw)),new(owner,new(true,0,null,states)),default);
            if(effect.Prepared is {} prepared)
            {
                Check.True(prepared.Commit() is null);
                effect=prepared.Success;
            }
            return (LocalWeiyangDungeonOutcome)effect.Outcome!;
        }

        // 1) 首把正常入场
        var firstAdmit=await SendAsync(account,assets,channel,LocalDungeonState.Empty,2,0);
        Check.True(!firstAdmit.SelectorPrepared);
        Check.True(firstAdmit.Result==LocalWeiyangDungeonStatus.Admitted,$"First Weiyang admit failed: {firstAdmit.Result} ({firstAdmit.Reason})");
        var acc1=firstAdmit.Account;
        var assets1=firstAdmit.Assets!;
        var activeRun=firstAdmit.Run with {Phase=LocalDungeonPhase.Ready,DungeonCleared=false};

        // 玩家在图内新得一张司南落在同一槽位 0
        var compassNext=MakeCompass(0);
        var assetsWithNext=assets1 with {Items=assets1.Items.Add(compassNext)};
        store.Current=assetsWithNext;

        // 2) 未通关战斗中：Boss 房未清完时放司南(op=0)必须拒绝；op=2 同槽保持原幂等 Replayed，异槽必须拒绝
        var midPreview=await SendAsync(acc1,assetsWithNext,channel,activeRun,0,0);
        Check.Equal(LocalWeiyangDungeonStatus.Rejected,midPreview.Result);
        var midSameSlotReplay=await SendAsync(acc1,assetsWithNext,channel,activeRun,2,0);
        Check.Equal(LocalWeiyangDungeonStatus.Replayed,midSameSlotReplay.Result);
        var midOtherSlotAdmit=await SendAsync(acc1,assetsWithNext,channel,activeRun,2,1);
        Check.Equal(LocalWeiyangDungeonStatus.Rejected,midOtherSlotAdmit.Result);

        // 3) Boss 房已通关 (DungeonCleared=true)：允许 op=0 放司南预览，并允许 op=2 直接复用同槽 0 无缝开新局（不误判 Replayed）
        var clearedRun=activeRun with {DungeonCleared=true};
        var bossPreview=await SendAsync(acc1,assetsWithNext,channel,clearedRun,0,0);
        Check.Equal(LocalWeiyangDungeonStatus.Previewed,bossPreview.Result);
        Check.Equal(compassNext.InstanceId,bossPreview.Compass!.InstanceId);
        var preview=bossPreview.StateChanges.OfType<LocalWeiyangCompassPreview>().Single();
        Check.Equal(clearedRun.RunId,preview.RunId);
        Check.Equal(assetsWithNext,bossPreview.Assets!);
        var cancel=await SendAsync(acc1,assetsWithNext,channel,clearedRun,1,0,preview);
        Check.Equal(Guid.Empty,cancel.StateChanges.OfType<LocalWeiyangCompassPreview>().Single().RunId);

        // The party guard runs before the personal entry executor in production.
        var party=new LocalWeiyangPartyProof(Guid.NewGuid(),1,[1,2,3],[0,1,2]);
        var shared=clearedRun with
        {
            SharedPartyGeneration=party.Generation,PartyMemberCount=3,
            PartyCombatMembers=party.Characters,PartyCombatSlots=party.Slots,
            WeiyangEntry=clearedRun.WeiyangEntry! with {Party=party}
        };
        var next=await SendAsync(acc1,assetsWithNext,channel,shared,0,0);
        Check.Equal(LocalWeiyangDungeonStatus.Previewed,next.Result);
        Check.Equal(shared.RunId,next.PreviewChange!.RunId);
        Check.Equal(compassNext.InstanceId,next.Compass!.InstanceId);
        Check.True(next.StateChanges.All(state=>state is LocalAssetsSnapshot or LocalWeiyangCompassPreview));
        var remove=await SendAsync(acc1,assetsWithNext,channel,shared,1,0,next.PreviewChange);
        Check.Equal(LocalWeiyangDungeonStatus.Cancelled,remove.Result);
        Check.Equal(Guid.Empty,remove.PreviewChange!.RunId);
        var follower=shared with {WeiyangEntry=shared.WeiyangEntry! with {Party=party with {Leader=2}}};
        foreach(var blocked in new[]{shared with {DungeonCleared=false},follower,shared with {SharedPartyGeneration=Guid.NewGuid()}})
        {
            var denied=await SendAsync(acc1,assetsWithNext,channel,blocked,0,0);
            Check.True(denied.Result==LocalWeiyangDungeonStatus.Rejected&&denied.StateChanges.IsEmpty);
        }
        Check.Equal(LocalWeiyangDungeonStatus.Rejected,(await SendAsync(acc1,assetsWithNext,channel,shared,2,0)).Result);
        Check.Equal(assetsWithNext,store.Current);

        // A committed reservation prepares the selector exactly once. Only the client's following op2 admits.
        var exit=new LocalDungeonSettlementState(owner,acc1.Epoch,acc1.Selected!.Id,clearedRun.RunId,1)
            {ExitOption=1,WeiyangExit=true,WeiyangReservedReturn=true};
        async Task<LocalWeiyangSelectorOutcome> Prepare(LocalDungeonSettlementState state,Guid requested)
        {
            var modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),acc1)
                .Add(typeof(LocalChannelState),channel).Add(typeof(LocalDungeonState),LocalDungeonState.Empty)
                .Add(typeof(LocalDungeonSettlementState),state);
            var effect=await executor.ExecuteAsync(new LocalWeiyangPrepareSelectorCommand(requested),new(owner,new(true,0,null,modules)),default);
            Check.True(effect.Prepared is null);
            return (LocalWeiyangSelectorOutcome)effect.Outcome!;
        }
        Check.True(!(await Prepare(exit,Guid.NewGuid())).Accepted);
        Check.True(!(await Prepare(exit with {WeiyangReservedReturn=false},exit.RunId)).Accepted);
        var preparedSelector=await Prepare(exit,exit.RunId);
        var marked=preparedSelector.StateChanges.OfType<LocalDungeonSettlementState>().Single();
        Check.True(preparedSelector.Accepted&&marked.WeiyangSelectorPrepared);
        var repeatedSelector=await Prepare(marked,exit.RunId);
        Check.True(repeatedSelector.Accepted&&repeatedSelector.StateChanges.IsEmpty);
        Check.Equal(assetsWithNext,store.Current);
        var townAdmit=await SendAsync(acc1,assetsWithNext,channel,LocalDungeonState.Empty,2,0,preview,marked);
        Check.Equal(LocalWeiyangDungeonStatus.Admitted,townAdmit.Result);
        Check.True(townAdmit.SelectorPrepared);
        Check.True(townAdmit.StateChanges.Contains(LocalDungeonSettlementState.Empty));
        Check.True(!townAdmit.Assets!.Items.Any(i=>i.InstanceId==compassNext.InstanceId));
        var replay=await SendAsync(townAdmit.Account,townAdmit.Assets,channel,townAdmit.Run,2,0,preview);
        Check.Equal(LocalWeiyangDungeonStatus.Replayed,replay.Result);
        Check.True(replay.StateChanges.IsEmpty);

        store.Current=assetsWithNext;
        var chainAdmit=await SendAsync(acc1,assetsWithNext,channel,clearedRun,2,0);
        Check.Equal(LocalWeiyangDungeonStatus.Admitted,chainAdmit.Result);
        Check.True(chainAdmit.Run.RunId!=clearedRun.RunId,"Chained boss-room Weiyang admission must start a brand new RunId");
        Check.True(!chainAdmit.Assets!.Items.Any(i=>i.InstanceId==compassNext.InstanceId),"Second compass must be consumed atomically");

        // 4) 普通城镇频道 (125/0) 下已通关未央 Boss 房同样放行场景校验，未通关则拒绝
        var ordinaryChar=acc1.Selected! with {Town=125,Area=0,X=100,Y=200};
        var ordinaryAcc=acc1 with {Phase=LocalEntryPhase.TownReady,Selected=ordinaryChar,Characters=[ordinaryChar]};
        var ordinaryCh=new LocalChannelState(LocalChannelKind.Town,true,new(125,0,100,200,5));
        var ordClearedStates=ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),ordinaryAcc)
            .Add(typeof(LocalChannelState),ordinaryCh)
            .Add(typeof(LocalDungeonState),clearedRun);
        Check.True(LocalWeiyangEntryScene.Require(new(owner,new(true,0,null,ordClearedStates)),ordinaryAcc,new ChannelTowns()) is null);
        var ordActiveStates=ordClearedStates.SetItem(typeof(LocalDungeonState),activeRun);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangEntryScene.Require(new(owner,new(true,0,null,ordActiveStates)),ordinaryAcc,new ChannelTowns()));
    }
}

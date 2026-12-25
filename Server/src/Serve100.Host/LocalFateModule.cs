using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Native Destiny2 adaptation using the existing routes, serial owner and bounded transport.</summary>
public static class LocalFateModule
{
    private static readonly ushort[] EventOpcodes=[1918,1919,1894,681,1895,1896,18];
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,ILocalFateCatalog catalog,LocalBattlePassSchedule? battlePass=null)
    {
        var keys=new HashSet<RouteKey>();
        foreach(var route in inner)
        {
            keys.Add(route.Key);
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                ?new(route.Key,LocalItemActionModule.Wrap(route.Value,handler=>new Handler(handler,catalog,battlePass))):route;
        }
        foreach(ushort opcode in EventOpcodes.Concat(new ushort[]{1943}).Concat(LocalFateRules.AuxiliaryReportOpcodes))
        {
            var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,opcode);
            if(keys.Add(key))yield return new(key,new Handler(null,catalog,battlePass));
        }
    }
    private sealed class Handler(IFrameHandler? inner,ILocalFateCatalog catalog,LocalBattlePassSchedule? battlePass) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // C18 also owns ordinary discard. Native entries with all four
            // scalar fields require at least19 bytes; the existing9/native
            // and16/reference empty activity forms retain their own owner.
            if(packet.Opcode==18 && packet.Body.Length>16 && inner is not null)
                return await inner.HandleAsync(packet,context,token);
            var projectionGate=LocalSessionProjectionGate.For(context.Session);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            var definition=catalog.Definition;
            bool active=definition is not null && account is not null && run?.Current(account)==true
                && run.Definition?.Id==definition.DungeonId;
            bool grant=account is not null && context.Session.Snapshot.Get<LocalFateState>()?.Current(account)==true;
            bool resultExit=packet.Opcode==72 && account is not null && run?.Phase==LocalDungeonPhase.Idle
                && context.Session.Snapshot.Get<LocalFateState>()?.HasResultExit(account)==true;
            bool nativeTravel=packet.Opcode==36 && definition is not null
                && (LocalFatePackets.IsNpcActivityTownRequest(packet.Body,definition.Town.Camp.Town,definition.Town.CampNpc)
                    || context.Client110Bridge && IsClient110FateTravel(packet.Body,definition));
            bool auxiliary=active && LocalFateRules.AuxiliaryReportOpcodes.Contains(packet.Opcode);
            // 110CN：opcode 681 同时是 4163 活动(C681)，opcode 18 同时是普通物品丢弃(C18)。
            // 只有明确属于命运活动的包才拦截：681 以事件 4171 开头，18 仅在活动副本内。
            // 其余请求原样交还给 110CN 自己的处理链。
            if(context.Client110Bridge)
            {
                if(packet.Opcode==681 && !(packet.Body.Length>=4
                    && System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(packet.Body)==LocalFatePackets.EventId))
                {
                    if(inner is not null)return await inner.HandleAsync(packet,context,token);
                    return new("UnsupportedOpcode","Non-fate 681 has no owner");
                }
                if(packet.Opcode==18 && !active)
                {
                    if(inner is not null)return await inner.HandleAsync(packet,context,token);
                    return new("UnsupportedOpcode","Non-fate 18 has no owner");
                }
            }
            bool intercept=EventOpcodes.Contains(packet.Opcode) || (context.Client110Bridge && packet.Opcode==1943)
                || nativeTravel || auxiliary || resultExit
                || (active || grant) && packet.Opcode is 15 or 16 or 37 or 45 or 40 or 41 or 42 or 72 or 132 or 43 or 39;
            if(!intercept)
            {
                if(inner is null)
                {
                    if(LocalFateRules.AuxiliaryReportOpcodes.Contains(packet.Opcode))
                        return new("PENDING","Activity report has no current run; no reply sent");
                    throw new ProtocolException("Unsupported activity route");
                }
                if(packet.Opcode==120 && !context.Client110Bridge && definition is not null && account?.Selected is not null
                    && account.Phase==LocalEntryPhase.Selected)
                {
                    LocalEntryPackets.ReadEmptyRequest(packet.Body);
                    var passActive=battlePass?.Active(DateTimeOffset.UtcNow)==true;
                    await Send(context,packet.Sequence,0,108,LocalFatePackets.EventVisibility108(
                        LocalServerActivities.ClientVisibility.Where(id=>id!=2520||passActive).ToArray(),passActive?battlePass!.ActivityEndsAt:null),token);
                }
                var result=await inner.HandleAsync(packet,context,token);
                if(result.Outcome is "LocalEntryTownLoading" or "LocalEntryTownEntered" && definition is not null)
                {
                    var current=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                    var assets=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
                    if(current?.Selected is {} && assets?.Current(current)==true)
                    {
                        await projectionGate.WaitAsync(token);
                        try{await ProjectAsync(context,packet.Sequence,current,assets,definition,token);}
                        finally{projectionGate.Release();}
                    }
                }
                return result;
            }
            if(nativeTravel)
            {
                // Native NPC21 fields differ from the legacy ordinary21 opaque tail.
                // The existing entry owner rechecks the exact source/target route and lease before COMMIT.
                LocalFateNpcTownRequest request;
                if(context.Client110Bridge && packet.Body.Length==25)
                {
                    var tc=Client110EntryPackets.ReadTownChangeRequest(packet.Body);
                    request=new LocalFateNpcTownRequest(tc.Town,tc.Area,tc.X,tc.Y,tc.Direction,tc.PreviousTown,
                        tc.PreviousArea,tc.CanonicalTargetNpcId,0,packet.Body.ToImmutableArray());
                }
                else request=packet.Body.Length==21?LocalFatePackets.ReadNpcTown21(packet.Body):LocalFatePackets.ReadNpcTown24(packet.Body);
                // Obes sends -1/-1 and zero coordinates for the return button.
                // Resolve only that exact marker; Game still checks the actual and
                // declared camp, level, phase, owner and the frozen NPC0 route.
                var returnPoint=definition!.Town.Seria;
                var target=LocalFatePackets.IsNpcReturnSentinel(request)?request with
                    {Town=returnPoint.Town,Area=checked((byte)returnPoint.Area),X=returnPoint.X,
                        Y=returnPoint.Y,Direction=returnPoint.Direction}:request;
                await projectionGate.WaitAsync(token);
                try
                {
                var effect=await context.Session.SubmitAsync(new LocalTownChangeCommand(target.Town,target.Area,target.X,target.Y,
                    target.Direction,request.PreviousTown,request.PreviousArea){TargetNpcId=request.DestinationNpc,NativeNpc=true},token);
                if(effect.Outcome is not LocalEntryOutcome outcome)
                    throw new ProtocolException("NPC activity town transition returned an unexpected result");
                if(outcome.Status is LocalEntryStatus.Invalid or LocalEntryStatus.InvalidPhase or LocalEntryStatus.TownRouteUnavailable)
                {
                    await Send(context,packet.Sequence,1,36,LocalEntryPackets.TownChangeRejected(target.Town,target.Area),token);
                    return new("LocalFateTownRejected",outcome.Status.ToString());
                }
                if(outcome.Status is not (LocalEntryStatus.TownAreaChanged or LocalEntryStatus.TownAreaReplay))
                    throw new ProtocolException("NPC activity town transition failed: "+outcome.Status);
                var actor=LocalEntryModule.View(outcome.State.Selected!);
                var frames=new[]{PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,36,packet.Sequence,LocalEntryPackets.Ack()),
                    PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,24,packet.Sequence,
                        context.Client110Bridge?Client110EntryPackets.Town(actor):LocalEntryPackets.Town(actor))};
                foreach(var frame in frames)await context.SendAsync(frame,token);
                return new("LocalFateTownChanged");
                }
                finally{projectionGate.Release();}
            }
            SessionCommand command=auxiliary?new LocalFateAuxiliaryReportCommand(packet.Opcode,packet.Body.ToImmutableArray()):Parse(packet);
            await projectionGate.WaitAsync(token);
            try
            {
                var effect=await context.Session.SubmitAsync(command,token);
                if(effect.Outcome is not LocalFateOutcome outcome)throw new ProtocolException("Activity owner returned an unexpected result");
                return await SendAsync(packet,outcome,context,token);
            }
            finally{projectionGate.Release();}
        }
    }
    private static SessionCommand Parse(WirePacket packet)
    {
        string immediate=$"{packet.Opcode}:{packet.Sequence}:{Convert.ToHexString(packet.Body)}";
        switch(packet.Opcode)
        {
            case 1918:LocalFatePackets.ReadAuthorize(packet.Body);return new LocalFateAuthorizeCommand([]);
            case 1943:LocalFatePackets.ReadAuthorize(packet.Body);return new LocalFateAuthorizeCommand([]);
            case 18:return new LocalFateEmptyConsumptionCommand((packet.Body.Length==9?
                LocalFatePackets.ReadEmptyConsumption9(packet.Body):LocalFatePackets.ReadEmptyConsumption16(packet.Body)).CompleteBody);
            case 1919:
                var node=packet.Body.Length==19?LocalFatePackets.ReadNode19(packet.Body):LocalFatePackets.ReadNode24(packet.Body);
                return new LocalFateNodeCommand(node.Phase,node.Node,node.ReportedShopPoints,node.CompleteBody);
            case 1894:
                var result=packet.Body.Length==8?LocalFatePackets.ReadResult8(packet.Body):LocalFatePackets.ReadResult16(packet.Body);
                return new LocalFateResultCommand(result.CompleteBody);
            case 1896:
                var ability=packet.Body.Length==12?LocalFatePackets.ReadAbilityReport12(packet.Body):LocalFatePackets.ReadAbilityReport16(packet.Body);
                return new LocalFateAbilityReportCommand(ability.Kind,ability.ReportedId,ability.CompleteBody);
            case 681:
                if(packet.Body.Length==8 && LocalFatePackets.IsStoryClose(packet.Body))
                    return new LocalFateStoryCloseCommand(LocalFatePackets.ReadStoryClose8(packet.Body).CompleteBody);
                if(LocalFatePackets.IsFaction(packet.Body))
                {var faction=packet.Body.Length==12?LocalFatePackets.ReadFaction12(packet.Body):LocalFatePackets.ReadFaction16(packet.Body);return new LocalFateFactionCommand(faction.Faction,faction.CompleteBody);}
                if(LocalFatePackets.IsShop(packet.Body))
                {
                    var shop=packet.Body.Length==24?LocalFatePackets.ReadShop24(packet.Body):LocalFatePackets.ReadShop32(packet.Body);
                    return new LocalFateShopCommand(shop.Kind,shop.ProductId,shop.ReportedPrice,shop.ReportedRemaining,shop.CompleteBody);
                }
                var rank=packet.Body.Length switch
                {8=>LocalFatePackets.ReadReset8(packet.Body),12=>LocalFatePackets.ReadRank12(packet.Body),_=>LocalFatePackets.ReadRank16(packet.Body)};
                return new LocalFateRankCommand(rank.Action,rank.Id,immediate,rank.CompleteBody);
            case 1895:var equipment=LocalFatePackets.ReadEquipment8(packet.Body);return new LocalFateEquipCommand(equipment.EquipmentId,equipment.Slot,immediate,equipment.CompleteBody);
            case 15:return new LocalDungeonSelectCommand(LocalDungeonPackets.ReadSelector(packet.Body));
            case 16:var entry=RequestParser.Enter(packet.Body);return new LocalDungeonEnterCommand(entry.Dungeon,LocalDungeonPackets.NormalOptions(entry),entry.QuestHint);
            case 37:LocalDungeonPackets.ReadLoaded(packet.Body);return new LocalDungeonLoadedCommand();
            case 45:var move=LocalDungeonPackets.ReadMove(packet.Body);return new LocalDungeonMoveCommand(move.X,move.Y);
            case 40:var death=LocalRevivalPackets.ReadDeath(packet.Body);return new LocalFateDeathCommand(death.X,death.Y,death.Related,packet.Body.ToImmutableArray());
            case 41:return new LocalCoinRevivalCommand(LocalRevivalPackets.ReadRevive(packet.Body));
            case 42:LocalEntryPackets.ReadEmptyRequest(packet.Body);return new LocalDungeonReturnCommand();
            case 72:
                var exit=LocalFatePackets.ReadResultExit3(packet.Body);
                return new LocalFateResultExitCommand(exit.Action,exit.Option,exit.CompleteBody);
            case 132:LocalEntryPackets.ReadEmptyRequest(packet.Body);return new LocalDungeonSelectionReturnCommand();
            case 43:
                var pickup=packet.Body.Length==20?LocalFatePackets.ReadPickup20(packet.Body):LocalFatePackets.ReadPickup24(packet.Body);
                return new LocalFatePickupCommand(pickup.Scene,pickup.CompleteBody);
            case 39:
                var report=LocalDungeonPackets.ReadDeathReport(packet.Body);
                return new LocalDungeonDeathCommand(report.ActorKey,report.ReportedOwnerKey,report.CompleteBody);
            default:throw new ProtocolException("Unknown activity command");
        }
    }
    public static async ValueTask<RouteResult> SendAsync(WirePacket packet,LocalFateOutcome outcome,RouteContext context,CancellationToken token)
    {
        await context.RecordResultAsync("LocalFate"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
        {outcome.Reason,Character=outcome.Account.Selected?.Id,Run=outcome.Dungeon.RunId,Phase=outcome.Dungeon.Phase,
            Resource=outcome.Definition?.ResourceHash,Policy="LocalClientDelegatedDestiny2/v1",ClientUI="NOT_OBSERVED"}));
        if(outcome.Result==LocalFateStatus.LeaseLost)throw new ProtocolException("Activity account owner is retired");
        // C1896 reports an effect already applied by the native event. No matching
        // ACK is proved; N1896 is a separate U8-counted list and must not be forged.
        // Out-of-scope reports are diagnosed without granting a success envelope.
        if(packet.Opcode==1896)return new("LocalFate"+outcome.Result,outcome.Reason);
        if(outcome.Result is LocalFateStatus.Rejected or LocalFateStatus.PersistenceFailure)
        {
            byte[] failure=packet.Opcode switch
            {
                1918 or 1943=>LocalFatePackets.AuthorizeRejected(),
                1919=>LocalFatePackets.NodeRejected(),
                1894=>LocalFatePackets.ResultRejected(),
                43=>LocalDungeonDropPackets.PickupRejected(),
                37 or 40 or 42=>LocalFatePackets.SceneReportRejected(),
                18=>LocalFatePackets.EmptyConsumptionRejected11(),
                72=>LocalFatePackets.ResultExitRejected(((LocalFateResultExitCommand)Parse(packet)).Option),
                681=>LocalFatePackets.IsFaction(packet.Body)?LocalFatePackets.FactionAck(false):
                    LocalFatePackets.IsShop(packet.Body)?LocalFatePackets.ShopAck(false):LocalFatePackets.RankAck(false),
                1895=>LocalFatePackets.EquipmentAck(false),
                16=>LocalDungeonPackets.EntryRejected(),15=>LocalEntryPackets.Failure(4),
                41=>LocalRevivalPackets.Rejected(),45=>[0,4,0],
                _=>throw new ProtocolException("Activity rejected without a proved failure envelope: "+outcome.Reason)
            };
            await Send(context,packet.Sequence,1,packet.Opcode,failure,token);return new("LocalFate"+outcome.Result,outcome.Reason);
        }
        var definition=outcome.Definition??throw new ProtocolException("Activity result omitted prepared resource facts");
        var character=outcome.Account.Selected??throw new ProtocolException("Activity result omitted its current character");
        var actor=LocalEntryModule.View(character);
        var bodies=new List<(byte Class,ushort Op,byte[] Body)>();
        void Ack(ushort opcode,byte[] body)=>bodies.Add((1,opcode,body));
        void Notice(ushort opcode,byte[] body)=>bodies.Add((0,opcode,body));
        void State()=>Notice(2055,StatePacket(character.Gameplay.Fate,definition,DateTimeOffset.UtcNow));
        void Collection()=>Notice(13,CollectionPacket(outcome.Assets??throw new ProtocolException("Activity omitted shared collection assets"),outcome.Account.Adventure.Arad,context.Client110Bridge));
        void ChangedMail()
        {
            // A repeated positive N99 plays the native new-letter prompt.
            // Notify only committed delivery, not activity/scene refreshes.
            if(outcome.MailChanged)
                foreach(var mail in LocalCommerceModule.MailboxProjection(outcome.Account))Notice(mail.Opcode,mail.Body);
        }
        switch(outcome.Result)
        {
            case LocalFateStatus.Authorized:case LocalFateStatus.AuthorizationReplay:
                Collection();State();Notice(5,LocalDungeonPackets.Permissions([definition.DungeonId]));
                Ack(packet.Opcode==1943?(ushort)1943:(ushort)1918,LocalFatePackets.Authorize15(outcome.Fate.Presets));
                ChangedMail();
                break;
            case LocalFateStatus.Selector:case LocalFateStatus.SelectorReplay:
                Ack(15,LocalEntryPackets.Ack());break;
            case LocalFateStatus.Entered:
                var room=outcome.Dungeon.Room??definition.LoadingDungeon.Start;
                if(context.Client110Bridge)
                {
                    // 110CN 的进图序列与 100CN 不同：N27 44字节、N28 41字节、N29 110CN扩展格式，
                    // 并且需要 N2 Mode0/Mode1 + 穿戴188同步，否则客户端在加载场景时闪退。
                    var monsters110=room.Monsters.Where(m=>!m.WatcherIntruder)
                        .Select(m=>new LocalDungeonWireMonster(m.Code,m.Level,m.Type)
                        {
                            AiScriptIndex=m.AiScriptIndex,NativeSpawnIndex=m.NativeSpawnIndex,
                            SpecialPassiveObjectIndex=m.SpecialPassiveObjectIndex,HellPhase=m.HellPhase
                        }).ToArray();
                    var wire110=new LocalDungeonWireRun(definition.DungeonId,definition.LoadingDungeon.MazeIndex,
                        definition.LoadingDungeon.BossX,definition.LoadingDungeon.BossY,room.X,room.Y,room.MapId,
                        outcome.Dungeon.Seed,monsters110,outcome.Dungeon.ActorFirst,CreateRoom:true)
                    {
                        Difficulty=definition.LoadingDungeon.Difficulty,
                        ChallengeStage=definition.LoadingDungeon.ChallengeStage,
                        Companions=room.Companions.Select(c=>new LocalDungeonWireCompanion(c.Code,c.Level,c.Type,c.ScriptIndex)).ToArray()
                    };
                    Notice(27,Client110DungeonPackets.EmptyN27());
                    Ack(16,Client110DungeonPackets.EnterAccepted());
                    Notice(5,Client110DungeonModule.BuildPermissionsN5(character,[definition.DungeonId]));
                    Notice(2,LocalActorProjection.Mode0(context,actor));
                    Notice(2,LocalActorProjection.Mode1(context,actor));
                    await Client110AssetsSkillsModule.ProjectAllWorn188Async(context,packet.Sequence,character,outcome.Assets,token);
                    Notice(28,Client110DungeonPackets.DungeonStateN28(wire110));
                    Notice(Client110DungeonPackets.ConsumableUseLimitNoticeOpcode,Client110DungeonPackets.ConsumableUseLimitN1584());
                    Notice(29,Client110DungeonPackets.RoomStateN29(wire110));
                    Notice(36,Client110EntryPackets.Fatigue(actor));
                    Notice(120,LocalEntryPackets.TownScene());
                    break;
                }
                var wire=new LocalDungeonWireRun(definition.DungeonId,definition.LoadingDungeon.MazeIndex,definition.LoadingDungeon.BossX,
                    definition.LoadingDungeon.BossY,room.X,room.Y,room.MapId,outcome.Dungeon.Seed,
                    room.Monsters.Select(m=>new LocalDungeonWireMonster(m.Code,m.Level,m.Type)).ToArray(),outcome.Dungeon.ActorFirst);
                // Activity C16 can arrive without the ordinary C15/N27 flow.
                // Prepare scene2 before N28 selects Destiny2 and N29 checks
                // the native loading scene. Only the accepted first entry
                // prepares it; EntryReplay must not reset the active scene.
                Notice(27,LocalDungeonPackets.SelectorPreparation47());
                Ack(16,LocalFatePackets.EntryAccepted());
                Notice(3,LocalDungeonPackets.State(actor.Id));
                Notice(28,LocalFatePackets.Info36(wire));
                Notice(1774,LocalFatePackets.Grade());
                if(definition.InstanceBuff>0 && actor.Level>=definition.BuffMinimumLevel && actor.Level<=definition.BuffMaximumLevel)
                {Notice(473,LocalFatePackets.BuffAdd17(definition.InstanceBuff));Notice(475,LocalFatePackets.BuffActivate6(definition.InstanceBuff));}
                Notice(29,LocalFatePackets.StartLayered(wire,Array.Empty<LocalFateWireObject>()));
                break;
            case LocalFateStatus.EntryReplay:Ack(16,LocalFatePackets.EntryAccepted());break;
            case LocalFateStatus.Loaded:
                if(context.Client110Bridge)
                {
                    Ack(37,Client110DungeonPackets.EnterAccepted());Notice(37,LocalEntryModule.CharacterState(character));
                    Notice(30,new byte[5]);Notice(120,LocalEntryPackets.TownScene());
                    Notice(36,Client110EntryPackets.Fatigue(actor));Notice(3,LocalDungeonPackets.State(actor.Id));
                    break;
                }
                Ack(37,LocalEntryPackets.Ack());Notice(37,LocalEntryModule.CharacterState(character));
                Notice(30,new byte[5]);Notice(3,LocalDungeonPackets.State(actor.Id));break;
            case LocalFateStatus.LoadReplay:Ack(37,LocalEntryPackets.Ack());break;
            case LocalFateStatus.Node:case LocalFateStatus.NodeReplay:
                // The matched handler publishes its frozen ground object
                // before the node ACK and the following state projection.
                if(outcome.Ground is {Claimed:false} ground)
                    Notice(40,LocalFatePackets.Ground40(actor.Id,ground.X,ground.Y,ground.SceneSlot,LocalFatePackets.GroundCore153(ground.Template.TemplateId)));
                Ack(1919,LocalFatePackets.NodeAck());State();
                break;
            case LocalFateStatus.Result:case LocalFateStatus.ResultReplay:
                var saved=character.Gameplay.Fate.Run??throw new ProtocolException("Activity result omitted its frozen run");
                Ack(1894,LocalFatePackets.Result57(saved.CompletedPhases.Count,saved.EarnedPoints,
                    saved.DeliveredRewards.Select(r=>new LocalFateWireReward(checked((int)r.Template.TemplateId),checked((int)r.Count))).ToArray()));
                State();ChangedMail();break;
            case LocalFateStatus.ResultQuery:Ack(1894,LocalFatePackets.Result57(0,0,[]));break;
            case LocalFateStatus.Rank:case LocalFateStatus.RankReplay:State();Ack(681,LocalFatePackets.RankAck(true));break;
            case LocalFateStatus.Equipped:case LocalFateStatus.EquipReplay:State();Ack(1895,LocalFatePackets.EquipmentAck(true));break;
            case LocalFateStatus.Shop:Ack(681,LocalFatePackets.ShopAck(true));break;
            case LocalFateStatus.Faction:Ack(681,LocalFatePackets.FactionAck(true));break;
            case LocalFateStatus.Consumed:Ack(18,LocalFatePackets.EmptyConsumptionAccepted9());break;
            case LocalFateStatus.PickedUp:
                if(outcome.Ground is not {} claimed || outcome.CollectionSlot is not {} slot)throw new ProtocolException("Activity pickup omitted its committed object identity");
                Ack(43,LocalEntryPackets.Ack());Notice(39,LocalFatePackets.CollectionPickup39(claimed.SceneSlot,actor.Id,slot));Collection();State();break;
            case LocalFateStatus.PickupReplay:
                // The reliable original notification consumed the ground
                // object. Replay only final facts, never an incremental move.
                Ack(43,LocalEntryPackets.Ack());Collection();State();break;
            case LocalFateStatus.Dead:case LocalFateStatus.DeathReplay:Notice(32,LocalRevivalPackets.State(actor.Id,false));break;
            case LocalFateStatus.ResultExitPreview:
                Ack(72,LocalFatePackets.ResultExitAccepted(2,((LocalFateResultExitCommand)Parse(packet)).Option));break;
            case LocalFateStatus.Returned:case LocalFateStatus.ReturnReplay:
                // C42 clears its native request field in337C370. Confirm the
                // committed abandonment before notifying the camp scene.
                if(packet.Opcode==42)Ack(42,LocalEntryPackets.Ack());
                if(packet.Opcode==72)
                {
                    Ack(72,LocalFatePackets.ResultExitAccepted(1,((LocalFateResultExitCommand)Parse(packet)).Option));
                    if(outcome.Result==LocalFateStatus.ReturnReplay)break;
                }
                if(outcome.RemoveInstanceBuff && definition.InstanceBuff>0 && !context.Client110Bridge)
                    Notice(474,LocalFatePackets.BuffRemove5(definition.InstanceBuff));
                if(context.Client110Bridge)
                {Notice(23,Client110EntryPackets.Area(actor));Notice(24,Client110EntryPackets.Town(actor));}
                else
                {Notice(23,LocalEntryPackets.Area(actor));Notice(24,LocalEntryPackets.Town(actor));}
                ChangedMail();break;
            case LocalFateStatus.Ignored:break;
            default:throw new ProtocolException("Unsupported activity projection state");
        }
        // Construct the entire projection before sending. A failed send never repeats a committed reward.
        var frames=bodies.Select(body=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,body.Class,body.Op,packet.Sequence,body.Body)).ToArray();
        foreach(byte[] frame in frames)await context.SendAsync(frame,token);
        return new("LocalFate"+outcome.Result,outcome.Reason);
    }
    private static bool IsClient110FateTravel(ReadOnlySpan<byte> body,LocalFateDefinition definition)
    {
        if(body.Length!=25)return false;
        try
        {
            var request=Client110EntryPackets.ReadTownChangeRequest(body);
            bool campToSeria=request.PreviousTown==definition.Town.Camp.Town && request.PreviousArea==definition.Town.Camp.Area
                && request.Town==definition.Town.Seria.Town && request.Area==definition.Town.Seria.Area;
            bool seriaToCamp=request.Town==definition.Town.Camp.Town && request.Area==definition.Town.Camp.Area;
            return campToSeria||seriaToCamp;
        }
        catch{return false;}
    }
    public static byte[] CollectionPacket(LocalAssetsSnapshot assets,LocalAradAccountState? arad=null,bool client110=false)
    {
        var rows=assets.Items.Where(row=>row.Location==44).ToDictionary(row=>row.Slot,row=>LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row)));
        if(arad!=null)
        {
            ushort slot=0;
            foreach(var (item,count) in arad.Items.OrderBy(pair=>pair.Key))
            {
                if(count==0||item==10316360)continue;
                while(rows.ContainsKey(slot))slot=checked((ushort)(slot+1));
                rows.Add(slot,LocalAradEconomyPackets.Item(slot,item,count));
            }
        }
        return LocalFatePackets.Collection44(rows.OrderBy(pair=>pair.Key).Select(pair=>pair.Value).ToArray(),client110);
    }
    public static byte[] StatePacket(LocalFateProfile profile,LocalFateDefinition definition,DateTimeOffset now)
        =>LocalFatePackets.State178(new(profile.ArchangelPoints,profile.Blessings,profile.Sins,
            profile.Sins.Select((rank,index)=>checked(rank*definition.Sins[index].Cost)).Sum(),profile.EquippedEffects,
            profile.StoryCount>=definition.StoryCapacity || profile.StoryWeek==LocalFateRules.WeekKey(now),profile.StoryCount,profile.FullClears));
    private static async ValueTask ProjectAsync(RouteContext context,ushort sequence,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,LocalFateDefinition definition,CancellationToken token)
    {
        bool client110=context.Client110Bridge;
        var frames=new List<byte[]>{PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,sequence,CollectionPacket(assets,account.Adventure.Arad,client110))};
        // Actual common rows were already sent by the complete asset bootstrap;
        // an empty event inventory still clears any old client display here.
        if(!assets.Items.Any(row=>row.Location==LocalItemRules.CommonInventoryLocation))
            frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,sequence,
                client110?Client110FestivalItemsModule.CommonInventoryPacket188(assets):LocalAssetsModule.CommonInventoryPacket(assets)));
        // 110CN 客户端同样按 class0 N2055 消费 178 字节命运状态（class1 N2055 属于 2660 复兴系统，互不冲突）。
        frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2055,sequence,StatePacket(account.Selected!.Gameplay.Fate,definition,DateTimeOffset.UtcNow)));
        foreach(var frame in frames)await context.SendAsync(frame,token);
    }
    private static ValueTask Send(RouteContext context,ushort sequence,byte packetClass,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,packetClass,opcode,sequence,body),token);
}

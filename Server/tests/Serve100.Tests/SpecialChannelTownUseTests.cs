using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class SpecialChannelTownUseTests
{
    private static readonly DateTimeOffset Now=new(2026,11,13,7,0,0,TimeSpan.Zero);
    private static LocalItemTemplate Potion=>PotionTests.Template(10);
    private static LocalItemTemplate Fatigue=>PotionTests.Template(7005);
    private static LocalItemTemplate Box=>PotionTests.Template(7004);

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Black Purgatory cleared dungeon purchase uses the member scene and rejects mixed or stale proofs",DungeonPurchase);
        yield return("Weiyang lobby merchant and paid quick repair preserve Selected town and exact price",Repair);
        yield return("Special lobby special assets clone appearance rune socket and conqueror contract preserve Selected and guard phase",SpecialLobbySpecialAssetsAndClones);
        yield return("Special lobby dungeon equipment moves Seria cargo and inventory sorting preserve Selected and enforce room boundaries",SpecialLobbyDungeonMovesAndSeriaCargoSorting);
        yield return("Special lobby buff registration crystal contract damage fonts aura skin and Battle Pass enforce placed town scene and projections",SpecialLobbyProgressionAndCosmetics);
        yield return("110CN special lobby acknowledges an exact C36 after movement without resetting position",ReplayAreaChangeAfterMovement);
        yield return("110CN Noblesse accepts C36 facing 5 only for the projected waiting room arrival",NoblesseWaitingRoomArrival);
        foreach(var channel in LocalSpecialChannelRules.Channels)
        {
            var definition=channel;
            yield return($"Special channel{channel.Id} town scene preserves Selected and saved position and enforces admission",()=>SceneGuards(definition));
        }
        foreach(var kind in new[]{LocalChannelKind.Oculus,LocalChannelKind.Prey,LocalChannelKind.Siroco,LocalChannelKind.Ozma})
        {
            var native=kind;
            yield return($"Native {kind} town scene preserves TownReady and rejects armed party without published run",()=>NativeSceneGuards(native));
        }
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Special lobby MySQL personal and account cargo sorting preserves UID rollback replay and cold restore",CargoTransfersMySql);
        yield return("Weiyang owl personal cargo stores withdraws replays and rolls back without changing the saved town",WeiyangOwlCargo);
        yield return("Special channel mailbox claims complete odd attachments once in the admitted lobby",()=>LobbyMail(false));
        yield return("Raid channel mailbox claims complete odd attachments once in the admitted lobby",()=>LobbyMail(true));
        yield return("Special channel bag equipment moves preserve Selected replay rollback and cold restore in all lobbies",()=>BagEquipmentMoves(false));
        yield return("Special channel bag weapon moves preserve Selected replay rollback and cold restore in all lobbies",()=>BagEquipmentMoves(true));
        yield return("Special channel54 MySQL Seria purchase fatigue use and channel generation replay isolation",()=>PurchaseAndUse(54));
        yield return("Special channel66 MySQL Seria purchase fatigue use and channel generation replay isolation",()=>PurchaseAndUse(66));
        yield return("Special channel73 MySQL dungeon equipment moves Seria cargo sorting and progression preserve Selected",SpecialLobbyMySqlIntegration);
        yield return("Native Oculus MySQL ready lobby ordinary gift opens with projected scene and preserves saved town",OculusGift);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Special channels actual PVF validates Seria shop placement in entry rooms and lobbies",ActualResources);
    }

    private static LocalAccountSnapshot Account(LocalSpecialChannel definition)
    {
        var cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3149,1);
        if(definition.RequiredQuest!=0)cleared=cleared.SetItem(definition.RequiredQuest,1);
        var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("hp_max",10000).Add("mp_max",8000).Add("inventory_limit",60000));
        var character=new LocalCharacter(1,0,"频道场景",0,100,0,0,stats,38,1,500,330,5,0,new('A',64))
        {
            Gameplay=LocalGameplayProfile.Empty with
            {
                Initialized=true,Quests=LocalQuestState.Empty with {Cleared=cleared},
                Progression=LocalProgressionState.Empty with {Hp=1000,Mp=500,Fatigue=20,FatigueDay=LocalProgressionRules.DayKey(Now)}
            }
        };
        return new("local",Guid.NewGuid(),1,LocalEntryPhase.Selected,[character],character);
    }
    private static LocalAccountSnapshot WithCharacter(LocalAccountSnapshot account,LocalCharacter character)
        =>account with {Selected=character,Characters=[character]};
    private static LocalChannelState Channel(LocalSpecialChannel definition,ushort area=0,long generation=7)
        =>new(LocalChannelKind.SpecialLobby,true,new(definition.Town,area,500,330,5))
            {SpecialChannelId=definition.Id,SelectionGeneration=generation};
    private static CommandContext Context(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalChannelState channel,params IModuleState[] extra)
        =>new(account.OwnerGuid,new(true,0,null,
            new IModuleState[]{account,assets,channel}.Concat(extra).ToImmutableDictionary(state=>state.GetType())));

    private static Task NoblesseWaitingRoomArrival()
    {
        var definition=LocalSpecialChannelRules.Find(80)!;
        var account=Account(definition);
        var lobby=Channel(definition,1);
        var arrival=(LocalEntryOutcome)LocalSpecialChannelRules.Teleport(account,lobby,new(141,2,25,218,0)).Outcome!;
        Check.Equal(LocalEntryStatus.SpecialLobbyAreaChanged,arrival.Status);
        var request=new LocalTownChangeCommand(141,2,25,218,5,141,1);
        LocalEntryOutcome Change(LocalChannelState state,LocalTownChangeCommand command)
            =>(LocalEntryOutcome)LocalSpecialChannelRules.Change(account,state,command,null).Outcome!;
        var confirmed=Change(arrival.Channel!,request);
        Check.Equal(LocalEntryStatus.SpecialLobbyAreaChanged,confirmed.Status);
        Check.Equal(arrival.Channel,confirmed.Channel);
        var moved=(LocalEntryOutcome)LocalSpecialChannelRules.Move(account,confirmed.Channel!,123,222,null).Outcome!;
        Check.Equal(moved.Channel,Change(moved.Channel!,request).Channel);
        foreach(var invalid in new[]{request with {X=26},request with {Direction=4},request with {PreviousArea=0},
            request with {TargetNpcId=1},request with {TransitionKind=5}})
            Check.Equal(LocalEntryStatus.Invalid,Change(arrival.Channel!,invalid).Status);
        var facing=arrival.Channel! with {Position=new LocalTownPoint(141,2,25,218,5)};
        Check.Equal(LocalEntryStatus.Invalid,Change(facing,request with {TargetNpcId=1}).Status);
        Check.Equal(LocalEntryStatus.Invalid,Change(arrival.Channel! with {LastTransition=null},request).Status);
        var walked=Change(lobby,request with {Direction=0});
        Check.Equal(LocalEntryStatus.Invalid,Change(walked.Channel!,request).Status);
        return Task.CompletedTask;
    }

    private static Task ReplayAreaChangeAfterMovement()
    {
        var definition=LocalSpecialChannelRules.Find(81)!;
        var account=Account(definition);
        var channel=Channel(definition,1);
        var request=new LocalTownChangeCommand(146,2,400,220,5,146,1);
        LocalEntryOutcome Change(LocalChannelState state,LocalTownChangeCommand command)
            =>(LocalEntryOutcome)LocalSpecialChannelRules.Change(account,state,command,null).Outcome!;
        var arrived=Change(channel,request);
        Check.Equal(LocalEntryStatus.SpecialLobbyAreaChanged,arrived.Status);
        var movement=(LocalEntryOutcome)LocalSpecialChannelRules.Move(account,arrived.Channel!,415,223,null).Outcome!;
        var replay=Change(movement.Channel!,request);
        Check.Equal(LocalEntryStatus.SpecialLobbyAreaChanged,replay.Status);
        Check.Equal(movement.Channel!.Position,replay.Channel!.Position);
        Check.Equal(arrived.Channel!.LastTransition,replay.Channel.LastTransition);
        Check.Equal(LocalEntryStatus.Invalid,Change(movement.Channel,request with {X=401}).Status);
        Check.Equal(LocalEntryStatus.Invalid,Change(movement.Channel,request with {TransitionKind=5}).Status);
        Check.Equal(LocalEntryStatus.Invalid,Change(movement.Channel,request with {TargetNpcId=1}).Status);
        Check.Equal(LocalEntryStatus.Invalid,Change(movement.Channel with {Position=channel.Position},request with {PreviousArea=2}).Status);
        return Task.CompletedTask;
    }

    private static Task Repair()
    {
        var definition=LocalSpecialChannelRules.Find(69)!;
        var account=Account(definition);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[]);
        var channel=Channel(definition);
        var scene=LocalChannelTownScene.CaptureTown(Context(account,assets,channel),account)!;
        var item=EquipmentRepairTests.Template(20);
        var before=LocalAssetMutations.PlanChange(account,assets,[],[new(item,1,new(123,10))],new(Gold:500));
        var weapon=LocalItemRules.All(before).Single();
        var crafted=LocalEquipmentCraftRules.WithAttributes(weapon,weapon.Attributes with {Reinforcement=12,Forge=8});
        before=LocalItemRules.WithItems(before,[crafted]);
        var resources=new EquipmentRepairTests.Catalog(126,quote=>quote with {SupportsCrafted=true});
        foreach(bool quick in new[]{false,true})
        {
            var scope=new LocalSceneRepairCatalog(resources,account,null,null,quick,scene);
            var request=new LocalEquipmentRepairCommand(40,0,ushort.MaxValue,ushort.MaxValue,0,quick?(byte)1:(byte)0);
            var repaired=LocalEquipmentRepairRules.Plan(account,before,request,scope);
            Check.Equal(quick?368L:412L,repaired.Gold);
            var result=LocalItemRules.All(repaired).Single();
            Check.True(LocalItemRules.Same(crafted with {Attributes=crafted.Attributes with {Durability=45}},result));
            Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(account,before,request,resources));
        }
        return Task.CompletedTask;
    }
    private static Task DungeonPurchase()
    {
        var channel=LocalSpecialChannelRules.Find(73)!;
        var account=Account(channel) with {Account="cloud:731"};
        var buyer=account.Selected!;
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,buyer.Id,buyer.Revision,[]){Gold=50};
        var town=LocalChannelTownScene.CaptureTown(Context(account,assets,Channel(channel)),account)!;
        string hash=new('A',64);
        var room=new LocalDungeonRoom(0,0,123,[]){NpcTemplates=ImmutableHashSet.Create(2u)};
        var dungeon=new LocalDungeonDefinition(100000521,100,0,0,0,room){Rooms=[room],ResourceHash=hash};
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,buyer.Id,LocalDungeonPhase.Ready,-73,[dungeon.Id],dungeon,12)
        {
            RunId=Guid.NewGuid(),SharedPartyGeneration=Guid.NewGuid(),PartyMemberCount=2,RequestedDungeon=dungeon.Id,ActorFirst=402,
            Room=room,InitializedRooms=[(0,0)],ClearedRooms=[(0,0)],DungeonCleared=true
        };
        run=run with {BlackPurgatoryEntry=new(Guid.NewGuid(),run.RunId,run.SharedPartyGeneration,0,dungeon.Id,0,hash,hash,12,402,0,0,room.MapId,[buyer.Id,2])};
        Check.Equal(LocalEntryPhase.Selected,account.Phase);Check.True(run.Current(account));Check.True(town is not null);
        var catalog=new Catalog(channel.Town);
        var proof=new LocalNpcPurchaseProof(new(31,10,2,2,15),Now,0){Dungeon=run};
        var purchase=LocalNpcPurchaseRules.Plan(account,assets,proof,catalog);
        Check.Equal(40L,purchase.Assets.Gold);Check.Equal(2u,purchase.Assets.Items.Single().Count);
        Check.Equal(buyer,purchase.Character);LocalNpcPurchaseRules.Validate(account,assets,buyer,purchase.Assets,proof,catalog);
        foreach(var invalid in new[]{proof with {TownScene=town},proof with {Dungeon=null},proof with {Dungeon=run with {DungeonCleared=false}},
            proof with {Dungeon=run with {ClearedRooms=[]}},proof with {Dungeon=run with {BlackPurgatoryEntry=null}},
            proof with {Request=proof.Request with {Shop=16}}})
            Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(account,assets,invalid,catalog));
        return Task.CompletedTask;
    }
    private static Task SceneGuards(LocalSpecialChannel definition)
    {
        var account=Account(definition);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[]);
        var saved=LocalTownRules.Point(account.Selected);
        var channel=Channel(definition);
        foreach(ushort area in new ushort[]{0,definition.LobbyArea})
        {
            var scene=LocalChannelTownScene.CaptureTown(Context(account,assets,channel with {Position=channel.Position! with {Area=area}}),account);
            Check.True(scene is not null,$"Channel{definition.Id} area{area} did not capture its admitted town scene");
            scene!.RequireTown(account);
            Check.True(LocalChannelTownScene.ReadyTown(account,scene));
            Check.Equal(area==0&&definition.Town!=79,scene.IsSeriaRoom);
            var view=scene.TownCharacter(account);
            Check.Equal(definition.Town,view.Town);Check.Equal(area,view.Area);
            Check.Equal(saved,LocalTownRules.Point(account.Selected));Check.Equal(LocalEntryPhase.Selected,account.Phase);
            Check.Throws<InvalidDataException>(()=>(scene with {Owner=Guid.NewGuid()}).RequireTown(account));
            Check.Throws<InvalidDataException>(()=>(scene with {Epoch=account.Epoch+1}).RequireTown(account));
            Check.Throws<InvalidDataException>(()=>(scene with {CharacterId=2}).RequireTown(account));
        }
        var original=LocalChannelTownScene.CaptureTown(Context(account,assets,channel),account)!;
        var anotherGeneration=LocalChannelTownScene.CaptureTown(Context(account,assets,channel with {SelectionGeneration=8}),account)!;
        Check.True(original.TownIdentity!=anotherGeneration.TownIdentity,"A channel selection generation did not change the commerce scene identity");
        foreach(var invalid in new[]{channel with {Ready=false},channel with {PendingPlacement=true},
            channel with {Position=new(38,1,500,330,5)},channel with {Position=new(definition.Town,255,500,330,5)},
            channel with {Kind=LocalChannelKind.FreeDuel},channel with {SpecialChannelId=999}})
            Check.True(LocalChannelTownScene.CaptureTown(Context(account,assets,invalid),account) is null);
        foreach(var phase in new[]{LocalDungeonPhase.Loading,LocalDungeonPhase.Ready,LocalDungeonPhase.Selecting})
        {
            var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected.Id,phase,246,[],null,0);
            Check.True(LocalChannelTownScene.CaptureTown(Context(account,assets,channel,run),account) is null);
        }
        var recovery=new LocalTownRecovery(account.OwnerGuid,account.Epoch,account.Selected.Id,Guid.NewGuid()){WeiyangChannel=true};
        Check.True(recovery.Current(account));
        Check.True(LocalChannelTownScene.CaptureTown(Context(account,assets,channel,recovery),account) is null);
        Check.True(LocalChannelTownScene.CaptureTown(Context(account,assets,channel) with {SessionId=Guid.NewGuid()},account) is null);
        Check.True(LocalChannelTownScene.CaptureTown(Context(account,assets,channel),account with {Phase=LocalEntryPhase.TownLoading}) is null);
        var low=WithCharacter(account,account.Selected with {Level=(byte)(definition.MinimumLevel-1)});
        Check.True(LocalChannelTownScene.CaptureTown(Context(low,assets,channel),low) is null);
        if(definition.RequiredQuest!=0)
        {
            var selected=account.Selected;
            var missing=WithCharacter(account,selected with {Gameplay=selected.Gameplay with
                {Quests=selected.Gameplay.Quests with {Cleared=selected.Gameplay.Quests.Cleared.Remove(definition.RequiredQuest)}}});
            Check.True(LocalChannelTownScene.CaptureTown(Context(missing,assets,channel),missing) is null);
        }
        return Task.CompletedTask;
    }

    private static Task NativeSceneGuards(LocalChannelKind kind)
    {
        var (id,town,quest)=kind switch
        {
            LocalChannelKind.Oculus=>(63,81,12167),LocalChannelKind.Prey=>(50,59,8935),
            LocalChannelKind.Siroco=>(67,83,12312),LocalChannelKind.Ozma=>(76,98,12422),
            _=>throw new InvalidDataException("Unsupported native lobby")
        };
        var original=Account(LocalSpecialChannelRules.Find(id)??LocalSpecialChannelRules.Find(69)!);
        var selected=original.Selected!;
        var account=WithCharacter(original,selected with {Gameplay=selected.Gameplay with
            {Quests=selected.Gameplay.Quests with {Cleared=selected.Gameplay.Quests.Cleared.SetItem((ushort)quest,1)}}}) with {Phase=LocalEntryPhase.TownReady};
        var saved=LocalTownRules.Point(account.Selected!);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[]){Gold=500};
        var channel=new LocalChannelState(kind,true,new((ushort)town,1,500,330,5)){SelectionGeneration=9};
        var context=Context(account,assets,channel);
        Check.True(LocalChannelTownScene.RequiresScene(context));
        var scene=LocalChannelTownScene.CaptureTown(context,account);
        Check.True(scene is not null);scene!.RequireTown(account);
        Check.Equal(kind,scene.Kind);Check.Equal((ushort)id,scene.ChannelId);
        Check.Equal($"channel{id}:{town}:1:selection9",scene.TownIdentity);
        Check.True(!scene.IsSeriaRoom);Check.Equal((ushort)town,scene.TownCharacter(account).Town);
        Check.Equal((ushort)1,scene.TownCharacter(account).Area);
        Check.Equal(LocalEntryPhase.TownReady,account.Phase);Check.Equal(saved,LocalTownRules.Point(account.Selected!));
        foreach(var invalid in new[]{scene with {Kind=LocalChannelKind.SpecialLobby},scene with {ChannelId=999},
            scene with {Owner=Guid.NewGuid()},scene with {Epoch=account.Epoch+1},scene with {Position=new(38,1,500,330,5)}})
            Check.Throws<InvalidDataException>(()=>invalid.RequireTown(account));
        foreach(var invalid in new[]{channel with {Ready=false},channel with {PendingPlacement=true},
            channel with {Kind=LocalChannelKind.FreeDuel},channel with {Position=new(38,1,500,330,5)}})
            Check.True(LocalChannelTownScene.CaptureTown(Context(account,assets,invalid),account) is null);
        var catalog=new Catalog((ushort)town);
        var purchase=new LocalNpcPurchaseProof(new(31,10,2,2,15),Now,0);
        // The saved home really has a merchant; the qualified lobby has none.
        // Supplying the current scene must not borrow that saved placement.
        _=LocalNpcPurchaseRules.Plan(account,assets,purchase,catalog);
        Check.Throws<InvalidDataException>(()=>LocalNpcPurchaseRules.Plan(account,assets,purchase with {TownScene=scene},catalog));
        if(kind==LocalChannelKind.Oculus)
        {
            var party=new LocalOculusState(account.OwnerGuid,account.Epoch,account.Selected.Id,channel.SelectionGeneration,
                Guid.NewGuid(),1,0,LocalOculusPhase.Recruiting,0,[],0,new('A',64)){Members=[account.Selected.Id]};
            Check.True(party.Current(account,channel));
            Check.True(LocalChannelTownScene.CaptureTown(Context(account,assets,channel,party),account) is not null);
            foreach(var phase in new[]{LocalOculusPhase.Starting,LocalOculusPhase.Running})
            {
                var active=party with {Phase=phase};Check.True(active.Current(account,channel));
                Check.True(LocalChannelTownScene.CaptureTown(Context(account,assets,channel,active),account) is null);
            }
        }
        else
        {
            Check.True(LocalRaidLobbyRules.TryGetType(kind,out byte testRaidType));
            var party=new LocalRaidState(account.OwnerGuid,account.Epoch,account.Selected.Id,channel.SelectionGeneration,
                Guid.NewGuid(),1,testRaidType,LocalRaidMode.Normal,LocalRaidPhase.Recruiting,[],1,
                account.Selected.Id,[account.Selected.Id],new('A',64));
            Check.True(party.Current(account,channel));
            Check.True(LocalChannelTownScene.CaptureTown(Context(account,assets,channel,party),account) is not null);
            foreach(var phase in new[]{LocalRaidPhase.Preparing,LocalRaidPhase.Running})
            {
                var active=party with {Phase=phase};Check.True(active.Current(account,channel));
                Check.True(LocalChannelTownScene.CaptureTown(Context(account,assets,channel,active),account) is null);
            }
        }
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected.Id,LocalDungeonPhase.Loading,246,[],null,0);
        Check.True(LocalChannelTownScene.CaptureTown(Context(account,assets,channel,run),account) is null);
        var recovery=new LocalTownRecovery(account.OwnerGuid,account.Epoch,account.Selected.Id,Guid.NewGuid());
        Check.True(LocalChannelTownScene.CaptureTown(Context(account,assets,channel,recovery),account) is null);
        var missing=WithCharacter(account,account.Selected with {Gameplay=account.Selected.Gameplay with
            {Quests=account.Selected.Gameplay.Quests with {Cleared=account.Selected.Gameplay.Quests.Cleared.Remove((ushort)quest)}}});
        Check.True(LocalChannelTownScene.CaptureTown(Context(missing,assets,channel),missing) is null);
        Check.True(LocalChannelTownScene.CaptureTown(context,account with {Phase=LocalEntryPhase.Selected}) is null);
        return Task.CompletedTask;
    }

    private sealed class Catalog(params ushort[] towns):ILocalCommerceCatalog,ILocalItemTemplates,ILocalFatigueItemCatalog
    {
        private readonly LocalNpcOffer _offer=new(10,5,false){Purchase=new(Potion,[],null,1)};
        public LocalItemTemplate? Get(uint id)=>id switch {10=>Potion,7004=>Box,7005=>Fatigue,_=>null};
        public void RequireNpc(LocalCharacter character,uint npc)
        {
            if(npc!=2||!(towns.Contains(character.Town)&&character.Area==0||character.Town==38&&character.Area==1))
                throw new InvalidDataException("NPC2 requires the actual Seria placement rather than another saved town");
        }
        public void RequireSale(LocalCharacter character,uint npc,uint shop)
        {RequireNpc(character,npc);if(shop!=15)throw new InvalidDataException("NPC2 owns shop15 only");}
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)
        {RequireSale(character,npc,shop);return template==10?_offer:throw new InvalidDataException("Unknown product");}
        public LocalNpcOffer ResolveDungeonNpc(LocalCharacter character,LocalDungeonDefinition dungeon,LocalDungeonRoom room,uint npc,uint shop,uint template)
            =>dungeon.Id==100000521&&room.NpcTemplates.Contains(npc)&&npc==2&&shop==15&&template==10?_offer:
                throw new InvalidDataException("Unknown dungeon merchant offer");
        public ImmutableArray<LocalNpcOffer> NpcPurchaseOffers(LocalCharacter character,uint npc)
        {RequireNpc(character,npc);return [_offer];}
        public LocalGiftBoxDefinition? FindGiftBox(uint id)=>id!=7004?null:new(Box,-1,[new([new(10,2,Potion)],[])]);
        public LocalFatigueItemDefinition? GetFatigueItem(uint id)=>id==7005?new(Fatigue,30,100,0,null,["seria room"]):null;
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new InvalidDataException("No cash offer");
        public uint SalePrice(uint template)=>throw new InvalidDataException("No sale");
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw new InvalidDataException("No disassembly");
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>town==38&&area==1;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>town==38&&area==1||town is 67 or 124&&area<=1;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>false;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private sealed class Fixture:IAsyncDisposable
    {
        public required QuestCinematicTests.Fixture F;
        public readonly Catalog Catalog=new(LocalSpecialChannelRules.Find(54)!.Town,LocalSpecialChannelRules.Find(66)!.Town);
        public required LocalChannelState Channel;
        public LocalCommerceReplay? Replay;
        public CommandContext Context()
        {
            var context=F.Context();var modules=context.Snapshot.Modules!.SetItem(typeof(LocalChannelState),Channel);
            if(Replay is not null)modules=modules.SetItem(typeof(LocalCommerceReplay),Replay);
            return context with {Snapshot=context.Snapshot with {Modules=modules}};
        }
        public async Task<LocalCommerceOutcome> Trade(SessionCommand request,LocalCommerceStatus expected)
        {
            var commerce=new LocalCommerceExecutor(F.AssetsStore,Catalog,Catalog,new FoundationExecutor(),clock:()=>Now);
            var effect=await commerce.ExecuteAsync(request,Context(),default);using var prepared=effect.Prepared;
            var committed=prepared is null?effect:prepared.Commit()??prepared.Success;
            var result=(LocalCommerceOutcome)committed.Outcome!;
            Check.True(result.Result==expected,$"Expected {expected}, got {result.Result}: {result.Reason}");
            foreach(var state in result.StateChanges)switch(state)
            {
                case LocalAccountSnapshot account:F.Account=account;break;
                case LocalAssetsSnapshot assets:F.Assets=assets;break;
                case LocalCommerceReplay replay:Replay=replay;break;
            }
            return result;
        }
        public static async Task<Fixture> Create(ushort id)
        {
            var definition=LocalSpecialChannelRules.Find(id)!;
            var f=await QuestCinematicTests.Fixture.CreateMySql();
            try
            {
                var character=f.Account.Selected!;
                await f.Save(character with {Level=100,Stats=character.Stats with {Values=character.Stats.Values.SetItem("hp_max",10000).SetItem("mp_max",8000)},
                    Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with
                        {Hp=1000,Mp=500,Fatigue=20,FatigueDay=LocalProgressionRules.DayKey(Now)}}});
                await f.Position(38,1,500,330);
                var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(Fatigue,1,Now)],new(Gold:500),preferQuickSlots:false);
                using(var prepared=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
                {prepared.Commit();f.Account=prepared.ProposedAccount;f.Assets=prepared.ProposedAssets;}
                await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET phase=2 WHERE account='local'");
                f.Account=f.Account with {Phase=LocalEntryPhase.Selected};
                return new(){F=f,Channel=SpecialChannelTownUseTests.Channel(definition)};
            }
            catch {await f.DisposeAsync();throw;}
        }
        public ValueTask DisposeAsync()=>F.DisposeAsync();
    }

    private static async Task WeiyangOwlCargo()
    {
        await using var fixture=await Fixture.Create(69);var f=fixture.F;
        var definition=LocalSpecialChannelRules.Find(69)!;
        fixture.Channel=Channel(definition,definition.LobbyArea);
        var character=f.Account.Selected!;
        await f.Save(character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with
            {Cleared=character.Gameplay.Quests.Cleared.SetItem(definition.RequiredQuest,1)}}});
        var template=new LocalItemTemplate(99010,LocalItemKind.Equipment,9,64,21,1,0,1,1,new('A',64)){WornSlotIsNative=true};
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(template,1,new(123,0)));
        using(var seed=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
        var source=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==99010);
        var saved=LocalTownRules.Point(f.Account.Selected!);
        var executor=new LocalAssetsExecutor(f.AssetsStore,new FoundationExecutor());
        var deposit=new LocalAssetMove(200,0,source.Slot,99010,1,2,0,0,0,uint.MaxValue,0,0);
        await Move(deposit,LocalAssetsStatus.Moved);
        Check.True(LocalItemRules.Same(source with {Location=2,Slot=0},LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==source.InstanceId)));
        long revision=f.Assets.Revision;await Move(deposit,LocalAssetsStatus.Replayed);Check.Equal(revision,f.Assets.Revision);
        var withdraw=deposit with {Sequence=201,SourceList=2,SourceSlot=0,DestinationList=0,DestinationSlot=source.Slot};
        var before=f.Assets;
        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_owl_move BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='owl move failure'");
        await Move(withdraw,LocalAssetsStatus.PersistenceFailure);
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_owl_move");
        await Move(withdraw,LocalAssetsStatus.Moved);
        Check.True(LocalItemRules.Same(source,LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==source.InstanceId)));
        var valid=fixture.Channel;
        foreach(var invalid in new[]{valid with {Ready=false},valid with {PendingPlacement=true},valid with {Position=new(38,1,500,330,5)}})
        {fixture.Channel=invalid;await Move(deposit with {Sequence=202},LocalAssetsStatus.Rejected);}
        fixture.Channel=valid;
        var ctx=fixture.Context();var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Loading,246,[],null,0);
        await Move(deposit with {Sequence=203},LocalAssetsStatus.Rejected,ctx with {Snapshot=ctx.Snapshot with {Modules=ctx.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run)}});
        var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(LocalEntryPhase.Selected,restored.Phase);Check.Equal(saved,LocalTownRules.Point(restored.Selected!));
        Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(restored,default)));
        async Task Move(LocalAssetMove request,LocalAssetsStatus expected,CommandContext? context=null)
        {
            var effect=await executor.ExecuteAsync(new LocalAssetsMoveCommand(request),context??fixture.Context(),default);
            using var prepared=effect.Prepared;var committed=prepared is null?effect:prepared.Commit()??prepared.Success;
            var result=(LocalAssetsOutcome)committed.Outcome!;
            Check.True(result.Result==expected,$"Expected {expected}, got {result.Result}: {result.Reason}");
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;}
        }
    }

    private static async Task BagEquipmentMoves(bool weapon)
    {
        await using var fixture=await Fixture.Create(54);var f=fixture.F;
        var character=f.Account.Selected!;
        var quests=character.Gameplay.Quests.Cleared;
        foreach(var channel in LocalSpecialChannelRules.Channels.Where(channel=>channel.RequiredQuest!=0))
            quests=quests.SetItem(channel.RequiredQuest,1);
        await f.Save(character with {Gameplay=character.Gameplay with {Quests=character.Gameplay.Quests with {Cleared=quests}}});
        var template=new LocalItemTemplate(weapon?408030089u:99010u,weapon?LocalItemKind.Weapon:LocalItemKind.Equipment,
            9,64,weapon?(ushort)12:(ushort)21,1,0,1,1,new string('A',64)){WornSlotIsNative=!weapon};
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(template,1,new(123,0)),new LocalAssetGrant(template,1,new(456,0)));
        using(var seed=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
        var original=LocalItemRules.All(f.Assets).Single(row=>row.Slot==9);
        var other=LocalItemRules.All(f.Assets).Single(row=>row.Slot==10);
        var saved=LocalTownRules.Point(f.Account.Selected!);
        var executor=new LocalAssetsExecutor(f.AssetsStore,new FoundationExecutor());
        ushort sequence=100;
        foreach(var definition in LocalSpecialChannelRules.Channels)
        foreach(ushort area in new ushort[]{0,definition.LobbyArea})
        {
            fixture.Channel=Channel(definition,area);
            var move=new LocalAssetMove(sequence++,0,9,template.TemplateId,area==0?0u:1u,0,11,0,0,uint.MaxValue,0,0);
            await Move(move,LocalAssetsStatus.Moved);
            long revision=f.Assets.Revision;
            await Move(move,LocalAssetsStatus.Replayed);Check.Equal(revision,f.Assets.Revision);
            Check.True(LocalItemRules.Same(original with {Slot=11},LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==original.InstanceId)));
            await Move(move with {Sequence=sequence++,SourceSlot=11,DestinationSlot=10,DestinationTemplate=template.TemplateId},LocalAssetsStatus.Moved);
            Check.True(LocalItemRules.Same(other with {Slot=11},LocalItemRules.All(f.Assets).Single(row=>row.InstanceId==other.InstanceId)));
            await Move(move with {Sequence=sequence++,SourceSlot=10,DestinationSlot=9},LocalAssetsStatus.Moved);
            await Move(move with {Sequence=sequence++,SourceSlot=11,DestinationSlot=10},LocalAssetsStatus.Moved);
            Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);Check.Equal(saved,LocalTownRules.Point(f.Account.Selected!));
        }
        var valid=fixture.Channel;
        var request=new LocalAssetMove(sequence++,0,9,template.TemplateId,0,0,11,0,0,uint.MaxValue,0,0);
        foreach(var invalid in new[]{valid with {Ready=false},valid with {PendingPlacement=true},valid with {Position=new(38,1,500,330,5)}})
        {
            fixture.Channel=invalid;
            await Move(request,LocalAssetsStatus.Rejected);
        }
        fixture.Channel=valid;
        await Move(request with {DestinationList=2,DestinationSlot=0},LocalAssetsStatus.Rejected);
        await Move(request with {DestinationSlot=65},LocalAssetsStatus.Rejected);
        var before=f.Assets;
        string table=weapon?"local_weapon_assets":"local_item_assets";
        await f.ExecuteMySqlAsync($"CREATE TRIGGER fail_bag_move BEFORE UPDATE ON {table} FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='bag move failure'");
        await Move(request,LocalAssetsStatus.PersistenceFailure);
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_bag_move");
        await Move(request,LocalAssetsStatus.Moved);
        var cold=await f.ColdMySqlStoreAsync();
        var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(LocalEntryPhase.Selected,restored.Phase);Check.Equal(saved,LocalTownRules.Point(restored.Selected!));
        Check.True(LocalItemRules.SameAssets(f.Assets,await cold.ReadAssetsAsync(restored,default)));
        var staleContext=fixture.Context();
        await f.Reconnect(Guid.NewGuid());
        await Move(request with {Sequence=sequence++,SourceSlot=11,DestinationSlot=9},LocalAssetsStatus.LeaseLost,staleContext);

        async Task Move(LocalAssetMove request,LocalAssetsStatus expected,CommandContext? context=null)
        {
            var effect=await executor.ExecuteAsync(new LocalAssetsMoveCommand(request),context??fixture.Context(),default);
            using var prepared=effect.Prepared;
            var committed=prepared is null?effect:prepared.Commit()??prepared.Success;
            var result=(LocalAssetsOutcome)committed.Outcome!;
            Check.True(result.Result==expected,$"Expected {expected}, got {result.Result}: {result.Reason}");
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;}
        }
    }

    private static async Task LobbyMail(bool raid)
    {
        await using var fixture=await Fixture.Create(54);
        var f=fixture.F;
        if(raid)
        {
            using var ready=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady},false,default);
            ready.Commit();
            f.Account=ready.Proposed;
            f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
            var actor=f.Account.Selected!;
            await f.Save(actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with
                {Cleared=actor.Gameplay.Quests.Cleared.SetItem(12312,1)}}});
            fixture.Channel=new(LocalChannelKind.Siroco,true,new(83,1,500,330,5)){SelectionGeneration=1};
        }
        var phase=f.Account.Phase;
        var position=LocalTownRules.Point(f.Account.Selected!);
        var gold=f.Assets.Gold;
        var gm=new LocalGmExecutor(f.AssetsStore,f.Catalog,fixture.Catalog.Get,new(["local"]),new FoundationExecutor());
        var intent=new LocalGmMailGrantCommand(f.Account.Account,f.Account.Selected!.Id,10,1,Guid.NewGuid(),"lobby delivery");
        var effect=await gm.ExecuteAsync(intent,fixture.Context(),default);
        using(var write=effect.Prepared)
        {
            Check.True(write is not null,(effect.Outcome as LocalGmOutcome)?.Reason??"GM mail was not prepared");
            var grant=(LocalGmOutcome)(write!.Commit()??write.Success).Outcome!;
            Check.Equal(LocalGmStatus.Granted,grant.Result);
            f.Account=grant.Account;
            f.Assets=grant.Assets!;
        }
        var retry=await gm.ExecuteAsync(intent,fixture.Context(),default);
        Check.Equal(LocalGmStatus.Replay,((LocalGmOutcome)retry.Outcome!).Result);
        var draft=WeiyangMailTests.TwoOddDraft();
        await fixture.Trade(new LocalSystemMailCommand("lobby-mail",draft,1),LocalCommerceStatus.MailDelivered);
        await fixture.Trade(new LocalMailReadCommand(),LocalCommerceStatus.MailRead);
        var attachments=f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.DeliveryKey=="lobby-mail").Attachments;
        var request=new LocalMailClaimCommand(12,attachments.Select(a=>a.ClaimId).ToImmutableArray());
        fixture.Channel=fixture.Channel with {PendingPlacement=true};
        await fixture.Trade(request,LocalCommerceStatus.Rejected);
        fixture.Channel=fixture.Channel with {PendingPlacement=false};
        await fixture.Trade(request,LocalCommerceStatus.MailClaimed);
        await fixture.Trade(request,LocalCommerceStatus.Replayed);
        var cold=await f.ColdMySqlStoreAsync();
        var restored=await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await cold.ReadAssetsAsync(restored,default);
        Check.Equal(phase,restored.Phase);
        Check.Equal(position,LocalTownRules.Point(restored.Selected!));
        Check.Equal(gold+draft.Gold,assets.Gold);
        foreach(var attachment in attachments)
            Check.True(LocalItemRules.All(assets).Single(a=>a.InstanceId==attachment.Asset.InstanceId).Location==47);
    }

    private static async Task PurchaseAndUse(ushort id)
    {
        await using var fixture=await Fixture.Create(id);var f=fixture.F;
        var saved=LocalTownRules.Point(f.Account.Selected!);var request=new LocalNpcBuyCommand(31,10,2,2,15);
        await fixture.Trade(request,LocalCommerceStatus.Bought);
        var uid=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==10).InstanceId;
        Check.True(uid!=Guid.Empty);Check.Equal(490L,f.Assets.Gold);
        await fixture.Trade(request,LocalCommerceStatus.Replayed);
        Check.Equal(490L,f.Assets.Gold);Check.Equal(2u,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==10).Count);
        var other=LocalSpecialChannelRules.Find(id==54?66:54)!;
        fixture.Channel=fixture.Channel with {SpecialChannelId=other.Id};
        await fixture.Trade(request,LocalCommerceStatus.Rejected);
        fixture.Channel=Channel(other,generation:fixture.Channel.SelectionGeneration);
        await fixture.Trade(request,LocalCommerceStatus.Bought);
        Check.Equal(480L,f.Assets.Gold);Check.Equal(4u,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==10).Count);
        await fixture.Trade(request,LocalCommerceStatus.Replayed);Check.Equal(480L,f.Assets.Gold);
        fixture.Channel=fixture.Channel with {SelectionGeneration=fixture.Channel.SelectionGeneration+1};
        await fixture.Trade(request,LocalCommerceStatus.Bought);
        Check.Equal(470L,f.Assets.Gold);Check.Equal(6u,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==10).Count);
        await fixture.Trade(request,LocalCommerceStatus.Replayed);Check.Equal(470L,f.Assets.Gold);
        fixture.Channel=fixture.Channel with {Position=fixture.Channel.Position! with {Area=1}};
        var before=f.Assets;
        await fixture.Trade(request with {Seq=32},LocalCommerceStatus.Rejected);
        Check.True(LocalItemRules.SameAssets(before,f.Assets));
        var fatigue=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==7005);
        var fatigueExecutor=new LocalFatigueItemExecutor(f.AssetsStore,fixture.Catalog,new Towns(),new FoundationExecutor(),()=>Now.ToUnixTimeMilliseconds());
        var denied=await fatigueExecutor.ExecuteAsync(new LocalFatigueItemCommand(40,fatigue.Slot,0),fixture.Context(),default);
        using(denied.Prepared)
        {
            Check.Equal(LocalFatigueItemStatus.Rejected,((LocalFatigueItemOutcome)denied.Outcome!).Result);
            Check.True(denied.Prepared is null);
        }
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        fixture.Channel=fixture.Channel with {Position=fixture.Channel.Position! with {Area=0}};
        var effect=await fatigueExecutor.ExecuteAsync(new LocalFatigueItemCommand(41,fatigue.Slot,0),fixture.Context(),default);
        using(var prepared=effect.Prepared)
        {
            Check.True(prepared is not null,(effect.Outcome as LocalFatigueItemOutcome)?.Reason??"Fatigue use was not prepared");
            Check.True(prepared!.Commit() is null);var result=(LocalFatigueItemOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalFatigueItemStatus.Used,result.Result);f.Account=result.Account;f.Assets=result.Assets!;
        }
        Check.Equal((ushort)50,f.Account.Selected!.Gameplay.Progression.Fatigue);
        Check.True(LocalItemRules.All(f.Assets).All(row=>row.Template.TemplateId!=7005));
        Check.Equal(uid,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==10).InstanceId);
        Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);Check.Equal(saved,LocalTownRules.Point(f.Account.Selected));
        var cold=await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(LocalEntryPhase.Selected,cold.Phase);Check.Equal(saved,LocalTownRules.Point(cold.Selected!));
        Check.Equal((ushort)50,cold.Selected!.Gameplay.Progression.Fatigue);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(cold,default)));
    }

    private static async Task OculusGift()
    {
        await using var fixture=await Fixture.Create(54);var f=fixture.F;
        using(var ready=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady},false,default))
        {ready.Commit();f.Account=ready.Proposed;f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);}
        var selected=f.Account.Selected!;
        await f.Save(selected with {Gameplay=selected.Gameplay with {Quests=selected.Gameplay.Quests with
            {Cleared=selected.Gameplay.Quests.Cleared.SetItem(LocalOculusLobbyRules.RequiredQuestId,1)}}});
        var saved=LocalTownRules.Point(f.Account.Selected!);
        fixture.Channel=new(LocalChannelKind.Oculus,true,new(81,1,500,330,5)){SelectionGeneration=11};
        var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(Box,1,Now)],new(),preferQuickSlots:false);
        using(var seed=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {seed.Commit();f.Account=seed.ProposedAccount;f.Assets=seed.ProposedAssets;}
        var scene=LocalChannelTownScene.CaptureTown(fixture.Context(),f.Account);
        Check.True(scene is not null);Check.Equal((ushort)81,scene!.Position.Town);Check.Equal((ushort)1,scene.Position.Area);
        Check.True(!scene.IsSeriaRoom);
        var box=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==7004);
        var request=new LocalCashPackageOpenCommand(51,box.Slot);
        await fixture.Trade(request,LocalCommerceStatus.PackageOpened);
        Check.True(LocalItemRules.All(f.Assets).All(row=>row.Template.TemplateId!=7004));
        Check.Equal(2u,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==10).Count);
        await fixture.Trade(request,LocalCommerceStatus.Replayed);
        Check.Equal(2u,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==10).Count);
        Check.Equal(500L,f.Assets.Gold);Check.Equal(LocalEntryPhase.TownReady,f.Account.Phase);
        Check.Equal(saved,LocalTownRules.Point(f.Account.Selected!));
        var before=f.Assets;
        await fixture.Trade(new LocalNpcBuyCommand(52,10,1,2,15),LocalCommerceStatus.Rejected);
        Check.True(LocalItemRules.SameAssets(before,f.Assets));
        var cold=await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal(LocalEntryPhase.TownReady,cold.Phase);Check.Equal(saved,LocalTownRules.Point(cold.Selected!));
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(cold,default)));
    }

    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var commerce=new LocalCommerceCatalog(provider);commerce.Prepare();
        int seria=0;
        foreach(var definition in LocalSpecialChannelRules.Channels)
        {
            var account=Account(definition);var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[]);
            var scene=LocalChannelTownScene.CaptureTown(Context(account,assets,Channel(definition)),account)!;
            var view=scene.TownCharacter(account);
            if(definition.Town==79)
            {
                Check.True(!scene.IsSeriaRoom);
                Check.Throws<InvalidDataException>(()=>commerce.RequireSale(view,2,15));
            }
            else if(definition.Town==124)
            {
                // The challenge room has a post box (32) and storage (22).
                // The current map has no indexed placement for Seria's shop 15.
                Check.True(scene.IsSeriaRoom);
                Check.Throws<InvalidDataException>(()=>commerce.RequireSale(view,2,15));
            }
            else
            {
                Check.True(scene.IsSeriaRoom);
                commerce.RequireSale(view,2,15);
                Check.True(!commerce.NpcPurchaseOffers(view,2).IsDefaultOrEmpty);seria++;
            }
            Check.Throws<InvalidDataException>(()=>commerce.RequireSale(view with {Area=definition.LobbyArea},2,15));
            var lobby=LocalChannelTownScene.CaptureTown(Context(account,assets,Channel(definition,definition.LobbyArea)),account)!;
            Check.True(!lobby.IsSeriaRoom);Check.Equal((ushort)definition.LobbyArea,lobby.Position.Area);
        }
        Check.Equal(12,seria);Check.Equal(14,LocalSpecialChannelRules.Channels.Length);
        return Task.CompletedTask;
    }
}

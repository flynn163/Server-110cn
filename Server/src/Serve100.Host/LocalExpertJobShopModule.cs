using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Native profession stalls share the existing session owners and bilateral asset transaction.</summary>
public sealed partial class LocalExpertJobShopModule(ILocalSocialTransferStore store,ILocalExpertJobCatalog catalog,
    ILocalItemTemplates templates,ILocalEquipmentCraftCatalog equipment,ILocalCommerceCatalog commerce,TimeProvider? clock=null)
{
    private readonly TimeProvider _clock=clock??TimeProvider.System;
    public Action<IEnumerable<uint>>? PrepareEquipment {get;init;}
    public ILocalTownRoutes? Towns {get;init;}
    public ILocalQuestCatalog? Quests {get;init;}
    public Action<IEnumerable<uint>>? PrepareDisassembly {get;init;}
    public ILocalClient110GrowthCatalog? Growth110 {get;init;}
    private long Now=>_clock.GetUtcNow().ToUnixTimeSeconds();
    private sealed class Rejected(string reason):Exception(reason);
    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        var routes=inner.ToArray();
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer}
                ?new(route.Key,new Handler(this,route.Value)):route;
        foreach(ushort opcode in new ushort[]{590,591,592})
        {
            var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,opcode);
            if(!routes.Any(route=>route.Key==key))yield return new(key,new Handler(this,null));
        }
    }
    private sealed class Handler(LocalExpertJobShopModule module,IFrameHandler? inner):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool handling=false,delegated=false,placementMovement=false;
            try
            {
                if(packet.Class==1)
                {
                    if(packet.Opcode is 590 or 591 or 592)
                    {
                        handling=true;
                        return packet.Opcode switch
                        {
                            590=>await module.OpenAsync(packet,context,token),
                            591=>await module.EnterAsync(packet,context,token),
                            _=>await module.CloseAsync(packet,context,token)
                        };
                    }
                    if(packet.Opcode is 235 or 593)
                    {
                        handling=true;
                        ushort owner=packet.Opcode==235?LocalExpertJobPackets.ReadDisassembly(packet.Body).Owner
                            :LocalEquipmentCraftPackets.ReadExpertEnchant(packet.Body).OwnerUserId;
                        if(owner!=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id)
                            return await module.ServiceAsync(packet,context,owner,token);
                        handling=false;
                    }
                    if(packet.Opcode==239&&context.NativeRequestIsNew!=false
                        &&context.Session.Snapshot.Get<LocalExpertJobShopState>() is {Active:true})
                    {
                        handling=true;LocalExpertJobPackets.ReadEmpty(packet.Body);
                        throw new Rejected("请先收摊，再放弃副职业。");
                    }
                    // Enchanters can equip and unequip targets while their stall is deployed.
                    // A real trade or scene change still invalidates the stall through Live.
                    if(context.NativeRequestIsNew!=false&&context.Session.Snapshot.Get<LocalExpertJobShopState>() is {Active:true} stall
                        &&(packet.Opcode is 240 or 236 or 603 or 44 or 238 or 10 or 11 or 24 || packet.Opcode==19&&stall.Job!=1))
                        await EndAsync(context,token);
                }
                delegated=true;
                var result=inner is null?new RouteResult("LocalExpertJobShopIgnored"):await inner.HandleAsync(packet,context,token);
                placementMovement=packet.Class==1
                    &&(packet.Opcode==35&&result.Outcome=="LocalEntryPositionSaved"
                        ||packet.Opcode==623&&result.Outcome=="LocalEntryMotionSaved");
                return result;
            }
            catch(Exception ex) when(handling&&!delegated&&!ReferenceEquals(context.Session.UncertainCommit?.Cause,ex)
                &&ex is Rejected or ProtocolException or InvalidDataException or OverflowException or LocalEntryLeaseException or LocalEntryPersistenceException)
            {
                if(packet.Opcode!=592)await LocalSocialDelivery.SendFramesAsync(context,
                    [Frame(packet.Opcode,LocalExpertJobPackets.Rejected(),packet.Sequence,1)],token);
                await context.RecordResultAsync("LocalExpertJobShopRejected",ex.Message);
                return new("LocalExpertJobShopRejected",ex.Message);
            }
            finally
            {
                if(delegated&&context.Session.Snapshot.Active&&context.Session.Snapshot.Get<LocalExpertJobShopState>() is {Active:true} active
                    &&!Live(context,active))await EndAsync(context,token,placementMovement);
            }
        }
    }
    private static LocalAccountSnapshot Account(SessionSnapshot snapshot)=>snapshot.Get<LocalAccountSnapshot>()??throw new Rejected("Profession account is unavailable");
    private static LocalAssetsSnapshot Assets(SessionSnapshot snapshot)=>snapshot.Get<LocalAssetsSnapshot>()??throw new Rejected("Profession inventory is unavailable");
    private static void Require(bool valid,string reason){if(!valid)throw new Rejected(reason);}
    private static bool Eligible(RouteContext context,SessionSnapshot snapshot)=>snapshot.Active&&LocalPartyAuthority.Ready(snapshot)&&snapshot.Get<LocalChannelState>() is {Kind:LocalChannelKind.Town}
        &&snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownReady,Selected:{Gameplay.Progression.Hp:>0}} account
        &&account.OwnerGuid==context.Session.Id&&snapshot.Get<LocalPlayerTradeState>() is not {Active:true};
    internal static bool Live(RouteContext context,LocalExpertJobShopState shop)
    {
        var snapshot=context.Session.Snapshot;var account=snapshot.Get<LocalAccountSnapshot>();
        return account is not null&&shop.Current(account)&&Eligible(context,snapshot)
            &&account.Selected!.Gameplay.ExpertJob is {Durability:>0} expert&&expert.Job==shop.Job;
    }
    private static bool SamePlace(RouteContext left,RouteContext right)=>left.ChannelId==right.ChannelId
        &&left.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} first
        &&right.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} second&&first.Town==second.Town&&first.Area==second.Area;
    private static RouteContext Peer(RouteContext context,ushort character)
    {
        var found=context.OnlinePeers?.Invoke().Where(peer=>peer.Session!=context.Session&&peer.Session.Snapshot.Active
            &&peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id==character&&SamePlace(context,peer)).ToArray()??[];
        Require(found.Length==1,"Profession stall owner is not uniquely available in this area");return found[0];
    }
    private async Task<LocalSocialParticipant> ReadAsync(RouteContext context,LocalSocialOwners owners,CancellationToken token)
    {
        var snapshot=owners.Snapshot(context);Require(Eligible(context,snapshot),"Profession service requires a living town owner");
        var account=Account(snapshot);var durable=await store.ReadSocialParticipantAsync(account,token);
        Require(LocalAssetsRules.SameAccountFacts(account,durable.Account)&&durable.Assets is not null
            &&LocalItemRules.SameAssets(Assets(snapshot),durable.Assets),"Profession owner or complete inventory changed");
        return durable;
    }
    private async ValueTask<RouteResult> OpenAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        var request=LocalExpertJobShopPackets.ReadCreate(packet.Body);
        await using var owners=await LocalSocialOwners.AcquireAsync([context],token);
        var durable=await ReadAsync(context,owners,token);var expert=durable.Account.Selected!.Gameplay.ExpertJob;
        Require(expert is not null&&request.Level==LocalExpertJobModule.ServiceLevel(expert),"Profession stall level differs from saved state");
        Require(context.NativeRequestIsNew!=false,"Profession stall request was already consumed");
        if(Towns is not null)
        {
            var character=durable.Account.Selected!;
            Require(!Towns.IsRoom(character.Town,character.Area)&&Towns.AllowsPosition(character,
                LocalTownRules.Point(character) with {X=request.X,Y=request.Y}),"Profession stall placement is outside a public town walkable area");
        }
        var old=owners.Snapshot(context).Get<LocalExpertJobShopState>();
        Require(old is not {Active:true},"Profession stall is already open");
        var shop=LocalExpertJobShopRules.Open(durable.Account,request.Kind==0?(byte)3:(byte)1,request.Fee,request.X,request.Y,Guid.NewGuid(),catalog);
        owners.Commit(new Dictionary<GameSession,CommandEffect>{{context.Session,Effect("Opened",shop)}},static()=>{},token);
        await owners.ReleaseReservationsAsync();
        await LocalSocialDelivery.SendFramesAsync(context,[Frame(590,LocalExpertJobShopPackets.Created(),packet.Sequence,1),Opened(context,shop,packet.Sequence)],token);
        return new("LocalExpertJobShopOpened");
    }
    private async ValueTask<RouteResult> EnterAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        ushort id=LocalExpertJobShopPackets.ReadEnter(packet.Body);
        Require(context.NativeRequestIsNew!=false,"Profession stall entry request was already consumed");
        if(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id==id)
        {
            await using var own=await LocalSocialOwners.AcquireAsync([context],token);
            var seller=await ReadAsync(context,own,token);
            var deployed=own.Snapshot(context).Get<LocalExpertJobShopState>();
            Require(deployed is {Job:1}&&deployed.Character==id&&Live(context,deployed),"Own enchant stall is unavailable");
            await own.ReleaseReservationsAsync();
            await SendEnteredAsync(packet,context,context,deployed!,seller.Account.Selected!.Gameplay.ExpertJob!,token);
            return new("LocalExpertJobShopViewed");
        }
        var peer=Peer(context,id);
        await using var owners=await LocalSocialOwners.AcquireAsync([context,peer],token);
        await ReadAsync(context,owners,token);var keeper=await ReadAsync(peer,owners,token);
        var shop=owners.Snapshot(peer).Get<LocalExpertJobShopState>();
        Require(shop is not null&&Live(peer,shop)&&SamePlace(context,peer),"Profession stall has closed or moved");
        var expert=keeper.Account.Selected!.Gameplay.ExpertJob!;
        var visit=new LocalExpertJobShopVisit(context.Session.Id,Account(owners.Snapshot(context)).Epoch,
            Account(owners.Snapshot(context)).Selected!.Id,peer.Session.Id,shop!.ShopId,shop.Fee);
        owners.Commit(new Dictionary<GameSession,CommandEffect>{{context.Session,Effect("Entered",visit)},{peer.Session,Effect("Observed")}},static()=>{},token);
        await owners.ReleaseReservationsAsync();
        await SendEnteredAsync(packet,context,peer,shop,expert,token);
        return new("LocalExpertJobShopEntered");
    }
    private async ValueTask SendEnteredAsync(WirePacket packet,RouteContext context,RouteContext peer,
        LocalExpertJobShopState shop,LocalExpertJobState expert,CancellationToken token)
    {
        byte[] body=shop.Job==3?LocalExpertJobShopPackets.EnteredDisassembly(expert.MachineLevel,checked((int)shop.Fee),expert.Durability)
            :LocalExpertJobShopPackets.EnteredEnchant(shop.Character,expert.Durability);
        var guarded=context;
        if(context.TrySendProjection is {} enqueue)
            guarded=context with {TrySendProjection=(frames,current,sent)=>enqueue(frames,()=>current()
                &&peer.Session.Snapshot.Get<LocalExpertJobShopState>() is {} latest&&latest.ShopId==shop.ShopId
                &&Live(peer,latest)&&SamePlace(context,peer),sent)};
        await LocalSocialDelivery.SendFramesAsync(guarded,[Opened(peer,shop,packet.Sequence,expert),Frame(591,body,packet.Sequence,1)],token);
    }
    private async ValueTask<RouteResult> CloseAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        LocalExpertJobShopPackets.ReadClose(packet.Body,context.Client110Bridge);
        Require(context.NativeRequestIsNew!=false,"Profession stall close request was already consumed");
        await EndAsync(context,token);return new("LocalExpertJobShopClosed");
    }
    private static async ValueTask EndAsync(RouteContext context,CancellationToken token,bool placementMovement=false)
    {
        await using var owners=await LocalSocialOwners.AcquireAsync([context],token);
        var snapshot=owners.Snapshot(context);
        if(snapshot.Get<LocalExpertJobShopState>() is not {Active:true} shop)return;
        if(placementMovement&&snapshot.Get<LocalAccountSnapshot>() is {} account
            &&shop.Job is 1 or 3&&shop.AdvancePlacement(account) is {} advanced&&Live(context,advanced))
        {
            owners.Commit(new Dictionary<GameSession,CommandEffect>{{context.Session,Effect("PlacementAdvanced",advanced)}},static()=>{},token);
            return;
        }
        owners.Commit(new Dictionary<GameSession,CommandEffect>{{context.Session,Effect("Closed",shop with {Active=false})}},static()=>{},token);
        await owners.ReleaseReservationsAsync();
        await LocalSocialDelivery.SendFramesAsync(context,[Frame(526,LocalExpertJobShopPackets.Closed(shop.Character),0)],token);
    }
    internal byte[] Opened(RouteContext source,LocalExpertJobShopState shop,ushort sequence=0,LocalExpertJobState? frozen=null)
    {
        var expert=frozen??source.Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.ExpertJob!;
        return Frame(525,LocalExpertJobShopPackets.Opened(shop.Job==3?(byte)0:(byte)3,shop.Character,LocalExpertJobModule.ServiceLevel(expert),
            shop.Town,shop.Area,shop.X,shop.Y,checked((int)shop.Fee),LocalExpertJobShopPackets.DeployedState,Rarities(expert)),sequence);
    }
    internal byte[] Rarities(LocalExpertJobState expert)=>catalog.FindJob(expert.Job)?.RarityRecipes
        .Where(row=>expert.Recipes.Contains(row.RecipeId)).Select(row=>row.Rarity).Distinct().Order().ToArray()??[];
    private static CommandEffect Effect(string status,params IModuleState[] states)=>new("LocalExpertJobShop",new LocalSocialOutcome(status,states.ToImmutableArray()));
    private static byte[] Frame(ushort opcode,byte[] body,ushort sequence,byte kind=0)=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,opcode,sequence,body);
}

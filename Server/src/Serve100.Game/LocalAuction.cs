using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public interface ILocalAuctionPolicy : ILocalPlayerMailPolicy
{
    long GoldAmount(uint templateId);
    LocalAuctionItemPermission? AuctionAttachment(uint templateId)
        =>Attachment(templateId) is {} rule?new(rule.TemplateId,rule.ResourceHash,rule.Rule,rule.LifetimeRestricted):null;
}
public enum LocalAuctionStatus { Active, Sold, Cancelled, Expired }
public sealed record LocalAuctionListing(long Id,byte Subtype,LocalItemAsset? Item,uint ItemId,uint Quantity,long UnitPrice,
    long GoldAmount,long CreatedAt,long ExpiresAt,LocalAuctionStatus Status=LocalAuctionStatus.Active,long Revision=0)
{
    public long Price=>checked(UnitPrice*Quantity);
}
public sealed record LocalAuctionState(uint NextId,ImmutableArray<LocalAuctionListing> Listings)
{
    public static LocalAuctionState Empty {get;}=new(1,[]);
    public LocalAuctionMarketState Market {get;init;}=LocalAuctionMarketState.Empty;
}
public sealed partial record LocalGameplayProfile
{
    public LocalAuctionState Auction {get;init;}=LocalAuctionState.Empty;
}
public sealed record LocalAuctionListingView(string Account,ushort CharacterId,string SellerName,LocalAuctionListing Listing);
public readonly record struct LocalAuctionExpiryCandidate(ushort CharacterId,long ListingId);
public sealed record LocalAuctionListRequest(byte Subtype,byte SourceList,ushort SourceSlot,uint ItemId,uint Quantity,long UnitPrice);
public sealed record LocalAuctionPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,LocalAuctionListRequest? Request,
    long ListingId,bool Expired,long PlannedAt,LocalChannelTownScene? TownScene=null);
public interface ILocalAuctionStore
{
    Task<ImmutableArray<LocalAuctionListingView>> ReadAuctionListingsAsync(CancellationToken token);
    Task<ImmutableArray<LocalAuctionExpiryCandidate>> ReadDueAuctionListingsAsync(long now,long afterListingId,CancellationToken token);
    Task<LocalAuctionBook> ReadAuctionBookAsync(uint? itemId,CancellationToken token);
    // One consistent read: native page, complete filtered count and only that
    // page's newest bounded price samples. No fallback to a complete book read.
    Task<LocalAuctionSearchPage> ReadAuctionPageAsync(LocalAuctionSearchPlan plan,long now,CancellationToken token);
    Task<LocalSocialCharacter?> FindAuctionSellerAsync(ushort characterId,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PrepareAuctionAsync(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAuctionPlan plan,ILocalAuctionPolicy policy,CancellationToken token);
    ValueTask<IPreparedLocalAuctionExpiryWrite> PrepareAuctionExpiryAsync(LocalSocialParticipant owner,ushort characterId,
        long listingId,ILocalAuctionPolicy policy,long now,CancellationToken token);
}
public interface IPreparedLocalAuctionExpiryWrite : IDisposable
{
    LocalSocialParticipant Proposed {get;}
    void Commit();
}

public static partial class LocalAuctionRules
{
    // Explicit local fixed-price policy, pending 100 client gameplay acceptance.
    public const long ListingFeeGold=10000;
    public const long LifetimeSeconds=24*3600;
    public const int MaxActiveListings=100;
    public const int ExpiryBatchSize=32;
    public static ushort SellerCharacter(long listingId)=>listingId>0?checked((ushort)(listingId>>32)):(ushort)0;
    public static void Validate(LocalAuctionState state,ushort? characterId=null)
    {
        if(state is null||state.NextId==0||state.Listings.IsDefault||state.Listings.Any(l=>l is null)||state.Listings.Select(l=>l.Id).Distinct().Count()!=state.Listings.Length
            ||state.Listings.Count(l=>l.Status==LocalAuctionStatus.Active)>MaxActiveListings)
            throw new InvalidDataException("Auction ledger identity or capacity is invalid");
        LocalAuctionMarketRules.Validate(state.Market,characterId);
        foreach(var l in state.Listings)
        {
            if(l is null||l.Id<=0||l.Id>>48!=0||SellerCharacter(l.Id)==0||characterId is {} id&&SellerCharacter(l.Id)!=id
                ||(uint)l.Id==0||(uint)l.Id>=state.NextId||l.Subtype>1||l.ItemId==0||l.ItemId>int.MaxValue||l.Quantity==0
                ||l.Quantity>int.MaxValue||l.UnitPrice<=0||l.UnitPrice>int.MaxValue/l.Quantity||l.CreatedAt<=0
                ||l.ExpiresAt<=l.CreatedAt||l.ExpiresAt-l.CreatedAt>LifetimeSeconds||l.Revision<0||!Enum.IsDefined(l.Status))
                throw new InvalidDataException("Auction persisted listing is invalid");
            if(l.Subtype==0)
            {
                if(l.GoldAmount!=0||l.Item is not {} item||item.Template.TemplateId!=l.ItemId||item.Count!=l.Quantity
                    ||!LocalItemRules.ValidTemplate(item.Template))
                    throw new InvalidDataException("Auction escrow is not a complete transferable ordinary instance");
                if(LocalWeiyangAssetRules.IsWeiyang(item.Template))
                {
                    if(item.Count!=1||item.Attributes.Locked||LocalWeiyangAssetRules.Worn(item)||!LocalWeiyangAssetRules.SupportedNew(item))
                        throw new InvalidDataException("Auction escrow is not a complete transferable Weiyang instance");
                }
                else if(item.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment or LocalItemKind.Stackable)
                    ||item.Attributes.Amalgamation is not null||item.Attributes.Selection is not null||item.Attributes.Locked||item.Attributes.Binding>1||item.Raw119.Length!=119||item.Raw119[13]!=item.Attributes.Binding||!item.Detail.IsDefaultOrEmpty
                    ||LocalFixedExpirationPolicy.EffectiveExpiry(item) is {} deadline&&(deadline<l.ExpiresAt||!LocalAuctionItemRules.EscrowDeadline(item,l.CreatedAt))
                    ||item.Template.Kind!=LocalItemKind.Stackable&&item.Count!=1)
                    throw new InvalidDataException("Auction escrow is not a complete transferable ordinary instance");
                LocalItemRules.Validate(item,new(Guid.Empty,0,SellerCharacter(l.Id),0,[]),pending:true);
            }
            else if(l.Item is not null||l.GoldAmount<=0||l.GoldAmount>int.MaxValue)
                throw new InvalidDataException("Auction gold escrow is invalid");
        }
    }
    public static void RequireUnchanged(LocalGameplayProfile before,LocalGameplayProfile next)
    {
        Validate(before.Auction);
        if(ReferenceEquals(before.Auction,next.Auction))return;
        Validate(next.Auction);
        if(!SameState(before.Auction,next.Auction))throw new InvalidDataException("Auction changes require their sealed transaction proof");
    }
    public static bool SameState(LocalAuctionState first,LocalAuctionState second)
        =>ReferenceEquals(first,second)||JsonSerializer.Serialize(first)==JsonSerializer.Serialize(second);
    public static LocalAuctionPlan List(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAuctionListRequest request,
        ILocalAuctionPolicy policy,long now,LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);var character=account.Selected!;Validate(character.Gameplay.Auction,character.Id);
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene))throw new InvalidDataException("Auction listing requires the selected town owner");
        var state=character.Gameplay.Auction;
        if(now<=0||now>uint.MaxValue-LifetimeSeconds||request.Subtype>1||request.ItemId==0||request.ItemId>int.MaxValue
            ||request.Quantity==0||request.Quantity>int.MaxValue||state.NextId==uint.MaxValue)
            throw new InvalidDataException("Auction listing request is invalid");
        if(request.UnitPrice<=0||request.UnitPrice>int.MaxValue/request.Quantity)
            throw new InvalidDataException("Auction listing price is invalid");
        if(state.Listings.Count(l=>l.Status==LocalAuctionStatus.Active)>=MaxActiveListings)
            throw new InvalidDataException("Auction active listing limit reached");
        long id=((long)character.Id<<32)|state.NextId;LocalItemAsset? escrow=null;long gold=0;var assets=before;
        if(request.Subtype==1)
        {
            long unit=policy.GoldAmount(request.ItemId);
            if(unit<=0||unit>int.MaxValue/request.Quantity||request.SourceList!=0||request.SourceSlot!=0)
                throw new InvalidDataException("Auction gold selection is invalid");
            if(assets.Gold<unit*request.Quantity)throw new InvalidDataException("Auction seller gold is insufficient");
            gold=unit*request.Quantity;assets=assets with {Gold=assets.Gold-gold,LastMove=null};
        }
        else
        {
            if(request.SourceList is not (0 or LocalWeiyangAssetRules.OddInventory or LocalWeiyangAssetRules.CompassInventory)
                ||policy.GoldAmount(request.ItemId)!=0)throw new InvalidDataException("Auction listing source is invalid");
            if(assets.Gold<ListingFeeGold)throw new InvalidDataException("Auction seller gold is insufficient");
            var rows=LocalItemRules.All(before).ToList();var source=rows.SingleOrDefault(r=>r.Location==request.SourceList&&r.Slot==request.SourceSlot);
            if(source is null||source.Template.TemplateId!=request.ItemId)
                throw new InvalidDataException("Auction source no longer matches the complete held instance");
            if(source.Location==0&&!LocalItemQuickSlots.OpenInventory(source,before))
                throw new InvalidDataException("Auction listing source is invalid");
            if(source.Count<request.Quantity)throw new InvalidDataException("Auction listing quantity exceeds the held stack");
            var preparedEscrow=LocalAuctionItemRules.PrepareEscrow(source,policy,now);LocalItemRules.Validate(source,before);
            if(source.Template.Kind!=LocalItemKind.Stackable&&request.Quantity!=1)throw new InvalidDataException("Auction equipment quantity is invalid");
            escrow=preparedEscrow with {Count=request.Quantity,InstanceId=request.Quantity==source.Count?source.InstanceId:Guid.Empty};
            rows.Remove(source);if(request.Quantity<source.Count)rows.Add(source with {Count=source.Count-request.Quantity});
            assets=LocalItemRules.WithItems(before,rows) with {Gold=before.Gold-ListingFeeGold,LastMove=null};
        }
        long expiresAt=Math.Min(now+LifetimeSeconds,(escrow is null?null:LocalFixedExpirationPolicy.EffectiveExpiry(escrow))??long.MaxValue);
        var listing=new LocalAuctionListing(id,request.Subtype,escrow,request.ItemId,request.Quantity,request.UnitPrice,gold,now,expiresAt);
        var changed=character with {Gameplay=character.Gameplay with {Auction=state with {NextId=state.NextId+1,Listings=state.Listings.Add(listing)}}};
        return new(changed,assets,request,id,false,now,townScene);
    }
    public static LocalAuctionPlan Close(LocalAccountSnapshot account,LocalAssetsSnapshot before,long listingId,bool expired,
        ILocalAuctionPolicy policy,long now,LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);
        if(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account,townScene))throw new InvalidDataException("Auction closing requires the selected town owner");
        var character=CloseCharacter(account.Selected!,listingId,expired,policy,now);
        return new(character,before,null,listingId,expired,now,townScene);
    }
    public static LocalCharacter CloseCharacter(LocalCharacter character,long listingId,bool expired,ILocalAuctionPolicy policy,long now)
    {
        Validate(character.Gameplay.Auction,character.Id);
        var listing=character.Gameplay.Auction.Listings.SingleOrDefault(l=>l.Id==listingId);
        if(now<=0||listing is null||listing.Status!=LocalAuctionStatus.Active||expired&&listing.ExpiresAt>now||!expired&&listing.ExpiresAt<=now)
            throw new InvalidDataException("Auction listing is unavailable for closing");
        if(listing.Subtype==1&&(policy.GoldAmount(listing.ItemId)<=0||policy.GoldAmount(listing.ItemId)>int.MaxValue/listing.Quantity||policy.GoldAmount(listing.ItemId)*listing.Quantity!=listing.GoldAmount))
            throw new InvalidDataException("Auction gold resource changed");
        var mailbox=Deliver(character.Id,character.Gameplay.Mailbox,$"auction:{listing.Id}:{listing.Revision}:return",
            "拍卖行退回","未成交托管资产已退回。",listing.Subtype==1?listing.GoldAmount:0,listing.Item,now);
        var closed=listing with {Status=expired?LocalAuctionStatus.Expired:LocalAuctionStatus.Cancelled,Revision=checked(listing.Revision+1)};
        return character with {Gameplay=character.Gameplay with {Mailbox=mailbox,Auction=character.Gameplay.Auction with
            {Listings=character.Gameplay.Auction.Listings.Select(l=>l.Id==listingId?closed:l).ToImmutableArray()}}};
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAuctionPlan plan,ILocalAuctionPolicy policy,long? currentTime=null)
    {
        var verified=plan.Request is {} request?List(account,before,request,policy,plan.PlannedAt,plan.TownScene)
            :Close(account,before,plan.ListingId,plan.Expired,policy,plan.PlannedAt,plan.TownScene);
        if(verified.ListingId!=plan.ListingId||!SameCharacter(verified.Character,plan.Character)||!LocalItemRules.SameAssets(verified.Assets,plan.Assets))
            throw new InvalidDataException("Auction mutation differs from its complete frozen proof");
        if(plan.Request is not null&&currentTime is {} now&&now>=verified.Character.Gameplay.Auction.Listings[^1].ExpiresAt)
            throw new InvalidDataException("Auction listing expired while waiting for its transaction");
        if(plan.Request is null&&!plan.Expired&&currentTime is {} current&&account.Selected!.Gameplay.Auction.Listings.Single(l=>l.Id==plan.ListingId).ExpiresAt<=current)
            throw new InvalidDataException("Auction cancellation expired while waiting for its transaction");
    }
    public static void RequireTradable(LocalItemAsset row,ILocalAuctionPolicy policy,long now)
        =>LocalAuctionItemRules.RequireTradable(row,policy,now);
    internal static LocalMailboxState Deliver(ushort recipient,LocalMailboxState before,string key,string title,string body,long gold,LocalItemAsset? item,long now)
    {
        if(gold<0||gold>int.MaxValue||now<=0||now>uint.MaxValue)throw new InvalidDataException("Auction mail amount or time is invalid");
        var attachments=item is null?ImmutableArray<LocalMailAttachment>.Empty:[new LocalMailAttachment(LocalMailboxRules.StableId($"mail:{recipient}:{key}:attachment:0"),item)];
        long id=LocalMailboxRules.StableId($"mail:{recipient}:{key}");
        string fingerprint=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {title,body,gold,attachments})));
        if(before.DeliveryReceipts.TryGetValue(key,out var previous))
        {
            if(previous!=new LocalMailDeliveryReceipt(fingerprint,id))throw new InvalidDataException("Auction delivery identity changed payload");
            return before;
        }
        var mail=new LocalMail(id,key,fingerprint,"拍卖行",title,body,checked((uint)gold),checked((uint)now),attachments);
        var result=before with {Mails=before.Mails.Add(mail),DeliveryReceipts=before.DeliveryReceipts.Add(key,new(fingerprint,id))};
        LocalMailboxRules.Validate(result);return result;
    }
    internal static bool SameCharacter(LocalCharacter first,LocalCharacter second)
        =>LocalAssetsRules.SameAccountFacts(new("local",Guid.Empty,0,LocalEntryPhase.Exited,[first],null),new("local",Guid.Empty,0,LocalEntryPhase.Exited,[second],null));
    public static bool SamePlannedCharacter(LocalCharacter first,LocalCharacter second)=>SameCharacter(first,second);
    public static void ValidatePrepared(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAuctionPlan plan,IPreparedLocalAssetsWrite write)
    {
        var actual=write.ProposedAccount.Selected??throw new InvalidDataException("Auction prepared owner lost its selected character");
        var character=plan.Character with {Gameplay=MaterializedProfile(plan.Character.Gameplay,actual.Gameplay)};
        if(!LocalAssetsRules.MatchesMaterialization(before,plan.Assets,write.ProposedAssets)
            ||!LocalAssetsRules.SameAccountFacts(LocalAssetsRules.ProposedGameplayAccount(account,before,character,
                plan.Assets with {AccountRevision=write.ProposedAssets.AccountRevision}),write.ProposedAccount))
            throw new InvalidDataException("Auction prepared result differs from its complete mutation");
        LocalAssetsRules.Validate(write.ProposedAssets,write.ProposedAccount);
    }
    internal static LocalGameplayProfile MaterializedProfile(LocalGameplayProfile planned,LocalGameplayProfile actual)
    {
        return planned with
        {
            Auction=planned.Auction with {Listings=planned.Auction.Listings.Select(l=>l.Item is {InstanceId:var id}&&id==Guid.Empty
                ?l with {Item=l.Item with {InstanceId=actual.Auction.Listings.Single(a=>a.Id==l.Id).Item!.InstanceId}}:l).ToImmutableArray()},
            Mailbox=planned.Mailbox with {Mails=planned.Mailbox.Mails.Select(m=>m with {Attachments=m.Attachments.Select(a=>a.Asset.InstanceId==Guid.Empty
                ?a with {Asset=a.Asset with {InstanceId=actual.Mailbox.Mails.Single(x=>x.MailId==m.MailId).Attachments.Single(x=>x.ClaimId==a.ClaimId).Asset.InstanceId}}:a).ToImmutableArray()}).ToImmutableArray()}
        };
    }
}

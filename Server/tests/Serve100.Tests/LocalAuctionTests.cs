using Serve100.Game;
using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Tests;

internal static class LocalAuctionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("110CN B91 auction unopened stack cannot pay a fee or enter partial escrow",()=>Run(()=>UnopenedListing(false)));
        yield return ("110CN B91 auction validation rejects a whole listing built with another bag capacity",()=>Run(()=>UnopenedListing(true)));
        yield return ("110CN B91 auction expanded slot can list part and retain the seller UID",()=>Run(()=>AllowedListing(153,8,3)));
        yield return ("110CN B91 auction quick slot preserves the whole UID in escrow",()=>Run(()=>AllowedListing(3,0,10)));
        yield return ("Auction escrow must participate in the original gameplay reserved-asset owner", Owner);
        yield return ("Auction full escrow split purchase mail fee and tampering preserve exact asset facts",()=>Run(Items));
        yield return ("Auction consignment settles the offline seller account once and issues a nonclaimable receipt",()=>Run(Gold));
        yield return ("Auction rejection expiry and mail capacity leave the original owner unchanged",()=>Run(Rejects));
        yield return ("Auction supports Weiyang jade (list=47) and compass (list=48) listing, purchase, and cancellation",()=>Run(WeiyangJadeAndCompass));
    }
    private static Task Owner()
    {
        Check.True(typeof(LocalGameplayProfile).GetProperty("Auction") is not null);
        return Task.CompletedTask;
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}
    internal sealed class Policy : ILocalAuctionPolicy
    {
        public LocalMailAttachmentRule Rule=LocalMailAttachmentRule.Free;
        public long GoldAmount(uint id)=>id==2681725?1000000:0;
        public long GoldCarryLimit(byte level)=>int.MaxValue;
        public long ItemWeight(uint id)=>1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>new(id,new string('A',64),Rule);
        public LocalItemTemplate? WeiyangTradeTemplate(uint id)=>id is >=400410174 and <=400410176?LocalPlayerTradeTests.WeiyangItem((int)(id-400410174)).Template:null;
    }
    private static LocalSocialParticipant Listed(LocalSocialParticipant source,LocalAuctionPlan plan)
    {
        var character=plan.Character with {Gameplay=plan.Character.Gameplay.MaterializePendingAssets(Guid.NewGuid)};
        var account=source.Account with {Selected=character,Characters=[character]};
        return new(account,plan.Assets);
    }
    private static void UnopenedListing(bool recheck)
    {
        var policy=new Policy();
        var source=LocalPlayerTradeTests.Item(10,153);
        var seller=LocalPlayerTradeTests.Participant(1,"seller",20000,source);
        var before=seller.Assets! with {BagExpansion=0};
        var request=new LocalAuctionListRequest(0,0,source.Slot,110,recheck?10u:3u,100);
        LocalAssetsRules.Validate(before,seller.Account);
        if(recheck)
        {
            var listed=LocalAuctionRules.List(seller.Account,before with {BagExpansion=8},request,policy,100);
            // Make the result capacity match as well. Rechecking must verify the actual source slot.
            var stale=listed with {Assets=listed.Assets with {BagExpansion=0}};
            Check.Throws<InvalidDataException>(()=>LocalAuctionRules.ValidatePlan(seller.Account,before,stale,policy,101));
        }
        else Check.Throws<InvalidDataException>(()=>LocalAuctionRules.List(seller.Account,before,request,policy,100));
        Check.Equal(20000L,before.Gold);
        Check.True(LocalItemRules.Same(source,before.Items.Single()));
        Check.True(seller.Account.Selected!.Gameplay.Auction.Listings.IsEmpty);
    }
    private static void AllowedListing(ushort slot,ushort expansion,uint quantity)
    {
        var source=LocalPlayerTradeTests.Item(10,slot);
        var seller=LocalPlayerTradeTests.Participant(1,"seller",20000,source);
        var before=seller.Assets! with {BagExpansion=expansion};
        var policy=new Policy();
        var listed=LocalAuctionRules.List(seller.Account,before,new(0,0,slot,110,quantity,100),policy,100);
        LocalAuctionRules.ValidatePlan(seller.Account,before,listed,policy,101);
        var escrow=listed.Character.Gameplay.Auction.Listings.Single().Item!;
        Check.Equal(10000L,listed.Assets.Gold);
        Check.Equal(quantity,escrow.Count);
        Check.Equal(quantity==source.Count?source.InstanceId:Guid.Empty,escrow.InstanceId);
        if(quantity==source.Count)Check.True(listed.Assets.Items.IsEmpty);
        else Check.True(LocalItemRules.Same(source with {Count=source.Count-quantity},listed.Assets.Items.Single()));
    }
    private static void Items()
    {
        var policy=new Policy();var seller=LocalPlayerTradeTests.Participant(1,"cloud:1",100000,LocalPlayerTradeTests.Item(10));
        var buyer=LocalPlayerTradeTests.Participant(2,"cloud:2",10000);long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var source=seller.Assets!.Items.Single();
        var listing=LocalAuctionRules.List(seller.Account,seller.Assets,new(0,0,121,110,4,101),policy,now);
        Check.Equal(90000L,listing.Assets.Gold);Check.Equal(6U,listing.Assets.Items.Single().Count);
        Check.Equal(Guid.Empty,listing.Character.Gameplay.Auction.Listings.Single().Item!.InstanceId);
        Check.Equal(4U,listing.Character.Gameplay.ReservedAssets().Single().Count);
        seller=Listed(seller,listing);var escrow=seller.Account.Selected!.Gameplay.Auction.Listings.Single().Item!;
        Check.True(escrow.InstanceId!=Guid.Empty&&escrow.InstanceId!=source.InstanceId);
        var plan=LocalAuctionRules.Purchase(buyer,seller,1,listing.ListingId,3,303,110,0,policy,now);
        Check.Equal(9697L,plan.SenderNext.Assets!.Gold);Check.Equal(288U,plan.RecipientNext.Character.Gameplay.Mailbox.Mails.Single().Gold);
        Check.Equal(1U,plan.RecipientNext.Character.Gameplay.Auction.Listings.Single().Quantity);
        Check.Equal(LocalAuctionStatus.Active,plan.RecipientNext.Character.Gameplay.Auction.Listings.Single().Status);
        Check.Equal(escrow.InstanceId,plan.RecipientNext.Character.Gameplay.ReservedAssets().Single().InstanceId);
        var received=plan.SenderNext.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset;
        Check.Equal(Guid.Empty,received.InstanceId);Check.Equal(3U,received.Count);Check.True(LocalItemRules.Bytes(source.Raw119,received.Raw119));
        plan.Proof.Validate(plan,policy);
        Check.Throws<InvalidDataException>(()=>plan.Proof.Validate(plan with {SenderNext=plan.SenderNext with {Assets=plan.SenderNext.Assets with {Gold=9999}}},policy));
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireUnchanged(seller.Account.Selected.Gameplay,plan.RecipientNext.Character.Gameplay));
        var closed=LocalAuctionRules.Close(seller.Account,seller.Assets!,listing.ListingId,false,policy,now);
        Check.Equal(escrow.InstanceId,closed.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId);
        Check.Equal(1,closed.Character.Gameplay.ReservedAssets().Length);
    }
    private static void Gold()
    {
        var policy=new Policy();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var seller=LocalPlayerTradeTests.Participant(1,"cloud:1",3000000);
        var listed=LocalAuctionRules.List(seller.Account,seller.Assets!,new(1,0,0,2681725,2,50),policy,now);
        seller=Listed(seller,listed);Check.Equal(1000000L,seller.Assets!.Gold);
        var offline=seller.Account with {OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited,Selected=null,Cera=100};
        seller=new(offline,null);
        var buyer=LocalPlayerTradeTests.Participant(2,"cloud:2",0);
        buyer=buyer with {Account=buyer.Account with {Cera=500},Assets=buyer.Assets! with {Cera=500}};
        var plan=LocalAuctionRules.Purchase(buyer,seller,1,listed.ListingId,2,100,2681725,1,policy,now);
        Check.Equal(400L,plan.SenderNext.AccountCera!.Value);Check.Equal(195L,plan.RecipientNext.AccountCera!.Value);
        Check.True(plan.RecipientNext.Assets is null);Check.Equal(0U,plan.RecipientNext.Character.Gameplay.Mailbox.Mails.Single().Gold);
        Check.True(plan.RecipientNext.Character.Gameplay.Mailbox.Mails.Single().Attachments.IsEmpty);
        Check.Equal(2000000U,plan.SenderNext.Character.Gameplay.Mailbox.Mails.Single().Gold);
        plan.Proof.Validate(plan,policy);
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.Purchase(buyer,seller,1,listed.ListingId,1,50,2681725,1,policy,now));
        Check.Throws<InvalidDataException>(()=>plan.Proof.Validate(plan with {RecipientNext=plan.RecipientNext with {AccountCera=200}},policy));
    }
    private static void Rejects()
    {
        var policy=new Policy();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var seller=LocalPlayerTradeTests.Participant(1,"cloud:1",100000,LocalPlayerTradeTests.Item(10));
        string original=JsonSerializer.Serialize(seller);
        foreach(var rule in new[]{LocalMailAttachmentRule.Sealed,LocalMailAttachmentRule.TradeLimit,LocalMailAttachmentRule.Account,LocalMailAttachmentRule.Unsupported})
        {
            policy.Rule=rule;
            Check.Throws<InvalidDataException>(()=>LocalAuctionRules.List(seller.Account,seller.Assets!,new(0,0,121,110,1,101),policy,now));
        }
        Check.Equal(original,JsonSerializer.Serialize(seller));policy.Rule=LocalMailAttachmentRule.Free;
        var list=LocalAuctionRules.List(seller.Account,seller.Assets!,new(0,0,121,110,10,101),policy,now);
        seller=Listed(seller,list);
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.Close(seller.Account,seller.Assets!,list.ListingId,true,policy,now));
        var close=LocalAuctionRules.Close(seller.Account,seller.Assets!,list.ListingId,true,policy,now+LocalAuctionRules.LifetimeSeconds);
        Check.Equal(LocalAuctionStatus.Expired,close.Character.Gameplay.Auction.Listings.Single().Status);
        Check.Equal(seller.Account.Selected!.Gameplay.Auction.Listings.Single().Item!.InstanceId,
            close.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId);
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.Validate(close.Character.Gameplay.Auction with {NextId=1}));
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.Validate(close.Character.Gameplay.Auction,2));
        // Reference-equal unchanged guard must still validate invalid persisted auction state,
        // while equal clones pass and mutated states fail.
        var invalidAuction=close.Character.Gameplay with {Auction=close.Character.Gameplay.Auction with {NextId=1}};
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.RequireUnchanged(invalidAuction,invalidAuction with {}));
        LocalAuctionRules.RequireUnchanged(close.Character.Gameplay,close.Character.Gameplay with {Progression=close.Character.Gameplay.Progression with {Experience=1}});
        Check.True(LocalAuctionRules.SameState(close.Character.Gameplay.Auction,close.Character.Gameplay.Auction));
        LocalPlayerTradeRules.RequireReceiptsUnchanged(close.Character.Gameplay,close.Character.Gameplay with {Progression=close.Character.Gameplay.Progression with {Experience=1}});
        var tradeId=Guid.NewGuid();
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireReceiptsUnchanged(close.Character.Gameplay,
            close.Character.Gameplay with {PlayerTradeReceipts=close.Character.Gameplay.PlayerTradeReceipts.Add(tradeId,new(tradeId,2,1,0,0,[],[],now))}));
        var buyer=LocalPlayerTradeTests.Participant(2,"cloud:2",10000);
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.Purchase(buyer,seller,1,list.ListingId,1,102,110,0,policy,now));
        Check.Throws<InvalidDataException>(()=>LocalAuctionRules.Purchase(buyer,seller,1,list.ListingId,1,101,110,0,policy,now+LocalAuctionRules.LifetimeSeconds));
    }
    private static void WeiyangJadeAndCompass()
    {
        var policy=new Policy();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(int kind in new[]{0,1}) // 0 = WeiyangOdd (list=47), 1 = WeiyangCompass (list=48)
        {
            var item=LocalPlayerTradeTests.WeiyangItem(kind);
            var seller=LocalPlayerTradeTests.Participant(1,"cloud:1",100000,item);
            var buyer=LocalPlayerTradeTests.Participant(2,"cloud:2",100000);

            var listing=LocalAuctionRules.List(seller.Account,seller.Assets!,new(0,item.Location,item.Slot,item.Template.TemplateId,1,50000),policy,now);
            Check.True(listing.Assets.Items.IsEmpty);
            Check.Equal(item.InstanceId,listing.Character.Gameplay.Auction.Listings.Single().Item!.InstanceId);
            var listedSeller=Listed(seller,listing);

            // Purchase path
            var purchased=LocalAuctionRules.Purchase(buyer,listedSeller,1,listing.ListingId,1,50000,item.Template.TemplateId,0,policy,now);
            var mailAsset=purchased.SenderNext.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset;
            Check.Equal(item.InstanceId,mailAsset.InstanceId);
            Check.Equal(item.Attributes.WeiyangOdd,mailAsset.Attributes.WeiyangOdd);
            Check.Equal(item.Attributes.WeiyangCompass,mailAsset.Attributes.WeiyangCompass);
            purchased.Proof.Validate(purchased,policy);

            // Cancel path
            var cancelled=LocalAuctionRules.Close(listedSeller.Account,listedSeller.Assets!,listing.ListingId,false,policy,now);
            Check.Equal(item.InstanceId,cancelled.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId);
        }
    }
}

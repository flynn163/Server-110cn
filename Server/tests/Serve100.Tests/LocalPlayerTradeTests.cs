using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalPlayerTradeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B87 trade final plan rejects an unopened sender stack",()=>Run(()=>ClosedOffer(false)));
        yield return("110CN B87 trade final plan rejects an unopened counteroffer",()=>Run(()=>ClosedOffer(true)));
        yield return("110CN B18 trade auction-only offers are refused in the quote and bilateral plan",()=>Run(AuctionOnlyOffer));
        yield return("110CN B18 trade historical fixed expiry preserves the exact delivered item and spends one trade",()=>Run(()=>SuppressedExpiry(true,false)));
        yield return("110CN B18 trade historical relative expiry honors the full suppression policy at quotation",()=>Run(()=>SuppressedExpiry(false,false)));
        yield return("110CN B18 trade final checks honor suppressed deadlines on either side and enforce active limits",()=>Run(()=>SuppressedExpiry(false,true)));
        yield return("Weiyang player trade preserves sealed jade and compass facts across dedicated inventories",()=>Run(WeiyangTransfer));
        yield return("Player trade full and split items retain frozen facts with atomic gold and zero recipient fee",()=>Run(Exchange));
        yield return("Player trade rejects bound locked stale and unsupported offers without changing either participant",()=>Run(Rejects));
        yield return("Player trade capacity counts outgoing slots and preserves independent durable receipts",()=>Run(Capacity));
        yield return("Player trade preserves frozen deadlines and spends only the delivered portion's verified trade count",()=>Run(LimitedTransfer));
        yield return("Player trade recipient can open a received limited gift without resetting the remaining count",()=>Run(UseReceivedGift));
        yield return("Player trade matches absolute relative and calendar deadlines against frozen cores",()=>Run(DeadlineShapes));
        yield return("Player trade accepts sealed equipment, merges stacks into existing slot, and permits Archer gear",()=>Run(SealedEquipmentAndStackMerge));
        yield return("Player trade supports clear/color cube shared materials in fixed slots 363..374 with merge and full transfer",()=>Run(SharedCubeMaterialsTrade));
        yield return("Player trade accepts finite-trade sealed equipment with Epic110Options and advances trade count",()=>Run(FiniteSealedEquipmentTrade));
        yield return("110CN traded cards and beads keep verified levels and exhausted trades through sibling mail",()=>Run(UpgradedSiblingMail));
    }
    private static Task Run(Action action){action();return Task.CompletedTask;}
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Actual100 Weiyang trade accepts the reported sealed jade and preserves native resource qualification",()=>Run(ActualWeiyangTrade));
        yield return("Actual100 native limited vouchers and selection box recover their exact trade policy from cold PVF",()=>Run(ActualLimitedItems));
        yield return("Actual100 player trade accepts resource-verified upgraded cards and beads without losing their levels",()=>Run(ActualUpgradedEnchants));
    }
    private static void ActualUpgradedEnchants()
    {
        uint[] ids=[10316083,10316084,10317424];
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data","Pvf","Script.pvf");
        using var resources=new PvfResourceProvider(pvf,Path.Combine(Path.GetDirectoryName(pvf)!,"Client100Profile.json"));
        var templates=new LocalPvfItemTemplates(resources);templates.Prepare(ids);
        var policy=new LocalPlayerMailPolicy(resources,templates);policy.Prepare(ids);
        var at=DateTimeOffset.UtcNow;
        foreach(uint id in ids)
        {
            var template=policy.TradeTemplate(id)!;
            byte level=id==10317424?(byte)1:(byte)2;
            Check.True(policy.Attachment(id)!.TradeEnchantLevels.Contains(level));
            var grant=LocalGiftBoxRules.Grant(template,1,at);
            var row=Item(1,template.FirstBagSlot) with {Template=template,
                Attributes=grant.Attributes with {EnchantUpgradeCount=level},Raw119=grant.Raw119.SetItem(18,level)};
            var plan=LocalPlayerTradeRules.Plan(Participant(1,"cloud:1",0,row),Participant(2,"cloud:2",0),
                new(Guid.NewGuid(),[new(3,row,1)],[],0,0,at.ToUnixTimeSeconds()),policy);
            var received=plan.RecipientNext.Assets!.Items.Single();
            Check.Equal(level,received.Attributes.EnchantUpgradeCount);
            Check.Equal(level,received.Raw119[18]);
            Check.Equal(1,received.Attributes.TradeState!.Completed);
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(received,1,policy,at.ToUnixTimeSeconds()));
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(
                row with {Raw119=row.Raw119.SetItem(18,0)},1,policy,at.ToUnixTimeSeconds()));
        }
    }

    private static void ActualLimitedItems()
    {
        uint[] ids=[490707980,490708011,490708095,490708579,490708587,490708591,10320036,10320038];
        string pvf=Environment.GetEnvironmentVariable("SERVE100_SELECTION_PVF_PATH")??Path.Combine(Program.Root,"Data","Pvf","Script.pvf");
        using var resources=new PvfResourceProvider(pvf,Path.Combine(Path.GetDirectoryName(pvf)!,"Client100Profile.json"));
        var templates=new LocalPvfItemTemplates(resources);templates.Prepare(ids);
        var policy=new LocalPlayerMailPolicy(resources,templates);policy.Prepare(ids);
        var auction=new LocalAuctionCatalog(resources,policy);auction.Prepare(ids);
        var at=DateTimeOffset.FromUnixTimeSeconds(1794705370);
        foreach(uint id in ids)
        {
            var template=policy.TradeTemplate(id)??throw new InvalidDataException($"Missing native trade template {id}");
            Check.Equal(new LocalItemTradePolicy(1,true,template.ResourceHash),template.TradePolicy);
            Check.Equal(LocalMailAttachmentRule.TradeLimit,policy.Attachment(id)!.Rule);
            Check.Equal(id is 490707980 or 490708011?1901829600L:(long?)null,template.ResourceExpiration);
            Check.Equal(id is 490708095 or 490708579 or 490708587 or 490708591?30U*86400:0U,template.RelativeLifetimeSeconds);
            var grant=LocalGiftBoxRules.Grant(template,1,at);
            var source=Item(1,template.FirstBagSlot) with {Template=template,Attributes=grant.Attributes,Raw119=grant.Raw119};
            LocalPlayerTradeRules.RequireOffer(source,1,policy,at.ToUnixTimeSeconds());
            LocalAuctionItemRules.RequireTradable(source,auction,at.ToUnixTimeSeconds());
            var sender=Participant(1,"cloud:1",25000,source);var recipient=Participant(2,"cloud:2",10000);
            var transferred=LocalPlayerTradeRules.Plan(sender,recipient,new(Guid.NewGuid(),[new(3,source,1)],[],0,0,at.ToUnixTimeSeconds()),policy);
            Check.Equal(1,transferred.RecipientNext.Assets!.Items.Single().Attributes.TradeState!.Completed);
            Check.Equal(0,source.Attributes.TradeState!.Completed);
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(transferred.RecipientNext.Assets.Items.Single(),1,policy,at.ToUnixTimeSeconds()));
            var legacy=source with {Template=source.Template with {TradePolicy=null},Attributes=source.Attributes with {TradeState=null}};
            var legacyPlan=LocalPlayerTradeRules.Plan(Participant(1,"cloud:1",25000,legacy),recipient,
                new(Guid.NewGuid(),[new(3,legacy,1)],[],0,0,at.ToUnixTimeSeconds()),policy);
            var received=legacyPlan.RecipientNext.Assets!.Items.Single();
            Check.Equal(legacy.InstanceId,received.InstanceId);
            Check.Equal(legacy.Attributes.ExpiresAt,received.Attributes.ExpiresAt);
            Check.Equal(1,received.Attributes.TradeState!.Completed);
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(received,1,policy,at.ToUnixTimeSeconds()));
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(
                legacy with {Raw119=legacy.Raw119.SetItem(89,1)},1,policy,at.ToUnixTimeSeconds()));
        }
    }
    private static void UpgradedSiblingMail()
    {
        const long now=1_770_000_000;
        foreach(bool card in new[]{true,false})
        foreach(byte level in new byte[]{1,2})
        {
            var template=Stack with {MonsterCard=card,PvfGiftItem=true,TradePolicy=new(1,true,Stack.ResourceHash),AccountAfterFirstTrade=true};
            var policy=new Policy{Rule=LocalMailAttachmentRule.TradeLimit,Prepared=template,
                AllowClient110ExtendedMail=true,TradeEnchantLevels=[0,1,2]};
            var item=Item(1) with {Template=template,Attributes=new(0,0){TradeState=new(0,1,true,template.ResourceHash),EnchantUpgradeCount=level},
                Raw119=new byte[119].ToImmutableArray().SetItem(18,level)};
            var buyer=Participant(2,"cloud:2",10000);
            var trade=LocalPlayerTradeRules.Plan(Participant(1,"cloud:1",0,item),buyer,
                new(Guid.NewGuid(),[new(3,item,1)],[],0,0,now),policy);
            var assets=trade.RecipientNext.Assets!;
            var traded=assets.Items.Single();
            Check.Equal(1,traded.Attributes.TradeState!.Completed);
            var sibling=Participant(3,"cloud:2",0).Account.Selected! with {StorageSlot=1};
            var account=buyer.Account with {Selected=trade.RecipientNext.Character,Characters=[trade.RecipientNext.Character,sibling]};
            var send=new LocalPlayerMailSendCommand(1,sibling.Name,0,[new(0,traded.Slot,template.TemplateId,1)],"card");
            var plan=LocalPlayerMailRules.Plan(account,assets,send,policy,now,Guid.NewGuid());
            LocalPlayerMailValidation.ValidatePlan(account,assets,plan);
            var escrow=plan.Recipient.Gameplay.Mailbox.Mails.Single().Attachments.Single();
            Check.True(LocalItemRules.Same(traded,escrow.Asset));
            var receiving=account with {Selected=plan.Recipient,Characters=[plan.Sender,plan.Recipient]};
            var claimed=LocalMailboxRules.ClaimIntoInventory(receiving,assets with {CharacterId=sibling.Id,Items=[]},[escrow.ClaimId]);
            var received=claimed.Assets.Items.Single();
            Check.True(LocalItemRules.Same(traded,received));
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(received,1,policy,now));
            Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.PlanToRecipient(account,assets,
                account with {Account="cloud:3"},sibling.Id,send,policy,now,Guid.NewGuid()));
            Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,
                assets with {Items=[traded with {Raw119=traded.Raw119.SetItem(18,0)}]},send,policy,now,Guid.NewGuid()));
            var unsupported=new Policy{Rule=LocalMailAttachmentRule.TradeLimit,Prepared=template,AllowClient110ExtendedMail=true};
            Check.Throws<LocalPlayerMailRejectedException>(()=>LocalPlayerMailRules.Plan(account,assets,send,unsupported,now,Guid.NewGuid()));
        }
    }

    internal sealed class Policy : ILocalPlayerMailPolicy
    {
        public LocalMailAttachmentRule Rule=LocalMailAttachmentRule.Free;
        public bool AllowClient110ExtendedMail {get;init;}
        public ImmutableArray<byte> TradeEnchantLevels {get;init;}=[];
        public bool AuctionOnly {get;set;}
        public bool Timed;
        public LocalItemTemplate? Prepared;
        public LocalItemTemplate? TradeTemplate(uint id)=>Prepared?.TemplateId==id?Prepared:null;
        public long GoldCarryLimit(byte level)=>10000000;
        public long ItemWeight(uint id)=>1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>new(id,new string('A',64),Rule,Timed)
            {TradeOnlyAuction=AuctionOnly,TradeEnchantLevels=TradeEnchantLevels};
    }
    internal static LocalItemTemplate Stack=>new(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,100,0,1,ushort.MaxValue,new string('A',64));
    internal static LocalItemAsset Item(uint count,ushort slot=121)=>new(Guid.NewGuid(),Stack,count,0,slot,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
    private static void ClosedOffer(bool reverse)
    {
        var source=Item(8,153);
        var owner=Participant(1,"cloud:1",10000,source);
        var peer=Participant(2,"cloud:2",5000);
        var policy=new Policy();
        ImmutableArray<LocalPlayerTradeOffer> offers=[new(3,source,4)];
        var proof=new LocalPlayerTradeProof(Guid.NewGuid(),reverse?[]:offers,reverse?offers:[],100,200,1770000000);
        LocalSocialTransferPlan Plan(ushort expansion)
        {
            var side=owner with {Assets=owner.Assets! with {BagExpansion=expansion}};
            return reverse?LocalPlayerTradeRules.Plan(peer,side,proof,policy):LocalPlayerTradeRules.Plan(side,peer,proof,policy);
        }
        var expanded=Plan(8);
        proof.Validate(expanded,policy);
        Check.Equal(4u,(reverse?expanded.RecipientNext:expanded.SenderNext).Assets!.Items.Single().Count);
        Check.Throws<InvalidDataException>(()=>Plan(0));
        Check.Equal(8u,owner.Assets!.Items.Single().Count);
        Check.True(owner.Account.Selected!.Gameplay.PlayerTradeReceipts.IsEmpty);
    }

    private static void AuctionOnlyOffer()
    {
        const long at=1770000000;
        var template=Stack with {TemplateId=490711283,PvfGiftItem=true,TradePolicy=new(1,true,Stack.ResourceHash),AccountAfterFirstTrade=true};
        var source=Item(2) with {Template=template,Attributes=new(0,0){TradeState=LocalItemTradeRules.NewState(template)}};
        var policy=new Policy{Prepared=template,Rule=LocalMailAttachmentRule.TradeLimit,AllowClient110ExtendedMail=true};
        var sender=Participant(1,"cloud:1",2000,source);
        var other=Participant(2,"cloud:2",3000);
        var proof=new LocalPlayerTradeProof(Guid.NewGuid(),[new(3,source,1)],[],500,0,at);
        var quote=LocalPlayerTradeRules.Plan(sender,other,proof,policy);
        policy.AuctionOnly=true;
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(source,1,policy,at));
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.Plan(sender,other,proof,policy));
        Check.Throws<InvalidDataException>(()=>proof.Validate(quote,policy));
        Check.Equal(2000L,sender.Assets!.Gold);
        Check.Equal(0,sender.Assets.Items.Single().Attributes.TradeState!.Completed);
    }

    private static void SuppressedExpiry(bool fixedDate,bool commitOnly)
    {
        bool all=LocalFixedExpirationPolicy.DisableAllItemExpirations,fixedOnly=LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableAllItemExpirations=false;
            LocalFixedExpirationPolicy.DisableFixedExpirations=false;
            const long at=1770000000,end=at+3600;
            var template=Stack with {PvfGiftItem=true,TradePolicy=new(1,true,Stack.ResourceHash),AccountAfterFirstTrade=true,
                ResourceExpiration=fixedDate?end:null,RelativeLifetimeSeconds=fixedDate?0u:3600u};
            var grant=LocalGiftBoxRules.Grant(template,2,DateTimeOffset.FromUnixTimeSeconds(at));
            var source=Item(2) with {Template=template,Attributes=grant.Attributes,Raw119=grant.Raw119};
            var offers=ImmutableArray.Create(new LocalPlayerTradeOffer(3,source,2));
            var policy=new Policy{Prepared=fixedDate?template with {ResourceExpiration=null}:template,
                Timed=!fixedDate,AllowClient110ExtendedMail=true,Rule=LocalMailAttachmentRule.TradeLimit};
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(source,2,policy,end));
            Check.Throws<LocalPlayerTradeItemExpiredException>(()=>LocalPlayerTradeProof.RequireUnexpired(offers,[],end));
            LocalFixedExpirationPolicy.DisableFixedExpirations=true;
            if(!fixedDate)
            {
                Check.Throws<LocalPlayerTradeItemExpiredException>(()=>LocalPlayerTradeProof.RequireUnexpired([],offers,end));
                LocalFixedExpirationPolicy.DisableAllItemExpirations=true;
            }
            if(commitOnly)
            {
                LocalPlayerTradeProof.RequireUnexpired(offers,[],end);
                LocalPlayerTradeProof.RequireUnexpired([],offers,end);
                LocalFixedExpirationPolicy.DisableAllItemExpirations=false;
                Check.Throws<LocalPlayerTradeItemExpiredException>(()=>LocalPlayerTradeProof.RequireUnexpired([],offers,end));
                return;
            }
            var plan=LocalPlayerTradeRules.Plan(Participant(1,"cloud:1",0,source),Participant(2,"cloud:2",0),
                new(Guid.NewGuid(),offers,[],0,0,end),policy);
            var received=plan.RecipientNext.Assets!.Items.Single();
            Check.Equal(source.InstanceId,received.InstanceId);
            Check.Equal(end,received.Attributes.ExpiresAt!.Value);
            Check.True(LocalItemRules.Bytes(source.Raw119,received.Raw119));
            Check.Equal(1,received.Attributes.TradeState!.Completed);
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(received,1,policy,end));
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(source with {Raw119=Item(2).Raw119},2,policy,end));
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(source with {Attributes=source.Attributes with {Locked=true}},2,policy,end));
            if(!fixedDate)
            {
                var mixed=template with {ResourceExpiration=end,RelativeLifetimeSeconds=60};
                policy.Prepared=mixed;
                Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(source with {Template=mixed},2,policy,at));
            }
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableAllItemExpirations=all;
            LocalFixedExpirationPolicy.DisableFixedExpirations=fixedOnly;
        }
    }

    private static void UseReceivedGift()
    {
        var at=DateTimeOffset.UtcNow;
        var box=Stack with {TemplateId=490708011,PvfGiftItem=true,ResourceExpiration=at.AddDays(5).ToUnixTimeSeconds(),
            TradePolicy=new(1,true,Stack.ResourceHash),AccountAfterFirstTrade=true};
        var grant=LocalGiftBoxRules.Grant(box,2,at);
        var source=Item(2) with {Template=box,Raw119=grant.Raw119,Attributes=grant.Attributes};
        var sender=Participant(1,"cloud:1",0,source);var recipient=Participant(2,"cloud:2",0);
        var policy=new Policy{Prepared=box,Timed=true,Rule=LocalMailAttachmentRule.TradeLimit};
        var transfer=LocalPlayerTradeRules.Plan(sender,recipient,
            new(Guid.NewGuid(),[new(3,source,2)],[],0,0,at.ToUnixTimeSeconds()),policy);
        var received=transfer.RecipientNext.Assets!;
        var gift=new LocalGiftBoxDefinition(box,-1,[new([new(Stack.TemplateId,1,Stack)],[])]);
        var opened=LocalGiftBoxRules.Plan(recipient.Account,received,received.Items.Single().Slot,[],gift,at);
        var remaining=opened.Assets.Items.Single(i=>i.Template.TemplateId==box.TemplateId);
        Check.Equal(1U,remaining.Count);Check.Equal(1,remaining.Attributes.TradeState!.Completed);
        Check.Equal(box.ResourceExpiration,remaining.Attributes.ExpiresAt);
        Check.Equal(1U,opened.Assets.Items.Single(i=>i.Template.TemplateId==Stack.TemplateId).Count);
    }
    private static void LimitedTransfer()
    {
        const long now=1770000000,end=1901829600;
        var template=Stack with {TemplateId=490707980,PvfGiftItem=true,ResourceExpiration=end,TradePolicy=new(1,true,Stack.ResourceHash),AccountAfterFirstTrade=true};
        var grant=LocalGiftBoxRules.Grant(template,5,DateTimeOffset.FromUnixTimeSeconds(now));
        var source=Item(5) with {Template=template,Attributes=grant.Attributes,Raw119=grant.Raw119};
        var sender=Participant(1,"cloud:1",0,source);var recipient=Participant(2,"cloud:2",0);
        var permission=new Policy{Prepared=template,Timed=true,Rule=LocalMailAttachmentRule.TradeLimit};
        foreach(uint count in new[]{2U,5U})
        {
            var proof=new LocalPlayerTradeProof(Guid.NewGuid(),[new(3,source,count)],[],0,0,now);
            var plan=LocalPlayerTradeRules.Plan(sender,recipient,proof,permission);
            proof.Validate(plan,permission);
            var received=plan.RecipientNext.Assets!.Items.Single();
            Check.Equal(count,received.Count);Check.Equal(count==5?source.InstanceId:Guid.Empty,received.InstanceId);
            Check.Equal(1,received.Attributes.TradeState!.Completed);Check.Equal(end,received.Attributes.ExpiresAt!.Value);
            Check.True(LocalItemRules.Bytes(source.Raw119,received.Raw119));Check.Equal(source.Template,received.Template);
            if(count==5)Check.True(plan.SenderNext.Assets!.Items.IsEmpty);
            else Check.True(LocalItemRules.Same(source with {Count=3},plan.SenderNext.Assets!.Items.Single()));
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(received with {InstanceId=Guid.NewGuid()},1,permission,now));
            var reverted=received with {Attributes=source.Attributes};
            Check.Throws<InvalidDataException>(()=>proof.Validate(plan with {RecipientNext=plan.RecipientNext with {Assets=plan.RecipientNext.Assets with {Items=[reverted]}}},permission));
        }
        var legacy=source with {Template=template with {TradePolicy=null},Attributes=source.Attributes with {TradeState=null}};
        var legacyPlan=LocalPlayerTradeRules.Plan(Participant(1,"cloud:1",0,legacy),recipient,
            new(Guid.NewGuid(),[new(3,legacy,2)],[],0,0,now),permission);
        Check.Equal(3U,legacyPlan.SenderNext.Assets!.Items.Single().Count);
        Check.True(legacyPlan.SenderNext.Assets.Items.Single().Attributes.TradeState is null);
        Check.Equal(1,legacyPlan.RecipientNext.Assets!.Items.Single().Attributes.TradeState!.Completed);
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(source,1,new Policy{Prepared=template with {TradePolicy=new(2,true,template.ResourceHash)},Rule=LocalMailAttachmentRule.TradeLimit},now));
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(source,1,new Policy{Prepared=template,Rule=LocalMailAttachmentRule.Account},now));
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(source,1,permission,end));
    }
    private static void DeadlineShapes()
    {
        var at=DateTimeOffset.FromUnixTimeSeconds(1770000000);
        foreach(var t in new[]{Stack with {ResourceExpiration=1771230000},Stack with {RelativeLifetimeSeconds=1000},
            Stack with {DailyDeletion=true},Stack with {WeeklyDeletionDay=5},Stack with {FatigueTimeMonthlyDeletion=true}})
        {
            var template=t with {PvfGiftItem=true};
            var grant=LocalGiftBoxRules.Grant(template,1,at);
            var source=Item(1) with {Template=template,Attributes=grant.Attributes,Raw119=grant.Raw119};
            var permission=new Policy{Prepared=template,Timed=true};
            LocalPlayerTradeRules.RequireOffer(source,1,permission,at.ToUnixTimeSeconds()+1);
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(source with {Raw119=Item(1).Raw119},1,permission,at.ToUnixTimeSeconds()));
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(source with {Attributes=source.Attributes with {ExpiresAt=null}},1,permission,at.ToUnixTimeSeconds()));
            long later=grant.Attributes.ExpiresAt!.Value+1;
            var raw=grant.Raw119.ToArray();System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)later));
            var changed=source with {Attributes=source.Attributes with {ExpiresAt=later},Raw119=raw.ToImmutableArray()};
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(changed,1,permission,at.ToUnixTimeSeconds()));
        }
    }
    internal static LocalSocialParticipant Participant(ushort id,string account,long gold,params LocalItemAsset[] items)
    {
        var character=new LocalCharacter(id,0,"Trader"+id,0,10,0,1,new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",100000)),38,0,400,300,0,0,new string('A',64));
        var snapshot=new LocalAccountSnapshot(account,Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        return new(snapshot,new(snapshot.OwnerGuid,1,id,1,[]){Gold=gold,Items=items.ToImmutableArray()});
    }
    private static void Exchange()
    {
        var otherStack=Stack with {TemplateId=111};
        var a=Participant(1,"cloud:1",10000,Item(10));var b=Participant(2,"cloud:2",5000,Item(7) with {Template=otherStack});
        var proof=new LocalPlayerTradeProof(Guid.NewGuid(),[new(3,a.Assets!.Items[0],4)],[new(3,b.Assets!.Items[0],7)],1000,2000,1770000000);
        var plan=LocalPlayerTradeRules.Plan(a,b,proof,new Policy());
        Check.Equal(11000L,plan.SenderNext.Assets!.Gold);Check.Equal(4000L,plan.RecipientNext.Assets!.Gold);
        Check.Equal(6U,plan.SenderNext.Assets.Items.Single(x=>x.InstanceId==a.Assets.Items[0].InstanceId).Count);
        Check.Equal(b.Assets.Items[0].InstanceId,plan.SenderNext.Assets.Items.Single(x=>x.Count==7).InstanceId);
        var split=plan.RecipientNext.Assets.Items.Single();Check.Equal(Guid.Empty,split.InstanceId);Check.Equal(4U,split.Count);
        Check.Equal(a.Assets.Items[0].Template,split.Template);Check.True(LocalItemRules.Bytes(a.Assets.Items[0].Raw119,split.Raw119));
        Check.Equal(1,plan.SenderNext.Character.Gameplay.PlayerTradeReceipts.Count);
        Check.Equal(1,plan.RecipientNext.Character.Gameplay.PlayerTradeReceipts.Count);
        proof.Validate(plan,new Policy());
        Check.Throws<InvalidDataException>(()=>proof.Validate(plan with {RecipientNext=plan.RecipientNext with {Assets=plan.RecipientNext.Assets with {Gold=999999}}},new Policy()));
        Check.Equal(10000L,a.Assets.Gold);Check.Equal(5000L,b.Assets.Gold);
        Check.Equal(0L,LocalPlayerTradeRules.ReceivedGoldFee(101));
        Check.Equal(0L,LocalPlayerTradeRules.ReceivedGoldFee(int.MaxValue));
    }
    private static void Rejects()
    {
        var a=Participant(1,"cloud:1",10000,Item(10));var b=Participant(2,"cloud:2",0);
        var proof=new LocalPlayerTradeProof(Guid.NewGuid(),[new(3,a.Assets!.Items[0],4)],[],0,0,1770000000);
        string before=JsonSerializer.Serialize(new{a,b});
        foreach(var source in new[]{a.Assets.Items[0] with {Attributes=new(0,0,Locked:true)},a.Assets.Items[0] with {Attributes=new(0,0,Binding:1)},a.Assets.Items[0] with {Count=11},a.Assets.Items[0] with {InstanceId=Guid.NewGuid()}})
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.Plan(a,b,proof with {SenderOffers=[new(3,source,4)]},new Policy()));
        foreach(var rule in new[]{LocalMailAttachmentRule.Account,LocalMailAttachmentRule.TradeLimit,LocalMailAttachmentRule.Unsupported})
            Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.Plan(a,b,proof,new Policy{Rule=rule}));
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.Plan(a,b,proof with {SenderGold=10001},new Policy()));
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.Plan(a,b,proof,new Policy{Timed=true}));
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.Plan(a with {Account=a.Account with {Phase=LocalEntryPhase.TownLoading}},b,proof,new Policy()));
        var timed=a.Assets.Items[0] with {Attributes=new(0,0,ExpiresAt:1770009999)};
        var timedOwner=a with {Assets=a.Assets with {Items=[timed]}};
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.Plan(timedOwner,b,proof with {SenderOffers=[new(3,timed,1)]},new Policy()));
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.Plan(a,b,proof with {SenderOffers=[new(3,a.Assets.Items[0],1),new(4,a.Assets.Items[0],1)]},new Policy()));
        Check.Equal(before,JsonSerializer.Serialize(new{a,b}));
    }
    private static void Capacity()
    {
        var a=Participant(1,"cloud:1",0,Item(1));
        var mergeable=Enumerable.Range(121,56).Select(slot=>Item(1,(ushort)slot)).ToArray();
        var bMerge=Participant(2,"cloud:2",0,mergeable);
        var mergeProof=new LocalPlayerTradeProof(Guid.NewGuid(),[new(3,a.Assets!.Items[0],1)],[],0,0,1770000000);
        var mergePlan=LocalPlayerTradeRules.Plan(a,bMerge,mergeProof,new Policy());
        Check.Equal(56,mergePlan.RecipientNext.Assets!.Items.Length);
        Check.Equal(2U,mergePlan.RecipientNext.Assets.Items.Single(x=>x.Slot==121).Count);

        var full=Enumerable.Range(121,56).Select(slot=>Item(100,(ushort)slot)).ToArray();
        var b=Participant(2,"cloud:2",0,full);
        var proof=new LocalPlayerTradeProof(Guid.NewGuid(),[new(3,a.Assets!.Items[0],1)],[],0,0,1770000000);
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.Plan(a,b,proof,new Policy()));
        proof=proof with {RecipientOffers=[new(3,full[0],100)]};
        var plan=LocalPlayerTradeRules.Plan(a,b,proof,new Policy());
        Check.Equal(56,plan.RecipientNext.Assets!.Items.Length);
        Check.Equal(a.Assets.Items[0].InstanceId,plan.RecipientNext.Assets.Items.Single(x=>x.Slot==121).InstanceId);
    }
    private static void SealedEquipmentAndStackMerge()
    {
        var equipTemplate=new LocalItemTemplate(10040001,LocalItemKind.Equipment,9,64,14,1,35,105,ushort.MaxValue,new string('A',64)){WornSlotIsNative=true};
        var epic110=new LocalEpic110OptionState(OptionExp:0x1122334455667788UL,Option0:101,Option1:202,IsMistGear:true,ExtraFlags:0x5A);
        var sealedRaw=new byte[119];sealedRaw[13]=1;
        var sealedEquip=new LocalItemAsset(Guid.NewGuid(),equipTemplate,1,0,9,new(12345,35,Binding:1){Epic110Options=epic110},sealedRaw.ToImmutableArray(),[]);
        var policy=new Policy{Rule=LocalMailAttachmentRule.Sealed};
        var a=Participant(1,"cloud:1",0,sealedEquip);
        var b=Participant(2,"cloud:2",0);
        var plan=LocalPlayerTradeRules.Plan(a,b,new(Guid.NewGuid(),[new(3,sealedEquip,1)],[],0,0,1770000000),policy);
        var received=plan.RecipientNext.Assets!.Items.Single();
        Check.Equal(sealedEquip.InstanceId,received.InstanceId);
        Check.Equal((byte)1,received.Attributes.Binding);
        Check.Equal(epic110,received.Attributes.Epic110Options);

        var unsealed=sealedEquip with {Attributes=new(12345,35,Binding:0),Raw119=sealedRaw.ToImmutableArray().SetItem(13,0)};
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(unsealed,1,policy,1770000000));

        // 弓箭手 (Job=16) 装备穿戴校验（覆盖 ArcherPermitted）
        var archerTemplate=equipTemplate with {UsableJobs=0,ArcherPermitted=true};
        var archerChar=a.Account.Selected! with {Job=16};
        var archerAccount=a.Account with {Selected=archerChar,Characters=[archerChar]};
        var wornEquip=sealedEquip with {Template=archerTemplate,Location=3,Slot=14,Attributes=new(12345,35,Binding:0),Raw119=sealedRaw.ToImmutableArray().SetItem(13,0)};
        var archerAssets=new LocalAssetsSnapshot(archerAccount.OwnerGuid,1,archerChar.Id,1,[]){Items=[wornEquip]};
        LocalAssetsRules.Validate(archerAssets,archerAccount);
    }

    private static void SharedCubeMaterialsTrade()
    {
        var cubeTemplate=new LocalItemTemplate(3037,LocalItemKind.Stackable,121,176,ushort.MaxValue,100000,0,1,ushort.MaxValue,new string('A',64));
        var aCube=new LocalItemAsset(Guid.NewGuid(),cubeTemplate,1000,0,367,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        var policy=new Policy{Rule=LocalMailAttachmentRule.Free};

        // 1. 全量转出到对方空固定槽 367（保留原 InstanceId，绝不落入普通材料格 121..176，且 SharedInventoryChanged=true）
        var fullPlan=LocalPlayerTradeRules.Plan(Participant(1,"cloud:1",0,aCube),Participant(2,"cloud:2",0),
            new(Guid.NewGuid(),[new(3,aCube,1000)],[],0,0,1770000000),policy);
        Check.True(fullPlan.SenderNext.Assets!.Items.IsEmpty);
        var fullReceived=fullPlan.RecipientNext.Assets!.Items.Single();
        Check.Equal((byte)0,fullReceived.Location);
        Check.Equal((ushort)367,fullReceived.Slot);
        Check.Equal(1000u,fullReceived.Count);
        Check.Equal(aCube.InstanceId,fullReceived.InstanceId);
        Check.True(LocalPlayerTradeRules.SharedInventoryChanged(fullPlan.Sender.Assets!,fullPlan.SenderNext.Assets));
        Check.True(LocalPlayerTradeRules.SharedInventoryChanged(fullPlan.Recipient.Assets!,fullPlan.RecipientNext.Assets));

        // 2. 部分拆分转出到对方空固定槽 367（分配新 UID，发件人保留剩余 600）
        var splitPlan=LocalPlayerTradeRules.Plan(Participant(1,"cloud:1",0,aCube),Participant(2,"cloud:2",0),
            new(Guid.NewGuid(),[new(3,aCube,400)],[],0,0,1770000000),policy);
        Check.Equal(600u,splitPlan.SenderNext.Assets!.Items.Single().Count);
        Check.Equal((ushort)367,splitPlan.SenderNext.Assets.Items.Single().Slot);
        var splitReceived=splitPlan.RecipientNext.Assets!.Items.Single();
        Check.Equal((ushort)367,splitReceived.Slot);
        Check.Equal(400u,splitReceived.Count);
        Check.Equal(Guid.Empty,splitReceived.InstanceId);

        // 3. 接收方已有固定槽 367 小晶块 -> 精确合并进已有 UID，超 StackLimit 时拒绝
        var bCube=new LocalItemAsset(Guid.NewGuid(),cubeTemplate,250,0,367,new(0,0),ImmutableArray.CreateRange(new byte[119]),[]);
        var mergePlan=LocalPlayerTradeRules.Plan(Participant(1,"cloud:1",0,aCube),Participant(2,"cloud:2",0,bCube),
            new(Guid.NewGuid(),[new(3,aCube,400)],[],0,0,1770000000),policy);
        var merged=mergePlan.RecipientNext.Assets!.Items.Single();
        Check.Equal(bCube.InstanceId,merged.InstanceId);
        Check.Equal((ushort)367,merged.Slot);
        Check.Equal(650u,merged.Count);
        var fullReceiver=bCube with {Count=99900};
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.Plan(Participant(1,"cloud:1",0,aCube),Participant(2,"cloud:2",0,fullReceiver),
            new(Guid.NewGuid(),[new(3,aCube,200)],[],0,0,1770000000),policy));

        // 4. 伪造放在普通材料槽 121 的小晶块必须拒绝
        var bogusSlotCube=aCube with {Slot=121};
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(bogusSlotCube,10,policy,1770000000));
    }

    private static void FiniteSealedEquipmentTrade()
    {
        var hash=new string('A',64);
        var tradePolicy=new LocalItemTradePolicy(1,true,hash);
        var equipTemplate=new LocalItemTemplate(10040002,LocalItemKind.Equipment,9,64,14,1,35,105,ushort.MaxValue,hash)
        {
            WornSlotIsNative=true,PvfGiftItem=true,InitialSealed=true,AccountAfterFirstTrade=true,TradePolicy=tradePolicy
        };
        var epic110=new LocalEpic110OptionState(OptionExp:0x0102030405060708UL,Option0:501,Option1:502,IsMistGear:false,ExtraFlags:1);
        var sealedRaw=new byte[119];sealedRaw[13]=1;
        var sealedEquip=new LocalItemAsset(Guid.NewGuid(),equipTemplate,1,0,9,
            new(12345,35,Binding:1){TradeState=LocalItemTradeRules.NewState(equipTemplate),Epic110Options=epic110},
            sealedRaw.ToImmutableArray(),[]);
        var policy=new Policy{Rule=LocalMailAttachmentRule.TradeLimit,Prepared=equipTemplate};
        var plan=LocalPlayerTradeRules.Plan(Participant(1,"cloud:1",0,sealedEquip),Participant(2,"cloud:2",0),
            new(Guid.NewGuid(),[new(3,sealedEquip,1)],[],0,0,1770000000),policy);
        var received=plan.RecipientNext.Assets!.Items.Single();
        Check.Equal(1,received.Attributes.TradeState!.Completed);
        Check.Equal(epic110,received.Attributes.Epic110Options);
        Check.Throws<InvalidDataException>(()=>LocalPlayerTradeRules.RequireOffer(received,1,policy,1770000000));
    }
}

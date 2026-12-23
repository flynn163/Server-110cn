using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalForgeTicket2021Tests
{
    private const uint Ticket=490700008;
    private const string Hash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static readonly EquipmentCraftTests.Templates Templates=new();
    internal static LocalItemTemplate TicketTemplate()=>new(Ticket,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash)
        {ResourceExpiration=2000000000,PvfGiftItem=true};
    internal static EquipmentCraftTests.Catalog Catalog()=>new(){Tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty
        .Add(Ticket,new(Ticket,LocalEquipmentTicketKind.Forge,8,[],Hash))};
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B68 craft received forge ticket keeps the remaining stack account bound",()=>ForgeTrade(true));
        yield return("110CN B68 craft unused forge ticket keeps its trade and rejects damaged sources",()=>ForgeTrade(false));
        var pvf=Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        var profile=Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if(File.Exists(pvf)&&File.Exists(profile))
            yield return("110CN B68 craft actual PVF seven traded +8 forge tickets work on weapon 101040585",()=>ForgeTradeResources(pvf,profile));
        yield return("Forge probability tickets cover fixed native levels and probability boundaries without losing attributes",ProbabilityTickets);
        yield return("Forge8 native430 ticket mode1 jumps to fixed8 without relaxing ordinary +1 ACK",Packets);
        yield return("Forge8 ticket consumes one full source preserves other attributes and rejects wrong mode kind target lock expiry and already8",Rules);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual2021 Spring and May reward graph forge8 sources resolve their native ticket use effect",Actual);}
    private static Task Packets()
    {
        var body=Convert.FromHexString("000900B91B000041000000000001");
        var dto=LocalEquipmentCraftPackets.ReadForge(body);Check.Equal((byte)1,dto.Mode);Check.Equal((short)65,dto.MaterialSlot);Check.Equal((ushort)9,dto.Slot);
        Check.Bytes(Convert.FromHexString("01410001000000000008000900"),LocalEquipmentCraftPackets.ForgedTicket(0,9,65,1,0,8));
        Check.Bytes(Convert.FromHexString("01410001000000000005000900"),LocalEquipmentCraftPackets.ForgedTicket(0,9,65,1,0,5));
        Check.Bytes(Convert.FromHexString("01410001000000020102000900"),LocalEquipmentCraftPackets.ForgedTicket(0,9,65,1,2,2,false));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ForgedTicket(0,9,65,1,2,3,false));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.Forged(0,9,65,1,0,true,8));
        Check.Throws<ProtocolException>(()=>LocalEquipmentCraftPackets.ForgedTicket(0,9,65,1,8,8));
        Check.Bytes(Convert.FromHexString("01410001000000000001000900"),LocalEquipmentCraftPackets.Forged(0,9,65,1,0,true,1));
        return Task.CompletedTask;
    }
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalEquipmentCraftCommand Request) Seed(
        LocalItemTemplate? ticket=null,LocalItemTemplate? weapon=null)
    {
        ticket??=TicketTemplate();
        weapon??=Templates.Get(EquipmentCraftTests.Weapon)!;
        var(a,b,_)=LocalDamageFontTests.Seed();b=b with {Items=[]};
        b=LocalAssetsRules.PlanGrant(a,b,LocalGiftBoxRules.Grant(ticket,2,DateTimeOffset.UtcNow),new LocalAssetGrant(weapon,1,new(123456,weapon.MaximumDurability)));
        b=LocalItemRules.WithItems(b,LocalItemRules.All(b).Select(x=>x with {InstanceId=Guid.NewGuid()}));
        var target=LocalItemRules.All(b).Single(x=>x.Template.Kind==LocalItemKind.Weapon);
        target=LocalEquipmentCraftRules.WithAttributes(target,target.Attributes with {Reinforcement=12,AmplificationType=1,AmplificationValue=42,Enchantment=777,EnchantUpgradeCount=2});
        b=LocalItemRules.WithItems(b,LocalItemRules.All(b).Select(x=>x.InstanceId==target.InstanceId?target:x));
        return(a,b,new(1,LocalEquipmentCraftMethod.Forge,0,target.Slot,target.Template.TemplateId,(short)LocalItemRules.All(b).Single(x=>x.Template.TemplateId==ticket.TemplateId).Slot,Mode:1));
    }
    private static Task ForgeTrade(bool received)
    {
        var ticket=TicketTemplate() with {AccountAfterFirstTrade=true,TradePolicy=new(1,true,Hash)};
        VerifyForgeTrade(ticket,Templates.Get(EquipmentCraftTests.Weapon)!,Catalog(),Templates,received);
        return Task.CompletedTask;
    }
    private static void VerifyForgeTrade(LocalItemTemplate ticket,LocalItemTemplate weapon,ILocalEquipmentCraftCatalog catalog,
        ILocalItemTemplates items,bool received)
    {
        var(account,assets,request)=Seed(ticket,weapon);
        var fresh=assets.Items.Single(x=>x.Template.TemplateId==ticket.TemplateId);
        var source=received?LocalItemTradeRules.AdvanceTransfer(fresh):fresh;
        var state=source.Attributes.TradeState!;
        Check.Equal(received?1:0,state.Completed);
        LocalAssetsSnapshot Replace(LocalAssetsSnapshot snapshot,LocalItemAsset row)
            =>LocalItemRules.WithItems(snapshot,LocalItemRules.All(snapshot).Select(x=>x.InstanceId==row.InstanceId?row:x));
        var before=Replace(assets,source);
        var original=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==weapon.TemplateId);
        var plan=LocalEquipmentCraftRules.Plan(account,before,request,catalog,items,99999);
        Check.True(plan.Result is {Succeeded:true,NewLevel:8,MaterialRemaining:1});
        Check.Equal(ticket.TemplateId,plan.Result.MaterialId);
        Check.Equal(before.Gold,plan.Assets.Gold);
        var remaining=plan.Assets.Items.Single(x=>x.InstanceId==source.InstanceId);
        Check.True(LocalItemRules.Same(source with {Count=1},remaining));
        var changed=LocalItemRules.All(plan.Assets).Single(x=>x.InstanceId==original.InstanceId);
        Check.True(LocalItemRules.Same(original with {Attributes=original.Attributes with {Forge=8},Raw119=original.Raw119.SetItem(0x57,8)},changed));
        LocalEquipmentCraftRules.ValidateTransition(account,before,account.Selected!,plan.Assets,catalog,items);
        if(received)
        {
            Check.Throws<InvalidDataException>(()=>LocalItemTradeRules.AdvanceTransfer(remaining));
            var reset=Replace(plan.Assets,fresh with {Count=1});
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(account,before,account.Selected!,reset,catalog,items));
            return;
        }
        Check.Equal(1,LocalItemTradeRules.AdvanceTransfer(remaining).Attributes.TradeState!.Completed);
        foreach(var invalid in new[]{
            source with {Attributes=source.Attributes with {TradeState=state with {Completed=2}}},
            source with {Attributes=source.Attributes with {TradeState=state with {Completed=1,ResourceHash=new string('B',64)}}},
            source with {Attributes=source.Attributes with {Locked=true}},
            source with {Raw119=source.Raw119.SetItem(41,1)}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(account,Replace(before,invalid),request,catalog,items,0));
    }
    private static Task ForgeTradeResources(string pvf,string profile)
    {
        using var provider=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var items=new LocalPvfItemTemplates(provider);
        var catalog=new LocalEquipmentCraftCatalog(provider);
        items.Prepare([101040585]);
        var weapon=items.Get(101040585)??throw new InvalidDataException("Missing forgeable weapon");
        bool prior=LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=true;
            foreach(uint id in new uint[]{490707978,490708644,490710527,490710889,490712271,490712726,490714242})
            {
                var ticket=items.Get(id)??throw new InvalidDataException($"Missing forge ticket {id}");
                Check.True(ticket.TradePolicy is {Limit:1,AccountAfterTrade:true});
                Check.True(catalog.FindEquipmentTicket(id) is {Kind:LocalEquipmentTicketKind.Forge,Level:8,ChancePercent:100});
                VerifyForgeTrade(ticket,weapon,catalog,items,true);
            }
        }
        finally{LocalFixedExpirationPolicy.DisableFixedExpirations=prior;}
        return Task.CompletedTask;
    }
    private static Task ProbabilityTickets()
    {
        var(a,b,request)=Seed();
        foreach(byte level in new byte[]{3,5,6,7,8})
        foreach(int chance in new[]{10,30,50,70,90,100})
        {
            string definition=$"[usable job]\n`[all]`\n[minimum level]\n1\n[attach type]\n`[free]`\n[stackable type]\n`[etc]` 1\n[stack limit]\n1000\n[equipment separate reinforcement ticket]\n{level} {chance} `fixed` -1\n";
            var acquired=LocalPvfGiftItemTemplates.Parse(Ticket,false,definition,Hash);
            Check.Equal(LocalItemKind.Stackable,acquired.Kind);
            var catalog=new EquipmentCraftTests.Catalog{Tickets=ImmutableDictionary<uint,LocalEquipmentTicketDefinition>.Empty
                .Add(Ticket,new(Ticket,LocalEquipmentTicketKind.Forge,level,[],Hash){ChancePercent=chance})};
            foreach(int draw in new[]{chance*1000-1,Math.Min(chance*1000,99999)})
            {
                bool success=draw<chance*1000;
                var plan=LocalEquipmentCraftRules.Plan(a,b,request,catalog,Templates,draw);
                var target=LocalItemRules.All(plan.Assets).Single(x=>x.Template.Kind==LocalItemKind.Weapon);
                Check.Equal(success,plan.Result.Succeeded);Check.Equal(success?level:(byte)0,target.Attributes.Forge);
                Check.Equal((byte)12,target.Attributes.Reinforcement);Check.Equal((ushort)42,target.Attributes.AmplificationValue);
                Check.Equal(1u,LocalItemRules.All(plan.Assets).Single(x=>x.Template.TemplateId==Ticket).Count);Check.Equal(b.Gold,plan.Assets.Gold);
                LocalEquipmentCraftRules.ValidateTransition(a,b,a.Selected!,plan.Assets,catalog,Templates);
            }
        }
        return Task.CompletedTask;
    }
    private static Task Rules()
    {
        var(a,b,r)=Seed();var c=Catalog();var original=LocalItemRules.All(b).Single(x=>x.Template.Kind==LocalItemKind.Weapon);
        var plan=LocalEquipmentCraftRules.Plan(a,b,r,c,Templates,99999);var changed=LocalItemRules.All(plan.Assets).Single(x=>x.Template.Kind==LocalItemKind.Weapon);
        Check.True(plan.Result.Succeeded);Check.Equal((byte)8,changed.Attributes.Forge);Check.Equal((byte)8,changed.Raw119[0x57]);
        Check.True(LocalItemRules.Same(original,changed with {Attributes=changed.Attributes with {Forge=original.Attributes.Forge},Raw119=changed.Raw119.SetItem(0x57,original.Raw119[0x57])}));
        Check.Equal(1u,LocalItemRules.All(plan.Assets).Single(x=>x.Template.TemplateId==Ticket).Count);Check.Equal(b.Gold,plan.Assets.Gold);Check.Equal(0,c.QuoteCalls);
        LocalEquipmentCraftRules.ValidateTransition(a,b,a.Selected!,plan.Assets,c,Templates);
        foreach(var bad in new[]{r with {Mode=0},r with {Mode=2},r with {Method=LocalEquipmentCraftMethod.Reinforce},r with {Method=LocalEquipmentCraftMethod.Ticket}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(a,b,bad,c,Templates,0));
        foreach(var row in new[]{original with {Attributes=original.Attributes with {Locked=true}},LocalEquipmentCraftRules.WithAttributes(original,original.Attributes with {Forge=8})})
        {var invalid=LocalItemRules.WithItems(b,LocalItemRules.All(b).Select(x=>x.InstanceId==original.InstanceId?row:x));Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(a,invalid,r,c,Templates,0));}
        var ticket=LocalItemRules.All(b).Single(x=>x.Template.TemplateId==Ticket);
        foreach(var row in new[]{ticket with {Attributes=ticket.Attributes with {Locked=true}},ticket with {Attributes=ticket.Attributes with {ExpiresAt=1}},ticket with {Template=ticket.Template with {ResourceHash=new string('B',64)}}})
        {var invalid=LocalItemRules.WithItems(b,LocalItemRules.All(b).Select(x=>x.InstanceId==ticket.InstanceId?row:x));Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(a,invalid,r,c,Templates,0));}
        Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(a,b,a.Selected!,plan.Assets with {Gold=plan.Assets.Gold+1},c,Templates));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare([490708020,490708021,490708666,490708660,490708661,490708662,490708663,490708664,490708665]);
        var index=provider.ReadCommerceIndex("stackable").Entries;
        var sources=gifts.Templates.Values.Where(x=>index.TryGetValue(x.TemplateId,out var path)&&provider.ReadCommerceText(path).Contains("[equipment separate reinforcement ticket]",StringComparison.Ordinal)).ToArray();
        Check.True(sources.Length>0,"Actual festival graph contains no forge8 source");
        var catalog=new LocalEquipmentCraftCatalog(provider);catalog.Prepare(sources.Select(x=>x.TemplateId).Append(101040585u));
        Check.True(catalog.FindEquipment(101040585)!.CanForge);
        var items=new LocalPvfItemTemplates(provider);items.Prepare([101040585]);
        var weapon=items.Get(101040585)??throw new InvalidDataException("Actual forge weapon acquisition is unavailable");
        foreach(var source in sources)
        {
            var effect=catalog.FindEquipmentTicket(source.TemplateId);Check.True(effect is not null,$"Forge source {source.TemplateId} has no usable effect");
            Check.Equal(LocalEquipmentTicketKind.Forge,effect!.Kind);Check.Equal((byte)8,effect.Level);Check.Equal(100,effect.ChancePercent);Check.Equal(source.ResourceHash,effect.ResourceHash);
            var(a,b,_)=LocalDamageFontTests.Seed();b=b with {Items=[]};
            b=LocalAssetsRules.PlanGrant(a,b,LocalGiftBoxRules.Grant(source,2,DateTimeOffset.UtcNow),new LocalAssetGrant(weapon,1,new(123456,weapon.MaximumDurability)));
            b=LocalItemRules.WithItems(b,LocalItemRules.All(b).Select(x=>x with {InstanceId=Guid.NewGuid()}));
            var ticket=LocalItemRules.All(b).Single(x=>x.Template.TemplateId==source.TemplateId);var target=LocalItemRules.All(b).Single(x=>x.Template.TemplateId==weapon.TemplateId);
            var command=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Forge,0,target.Slot,weapon.TemplateId,(short)ticket.Slot,Mode:1);
            var plan=LocalEquipmentCraftRules.Plan(a,b,command,catalog,items,99999);
            LocalEquipmentCraftRules.ValidateTransition(a,b,a.Selected!,plan.Assets,catalog,items);
            Check.Equal((byte)8,LocalItemRules.All(plan.Assets).Single(x=>x.InstanceId==target.InstanceId).Attributes.Forge);
            Check.Equal(1u,LocalItemRules.All(plan.Assets).Single(x=>x.InstanceId==ticket.InstanceId).Count);
        }
        return Task.CompletedTask;
    }
}

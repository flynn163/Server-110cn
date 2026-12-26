using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private const uint GiftBoxId=700001,GiftStackId=700002,GiftMaterialId=700003;
    private const long GiftExpiry=1919368800;
    private static readonly DateTimeOffset GiftNow=DateTimeOffset.FromUnixTimeSeconds(1800000000);

    private static IEnumerable<(string,Func<Task>)> GiftBoxCases()
    {
        yield return("Gift batch captured native8 request preserves nine requested opens",GiftBatchWire);
        yield return("Gift batch independent per-open pools debit all materials and reserve full capacity before drawing",GiftBatchRules);
        yield return("Gift box fixed selected and complete-category rules use resource quantities and mandatory choices",GiftBoxChoices);
        yield return("Gift box source lock expiry level job full bag and consumed-slot capacity guards",GiftBoxGuards);
        yield return("Gift box PVF plain-item expiry is part of the complete119 core",GiftBoxCore);
        yield return("Gift box synthetic PVF keeps required and unknown rewards and rejects malformed source categories",GiftBoxResources);
        yield return("Raid refund jar validates the traded product and opens for its new owner",RaidRefundJar);
        yield return("Gift-only nested pet eggs prepare hatching before ownership without admitting unsupported outputs",GiftOnlyHatchPreparation);
        yield return("Gift-only avatar rewards prepare dye targets before ownership without scanning unrelated equipment",GiftOnlyDyePreparation);
        yield return("Gift owner prepares a single post-startup row on demand then reuses it",GiftOnlyOnDemandPreparation);
        yield return("Gift item PVF preserves ordinary templates and rejects malformed absolute expiration",GiftItemResources);
        yield return("Gift box independent native160 request and ordinary result vectors",GiftBoxWire);
        yield return("Gift special complete eight-piece clone aura weapon choices and pet artifact details",GiftSpecialModels);
        yield return("Gift aura omitted cash models retain base sockets lifetime and reject malformed or non-aura fallback",GiftAuraModels);
        yield return("Gift aura timed row days bounded expiry and identical attachment declarations remain exact",TimedAuraModels);
        yield return("Gift special resource mixed sockets absolute and resolved relative core153 lifetimes",GiftSpecialResources);
        yield return("Gift upgrade PVF weighted ranks complete cores and invalid metadata refuse",GiftUpgradeRules);
        yield return("Gift epic exchange selection flag materials and invalid metadata",GiftEpicExchangeRules);
        yield return("Gift legacy stackable source qualification compatibility remains narrow",LegacyGiftSourceRules);
        foreach(var test in RandomGiftBoxCases())yield return test;
        foreach(var test in GiftBoxUsageCases())yield return test;
        foreach(var test in GiftLifetimeCases())yield return test;
    }

    private static LocalItemTemplate GiftTemplate(uint id)=>id switch
    {
        GiftBoxId=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,Hash){PvfGiftItem=true},
        GiftStackId=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,5,0,1,ushort.MaxValue,Hash){PvfGiftItem=true,ResourceExpiration=GiftExpiry},
        GiftMaterialId=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true},
        _=>new Items().Get(id)??throw new InvalidDataException("Unknown synthetic gift template")
    };
    private static LocalItemAsset GiftRow(LocalItemTemplate template,ushort slot,uint count=1)
    {
        var raw=new byte[119];
        if(template.ResourceExpiration is {} expiry)BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)expiry));
        return new(Guid.NewGuid(),template,count,0,slot,new(0,template.MaximumDurability,ExpiresAt:template.ResourceExpiration),raw.ToImmutableArray(),[]);
    }
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) GiftState(LocalItemTemplate? sourceTemplate=null)
    {
        var character=new LocalCharacter(1,0,"GIFT",0,20,0,0,new Characters().Get(0)!.Stats,38,0,0,0,0,0,Hash);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,50);
        return(account,new(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[])
            {Items=[GiftRow(sourceTemplate??GiftTemplate(GiftBoxId),65)],Gold=500,Cera=50});
    }
    private static LocalGiftBoxDefinition GiftDefinition(int count)=>new(GiftTemplate(GiftBoxId),count,
        [new([new(GiftStackId,7,GiftTemplate(GiftStackId)),new(20,1,GiftTemplate(20))],[]){Index=2,SubIndex=3}]);
    private static LocalCashPackageOpenCommand GiftCommand(ushort sequence,ushort slot,int count)=>new(sequence,slot)
    {
        RequestOpcode=count<0?(ushort)510:(ushort)160,Category=2,Subcategory=3,
        Selections=count<0?[]:[new(GiftStackId,0),new(20,0)]
    };

    private static Task GiftBoxChoices()
    {
        var (account,before)=GiftState();
        foreach(int count in new[]{-1,2,0})
        {
            var command=GiftCommand(900,65,count);
            var after=LocalGiftBoxRules.Open(account,before,65,command.Selections,GiftDefinition(count),GiftNow,2,3);
            Check.True(after.Items.All(row=>row.Template.TemplateId!=GiftBoxId));
            Check.Equal(2,after.Items.Length);Check.Equal(7L,after.Items.Sum(row=>(long)row.Count));
            Check.Equal(1,after.Weapons.Length);Check.Equal(20u,after.Weapons[0].Weapon.TemplateId);
            Check.Equal((ushort)45,after.Weapons[0].Weapon.Durability);
            Check.True(after.Weapons[0].Weapon.QualitySeed is >0 and <999999999);
            Check.Equal(before.Gold,after.Gold);Check.Equal(before.Cera,after.Cera);
            Check.Equal(1,before.Items.Length);Check.Equal(GiftBoxId,before.Items[0].Template.TemplateId);
        }
        var required=new LocalGiftBoxCategory([
            new(GiftStackId,7,GiftTemplate(GiftStackId)),new(20,1,GiftTemplate(20)),new(GiftMaterialId,9,GiftTemplate(GiftMaterialId))],[GiftStackId]){Index=2,SubIndex=3};
        var other=new LocalGiftBoxCategory([new(10,4,GiftTemplate(10))],[]){Index=2,SubIndex=4};
        var selectable=new LocalGiftBoxDefinition(GiftTemplate(GiftBoxId),2,[required,other]);
        var selected=LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(GiftMaterialId,0)],selectable,GiftNow,2,3);
        Check.Equal(7L,selected.Items.Where(row=>row.Template.TemplateId==GiftStackId).Sum(row=>(long)row.Count));
        Check.Equal(9u,selected.Items.Single(row=>row.Template.TemplateId==GiftMaterialId).Count);
        foreach(var choices in new ImmutableArray<LocalGiftBoxSelection>[]
        {
            default,[],[new(GiftStackId,0)],[new(GiftStackId,0),new(20,0),new(GiftMaterialId,0)],
            [new(GiftStackId,0),new(GiftStackId,0)],[new(20,0),new(GiftMaterialId,0)],
            [new(GiftStackId,0),new(10,0)],[new(GiftStackId,0),new(999,0)],
            [new(GiftStackId,0),new(0,0)],[new(GiftStackId,0),new(uint.MaxValue,0)],
            [new(GiftStackId,1),new(20,0)]
        })Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,choices,selectable,GiftNow,2,3));
        foreach(var (category,subcategory) in new (byte,byte)[]{(0,3),(2,0),(2,4)})
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(20,0)],selectable,GiftNow,category,subcategory));
        var complete=selectable with {SelectionCount=0};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(20,0)],complete,GiftNow,2,3));
        var all=LocalGiftBoxRules.Open(account,before,65,[new(20,0),new(GiftMaterialId,0),new(GiftStackId,0)],complete,GiftNow,2,3);
        Check.Equal(17L,LocalItemRules.All(all).Sum(row=>(long)row.Count));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0)],GiftDefinition(-1),GiftNow));
        var unavailable=selectable with {Categories=[required with {UnavailableReason="unsupported category"}]};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(20,0)],unavailable,GiftNow,2,3));
        var unsupported=GiftDefinition(-1) with {Categories=[new([new(999,1,null,"unsupported detail")],[])]};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[],unsupported,GiftNow));
        var ambiguous=selectable with {Categories=[required,required with {Rewards=required.Rewards.SetItem(0,required.Rewards[0] with {Count=8})}]};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(20,0)],ambiguous,GiftNow,2,3));
        return Task.CompletedTask;
    }

    private static void GiftGuardRefused(LocalGiftFailure cause,Action action)
    {
        try{action();}
        catch(InvalidDataException ex){Check.Equal(cause,ex.Data[nameof(LocalGiftFailure)]);return;}
        throw new InvalidOperationException("Expected a gift refusal");
    }

    private static Task GiftBoxGuards()
    {
        var (account,before)=GiftState();var source=before.Items.Single();var definition=GiftDefinition(-1);
        GiftGuardRefused(LocalGiftFailure.MissingSource,()=>LocalGiftBoxRules.Open(account,before,66,[],definition,GiftNow));
        GiftGuardRefused(LocalGiftFailure.Locked,()=>LocalGiftBoxRules.Open(account,before with {Items=[source with {Attributes=source.Attributes with {Locked=true}}]},65,[],definition,GiftNow));
        var expiring=source.Template with {ResourceExpiration=GiftExpiry};var expired=GiftRow(expiring,65);
        GiftGuardRefused(LocalGiftFailure.Expired,()=>LocalGiftBoxRules.Open(account,before with {Items=[expired]},65,[],definition with {Template=expiring},DateTimeOffset.FromUnixTimeSeconds(GiftExpiry)));
        GiftGuardRefused(LocalGiftFailure.TooEarly,()=>LocalGiftBoxRules.Open(account,before,65,[],definition with {UsableFrom=GiftNow.ToUnixTimeSeconds()+1},GiftNow));
        foreach(var (template,cause) in new[]{(source.Template with {MinimumLevel=21},LocalGiftFailure.Level),(source.Template with {UsableJobs=2},LocalGiftFailure.Job)})
            GiftGuardRefused(cause,()=>LocalGiftBoxRules.Open(account,before with {Items=[GiftRow(template,65)]},65,[],definition with {Template=template},GiftNow));
        GiftGuardRefused(LocalGiftFailure.UnavailableReward,()=>LocalGiftBoxRules.Open(account,before,65,[],definition with {Categories=[]},GiftNow));
        var filler=new Items().Get(10)!;
        var full=before with {Items=before.Items.AddRange(Enumerable.Range(3,6).Concat(Enumerable.Range(66,55)).Select(slot=>GiftRow(filler,(ushort)slot,5)))};
        var single=definition with {Categories=[new([new(GiftStackId,1,GiftTemplate(GiftStackId))],[])]};
        var fits=LocalGiftBoxRules.Open(account,full,65,[],single,GiftNow);
        Check.Equal(62,fits.Items.Length);Check.Equal(GiftStackId,fits.Items.Single(row=>row.Slot==65).Template.TemplateId);
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,full,65,[],definition,GiftNow));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,full with {Items=full.Items.SetItem(0,source with {Count=2})},65,[],single,GiftNow));
        Check.Equal(62,full.Items.Length);Check.Equal(source.InstanceId,full.Items[0].InstanceId);Check.Equal(1u,full.Items[0].Count);
        return Task.CompletedTask;
    }

    private static Task GiftBoxCore()
    {
        var template=GiftTemplate(GiftStackId);var source=GiftRow(template,65);
        Check.True(LocalItemRules.ValidTemplate(template));Check.True(LocalItemRules.OrdinaryNew(source));
        Check.Equal(GiftExpiry,source.Attributes.ExpiresAt!.Value);Check.Equal((int)GiftExpiry,BinaryPrimitives.ReadInt32LittleEndian(source.Raw119.AsSpan(56,4)));
        Check.True(!LocalItemRules.OrdinaryNew(source with {Attributes=source.Attributes with {ExpiresAt=GiftExpiry+1}}));
        Check.True(!LocalItemRules.OrdinaryNew(source with {Raw119=source.Raw119.SetItem(60,1)}));
        Check.True(!LocalItemRules.OrdinaryNew(source with {Detail=[1]}));
        Check.True(LocalItemRules.OrdinaryNew(GiftRow(GiftTemplate(GiftBoxId),65)));
        Check.True(!LocalItemRules.ValidTemplate(template with {PvfGiftItem=false}));
        Check.True(!LocalItemRules.ValidTemplate(template with {ResourceExpiration=-1}));
        Check.True(!LocalItemRules.ValidTemplate(template with {ResourceExpiration=(long)int.MaxValue+1}));
        var grant=LocalGiftBoxRules.Grant(template,7,GiftNow);
        Check.Equal(7u,grant.Count);Check.Equal(GiftExpiry,grant.Attributes.ExpiresAt!.Value);
        var expected=new byte[119];BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(56),(int)GiftExpiry);
        Check.Bytes(expected,grant.Raw119.ToArray());
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Grant(template,0,GiftNow));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Grant(template,1,DateTimeOffset.FromUnixTimeSeconds(GiftExpiry)));
        return Task.CompletedTask;
    }

    private sealed class GiftTemplates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id is GiftBoxId or GiftStackId or GiftMaterialId?GiftTemplate(id):new Items().Get(id);
    }
    private static Task GiftBoxResources()
    {
        const string source="[stackable type]\n`[booster selection]` 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[minimum level]\n1\n[stack limit]\n10\n[booster selection num]\n2\n[booster category num]\n2 1 1\n";
        const string category="[booster select category]\n0 0\n[default select]\n1 700002\n[etc]\n700002 7 999999 3 20 1\n[/etc]\n[/booster select category]\n";
        LocalGiftBoxReward Resolve(uint id,uint count,string? reason)=>new(id,count,id==999999?null:GiftTemplate(id),reason??(id==999999?"unknown synthetic detail":null));
        LocalGiftBoxDefinition Parse(string text)=>LocalPvfGiftBoxCatalog.Parse(GiftTemplate(GiftBoxId),text,Resolve);
        var definition=Parse(source+category);Check.Equal(2,definition.SelectionCount);Check.Equal(1,definition.Categories.Length);
        var group=definition.Categories.Single();Check.True(group.UnavailableReason is null);Check.Equal((byte)0,group.Index);Check.Equal((byte)0,group.SubIndex);
        Check.Equal(3,group.Rewards.Length);Check.Equal(GiftStackId,group.RequiredItems.Single());Check.Equal(7u,group.Rewards[0].Count);
        var unknown=group.Rewards.Single(reward=>reward.TemplateId==999999);Check.Equal(3u,unknown.Count);Check.True(unknown.Template is null);Check.Equal("unknown synthetic detail",unknown.UnavailableReason);
        var (account,before)=GiftState();
        var accepted=LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(20,0)],definition,GiftNow);
        Check.Equal(8L,LocalItemRules.All(accepted).Sum(row=>(long)row.Count));
        var limited=Parse(source+category+"[maximum level]\n19\n");Check.Equal((byte)19,limited.MaximumLevel);
        var shopFields="[purchase minimum level]\n105\n[use custom buy confirm msg]\n`confirm`\n";
        var shopGated=Parse(source+category+shopFields);Check.Equal(2,shopGated.SelectionCount);Check.Equal(1,shopGated.Categories.Length);
        var shopGated110=LocalPvfGiftBoxCatalog.Parse(GiftTemplate(GiftBoxId),source+category+shopFields,Resolve,null,isClient110:true);
        Check.Equal(2,shopGated110.SelectionCount);
        var openedShopGated=LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(20,0)],shopGated,GiftNow);
        Check.Equal(8L,LocalItemRules.All(openedShopGated).Sum(row=>(long)row.Count));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(20,0)],limited,GiftNow));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(999999,0)],definition,GiftNow));
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(20,0),new(999999,0)],definition,GiftNow));
        Check.Throws<InvalidDataException>(()=>Parse(source+category+"[unsupported use condition]\n1\n"));
        Check.Throws<InvalidDataException>(()=>Parse(source+category.Replace("[/booster select category]\n","")));
        Check.Throws<InvalidDataException>(()=>Parse(source+category+category));
        foreach(string malformed in new[]{category.Replace("700002 7","700002 0"),category.Replace("700002 7","700002 -1"),
            category.Replace("700002 7","700002 4294967296"),category.Replace("700002 7","700002"),
            category.Replace("[/etc]\n",""),category.Replace("1 700002","2 700002")})
        {
            var rejected=Parse(source+malformed);Check.True(rejected.Categories.Single().UnavailableReason is not null);
            Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Open(account,before,65,[new(GiftStackId,0),new(20,0)],rejected,GiftNow));
        }
        return Task.CompletedTask;
    }
    private static Task GiftItemResources()
    {
        const string ordinary="[stackable type]\n`[waste]` 0\n[attach type]\n`[account]`\n[usable job]\n`[all]`\n[minimum level]\n1\n[stack limit]\n10\n";
        var frozen=LocalPvfItemTemplates.Parse(GiftBoxId,false,ordinary,Hash);
        Check.Equal(frozen,LocalPvfGiftItemTemplates.Parse(GiftBoxId,false,ordinary,Hash));Check.True(!frozen.PvfGiftItem);
        const string equipment="[equipment type]\n`[weapon]`\n[usable job]\n`[all]`\n[minimum level]\n1\n[durability]\n45\n";
        Check.Equal(LocalPvfItemTemplates.Parse(20,true,equipment,Hash),LocalPvfGiftItemTemplates.Parse(20,true,equipment,Hash));
        string selection=ordinary.Replace("`[waste]`","`[booster selection]`");
        var intact=LocalPvfGiftItemTemplates.Parse(GiftBoxId,false,selection,Hash);
        Check.True(intact.PvfGiftItem);Check.True(intact.ResourceExpiration is null);Check.Equal((ushort)65,intact.FirstBagSlot);
        string recipe=ordinary.Replace("`[waste]` 0","`[recipe]` 1",StringComparison.Ordinal)
            .Replace("`[account]`","`[free]`",StringComparison.Ordinal)+"[input item]\n10 2\n[/input item]\n[output item]\n20 1\n[/output item]\n";
        var blueprint=LocalPvfGiftItemTemplates.Parse(GiftBoxId,false,recipe,Hash);
        Check.True(blueprint.PvfGiftItem);Check.Equal((ushort)65,blueprint.FirstBagSlot);Check.Equal((ushort)120,blueprint.LastBagSlot);
        Check.Equal(Hash,blueprint.ResourceHash);Check.Equal(LocalItemKind.Stackable,blueprint.Kind);
        var granted=LocalGiftBoxRules.Grant(blueprint,1,GiftNow);
        Check.Equal(1U,granted.Count);Check.Equal(119,granted.Raw119.Length);Check.Equal((byte)0,granted.Attributes.Binding);
        foreach(string unsupported in new[]{"`[recipe]` 0","`[recipe]` 6"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(GiftBoxId,false,recipe.Replace("`[recipe]` 1",unsupported,StringComparison.Ordinal),Hash));
        foreach(string attach in new[]{"`[trade limit]`","`[trade limit account]`"})
        {
            var noTrade=LocalPvfGiftItemTemplates.Parse(GiftBoxId,false,selection.Replace("`[account]`",attach)+"[trade limit max]\n0\n",Hash);
            Check.True(noTrade.PvfGiftItem);Check.Equal((byte)0,LocalGiftBoxRules.Grant(noTrade,1,GiftNow).Attributes.Binding);
        }
        var expiring=LocalPvfGiftItemTemplates.Parse(GiftBoxId,false,selection+"[expiration date]\n`2030-10-28 06:00:00`\n",Hash);
        Check.True(expiring.PvfGiftItem);Check.Equal(GiftExpiry,expiring.ResourceExpiration!.Value);
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Grant(expiring,1,DateTimeOffset.FromUnixTimeSeconds(GiftExpiry)));
        foreach(string invalid in new[]{"2030 10 28","`2030-02-30 06:00:00`","`2030-10-28`","`2100-10-28 06:00:00`","`1970-01-01 00:00:00`"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(GiftBoxId,false,selection+"[expiration date]\n"+invalid+"\n",Hash));
        return Task.CompletedTask;
    }
    private static Task GiftSpecialModels()
    {
        string Source(int count,string tuples)=>"[stackable type]\n`[booster selection]` 0\n[attach type]\n`[account]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[stack limit]\n10\n"
            +"[booster category num]\n1 1\n[booster selection num]\n"+count+"\n[booster select category]\n0 0\n[avatar]\n"+tuples+"\n[/avatar]\n[/booster select category]\n";
        var emptyCases=ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>.Empty;
        var clone=LocalCashAvatarCatalog.ParseAvatarBox(GiftBoxId,Source(0,string.Join(" ",Enumerable.Range(0,8).Select(i=>$"{60100+i} 1 3 0"))),Hash,BoxEquipment,emptyCases);
        Check.Equal(8,clone.Categories.Single().Products.Length);Check.Equal(0,clone.SelectionCount);
        var priced=LocalCashAvatarCatalog.ParseAvatarBox(GiftBoxId,Source(1,"60100 1 3 0")+"[need material]\n10 1\n[/need material]\n",Hash,BoxEquipment,emptyCases);
        var (pricedAccount,pricedBefore)=GiftState(priced.Source);
        var pricedNext=LocalAvatarBoxRules.Plan(pricedAccount,pricedBefore,new(949,65,0,0,[new(60100,0)]),priced,GiftNow,out var pricedAssets);
        Check.Equal(0,pricedAssets.Items.Length);Check.Equal(1,pricedNext.Gameplay.SpecialAssets.Items.Length);
        foreach(string policy in new[]{EpicExchangeFlag,"[impossible contents]\n`delete booster`\n",
            "[usable datetime]\n`2030-10-28 06:00:00`\n"})
        {
            string restricted=Source(1,"60100 1 3 0")+policy;
            Check.Throws<InvalidDataException>(()=>LocalCashAvatarCatalog.ParseAvatarBox(GiftBoxId,restricted,Hash,BoxEquipment,emptyCases));
            var generic=LocalPvfGiftBoxCatalog.Parse(GiftTemplate(GiftBoxId),restricted,(id,count,reason)=>new(id,count,null,reason));
            Check.True(generic.SetEpicExchangeInstanceType || generic.Usage is {ConsumeSource:false} || generic.UsableFrom is not null);
        }
        var (account,before)=GiftState(clone.Source);
        var request=new LocalAvatarBoxCommand(950,65,0,0,Enumerable.Range(0,8).Select(i=>new LocalAvatarBoxChoice((uint)(60100+i),(byte)(i%2))).ToImmutableArray());
        var next=LocalAvatarBoxRules.Plan(account,before,request,clone,GiftNow,out var consumed);
        Check.Equal(8,next.Gameplay.SpecialAssets.Items.Length);Check.Equal(0,consumed.Items.Length);
        Check.True(next.Gameplay.SpecialAssets.Items.All(row=>row.InstanceId==Guid.Empty && row.Avatar is {DetailId:var detail} && detail==Guid.Empty && row.Core153.Length==153));
        const string aura="[equipment type]\n`[aurora avatar]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[all]`\n[emblem socket default]\n`[M socket]` `[M socket]`\n[/emblem socket default]\n[avatar emblem socket num]\n2\n";
        const string weapon="[equipment type]\n`[weapon avatar]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[all]`\n[avatar type select]\n7 0 0 700 0 0 0 30 0 0 1300 0 0 0 0 0 0 2700 0 0 0\n[/avatar type select]\n";
        (string Definition,string Hash) Read(uint id)=>(id==60200?aura:weapon,Hash);
        var halo=LocalCashAvatarCatalog.ParseAvatarBox(GiftBoxId,Source(1,"60200 1 4 0"),Hash,Read,emptyCases);
        var haloProduct=halo.Categories.Single().Products.Single();Check.Equal((ushort)9,haloProduct.Template.WornSlot);
        Check.Equal((byte)2,haloProduct.Template.InitialAvatarSocketCount);Check.Equal((ushort)0xFFEF,haloProduct.Template.InitialAvatarSocketType);
        var haloGrant=LocalGiftSpecialRewards.Avatar(haloProduct,0,GiftNow,123);
        Check.Equal(153,haloGrant.Core153.Length);Check.Equal(30,haloGrant.Avatar!.Sockets.Length);Check.Equal((ushort)0,haloGrant.Attributes.Durability);
        Check.Throws<InvalidDataException>(()=>LocalGiftSpecialRewards.Avatar(haloProduct,1,GiftNow));
        var weapons=LocalCashAvatarCatalog.ParseAvatarBox(GiftBoxId,Source(1,"60201 1 4 0 60202 1 4 0"),Hash,Read,emptyCases);
        var weaponRequest=new LocalAvatarBoxCommand(951,65,0,0,[new(60202,0)]);
        var weaponNext=LocalAvatarBoxRules.Plan(account,before,weaponRequest,weapons,GiftNow,out _);
        Check.Equal(1,weaponNext.Gameplay.SpecialAssets.Items.Length);Check.Equal(60202u,weaponNext.Gameplay.SpecialAssets.Items[0].Template.TemplateId);
        Check.Equal((ushort)10,weaponNext.Gameplay.SpecialAssets.Items[0].Template.WornSlot);Check.Equal(0,weaponNext.Gameplay.SpecialAssets.Items[0].Avatar!.Sockets.Length);
        Check.Throws<InvalidDataException>(()=>LocalAvatarBoxRules.Plan(account,before,weaponRequest with {Choices=[new(60201,0),new(60202,0)]},weapons,GiftNow,out _));

        var noSelection=weaponRequest with {Choices=[new(60202,255)]};
        var neutral=LocalAvatarBoxRules.Plan(account,before,noSelection,weapons,GiftNow,out var neutralAssets);
        Check.Equal((ushort)0,neutral.Gameplay.SpecialAssets.Items.Single().Attributes.Durability);
        Check.Equal(0,neutralAssets.Items.Length);
        var noOptionProduct=LocalPvfGiftSpecialResources.Parse(60202,weapon,Hash,4);
        Check.Equal((ushort)0,LocalGiftSpecialRewards.Create(noOptionProduct,255,GiftNow).Attributes.Durability);
        var genericWeaponBox=new LocalGiftBoxDefinition(clone.Source,1,[new([new(60202,1,null){SpecialProduct=noOptionProduct}],[])]);
        var genericPlan=LocalGiftBoxRules.Plan(account,before,65,[new(60202,0)],genericWeaponBox,GiftNow,attributes:[new(60202,255)]);
        Check.Equal((ushort)0,genericPlan.Character.Gameplay.SpecialAssets.Items.Single().Attributes.Durability);
        var selectable=weapon+"[avatar select ability]\n0 `[PHYSICAL_ATTACK]` `+` 1\n[/avatar select ability]\n";
        var selectedProduct=LocalPvfGiftSpecialResources.Parse(60202,selectable,Hash,4);
        Check.Throws<InvalidDataException>(()=>LocalGiftSpecialRewards.Create(selectedProduct,255,GiftNow));
        var invalidGeneric=genericWeaponBox with {Categories=[new([new(60202,1,null){SpecialProduct=selectedProduct}],[])]};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[new(60202,0)],invalidGeneric,GiftNow,attributes:[new(60202,255)]));
        var fixedGeneric=invalidGeneric with {Categories=[new([new(60202,1,null){SpecialProduct=selectedProduct,FixedAbility=0}],[])]};
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[new(60202,0)],fixedGeneric,GiftNow,attributes:[new(60202,255)]));
        Check.Throws<InvalidDataException>(()=>LocalAvatarBoxRules.Plan(account,before,request with {Choices=request.Choices.SetItem(0,new(60100,255))},clone,GiftNow,out _));
        Check.Equal((ushort)0,LocalGiftSpecialRewards.Avatar(haloProduct,255,GiftNow).Attributes.Durability);
        var selectedHalo=LocalPvfGiftSpecialResources.Parse(60200,aura+"[avatar select ability]\n0 `[PHYSICAL_ATTACK]` `+` 1\n[/avatar select ability]\n",Hash,4);
        Check.Throws<InvalidDataException>(()=>LocalGiftSpecialRewards.Avatar(new(selectedHalo.Template,selectedHalo.Abilities){Model=selectedHalo.Model,AllowsUnselectedAbility=selectedHalo.AllowsUnselectedAbility},255,GiftNow));
        var petTemplate=new LocalSpecialTemplate(60300,LocalSpecialItemKind.Pet,26,0,1,ushort.MaxValue,Hash);
        var artifactTemplate=new LocalSpecialTemplate(60301,LocalSpecialItemKind.PetArtifact,28,45,1,ushort.MaxValue,Hash);
        var pet=LocalGiftSpecialRewards.Pet(petTemplate,GiftNow);var artifact=LocalGiftSpecialRewards.Artifact(artifactTemplate,GiftNow,456);
        var profile=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[haloGrant,pet,artifact]);
        uint serial=0;var actual=profile.MaterializeSpecialAssets(Guid.NewGuid,()=>++serial);LocalSpecialAssetsRules.Validate(actual.SpecialAssets);
        Check.Equal(3,actual.SpecialAssets.Items.Length);Check.Equal(1u,actual.SpecialAssets.Items.Single(row=>row.Pet is not null).Pet!.NativeSerial);
        Check.Equal((byte)28,actual.SpecialAssets.Items.Single(row=>row.Artifact is not null).Artifact!.Color);
        Check.True(LocalSpecialAssetsRules.MatchesSpecialMaterialization(profile,actual));
        return Task.CompletedTask;
    }
    private static Task GiftSpecialResources()
    {
        const string timedAvatar="[equipment type]\n`[weapon avatar]` 0\n[usable job]\n`[all]`\n[avatar type select]\n7 0 0 700 0 0 0 30 0 0 1300 0 0 0 0 0 0 2700 0 0 0\n[/avatar type select]\n";
        foreach(var (model,days) in new[]{(1u,7u),(2u,30u)})
        {
            var limited=LocalPvfGiftSpecialResources.Parse(60402,timedAvatar,Hash,model);
            Check.Equal(days*86400,limited.Template.RelativeLifetimeSeconds);
            var created=LocalGiftSpecialRewards.Create(limited,0,GiftNow,321);
            Check.Equal(GiftNow.ToUnixTimeSeconds()+days*86400,created.Attributes.ExpiresAt!.Value);
            Check.Equal((int)created.Attributes.ExpiresAt.Value,BinaryPrimitives.ReadInt32LittleEndian(created.Core153.AsSpan(56,4)));
        }
        const string mixed="[equipment type]\n`[aurora avatar]` 0\n[usable job]\n`[all]`\n[emblem socket default]\n`[A socket]` `[M socket]`\n[/emblem socket default]\n[avatar emblem socket num]\n2\n";
        var product=LocalPvfGiftSpecialResources.Parse(60400,mixed,Hash,4);
        Check.True(product.Template.InitialAvatarSocketLayout is not null);Check.Equal((ushort)1,product.Template.InitialAvatarSocketLayout!.First);
        Check.Equal((ushort)0xFFEF,product.Template.InitialAvatarSocketLayout.Second);
        var grant=LocalGiftSpecialRewards.Create(product,0,GiftNow,321);var expected=new byte[30];
        Convert.FromHexString("0100FFFFFFFFEFFFFFFFFFFF").CopyTo(expected,0);Check.Bytes(expected,grant.Avatar!.Sockets.ToArray());
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(60400,mixed.Replace("[M socket]","[unknown socket]"),Hash,4));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(60400,mixed.Replace("\n2\n","\n3\n"),Hash,4));
        const string artifact="[equipment type]\n`[artifact green]` 0\n[usable job]\n`[all]`\n[durability]\n60\n";
        var absolute=LocalPvfGiftSpecialResources.Parse(60401,artifact+"[expiration date]\n`2030-10-28 06:00:00`\n",Hash);
        var timed=LocalGiftSpecialRewards.Create(absolute,0,GiftNow,654);Check.Equal(GiftExpiry,timed.Attributes.ExpiresAt!.Value);
        Check.Equal((int)GiftExpiry,BinaryPrimitives.ReadInt32LittleEndian(timed.Core153.AsSpan(56,4)));
        Check.Equal((byte)29,timed.Artifact!.Color);Check.Equal((ushort)60,timed.Attributes.Durability);
        var relative=LocalPvfGiftSpecialResources.Parse(60401,artifact,Hash,resourcePeriod:7,verifiedLifetimeSeconds:60);
        var first=LocalGiftSpecialRewards.Create(relative,0,GiftNow,654);Check.Equal(GiftNow.ToUnixTimeSeconds()+60,first.Attributes.ExpiresAt!.Value);
        var profile=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[first]);
        var actual=profile.MaterializeSpecialAssets(Guid.NewGuid,()=>1);Check.True(LocalSpecialAssetsRules.MatchesSpecialMaterialization(profile,actual));
        Check.Equal(first.Attributes.ExpiresAt,actual.SpecialAssets.Items.Single().Attributes.ExpiresAt);
        var malformed=first with {Core153=first.Core153.SetItem(56,(byte)(first.Core153[56]^1))};
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[malformed]));
        Check.Throws<InvalidDataException>(()=>LocalGiftSpecialRewards.Create(absolute,0,DateTimeOffset.FromUnixTimeSeconds(GiftExpiry),654));
        var unresolved=LocalPvfGiftSpecialResources.Parse(60401,artifact,Hash,resourcePeriod:-1);Check.Equal(-1L,unresolved.ResourcePeriod);
        Check.Throws<InvalidDataException>(()=>LocalGiftSpecialRewards.Create(unresolved,0,GiftNow));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftSpecialResources.Parse(60401,artifact+"[expiration date]\n`bad date`\n",Hash));
        // Existing entry points keep their previous acquisition policy; gift parsing is explicit.
        Check.Throws<InvalidDataException>(()=>LocalPvfSpecialTemplates.Parse(60401,artifact+"[usable period]\n7\n",Hash));
        return Task.CompletedTask;
    }
    private static async Task GiftSpecialStorage()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);var store=(await path.OpenStoreAsync());LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        var before=await store.ReadAssetsAsync(account,default);
        var halo=new LocalSpecialTemplate(60500,LocalSpecialItemKind.Avatar,9,45,1,ushort.MaxValue,Hash)
            {InitialAvatarSocketCount=2,InitialAvatarSocketLayout=new(1,0xFFEF),ResourceExpiration=GiftExpiry};
        var pet=new LocalSpecialTemplate(60501,LocalSpecialItemKind.Pet,26,0,1,ushort.MaxValue,Hash){RelativeLifetimeSeconds=60};
        var artifact=new LocalSpecialTemplate(60502,LocalSpecialItemKind.PetArtifact,27,45,1,ushort.MaxValue,Hash){RelativeLifetimeSeconds=60};
        var profile=LocalSpecialAssetsRules.PlanGrant(account.Selected!.Gameplay,[
            LocalGiftSpecialRewards.Avatar(new(halo,ImmutableDictionary<byte,ushort>.Empty.Add(0,ushort.MaxValue)),0,GiftNow,123),
            LocalGiftSpecialRewards.Pet(pet,GiftNow,"GIFT"),LocalGiftSpecialRewards.Artifact(artifact,GiftNow,456)]);
        var nextAssets=LocalAssetMutations.PlanChange(account,before,[],[],new(Gold:-50,Cera:-5));
        Sql(path,"CREATE TRIGGER reject_gift_special BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='gift special rollback'");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>
        {using var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected with {Gameplay=profile},nextAssets,default);write.Commit();});
        Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(account,default)));
        var rolledBack=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);Check.Equal(0,rolledBack.Selected!.Gameplay.SpecialAssets.Items.Length);
        using(var db=Open(path))using(var sql=db.CreateCommand())
        {sql.CommandText="SELECT `next` FROM local_asset_sequences WHERE name='pet_serial'";Check.Equal(1L,(long)sql.ExecuteScalar()!);}
        Sql(path,"DROP TRIGGER reject_gift_special");
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected with {Gameplay=profile},nextAssets,default))
        {Check.True(LocalSpecialAssetsRules.MatchesSpecialMaterialization(profile,write.ProposedAccount.Selected!.Gameplay));write.Commit();account=write.ProposedAccount;}
        var committed=account.Selected!.Gameplay.SpecialAssets;Check.Equal(3,committed.Items.Length);Check.Equal(1u,committed.Items.Single(row=>row.Pet is not null).Pet!.NativeSerial);
        var saved=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);Check.True(LocalSpecialAssetsRules.SameState(committed,saved.Selected!.Gameplay.SpecialAssets));
        using(var exit=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        var reopened=(await path.RestartStoreAsync());await reopened.InitializeLocalEntryAsync(default);
        using(var login=await reopened.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        var restored=account.Characters.Single().Gameplay.SpecialAssets;Check.True(LocalSpecialAssetsRules.SameState(committed,restored));
        Check.Equal(GiftExpiry,restored.Items.Single(row=>row.Avatar is not null).Attributes.ExpiresAt!.Value);
        foreach(var row in restored.Items.Where(row=>row.Avatar is null))Check.Equal(GiftNow.ToUnixTimeSeconds()+60,row.Attributes.ExpiresAt!.Value);
        using(var exit=await reopened.PrepareSaveAsync(account,account with {OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
    }
    private static Task GiftBoxWire()
    {
        // SourceDerived160 ordinary branch; frozen synthetic IDs, quantities and attachment values.
        // U16 slot, U32 opens, U8 category/subcategory, U32 item IDs, zero attribute count and tail.
        byte[] body=Convert.FromHexString("410001000000020362AE0A0063AE0A000000");
        var request=LocalCommercePackets.ReadSelectionBoxOpen(body);
        Check.Equal((ushort)65,request.Slot);Check.Equal((byte)2,request.Category);Check.Equal((byte)3,request.Subcategory);
        Check.Equal(2,request.Items.Length);Check.Equal(GiftStackId,request.Items[0]);Check.Equal(GiftMaterialId,request.Items[1]);
        Check.Bytes(Convert.FromHexString("010061AE0A0041000100000000000000030062AE0A0005000000000562AE0A0002000000000563AE0A00090000000000"),
            LocalCommercePackets.SelectionBoxOpened(GiftBoxId,65,[new(GiftStackId,5,5),new(GiftStackId,2,5),new(GiftMaterialId,9,0)]));
        Check.Bytes(Convert.FromHexString("010061AE0A0041000100000000000000010014000000785634120000"),
            LocalCommercePackets.SelectionBoxOpened(GiftBoxId,65,[new(20,0x12345678,0)]));
        Check.Bytes(Convert.FromHexString("000400"),LocalCommercePackets.Rejected(4));
        Check.Bytes(Convert.FromHexString("001600"),LocalCommercePackets.Rejected(22));
        foreach(byte[] malformed in new[]{Array.Empty<byte>(),body[..10],body[..13],body[..17],body.Concat(new byte[]{0}).ToArray(),
            Convert.FromHexString("410001000000020362AE0A0062AE0A000000"),
            Convert.FromHexString("41000100000002030000000063AE0A000000"),
            Convert.FromHexString("4100010000000203FFFFFFFF63AE0A000000")})
            Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadSelectionBoxOpen(malformed));
        foreach(var (offset,value) in new (int,byte)[]{(0,64),(0,121),(2,0),(2,2),(16,1),(17,1)})
        {
            var malformed=(byte[])body.Clone();malformed[offset]=value;
            Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadSelectionBoxOpen(malformed));
        }
        return Task.CompletedTask;
    }
    private static async Task GiftRefused(System.Net.Sockets.Socket socket,ushort opcode,ushort sequence,string? message=null)
    {
        Check.Bytes([0,0,0],(await Expected(socket,1,opcode,sequence)).Body);
        var notice=await Expected(socket,0,488,sequence);
        if(message is not null)Check.Bytes(LocalServerNoticePackets.Announcement(message),notice.Body);
    }

    private static async Task GiftBoxTcp()
    {
        string folder=Path.Combine(Program.Work,"gift-box-tcp");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        Sql(path,"UPDATE local_entry_characters SET gold=10000,revision=revision+1");
        var definition=new LocalGiftBoxDefinition(GiftTemplate(GiftBoxId),2,
            [new([new(GiftStackId,7,GiftTemplate(GiftStackId)){AttachType=5},new(GiftMaterialId,9,GiftTemplate(GiftMaterialId)){AttachType=0}],[]){Index=2,SubIndex=3}]);
        await using var fixture=await Fixture.Create(folder,path,commerce:new GiftCatalog(definition),items:new GiftTemplates());
        LocalAssetsSnapshot committed;
        using(var socket=await fixture.Open())
        {
            await Enter(socket);await Send(socket,64,CommerceTests.CashCartBody(900001),930);
            await Expected(socket,1,64,930);await Expected(socket,0,53,930);AssertMileageSnapshot((await Expected(socket,0,413,930)).Body);await Expected(socket,0,13,930);
            var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(GiftBoxId,before.Items.Single().Template.TemplateId);
            Check.Equal((ushort)0,before.BagExpansion);string facts=CashCartFacts(path);
            await Send(socket,510,Convert.FromHexString("410000"),931);
            await GiftRefused(socket,510,931,"开启方式与礼盒不符，请重新打开礼盒。");
            await CashCartBarrier(socket,932);Check.Equal(facts,CashCartFacts(path));
            await Send(socket,160,Convert.FromHexString("410001000000020362AE0A00140000000000"),933);
            Check.Bytes([0,0,0],(await Expected(socket,1,160,933)).Body);
            Check.Bytes(LocalServerNoticePackets.Announcement("请选择该礼盒提供的奖励。"),(await Expected(socket,0,488,933)).Body);
            await CashCartBarrier(socket,934);Check.Equal(facts,CashCartFacts(path));
            // The existing owner helper prepares the full inventory without another NPC wire matrix.
            var full=await Run(fixture.Sessions.Last(),new LocalNpcBuyCommand(935,10,185,1,2));Check.Equal(LocalCommerceStatus.Bought,full.Result);
            Check.Equal(38,full.Assets!.Items.Length);facts=CashCartFacts(path);
            byte[] open=Convert.FromHexString("410001000000020362AE0A0063AE0A000000");
            await Send(socket,160,open,936);Check.Bytes([0,4,0],(await Expected(socket,1,160,936)).Body);
            await CashCartBarrier(socket,937);Check.Equal(facts,CashCartFacts(path));
            Check.Equal(before.Items[0].InstanceId,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Items.Single(row=>row.Template.TemplateId==GiftBoxId).InstanceId);
            var cleared=await Run(fixture.Sessions.Last(),new LocalSellCommand(938,1,2,[new(0,4,5)]));Check.Equal(LocalCommerceStatus.Sold,cleared.Result);
            await Send(socket,160,open,939);
            byte[] ack=(await Expected(socket,1,160,939)).Body;
            // 回包现在按礼包定义本次实际抽到的奖励投影：契约/帐号共同库存合并行不会漏项，
            // 因此同一模板的合并发放聚合成一条(7)而不是旧反推的两条(5+2)。
            Check.Bytes(Convert.FromHexString("010061AE0A0041000100000000000000020062AE0A0007000000000563AE0A00090000000000"),ack);
            byte[] bag=(await Expected(socket,0,13,939)).Body;AssertBag(bag,9085,180);Check.Equal((ushort)41,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));
            await CashCartBarrier(socket,940);committed=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(7L,committed.Items.Where(row=>row.Template.TemplateId==GiftStackId).Sum(row=>(long)row.Count));
            Check.Equal(9u,committed.Items.Single(row=>row.Template.TemplateId==GiftMaterialId).Count);
            Check.True(committed.Items.All(row=>row.Template.TemplateId!=GiftBoxId));
        }
        using var reconnected=await fixture.Open();byte[] restoredBag=(await Enter(reconnected)).Body;AssertBag(restoredBag,9085,180);
        Check.True(LocalItemRules.SameAssets(committed,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
    }
    private sealed class GiftCatalog(LocalGiftBoxDefinition definition) : ILocalCommerceCatalog
    {
        private readonly ILocalCommerceCatalog inner=CommerceTests.FixtureCatalog();
        public LocalGiftBoxDefinition? FindGiftBox(uint template)=>template==definition.Template.TemplateId?definition:inner.FindGiftBox(template);
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>commodity==900001?new(commodity,GiftBoxId,1,7):inner.ResolveCash(character,commodity);
        public LocalCashPackageOffer ResolvePackage(uint template)=>inner.ResolvePackage(template);
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>inner.ResolveNpc(character,npc,shop,template);
        public uint SalePrice(uint template)=>inner.SalePrice(template);
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>inner.DisassemblyRewards(template,random);
        public void RequireNpc(LocalCharacter character,uint npc)=>inner.RequireNpc(character,npc);
    }
    // A row admitted after startup has no frozen FindGiftBox entry yet. The executor must
    // fall back to the single-template on-demand owner instead of the fixed-package route.
    private sealed class OnDemandGiftCatalog(LocalGiftBoxDefinition definition) : ILocalCommerceCatalog
    {
        private readonly ILocalCommerceCatalog inner=CommerceTests.FixtureCatalog();
        public LocalGiftBoxDefinition? FindGiftBox(uint template)=>null;
        public LocalGiftBoxDefinition? EnsureGiftBox(uint template)=>template==definition.Template.TemplateId?definition:inner.FindGiftBox(template);
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>commodity==900001?new(commodity,GiftBoxId,1,7):inner.ResolveCash(character,commodity);
        public LocalCashPackageOffer ResolvePackage(uint template)=>inner.ResolvePackage(template);
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>inner.ResolveNpc(character,npc,shop,template);
        public uint SalePrice(uint template)=>inner.SalePrice(template);
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>inner.DisassemblyRewards(template,random);
        public void RequireNpc(LocalCharacter character,uint npc)=>inner.RequireNpc(character,npc);
    }
    private static async Task GiftOnDemandOpen()
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var store=(await path.OpenStoreAsync());var catalog=new OnDemandGiftCatalog(GiftDefinition(2));
        await using var owner=new GameSession(8,new LocalCommerceExecutor(store,catalog,new GiftTemplates(),
            new LocalEntryExecutor(store,new Characters()),clock:()=>GiftNow));
        await Enter(owner);
        var purchased=await Run(owner,new LocalCashBuyCommand(910,900001));Check.Equal(LocalCommerceStatus.CashBought,purchased.Result);
        var source=purchased.Assets!.Items.Single();var beforeRevision=purchased.Account.Selected!.Revision;
        var opened=await Run(owner,GiftCommand(911,source.Slot,2));
        Check.Equal(LocalCommerceStatus.PackageOpened,opened.Result);
        Check.Equal(beforeRevision+1,opened.Account.Selected!.Revision);
        Check.True(LocalItemRules.All(opened.Assets!).All(row=>row.Template.TemplateId!=GiftBoxId));
        Check.True(LocalItemRules.All(opened.Assets!).Any(row=>row.Template.TemplateId==GiftStackId));
    }
    private static async Task GiftBoxStorage(int selectionCount)
    {
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var store=(await path.OpenStoreAsync());var boundary=new CartAssetStore(store);var catalog=new GiftCatalog(GiftDefinition(selectionCount));
        GameSession OwnerForGift(MySqlStateStore database,ILocalAssetsStore assets)=>new(8,
            new LocalCommerceExecutor(assets,catalog,new GiftTemplates(),new LocalEntryExecutor(database,new Characters()),clock:()=>GiftNow));
        LocalAssetsSnapshot committed;
        await using(var owner=OwnerForGift(store,boundary))
        {
            await Enter(owner);var purchased=await Run(owner,new LocalCashBuyCommand(910,900001));Check.Equal(LocalCommerceStatus.CashBought,purchased.Result);
            var before=purchased.Assets!;var source=before.Items.Single();Check.Equal(43L,before.Cera);string facts=CashCartFacts(path);
            var command=GiftCommand(911,source.Slot,selectionCount);
            var wrongOpcode=command with {RequestOpcode=selectionCount<0?(ushort)160:(ushort)510};
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,wrongOpcode)).Result);Check.Equal(1,boundary.Preparations);Check.Equal(facts,CashCartFacts(path));
            Sql(path,"CREATE TRIGGER reject_gift_reward BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF json_extract(CONVERT(NEW.template_json USING utf8mb4),'$.TemplateId')="+GiftStackId+" AND NEW.slot=4 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='gift reward rollback'; END IF; END");
            var failed=await Run(owner,command);Check.Equal(LocalCommerceStatus.PersistenceFailure,failed.Result);
            Check.Equal(2,boundary.Preparations);Check.Equal(before.Revision,Account(owner).Selected!.Revision);Check.Equal(facts,CashCartFacts(path));
            Check.True(LocalItemRules.SameAssets(before,await store.ReadAssetsAsync(Account(owner),default)));
            Sql(path,"DROP TRIGGER reject_gift_reward");
            var opened=await Run(owner,command);Check.Equal(LocalCommerceStatus.PackageOpened,opened.Result);committed=opened.Assets!;
            Check.Equal(3,boundary.Preparations);Check.Equal(before.Revision+1,committed.Revision);
            Check.Equal(before.Gold,committed.Gold);Check.Equal(before.Cera,committed.Cera);Check.Equal(before.Coin,committed.Coin);
            Check.Equal(3,LocalItemRules.All(committed).Length);Check.Equal(8L,LocalItemRules.All(committed).Sum(row=>(long)row.Count));
            Check.True(LocalItemRules.All(committed).All(row=>row.InstanceId!=Guid.Empty && row.InstanceId!=source.InstanceId));
            Check.Equal(7L,committed.Items.Where(row=>row.Template.TemplateId==GiftStackId).Sum(row=>(long)row.Count));
            Check.Equal(1u,LocalItemRules.All(committed).Single(row=>row.Template.TemplateId==20).Count);
            foreach(var row in committed.Items)
            {
                Check.True(LocalItemRules.OrdinaryNew(row));Check.Equal(GiftExpiry,row.Attributes.ExpiresAt!.Value);
                Check.Equal((int)GiftExpiry,BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4)));
            }
            Check.True(LocalItemRules.SameAssets(committed,await store.ReadAssetsAsync(Account(owner),default)));facts=CashCartFacts(path);
            var replay=await Run(owner,command);Check.Equal(LocalCommerceStatus.Replayed,replay.Result);
            Check.Equal(3,boundary.Preparations);Check.Equal(committed.Revision,Account(owner).Selected!.Revision);
            Check.True(opened.Grants.SequenceEqual(replay.Grants));Check.True(LocalItemRules.SameAssets(committed,replay.Assets!));Check.Equal(facts,CashCartFacts(path));
            Check.Equal(LocalCommerceStatus.Rejected,(await Run(owner,GiftCommand(912,source.Slot,selectionCount))).Result);
            Check.Equal(3,boundary.Preparations);Check.Equal(facts,CashCartFacts(path));
            await owner.SubmitAsync(new LocalExitCommand(0));
        }
        var reopenedStore=(await path.OpenStoreAsync());await reopenedStore.InitializeLocalEntryAsync(default);
        await using var reconnected=OwnerForGift(reopenedStore,reopenedStore);await Enter(reconnected);
        var restored=await reopenedStore.ReadAssetsAsync(Account(reconnected),default);
        Check.True(LocalItemRules.SameAssets(committed,restored));
        foreach(var row in LocalItemRules.All(committed))Check.True(LocalItemRules.Same(row,LocalItemRules.All(restored).Single(saved=>saved.InstanceId==row.InstanceId)));
        string restoredFacts=CashCartFacts(path);
        Check.Equal(LocalCommerceStatus.Rejected,(await Run(reconnected,GiftCommand(911,65,selectionCount))).Result);
        Check.Equal(restoredFacts,CashCartFacts(path));
    }
}

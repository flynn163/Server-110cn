using MySqlConnector;
using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private const string UpgradeSource="[stackable type]\n`[booster selection]` 0\n[booster selection num]\n0\n[booster select category]\n0 0\n[booster equipment upgrade]\n255\n[random probability]\n1 35 2 25 3 15 4 10 5 15\n[/random probability]\n[broadcast upgrade]\n5\n[equipment]\n20 1\n[/equipment]\n[/booster select category]\n";
    private static LocalItemTemplate UpgradeEquipment=>GiftTemplate(20) with {PvfGiftItem=true};
    private static LocalGiftBoxDefinition UpgradeDefinition(string text=UpgradeSource)=>LocalPvfGiftBoxCatalog.Parse(GiftTemplate(GiftBoxId),text,
        (id,count,why)=>new(id,count,id==20?UpgradeEquipment:GiftTemplate(id),why));
    private static Task GiftUpgradeRules()
    {
        var definition=UpgradeDefinition();var (account,before)=GiftState();
        Check.True(definition.Categories.Single().UnavailableReason is null);
        var seen=new int[6];
        for(ulong draw=0;draw<100;draw++)
        {
            var plan=LocalGiftBoxRules.Plan(account,before,65,[new(20,0)],definition,GiftNow,random:limit=>{Check.Equal(100UL,limit);return draw;});
            var item=LocalItemRules.All(plan.Assets).Single();byte rank=item.Attributes.Reinforcement;
            seen[rank]++;Check.Equal(rank,item.Raw119[10]);Check.True(LocalItemRules.SupportedNew(item));
            LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
            Check.Equal(0,plan.Assets.Items.Count(row=>row.Template.TemplateId==GiftBoxId));
            Check.Equal(rank,LocalAssetsPackets.ItemRow(new(item.Slot,item.Template.TemplateId,item.Attributes.QualitySeed,item.Attributes.Durability,item.Raw119.ToArray(),true,rank))[10]);
        }
        Check.True(seen.SequenceEqual(new[]{0,35,25,15,10,15}));Check.Equal(GiftBoxId,before.Items.Single().Template.TemplateId);
        foreach(string text in new[]{UpgradeSource.Replace("1 35 2 25 3 15 4 10 5 15","1 0"),UpgradeSource.Replace("1 35 2 25 3 15 4 10 5 15","32 100"),
            UpgradeSource.Replace("1 35 2 25 3 15 4 10 5 15","1 40 1 60"),UpgradeSource.Replace("1 35 2 25 3 15 4 10 5 15","1"),
            UpgradeSource.Replace("[booster equipment upgrade]\n255\n",""),UpgradeSource.Replace("[broadcast upgrade]\n5","[broadcast upgrade]\n32")})
        {var invalid=UpgradeDefinition(text);Check.True(invalid.Categories.Single().UnavailableReason is not null);Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[new(20,0)],invalid,GiftNow));}
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[new(20,0)],definition,GiftNow,random:_=>100));
        var fixedDefinition=UpgradeDefinition(UpgradeSource.Replace("255\n[random probability]\n1 35 2 25 3 15 4 10 5 15\n[/random probability]","7"));
        var fixedItem=LocalItemRules.All(LocalGiftBoxRules.Plan(account,before,65,[new(20,0)],fixedDefinition,GiftNow,random:_=>throw new Exception("Fixed upgrade must not draw")).Assets).Single();
        Check.Equal((byte)7,fixedItem.Attributes.Reinforcement);
        Check.True(!LocalItemRules.SupportedNew(fixedItem with {Raw119=fixedItem.Raw119.SetItem(10,8)}));
        Check.True(!LocalItemRules.SupportedNew(fixedItem with {Raw119=fixedItem.Raw119.SetItem(22,1)}));
        Check.True(!LocalItemRules.SupportedNew(fixedItem with {Attributes=fixedItem.Attributes with {Enchantment=1}}));
        return Task.CompletedTask;
    }
    private sealed class UpgradeTemplates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==20?UpgradeEquipment:new GiftTemplates().Get(id);
    }
    private static Task GiftUpgradeTcp()=>GiftUpgradeTcp(false);
    private static async Task GiftUpgradeTcp(bool epicExchange)
    {
        string folder=Path.Combine(Program.Work,epicExchange?"gift-epic-exchange-tcp":"gift-upgrade-tcp");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var definition=UpgradeDefinition(UpgradeSource+(epicExchange?EpicExchangeFlag+"[need material]\n10 300\n[/need material]\n":""));
        await using var fixture=await Fixture.Create(folder,path,commerce:new GiftCatalog(definition),items:new UpgradeTemplates());
        LocalItemAsset awarded;
        using(var socket=await fixture.Open())
        {
            await Enter(socket);await Send(socket,64,CommerceTests.CashCartBody(900001),930);
            await Expected(socket,1,64,930);await Expected(socket,0,53,930);AssertMileageSnapshot((await Expected(socket,0,413,930)).Body);await Expected(socket,0,13,930);
            byte[] body=Convert.FromHexString("4100010000000000140000000000");
            string original=CashCartFacts(path);
            Sql(path,"CREATE TRIGGER fail_upgrade BEFORE INSERT ON local_weapon_assets FOR EACH ROW BEGIN IF NEW.template_id=20 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='upgrade rollback'; END IF; END");
            await Send(socket,160,body,931);await GiftRefused(socket,160,931,"礼盒开启结果保存失败，请稍后重试。");await CashCartBarrier(socket,932);
            Check.Equal(original,CashCartFacts(path));Sql(path,"DROP TRIGGER fail_upgrade");
            await Send(socket,160,body,933);Check.Equal((byte)1,(await Expected(socket,1,160,933)).Body[0]);
            byte[] bag=(await Expected(socket,0,13,933)).Body;await CashCartBarrier(socket,934);
            awarded=LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Single();
            Check.Equal(epicExchange,awarded.Attributes.EpicExchangeInstance);
            Check.True(awarded.Attributes.Reinforcement is >=1 and <=5);Check.Equal(awarded.Attributes.Reinforcement,awarded.Raw119[10]);
            AssertUpgradeBag(bag,awarded);
            string committed=CashCartFacts(path);
            await Send(socket,160,body,935);await GiftRefused(socket,160,935);await CashCartBarrier(socket,936);
            Check.Equal(committed,CashCartFacts(path));
        }
        using var reconnect=await fixture.Open();AssertUpgradeBag((await Enter(reconnect)).Body,awarded);
        Check.True(LocalItemRules.Same(awarded,LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Single()));
    }
    private static void AssertUpgradeBag(byte[] body,LocalItemAsset awarded)
    {
        int count=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3));
        var slots=Enumerable.Range(0,count).Select(i=>5+i*153).Where(i=>BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(i+2))==20).ToArray();
        Check.Equal(1,slots.Length);Check.Equal(awarded.Attributes.Reinforcement,body[slots[0]+10]);
    }
    internal static void ActualUpgradeGift(PvfResourceProvider resources)
    {
        var catalog=new LocalPvfGiftBoxCatalog(resources);catalog.Prepare([490018414]);
        var definition=catalog.Get(490018414)!;Check.True(definition is not null);
        Check.True(definition!.Categories.Single().UnavailableReason is null);
        Check.Equal(101040708u,definition.Categories.Single().Rewards.Single().TemplateId);
        var (account,before)=GiftState(definition.Template);
        account=account with {Selected=account.Selected! with {Level=100}};
        // Reproduce pre-qualification saved stackables against the actual current PVF.
        var saved=before.Items.Single();
        before=before with {Items=[saved with {Template=saved.Template with {WeaponQualification=LocalWeaponQualification.Unknown}}]};
        Check.True(before.Items.Single().Template!=definition.Template);
        foreach(var (draw,rank) in new (ulong,byte)[]{(0,1),(35,2),(60,3),(75,4),(85,5)})
        {
            var plan=LocalGiftBoxRules.Plan(account,before,65,[new(101040708,0)],definition,GiftNow,random:_=>draw);
            var reward=LocalItemRules.All(plan.Assets).Single();Check.Equal(rank,reward.Attributes.Reinforcement);Check.Equal(rank,reward.Raw119[10]);
            Check.Equal((ushort)48,reward.Attributes.Durability);Check.Equal((byte)1,reward.Attributes.Binding);
            LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
        }
    }
}

using MySqlConnector;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static Task LegacyGiftSourceRules()
    {
        var old=GiftTemplate(GiftBoxId);var current=old with {WeaponQualification=LocalWeaponQualification.None};
        Check.True(old!=current);Check.True(LocalItemRules.SameBoxSourceTemplate(old,current));
        Check.True(LocalItemRules.SameBoxSourceTemplate(current,current));
        Check.True(LocalItemRules.SameBoxSourceTemplate(current,old));
        foreach(var changed in new[]{current with {TemplateId=GiftBoxId+1},current with {ResourceHash=new string('F',64)},
            current with {MinimumLevel=2},current with {StackLimit=11},current with {ResourceExpiration=GiftExpiry},
            current with {InitialSealed=true},current with {UsableJobs=1},current with {FirstBagSlot=66},
            current with {AccountAfterFirstTrade=true},current with {WeaponQualification=new(true,[new(0,33)])}})
        {
            Check.True(!LocalItemRules.SameBoxSourceTemplate(old,changed));
            var legacy=changed.WeaponQualification==current.WeaponQualification
                ?changed with {WeaponQualification=old.WeaponQualification}:changed;
            Check.True(!LocalItemRules.SameBoxSourceTemplate(current,legacy));
        }
        var weapon=GiftTemplate(20);Check.True(!LocalItemRules.SameBoxSourceTemplate(weapon,weapon with {WeaponQualification=LocalWeaponQualification.None}));
        var (account,before)=GiftState();var definition=UpgradeDefinition() with {Template=current};
        var plan=LocalGiftBoxRules.Plan(account,before,65,[new(20,0)],definition,GiftNow,random:_=>85);
        Check.Equal((byte)5,LocalItemRules.All(plan.Assets).Single().Attributes.Reinforcement);
        LocalAssetsRules.ValidateGameplayPlan(account,before,plan.Character,plan.Assets);
        Check.True(!before.Items.Single().Template.WeaponQualification.Verified);
        Check.Throws<InvalidDataException>(()=>LocalGiftBoxRules.Plan(account,before,65,[new(20,0)],definition with {Template=current with {ResourceHash="DIFFERENT"}},GiftNow));
        return Task.CompletedTask;
    }
    private static async Task LegacyGiftSourceTcp()
    {
        string folder=Path.Combine(Program.Work,"gift-legacy-source");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);
        var definition=UpgradeDefinition() with {Template=GiftTemplate(GiftBoxId) with {WeaponQualification=LocalWeaponQualification.None}};
        await using var fixture=await Fixture.Create(folder,path,commerce:new GiftCatalog(definition),items:new UpgradeTemplates());
        using(var purchase=await fixture.Open())
        {
            await Enter(purchase);await Send(purchase,64,CommerceTests.CashCartBody(900001),950);
            await Expected(purchase,1,64,950);await Expected(purchase,0,53,950);AssertMileageSnapshot((await Expected(purchase,0,413,950)).Body);await Expected(purchase,0,13,950);
        }
        // Independent test database only. Reproduce an older serialized source,
        // then force a fresh owner to read that missing field from MySQL.
        Sql(path,"UPDATE local_item_assets SET template_json=json_remove(CONVERT(template_json USING utf8mb4),'$.WeaponQualification') WHERE json_extract(CONVERT(template_json USING utf8mb4),'$.TemplateId')="+GiftBoxId);
        LocalItemAsset awarded;
        using(var socket=await fixture.Open())
        {
            await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            var source=before.Items.Single();Check.True(!source.Template.WeaponQualification.Verified);
            Check.True(source.Template!=definition.Template);string original=CashCartFacts(path);
            Sql(path,"CREATE TRIGGER fail_legacy_gift BEFORE INSERT ON local_weapon_assets FOR EACH ROW BEGIN IF NEW.template_id=20 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='legacy gift rollback'; END IF; END");
            byte[] body=Convert.FromHexString("0300010000000000140000000000");
            await Send(socket,160,body,951);await GiftRefused(socket,160,951,"礼盒开启结果保存失败，请稍后重试。");await CashCartBarrier(socket,952);
            Check.Equal(original,CashCartFacts(path));
            Check.True(LocalItemRules.Same(source,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Items.Single()));
            Sql(path,"DROP TRIGGER fail_legacy_gift");
            await Send(socket,160,body,953);Check.Equal((byte)1,(await Expected(socket,1,160,953)).Body[0]);
            var bag=(await Expected(socket,0,13,953)).Body;await CashCartBarrier(socket,954);
            awarded=LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Single();
            Check.True(awarded.Attributes.Reinforcement is >=1 and <=5);AssertUpgradeBag(bag,awarded);
            string committed=CashCartFacts(path);
            await Send(socket,160,body,955);await GiftRefused(socket,160,955);await CashCartBarrier(socket,956);
            Check.Equal(committed,CashCartFacts(path));
        }
        using var reconnect=await fixture.Open();AssertUpgradeBag((await Enter(reconnect)).Body,awarded);
        Check.True(LocalItemRules.Same(awarded,LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Single()));
    }
}

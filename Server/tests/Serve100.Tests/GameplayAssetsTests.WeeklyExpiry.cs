using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static Task ValorTraceWeeklyReset()
    {
        var reset=new DateTimeOffset(2026,12,17,6,0,0,TimeSpan.FromHours(8));
        var character=new LocalCharacter(1,0,"Expiry",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new string('B',64));
        var owner=Guid.NewGuid();
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var fixedPolicy=LocalFixedExpirationPolicy.DisableFixedExpirations;
        var allPolicy=LocalFixedExpirationPolicy.DisableAllItemExpirations;
        var wirePolicy=LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=true;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=true;
            LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire=true;
            foreach(uint id in new uint[]{10332475,10336319,10338517,10350727})
            {
                var template=new LocalItemTemplate(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new string('B',64))
                    {PvfGiftItem=true,WeeklyDeletionDay=4,WeaponQualification=LocalWeaponQualification.None};
                LocalItemAsset Row(byte list,ushort slot,DateTimeOffset acquired)
                {
                    var grant=Client110LegionPreBakalModule.BuildDirectRewardGrant(template,6,acquired);
                    return new(Guid.NewGuid(),template,6,list,slot,grant.Attributes,grant.Raw119,[]);
                }
                var old=Row(0,121,reset.AddSeconds(-1));
                var fresh=Row(0,122,reset);
                var unrelated=old with {InstanceId=Guid.NewGuid(),Slot=123,Template=template with {TemplateId=490020105}};
                var before=new LocalAssetsSnapshot(owner,1,1,character.Revision,[])
                {
                    AccountCargoCapacity=8,
                    Items=[old,fresh,unrelated,Row(2,0,reset.AddDays(-8)),Row(12,0,reset.AddDays(-1)),
                        Row(LocalItemRules.ExtendedPersonalCargoLocation,0,reset.AddDays(-1)),Row(12,1,reset)]
                };
                var catalog=new ExpiryTemplates(template);
                var justOld=before with {Items=[old]};
                Check.False(LocalInventoryExpiryRules.HasRetirableExpired(justOld,reset.AddSeconds(-1)));
                Check.True(LocalInventoryExpiryRules.HasRetirableExpired(justOld,reset),$"Expired trace {id} was suppressed");
                Check.True(LocalInventoryExpiryRules.HasRetirableExpired(before with {Items=[before.Items[5]]},reset));
                Check.False(LocalFixedExpirationPolicy.IsExpired(unrelated,reset.ToUnixTimeSeconds()));
                Check.True(LocalFixedExpirationPolicy.HasActiveLifetimeRestriction(template));
                Check.Equal(reset.AddDays(7).ToUnixTimeSeconds(),LocalFixedExpirationPolicy.EffectiveExpiry(fresh));
                Check.True(LocalAssetsModule.ItemView(fresh).Raw119.AsSpan(56,4).SequenceEqual(fresh.Raw119.AsSpan(56,4)));
                var next=LocalInventoryExpiryRules.Plan(account,before,catalog,reset);
                Check.Equal(4,next.Receipts.Count);
                Check.Equal(3,next.Items.Length);
                foreach(var kept in new[]{fresh,unrelated,before.Items[6]})
                    Check.True(next.Items.Any(r=>LocalItemRules.Same(r,kept)));
                Check.True(ReferenceEquals(next,LocalInventoryExpiryRules.Plan(account,next,catalog,reset)));
                Check.True(ReferenceEquals(before,LocalInventoryExpiryRules.Plan(account,before,
                    new ExpiryTemplates(template with {ResourceHash=new string('C',64)}),reset)));
            }
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=fixedPolicy;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=allPolicy;
            LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire=wirePolicy;
        }
        return Task.CompletedTask;
    }

    private static Task WeeklyExpiry()
    {
        var now=new DateTimeOffset(2026,11,17,0,0,0,TimeSpan.Zero);
        var template=new LocalItemTemplate(490020105,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new string('B',64))
            {PvfGiftItem=true,WeeklyDeletionDay=4,WeaponQualification=LocalWeaponQualification.None};
        var character=new LocalCharacter(1,0,"Expiry",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new string('B',64));
        var owner=Guid.NewGuid();var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        LocalItemAsset Row(ushort slot,DateTimeOffset acquired)
        {
            var grant=LocalGiftBoxRules.Grant(template,16,acquired);
            return new(Guid.NewGuid(),template,16,0,slot,grant.Attributes,grant.Raw119,[]);
        }
        var expired=Row(147,now.AddDays(-8));var future=Row(148,now);
        var before=new LocalAssetsSnapshot(owner,1,1,character.Revision,[]){Items=[expired,future],Gold=17,Coin=2};
        var catalog=new ExpiryTemplates(template);
        var next=LocalInventoryExpiryRules.Plan(account,before,catalog,now);
        Check.Equal(1,next.Items.Length);Check.True(LocalItemRules.Same(future,next.Items.Single()));
        Check.Equal(before.Gold,next.Gold);Check.Equal(before.Coin,next.Coin);Check.Equal(before.Cera,next.Cera);
        var receipt=next.Receipts["inventory:weekly-expiry:"+expired.InstanceId.ToString("N")];
        var retired=JsonSerializer.Deserialize<LocalItemAsset>(receipt.Input)!;
        Check.True(LocalItemRules.Same(expired,retired));Check.Equal(expired.Attributes.ExpiresAt,retired.Attributes.ExpiresAt);
        Check.True(ReferenceEquals(next,LocalInventoryExpiryRules.Plan(account,next,catalog,now.AddDays(1))));
        foreach(var unproven in new[]{expired with {Raw119=expired.Raw119.SetItem(56,(byte)(expired.Raw119[56]^1))},
            expired with {Detail=[1]},expired with {Attributes=expired.Attributes with {Locked=true}}})
        {
            var state=before with {Items=[unproven]};
            Check.True(ReferenceEquals(state,LocalInventoryExpiryRules.Plan(account,state,catalog,now)));
        }
        foreach(var other in new[]{template with {ResourceHash=new string('C',64)},template with {TemplateId=490020106},template with {WeeklyDeletionDay=null}})
            Check.True(ReferenceEquals(before,LocalInventoryExpiryRules.Plan(account,before,new ExpiryTemplates(other),now)));
        var atDeadline=DateTimeOffset.FromUnixTimeSeconds(expired.Attributes.ExpiresAt!.Value);
        Check.True(ReferenceEquals(before,LocalInventoryExpiryRules.Plan(account,before,catalog,atDeadline.AddSeconds(-1))));
        Check.Equal(1,LocalInventoryExpiryRules.Plan(account,before,catalog,atDeadline).Items.Length);
        return Task.CompletedTask;
    }
}

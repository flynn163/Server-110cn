using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class CashNameTagTests
{
    internal const uint SevenDay=786001,ThirtyDay=786002,OtherStyle=786003,Template=836001,OtherTemplate=836002;
    internal const string Rows="[visual]\n786001 836001 -1 7 0 300 `Test name tag seven days` 0\n"
        +"786002 836001 -1 30 0 600 `Test name tag thirty days` 0\n786003 836002 -1 7 0 300 `Other style` 0\n[/visual]\n";
    internal const string Definition="[name]\n`Synthetic name tag`\n[explain]\n`Immediately activates; same style extends, another style replaces.`\n"
        +"[attach type]\n`[sealing]`\n[rarity]\n2\n[weight]\n0\n[usable job]\n`[all]`\n[/usable job]\n"
        +"[minimum level]\n1\n[icon]\n`Item/NameTag/test_icon.img` 0\n[equipment type]\n`[name tag]` 1\n[sub type]\n0\n"
        +"[move wav]\n`NAME_TOUCH`\n[physical attack]\n3\n[physical defense]\n3\n[magical attack]\n3\n[magical defense]\n3\n"
        +"[attack speed]\n10\n[cast speed]\n10\n[move speed]\n10\n[name tag img]\n`Item/NameTag/test.img` 0 1 2\n[/name tag img]\n"
        +"[name tag offset]\n-15 13 -10\n[/name tag offset]\n[name tag bar height rate]\n1\n[name tag bar alpha]\n150\n"
        +"[name tag bar offset]\n-8 4 -10\n[/name tag bar offset]\n[impossible equip module]\n`[pvp type]` `[pvp]` `[fair pvp]`\n[/impossible equip module]\n";
    private static string Hash(string value)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static LocalCashNameTagCatalog Catalog(string definition=Definition,string rows=Rows,string coupons="",string bonuses="")
        =>LocalCashNameTagCatalog.Parse(rows,new Dictionary<uint,(string Definition,string Hash)>
            {{Template,(definition,Hash(definition))},{OtherTemplate,(Definition,Hash(Definition))}},coupons,bonuses);
    private static LocalCharacter Character=>new(1,0,"NAMETAG",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"");
    private static readonly DateTimeOffset Time=new(2026,10,17,12,34,56,TimeSpan.FromHours(8));
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Cash name tag eight-field resource proof and native 0 FF FF selection reject incomplete policies",Resource);
        yield return("Cash name tag same-style extension replacement expiry and signed deadline use one frozen cart clock",Lifetime);
        yield return("Cash name tag independent character profile roundtrip preserves resource identity and expiry boundary",Persistence);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual all42 name tag SKUs and27 source templates validate complete immediate-service resources",Actual);}

    private static Task Resource()
    {
        var catalog=Catalog();Check.Equal(3,catalog.Prepare());Check.Equal(3,catalog.Offers.Length);Check.Equal(2,catalog.TemplateIds.Length);
        var offer=catalog.Resolve(Character,SevenDay,0,255,255);Check.Equal(Template,offer.Template.TemplateId);Check.Equal(7u,offer.Days);Check.Equal(300u,offer.Cera);
        Check.Equal(offer,catalog.Resolve(Character,SevenDay,0,255,0));
        Check.Equal(LocalCashNameTagRules.VerifiedEffects,offer.Template.Effects);Check.True(offer.Template.UnavailableModules.SequenceEqual(LocalCashNameTagRules.UnavailableModules));
        foreach(byte job in Enumerable.Range(0,17).Select(x=>(byte)x))Check.Equal(Template,catalog.Resolve(Character with {Job=job,Level=1},SevenDay,0,255,255).Template.TemplateId);
        foreach(var selection in new (byte Flag,byte Ability,byte Model)[]{(1,255,255),(0,0,255),(0,255,1),(0,255,2),(0,255,3)})
            Check.Throws<InvalidDataException>(()=>catalog.Resolve(Character,SevenDay,selection.Flag,selection.Ability,selection.Model));
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(Character with {Job=17},SevenDay,0,255,255));
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(Character with {Level=0},SevenDay,0,255,255));
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(Character,999999,0,255,255));
        foreach(string invalid in new[]{Definition+"[unknown service policy]\n1\n",Definition+"[minimum level]\n1\n",
            Definition.Replace("`[name tag]` 1","`[name tag]` 0",StringComparison.Ordinal),
            Definition.Replace("`[sealing]`","`[account]`",StringComparison.Ordinal),
            Definition.Replace("`[all]`","`[swordman]`",StringComparison.Ordinal),
            Definition.Replace("[physical attack]\n3","[physical attack]\n4",StringComparison.Ordinal),
            Definition.Replace("[attack speed]\n10","[attack speed]\n11",StringComparison.Ordinal),
            Definition.Replace("[/name tag img]\n","",StringComparison.Ordinal),
            Definition.Replace("[name tag offset]\n-15 13 -10","[name tag offset]\n-15 13",StringComparison.Ordinal),
            Definition.Replace("[name tag bar alpha]\n150","[name tag bar alpha]\n256",StringComparison.Ordinal),
            Definition.Replace("`[pvp type]` `[pvp]` `[fair pvp]`","`[pvp]`",StringComparison.Ordinal),
            Definition+"[expiration date]\n30\n",Definition+"[daily delete item]\n1\n"})
        {
            Check.Throws<InvalidDataException>(()=>LocalCashNameTagCatalog.ParseTemplate(Template,invalid,Hash(invalid)));
            var rejected=Catalog(invalid);Check.Equal(1,rejected.Prepare()); // The separate valid other style survives.
            Check.Throws<InvalidDataException>(()=>rejected.Resolve(Character,SevenDay,0,255,255));
        }
        foreach(string invalidRows in new[]{Rows.Replace("-1 7 0 300","-1 7 0 300 99",StringComparison.Ordinal),Rows.Replace("[/visual]","unexpected\n[/visual]",StringComparison.Ordinal),
            "[visual]\n786001 836001 -1 7 0 300 `label` 0 786001 836001 -1 30 0 600 `duplicate` 0\n[/visual]\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(rows:invalidRows).Prepare());
        foreach(string policy in new[]{"[buy restrict item]\n1 786001 101 1 1\n[/buy restrict item]\n",
            "[discount list]\n786001 50\n[/discount list]\n","[buy only cera point]\n836001\n[/buy only cera point]\n"})
            Check.Throws<InvalidDataException>(()=>Catalog(rows:Rows+policy).Resolve(Character,SevenDay,0,255,255));
        Check.Throws<InvalidDataException>(()=>Catalog(coupons:"[coupon]\n1 1 786001\n[/coupon]\n").Resolve(Character,SevenDay,0,255,255));
        Check.Throws<InvalidDataException>(()=>Catalog(bonuses:"786001").Resolve(Character,SevenDay,0,255,255));
        Check.Throws<InvalidDataException>(()=>LocalCashNameTagCatalog.ParseTemplate(Template,Definition,"bad hash"));
        return Task.CompletedTask;
    }
    private static Task Lifetime()
    {
        var catalog=Catalog();long now=Time.ToUnixTimeSeconds();
        var seven=catalog.Resolve(Character,SevenDay,0,255,255);var thirty=catalog.Resolve(Character,ThirtyDay,0,255,255);var other=catalog.Resolve(Character,OtherStyle,0,255,255);
        var before=LocalGameplayProfile.Empty;var first=LocalCashNameTagRules.Append(before,[seven],Time);
        Check.True(before.NameTag is null);Check.Equal(Template,first.NameTag!.TemplateId);Check.Equal(now+7*86400,first.NameTag.ExpiresAt);
        var extended=LocalCashNameTagRules.Append(first,[thirty],Time.AddDays(1));Check.Equal(now+37*86400,extended.NameTag!.ExpiresAt);
        var replaced=LocalCashNameTagRules.Append(extended,[other],Time.AddDays(1));Check.Equal(OtherTemplate,replaced.NameTag!.TemplateId);Check.Equal(now+8*86400,replaced.NameTag.ExpiresAt);
        var expired=LocalCashNameTagRules.Append(first,[seven],Time.AddDays(8));Check.Equal(now+15*86400,expired.NameTag!.ExpiresAt);
        var atBoundary=LocalCashNameTagRules.Append(first,[seven],Time.AddDays(7));Check.Equal(now+14*86400,atBoundary.NameTag!.ExpiresAt);
        var sameCart=LocalCashNameTagRules.Append(before,[seven,thirty,other,other],Time);Check.Equal(OtherTemplate,sameCart.NameTag!.TemplateId);Check.Equal(now+14*86400,sameCart.NameTag.ExpiresAt);
        var reverseCart=LocalCashNameTagRules.Append(before,[other,seven,thirty],Time);Check.Equal(Template,reverseCart.NameTag!.TemplateId);Check.Equal(now+37*86400,reverseCart.NameTag.ExpiresAt);
        var limit=DateTimeOffset.FromUnixTimeSeconds(int.MaxValue-7*86400L);
        Check.Equal((long)int.MaxValue,LocalCashNameTagRules.Append(before,[seven],limit).NameTag!.ExpiresAt);
        foreach(var timestamp in new[]{limit.AddSeconds(1),DateTimeOffset.FromUnixTimeSeconds(0),DateTimeOffset.FromUnixTimeSeconds((long)int.MaxValue+1)})
            Check.Throws<InvalidDataException>(()=>LocalCashNameTagRules.Append(before,[seven],timestamp));
        Check.Throws<InvalidDataException>(()=>LocalCashNameTagRules.Append(before,[],Time));
        Check.Throws<InvalidDataException>(()=>LocalCashNameTagRules.Append(before,Enumerable.Repeat(seven,256).ToImmutableArray(),Time));
        Check.Throws<InvalidDataException>(()=>LocalCashNameTagRules.Append(first,[seven with {Template=seven.Template with {ResourceHash=new string('0',64)}}],Time));
        Check.Throws<InvalidDataException>(()=>LocalCashNameTagRules.Append(before,[seven with {Days=0}],Time));
        Check.Throws<InvalidDataException>(()=>LocalCashNameTagRules.Append(before,[seven with {Cera=0}],Time));
        Check.Equal(now+7*86400,first.NameTag.ExpiresAt);return Task.CompletedTask;
    }
    private static Task Persistence()
    {
        var catalog=Catalog();var profile=LocalCashNameTagRules.Append(LocalGameplayProfile.Empty,[catalog.Resolve(Character,SevenDay,0,255,255)],Time);
        string json=JsonSerializer.Serialize(profile);var restored=JsonSerializer.Deserialize<LocalGameplayProfile>(json)??throw new InvalidDataException("Profile roundtrip is absent");
        var saved=restored.NameTag??throw new InvalidDataException("Restored name tag is absent");
        Check.Equal(profile.NameTag!,saved);catalog.RequireCurrent(saved);long deadline=saved.ExpiresAt;
        Check.Equal(restored.NameTag!,LocalCashNameTagRules.Project(restored,deadline-1)!);Check.True(LocalCashNameTagRules.Project(restored,deadline) is null);
        Check.True(LocalCashNameTagRules.Project(restored,deadline+1) is null);Check.True(restored.NameTag is not null);
        // Timer/reconnect projection clears native state, while retaining this historical durable fact.
        Check.Equal(profile.NameTag!,JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(restored))!.NameTag!);
        var otherCharacter=Character with {Id=2,Gameplay=LocalGameplayProfile.Empty};Check.True(LocalCashNameTagRules.Project(otherCharacter.Gameplay,Time.ToUnixTimeSeconds()) is null);
        foreach(var invalid in new[]{saved with {TemplateId=0},saved with {ExpiresAt=0},saved with {ExpiresAt=(long)int.MaxValue+1},saved with {ResourceHash=""}})
            Check.Throws<InvalidDataException>(()=>LocalCashNameTagRules.Project(restored with {NameTag=invalid},Time.ToUnixTimeSeconds()));
        Check.Throws<InvalidDataException>(()=>catalog.RequireCurrent(saved with {TemplateId=999}));
        Check.Throws<InvalidDataException>(()=>catalog.RequireCurrent(saved with {ResourceHash=new string('0',64)}));
        Check.True(JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(LocalGameplayProfile.Empty))!.NameTag is null);
        var owner=Guid.NewGuid();var previous=Character;var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[previous],previous);
        var assets=new LocalAssetsSnapshot(owner,1,previous.Id,previous.Revision,[]){Cera=1000};
        var purchased=previous with {Gameplay=profile};var paid=assets with {Cera=700};
        LocalCashNameTagRules.ValidateTransition(account,assets,purchased,paid);
        Check.Throws<InvalidDataException>(()=>LocalCashNameTagRules.ValidateTransition(account,assets,purchased,assets));
        var mixed=purchased with {Gameplay=profile with {SpecialAssets=profile.SpecialAssets with {AvatarExpansion=8}}};
        Check.Throws<InvalidDataException>(()=>LocalCashNameTagRules.ValidateTransition(account,assets,mixed,paid));
        Check.Throws<InvalidDataException>(()=>LocalCashNameTagRules.ValidateTransition(account,assets,purchased,paid with {Coin=1}));
        Check.Throws<InvalidDataException>(()=>LocalCashNameTagRules.ValidateTransition(account,assets,purchased with {Level=99},paid));
        Check.Throws<InvalidDataException>(()=>LocalCashNameTagRules.ValidateTransition(account,assets,purchased with {Stats=new(ImmutableDictionary<string,long>.Empty.Add("strength",1))},paid));
        var active=account with {Selected=purchased,Characters=[purchased]};
        Check.Throws<InvalidDataException>(()=>LocalCashNameTagRules.ValidateTransition(active,paid,previous,paid));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        var sources=new Dictionary<uint,(string Definition,string Hash)>();var expected=new List<(uint Sku,uint Id,uint Days,uint Cera)>();
        LocalCashNameTagCatalog catalog;
        using(var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath))
        {
            var resources=new CommerceResourceTexts(provider);string shop=resources.Text("etc/(r)cerashop.etc");
            string rowsText=CommerceResourceTexts.Block(shop,"visual");
            var rows=Regex.Matches(rowsText,@"\G\s*(\d+)\s+(\d+)\s+(-?\d+)\s+(\d+)\s+(-?\d+)\s+(\d+)\s+`([^`]+)`\s+(-?\d+)",RegexOptions.CultureInvariant);
            Check.Equal(42,rows.Count);Check.True(string.IsNullOrWhiteSpace(rowsText[(rows[^1].Index+rows[^1].Length)..]));
            foreach(Match row in rows)
            {
                uint Number(int index)=>uint.Parse(row.Groups[index].Value,CultureInfo.InvariantCulture);
                Check.Equal("-1",row.Groups[3].Value);Check.Equal("0",row.Groups[5].Value);Check.Equal("0",row.Groups[8].Value);
                uint id=Number(2),days=Number(4),cera=Number(6);Check.True(days is 7 or 30);Check.Equal(days==7?300u:600u,cera);
                Check.True(row.Groups[7].Value.Contains("("+days.ToString(CultureInfo.InvariantCulture)+"天)",StringComparison.Ordinal));
                if(!sources.ContainsKey(id))
                {
                    string path=resources.Resolve("equipment",id);Check.True(path.StartsWith("equipment/character/common/chn_nametag/",StringComparison.OrdinalIgnoreCase));
                    sources.Add(id,(resources.Text(path),resources.Hash(path)));
                }
                expected.Add((Number(1),id,days,cera));
            }
            Check.Equal(27,sources.Count);Check.Equal(15,expected.Count(x=>x.Days==7));Check.Equal(27,expected.Count(x=>x.Days==30));
            catalog=LocalCashNameTagCatalog.Parse(shop,sources,resources.Text("etc/chn_coupon.etc"),resources.Text("etc/chn_cerashop_multibonus.etc"));
        }
        Check.Equal(42,catalog.Prepare());Check.Equal(42,catalog.Offers.Length);Check.Equal(27,catalog.TemplateIds.Length);
        foreach(var row in expected)
        {
            var offer=catalog.Resolve(Character,row.Sku,0,255,255);Check.Equal(row.Id,offer.Template.TemplateId);Check.Equal(row.Days,offer.Days);Check.Equal(row.Cera,offer.Cera);
            Check.Equal(sources[row.Id].Hash,offer.Template.ResourceHash);Check.Equal((byte)1,offer.Template.MinimumLevel);Check.Equal(ushort.MaxValue,offer.Template.UsableJobs);
            var state=LocalCashNameTagRules.Append(LocalGameplayProfile.Empty,[offer],Time).NameTag!;
            Check.Equal(Time.ToUnixTimeSeconds()+row.Days*86400L,state.ExpiresAt);catalog.RequireCurrent(state);
            Check.Equal(offer,catalog.Resolve(Character,row.Sku,0,255,0));
            Check.Equal(LocalCashNameTagRules.VerifiedEffects,offer.Template.Effects);Check.Equal(3,offer.Template.Visual.ImageIndices.Length);
        }
        File.WriteAllText(Path.Combine(Program.Work,"cash-name-tag-coverage.json"),JsonSerializer.Serialize(new
            {Source="ActualResource.ReadOnlyPVF",Count=expected.Count,Templates=sources.Keys.Order(),Commodities=expected.Select(x=>x.Sku).Order(),
                DurationPolicy="PVF-derived same-style extension and replacement; native absolute deadline projection",ClientUI="NOT_OBSERVED"}));
        return Task.CompletedTask;
    }
}

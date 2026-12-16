using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    // Observed C2S64, permanent swordman coat with selected ability9. This is not a generated request.
    private const string CashAvatarRequestHex="00000100000903C72502000000000000000000";
    private const uint CashAvatarCommodity=140743,CashAvatarTemplate=401500095;
    private const string CashAvatarHash="6B66A22F7A640B8CA60B2BA4EAD04320929F2B720E16F5BD0F3A4C759254CE39";
    private static IEnumerable<(string,Func<Task>)> CashAvatarCases()
    {
        yield return("Cash avatar observed140743 selection and independent native permanent ability core",CashAvatarVectors);
        yield return("Cash avatar PVF catalog all parts prices ability cases and invalid selections",CashAvatarCatalogSelections);
        yield return("Cash avatar checkout rejects ordinary inventory items masquerading as exchange vouchers",CashAvatarUnverifiedCoupon);
    }
    internal static IEnumerable<(string,Func<Task>)> FullAvatarCases()
    {
        yield return("Cash avatar actual readonly PVF all standard parts permanent prices abilities and released provider snapshot",ActualCashAvatarResources);
    }
    private static Task ActualCashAvatarResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        var character=new LocalCharacter(1,0,"RESOURCE",0,1,0,0,new Characters().Get(0)!.Stats,38,1,0,0,0,0,"");
        LocalCashAvatarCatalog catalog;LocalCashAvatarOffer offer;
        using(var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath))
        {
            catalog=new LocalCashAvatarCatalog(provider);int prepared=catalog.Prepare();Check.True(prepared>1000);Check.Equal(prepared,catalog.Prepare());
            var box=catalog.FindBox(490709620)??throw new InvalidDataException("Actual avatar box was not prepared");
            Check.Equal(32,box.Categories.Length);Check.Equal(252,box.Categories.SelectMany(c=>c.Products).Select(p=>p.Template.TemplateId).Distinct().Count());
            byte[] chosen=[1,1,2,2,125,4,0,0,0];
            uint[] expected=[401550267,401560190,401570155,401520179,401500237,401530166,401510202,401540203,401580088];
            var sword=box.Categories.Single(c=>c.Index==0 && c.Color==0);
            Check.True(sword.Products.Select(p=>p.Template.TemplateId).SequenceEqual(expected));
            for(int i=0;i<9;i++)Check.True(sword.Products[i].Abilities.ContainsKey(chosen[i]));
            foreach(var category in box.Categories)
            {
                Check.Equal(9,category.Products.Length);Check.Equal(9,category.Products.Select(p=>p.Template.WornSlot).Distinct().Count());
                var skin=category.Products.Single(p=>p.Template.WornSlot==8);Check.Equal((byte)2,skin.Template.InitialAvatarSocketCount);
                Check.Equal((ushort)0xFFEF,skin.Template.InitialAvatarSocketType);
                Check.True(category.Products.All(p=>p.Abilities.Any(a=>(a.Value&p.Template.UsableJobs)!=0)));
            }
            Check.True(catalog.TemplateIds.Contains(401500095u));offer=catalog.Resolve(character,140743,0,9,3);
            Check.Equal(KnownAvatarCatalog.Offer,offer);
            var probe=provider.Probe("equipment/character/swordman/avatar/coat/401500095.equ");Check.Equal(CashAvatarHash,probe.Sha256);
            File.WriteAllText(Path.Combine(Program.Work,"cash-avatar-resource-evidence.json"),System.Text.Json.JsonSerializer.Serialize(new
            {Source="ActualResource.ReadOnlyPVF",offer.Commodity,offer.Cera,offer.AbilityId,offer.PurchaseModel,
                offer.Template.TemplateId,offer.Template.ResourceHash,probe.Path,probe.Bytes,ClientUI="NOT_OBSERVED"}));
        }
        Check.True(catalog.Prepare()>1000);Check.Equal(offer,catalog.Resolve(character,140743,0,9,3));
        foreach(var (commodity,template,slot,price,ability) in new (uint,uint,ushort,uint,byte)[]
        {
            (140734,401500092,3,2970,9),(145734,401510071,4,2970,0),(135617,401520052,6,1980,0),
            (150638,401530040,7,1980,0),(155734,401540067,5,1980,0),(120665,401550102,0,1980,0),
            (125746,401560059,1,2640,0),(130632,401570032,2,1980,0),(160029,401580062,8,1980,0),
            (619004,401600042,10,1590,0)
        })
        {
            var part=catalog.Resolve(character,commodity,0,ability,3);Check.Equal(template,part.Template.TemplateId);
            Check.Equal(slot,part.Template.WornSlot);Check.Equal(price,part.Cera);
            var grant=LocalCashAvatarRules.Grant(part,1234567);Check.Equal((ushort)ability,grant.Attributes.Durability);
            Check.Equal(template,BinaryPrimitives.ReadUInt32LittleEndian(grant.Core153.AsSpan(2,4)));
        }
        Check.Equal((byte)142,catalog.Resolve(character,140743,0,142,3).AbilityId);
        Check.Equal((byte)48,catalog.Resolve(character with {Job=9},140743,0,48,3).AbilityId);
        Check.Equal("9A30B5E26411B2E65742A24375D4B7EA983183FD133F6DF986C1E171F439EA35",
            catalog.Resolve(character,619004,0,0,3).Template.ResourceHash);
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(character,619004,0,1,3));
        Check.Bytes(CashAvatarCore(1234567),LocalCashAvatarRules.Grant(offer,1234567).Core153.ToArray());
        var advancedExchange=catalog.Resolve(character,140743,1,9,3);
        Check.Equal(2681593u,advancedExchange.RequiredVoucher!.TemplateId);Check.Equal(0u,advancedExchange.Cera);
        LocalCashAvatarRules.RequireOffer(advancedExchange);
        foreach(var (flag,ability,model) in new (byte,byte,byte)[]{(0,0,3),(0,9,1),(0,9,2),(0,9,4)})
            Check.Throws<InvalidDataException>(()=>catalog.Resolve(character,140743,flag,ability,model));
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(character with {Job=9},140743,0,9,3));
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(character with {Level=0},140743,0,9,3));
        return Task.CompletedTask;
    }
    // SourceDeclared.CompiledFacts: synthetic metadata for transaction/TCP, not an actual PVF Prepare test.
    private sealed class KnownAvatarCatalog : ILocalCashAvatarCatalog
    {
        internal static LocalCashAvatarOffer Offer=>new(CashAvatarCommodity,
            new(CashAvatarTemplate,LocalSpecialItemKind.Avatar,3,45,1,(1<<0)|(1<<9),CashAvatarHash),0,9,3,2970);
        public LocalCashAvatarOffer Resolve(LocalCharacter c,uint commodity,byte flag,byte ability,byte model)
        {
            if(commodity!=140743 || flag!=0 || ability!=9 || model!=3 || c.Job!=0 || c.Level<1)
                throw new InvalidDataException("Synthetic observed avatar selection is unavailable");
            return Offer;
        }
    }
    private static Task CashAvatarUnverifiedCoupon()
    {
        var fixture=EquipmentSelectionTests.Fixture();
        var coupon=EquipmentSelectionTests.Item(fixture.Assets,EquipmentSelectionTests.Coupon);
        var selection=new LocalCashBuySelection(140743,0,9,3){CouponTemplate=coupon.Template.TemplateId,CouponSlot=coupon.Slot};
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(fixture.Account,fixture.Assets,
            [selection],DateTimeOffset.UtcNow,new CartCatalog(),EquipmentSelectionTests.Items,new KnownAvatarCatalog()));
        var paid=LocalCashCartRules.Plan(fixture.Account with {Cera=2970},fixture.Assets with {Cera=2970},
            [selection with {CouponTemplate=0,CouponSlot=0}],DateTimeOffset.UtcNow,new CartCatalog(),EquipmentSelectionTests.Items,new KnownAvatarCatalog());
        Check.Equal(0L,paid.Assets.Cera);
        Check.Equal(coupon.Count,LocalItemRules.All(paid.Assets).Single(x=>x.InstanceId==coupon.InstanceId).Count);
        Check.Equal(1,paid.Character.Gameplay.SpecialAssets.Items.Length);
        return Task.CompletedTask;
    }
    private static Task CashAvatarVectors()
    {
        byte[] request=Convert.FromHexString(CashAvatarRequestHex);Check.Equal(19,request.Length);
        var selected=LocalCommercePackets.ReadCashSelections(request).Single();
        Check.Equal(140743u,selected.Commodity);Check.Equal((byte)0,selected.AvatarFlag);
        Check.Equal((byte)9,selected.AbilityId);Check.Equal((byte)3,selected.PurchaseModel);
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashCart(request));
        foreach(int index in new[]{0,1,3,4,11,18})
        {
            byte[] malformed=(byte[])request.Clone();malformed[index]=index==4?(byte)2:(byte)1;
            Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashSelections(malformed));
        }
        Check.Throws<ProtocolException>(()=>LocalCommercePackets.ReadCashSelections(request[..18]));
        // Observed failed weapon-avatar purchase,2026-10-15: no selectable ability, neutral ID0, permanent3.
        var weaponSelection=LocalCommercePackets.ReadCashSelections(Convert.FromHexString("00000100000003FC7109000000000000000000")).Single();
        Check.Equal(619004u,weaponSelection.Commodity);Check.Equal((byte)0,weaponSelection.AvatarFlag);
        Check.Equal((byte)0,weaponSelection.AbilityId);Check.Equal((byte)3,weaponSelection.PurchaseModel);
        var grant=LocalCashAvatarRules.Grant(KnownAvatarCatalog.Offer,1234567);
        Check.Bytes(CashAvatarCore(1234567),grant.Core153.ToArray());
        Check.Equal((ushort)9,grant.Attributes.Durability);Check.True(grant.Attributes.ExpiresAt is null);
        var detail=grant.Avatar??throw new InvalidDataException("Avatar grant lacks its pending detail");
        Check.Equal((byte)0,grant.Core153[56]);Check.Equal(Guid.Empty,detail.DetailId);
        Check.Equal(0,detail.Sockets.Length);Check.Equal(0,detail.Colors.Length);Check.Equal(0u,detail.Option);
        Check.Throws<InvalidDataException>(()=>LocalCashAvatarRules.Grant(KnownAvatarCatalog.Offer with {AbilityId=255},1234567));
        Check.Throws<InvalidDataException>(()=>LocalCashAvatarRules.Grant(KnownAvatarCatalog.Offer with {PurchaseModel=2},1234567));
        Check.Bytes(Convert.FromHexString("010000000000C72502000000000000000000000000000000"),LocalCommercePackets.CashBought(140743,category:0));
        return Task.CompletedTask;
    }
    private static Task CashAvatarCatalogSelections()
    {
        var definitions=new Dictionary<uint,(string Definition,string Hash)>();
        string[] parts=["hat","hair","face","coat","pants","shoes","breast","waist","skin","aurora","weapon","aura skin"];
        var catalogRows=new System.Text.StringBuilder("[avatar]\n");
        string cases="[ability datas]\n[ability case]\n50 9 `[SKILL_LEVEL]` `[swordman]` 38 1 142 `[SKILL_LEVEL]` `[swordman]` 67 1 48 `[SKILL_LEVEL]` `[demonic swordman]` 108 1\n[/ability case]\n[/ability datas]\n";
        for(int slot=0;slot<parts.Length;slot++)
        {
            uint id=(uint)(6000+slot),commodity=(uint)(7000+slot);
            catalogRows.Append($"{commodity} {id} 3 1 0 -1\n");
            string abilities=slot==10?"":slot==3?"[ability case index]\n50\n":
                "[avatar select ability]\n0 `[HP MAX]` `+` 280 2 `[MP MAX]` `+` 280\n[/avatar select ability]\n";
            definitions[id]=($"[equipment type]\n`[{parts[slot]} avatar]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[swordman]` `[demonic swordman]`\n[/usable job]\n[minimum level]\n1\n"+
                "[avatar type select]\n7 0 0 450 0 0 0\n30 0 0 990 0 0 0\n0 0 0 2970 0 0 0\n0 0 0 6500 0 0 2 `[C socket]` `[C socket]`\n[/avatar type select]\n"+abilities,new string('A',64));
        }
        string rows=catalogRows.Append("[/avatar]\n").ToString();var catalog=LocalCashAvatarCatalog.Parse(rows,definitions,cases);
        Check.Equal(12,catalog.Prepare());Check.Equal(12,catalog.TemplateIds.Length);
        var character=new LocalCharacter(1,0,"CATALOG",0,1,0,0,new Characters().Get(0)!.Stats,38,1,0,0,0,0,"");
        for(int slot=0;slot<parts.Length;slot++)
        {
            byte ability=slot==10?(byte)0:slot==3?(byte)142:(byte)2;var offer=catalog.Resolve(character,(uint)(7000+slot),0,ability,3);
            Check.Equal((ushort)slot,offer.Template.WornSlot);Check.Equal(2970u,offer.Cera);
            var grant=LocalCashAvatarRules.Grant(offer,1234567);Check.Equal((ushort)ability,grant.Attributes.Durability);
            Check.Equal(ability,grant.Core153[11]);Check.Equal((byte)0,grant.Core153[12]);
            var planned=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[grant]);
            Check.Equal((ushort)ability,planned.SpecialAssets.Items.Single().Attributes.Durability);
            Check.Throws<InvalidDataException>(()=>catalog.Resolve(character,(uint)(7000+slot),0,1,3));
        }
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(character,7003,0,48,3));
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(character,7010,0,2,3));
        foreach(string invalidAbility in new[]{"[avatar select ability]\n[/avatar select ability]\n","[ability case index]\n","[ability case index]\n999\n"})
        {
            var changed=new Dictionary<uint,(string Definition,string Hash)>(definitions);
            changed[6010]=(definitions[6010].Definition+invalidAbility,new string('A',64));
            var invalid=LocalCashAvatarCatalog.Parse(rows,changed,cases);Check.Equal(11,invalid.Prepare());
            Check.Throws<InvalidDataException>(()=>invalid.Resolve(character,7010,0,0,3));
        }
        Check.Equal((byte)48,catalog.Resolve(character with {Job=9},7003,0,48,3).AbilityId);
        Check.Throws<InvalidDataException>(()=>catalog.Resolve(character with {Job=1},7004,0,0,3));
        foreach(var (flag,model) in new (byte,byte)[]{(1,3),(0,1),(0,2),(0,4)})
            Check.Throws<InvalidDataException>(()=>catalog.Resolve(character,7004,flag,0,model));
        foreach(string bad in new[]{"0 0 0 0 0 0 0","0 0 0 2147483648 0 0 0","1 0 0 2970 0 0 0","0 1 0 2970 0 0 0","0 0 0 2970 0 0 2"})
        {
            var changed=new Dictionary<uint,(string Definition,string Hash)>(definitions);
            changed[6004]=(definitions[6004].Definition.Replace("0 0 0 2970 0 0 0",bad),new string('A',64));
            var invalid=LocalCashAvatarCatalog.Parse(rows,changed,cases);Check.Equal(11,invalid.Prepare());
            Check.Throws<InvalidDataException>(()=>invalid.Resolve(character,7004,0,0,3));
        }
        foreach(var (extra,coupons,bonuses) in new (string,string,string)[]
        {
            ("[buy restrict item]\n1 7004 101 1 1\n[/buy restrict item]\n","",""),
            ("[discount list]\n7004 50\n[/discount list]\n","",""),
            ("[buy only cera point]\n6004\n[/buy only cera point]\n","",""),
            ("","[coupon]\n1 7003 7004\n[/coupon]\n",""),
            ("","","[bonus]\n7004 1 25\n[/bonus]\n")
        })
        {
            var limited=LocalCashAvatarCatalog.Parse(rows+extra,definitions,cases,coupons,bonuses);
            Check.Equal(11,limited.Prepare());Check.Equal(2970u,limited.Resolve(character,7000,0,0,3).Cera);
            Check.Throws<InvalidDataException>(()=>limited.Resolve(character,7004,0,0,3));
        }
        Check.Throws<InvalidDataException>(()=>LocalCashAvatarCatalog.Parse(rows+"[discount list]\n7004\n[/discount list]\n",definitions,cases));
        Check.Throws<InvalidDataException>(()=>LocalCashAvatarRules.RequireOffer(KnownAvatarCatalog.Offer with {Cera=uint.MaxValue}));
        Check.Throws<InvalidDataException>(()=>LocalCashAvatarRules.RequireOffer(KnownAvatarCatalog.Offer with {Commodity=uint.MaxValue}));
        return Task.CompletedTask;
    }
    private static byte[] CashAvatarCore(uint quality)
    {
        byte[] core=new byte[153];BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),401500095);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),quality);core[11]=9;return core;
    }
    private static void AssertCashAvatars(LocalSpecialAssetsState state,int count)
    {
        Check.Equal(count,state.Items.Length);var identities=new HashSet<Guid>();
        foreach(var row in state.Items)
        {
            Check.Equal(CashAvatarTemplate,row.Template.TemplateId);Check.Equal(LocalSpecialItemKind.Avatar,row.Template.Kind);
            Check.Equal((byte)1,row.Location);Check.True(row.Slot<120+state.AvatarExpansion);Check.Equal(CashAvatarHash,row.Template.ResourceHash);
            Check.True(row.InstanceId!=Guid.Empty && identities.Add(row.InstanceId));
            var detail=row.Avatar??throw new InvalidDataException("Purchased avatar lacks its detail owner");
            Check.True(detail.DetailId!=Guid.Empty && identities.Add(detail.DetailId));
            Check.Equal(0,detail.Sockets.Length);Check.Equal(0,detail.Colors.Length);Check.Equal(0u,detail.Option);
            Check.True(row.Attributes.QualitySeed is >0 and <999999999);Check.Equal((ushort)9,row.Attributes.Durability);
            Check.True(row.Attributes.ExpiresAt is null);Check.Equal((byte)0,row.Attributes.Binding);
            Check.Bytes(CashAvatarCore(row.Attributes.QualitySeed),row.Core153.ToArray());
        }
    }
    private static void AssertCashAvatarBag(byte[] body,LocalSpecialAssetsState state)
    {
        Check.Equal(5+165*state.Items.Length,body.Length);var reader=new PacketReader(body);
        Check.Equal((byte)1,reader.U8());Check.Equal((ushort)0,reader.U16());Check.Equal((ushort)state.Items.Length,reader.U16());
        foreach(var row in state.Items.OrderBy(row=>row.Slot))
        {
            byte[] expected=CashAvatarCore(row.Attributes.QualitySeed);BinaryPrimitives.WriteUInt16LittleEndian(expected,row.Slot);
            // Core+6 projects remaining lifetime on the wire; permanent avatars use zero, not the stored quality seed.
            Check.True(row.Attributes.ExpiresAt is null);expected.AsSpan(6,4).Clear();
            Check.Bytes(expected,reader.Raw(153).ToArray());Check.Equal(0u,reader.U32());Check.Equal(0u,reader.U32());Check.Equal(0u,reader.U32());
        }
        reader.End();
    }
    private static byte[] CashAvatarMixedBody()
        =>Convert.FromHexString("0000030000FF00630000000000000000000000000903C7250200000000000000000000FF00630000000000000000000000");
    private static async Task SeedCashAvatar(CommerceTestDatabase path,long cera,int fullCount=0)
    {
        await Seed(path);
        Sql(path,$"UPDATE local_entry_accounts SET cera={cera+2970L*fullCount},asset_revision=asset_revision+1");
        if(fullCount==0)return;
        var store=(await path.OpenStoreAsync());await using var owner=new GameSession(8,new LocalCommerceExecutor(store,new CartCatalog(),new Items(),
            new LocalEntryExecutor(store,new Characters()),new KnownAvatarCatalog()));await Enter(owner);
        var ids=Enumerable.Repeat(140743u,fullCount).ToImmutableArray();
        var result=await Run(owner,new LocalCashBuyCommand(620,ids){Selections=ids.Select(id=>new LocalCashBuySelection(id,0,9,3)).ToImmutableArray()});
        Check.Equal(LocalCommerceStatus.CashBought,result.Result);Check.Equal(cera,result.Assets!.Cera);
        AssertCashAvatars(Account(owner).Selected!.Gameplay.SpecialAssets,fullCount);await owner.SubmitAsync(new LocalExitCommand(0));
    }
    private static async Task<LocalAssetsSnapshot> ReadCashAvatarPurchase(Fixture fixture,Socket socket,byte[] body,ushort sequence,
        long cera,uint ordinaryCount,int avatarCount,bool mixed=false)
    {
        await Send(socket,64,body,sequence);
        if(mixed)
        {
            Check.Bytes(CashCartAck(99,0,2),(await Expected(socket,1,64,sequence)).Body);
            byte[] avatarAck=CashCartAck(140743,1,2);avatarAck.AsSpan(2,4).Clear();Check.Bytes(avatarAck,(await Expected(socket,1,64,sequence)).Body);
            Check.Bytes(CashCartAck(99,2,2),(await Expected(socket,1,64,sequence)).Body);
        }
        else Check.Bytes(Convert.FromHexString("010000000000C72502000000000000000000000000000000"),(await Expected(socket,1,64,sequence)).Body);
        byte[] wallet=new byte[13];wallet[0]=1;BinaryPrimitives.WriteUInt32LittleEndian(wallet.AsSpan(1),checked((uint)cera));
        Check.Bytes(wallet,(await Expected(socket,0,53,sequence)).Body);AssertMileageSnapshot((await Expected(socket,0,413,sequence)).Body);AssertBag((await Expected(socket,0,13,sequence)).Body,500,ordinaryCount);
        byte[] avatarBag=(await Expected(socket,0,13,sequence)).Body;
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(cera,saved.Cera);Check.Equal(500L,saved.Gold);
        var profile=await fixture.Store.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
        var selected=profile.Selected??throw new InvalidDataException("Cold avatar profile omitted its selected character");
        AssertCashAvatars(selected.Gameplay.SpecialAssets,avatarCount);AssertCashAvatarBag(avatarBag,selected.Gameplay.SpecialAssets);
        Check.True(LocalSpecialAssetsRules.SameState(selected.Gameplay.SpecialAssets,fixture.Account.Selected!.Gameplay.SpecialAssets));
        await CashCartBarrier(socket,checked((ushort)(sequence+1000)));return saved;
    }
    private static async Task CashAvatarTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-avatar-tcp");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();await SeedCashAvatar(path,10000);
        LocalSpecialAssetsState committed;
        await using(var fixture=await Fixture.Create(folder,path,commerce:new CartCatalog(),avatars:new KnownAvatarCatalog()))
        {
            using(var socket=await fixture.Open())
            {
                await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
                var first=await ReadCashAvatarPurchase(fixture,socket,Convert.FromHexString(CashAvatarRequestHex),640,7030,0,1);
                Check.Equal(before.Revision+1,first.Revision);Check.Equal(before.AccountRevision+1,first.AccountRevision);
                string facts=CashCartFacts(path);var firstAvatar=fixture.Account.Selected!.Gameplay.SpecialAssets;
                var replay=await ReadCashAvatarPurchase(fixture,socket,Convert.FromHexString(CashAvatarRequestHex),640,7030,0,1);
                Check.True(LocalItemRules.SameAssets(first,replay));Check.Equal(facts,CashCartFacts(path));
                Check.True(LocalSpecialAssetsRules.SameState(firstAvatar,fixture.Account.Selected!.Gameplay.SpecialAssets));
                byte[] wrong=Convert.FromHexString(CashAvatarRequestHex);wrong[5]=8;
                await Send(socket,64,wrong,640);Check.Bytes(CashCartFailure(140743,20),(await Expected(socket,1,64,640)).Body);
                await CashCartBarrier(socket,641);Check.Equal(facts,CashCartFacts(path));
                var mixed=await ReadCashAvatarPurchase(fixture,socket,CashAvatarMixedBody(),642,4046,6,2,true);
                Check.Equal(first.Revision+1,mixed.Revision);Check.Equal(first.AccountRevision+1,mixed.AccountRevision);
                committed=fixture.Account.Selected!.Gameplay.SpecialAssets;
            }
            using var reconnect=await fixture.Open();await Enter(reconnect);
            var saved=await (await path.OpenStoreAsync()).ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
            Check.True(LocalSpecialAssetsRules.SameState(committed,saved.Selected!.Gameplay.SpecialAssets));
            // The same observed frame on a new owner is a legitimate new purchase.
            await ReadCashAvatarPurchase(fixture,reconnect,Convert.FromHexString(CashAvatarRequestHex),640,1076,6,3);
            committed=fixture.Account.Selected!.Gameplay.SpecialAssets;
        }
        await using(var cold=await Fixture.Create(folder,path,commerce:new CartCatalog(),avatars:new KnownAvatarCatalog()))
        {
            using var socket=await cold.Open();AssertBag((await Enter(socket)).Body,500,6);
            var saved=await (await path.OpenStoreAsync()).ReadLocalEntryAsync(cold.Account.OwnerGuid,cold.Account.Epoch,default);
            var selected=saved.Selected??throw new InvalidDataException("Restart avatar profile omitted its selected character");
            AssertCashAvatars(selected.Gameplay.SpecialAssets,3);Check.True(LocalSpecialAssetsRules.SameState(committed,selected.Gameplay.SpecialAssets));
            Check.Equal(1076L,(await cold.Store.ReadAssetsAsync(cold.Account,default)).Cera);
        }
    }
    private static async Task CashAvatarRejectedTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-avatar-rejected");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();await SeedCashAvatar(path,2969);
        await using(var fixture=await Fixture.Create(folder,path,commerce:new CartCatalog(),avatars:new KnownAvatarCatalog()))
        {
            using var socket=await fixture.Open();await Enter(socket);string facts=CashCartFacts(path);ushort sequence=660;
            var invalid=new List<(byte[],ushort)>{(Convert.FromHexString(CashAvatarRequestHex),11),(CashAvatarMixedBody(),11)};
            foreach(var (offset,value) in new (int,byte)[]{(5,8),(6,2),(6,4),(4,1)})
            {byte[] body=Convert.FromHexString(CashAvatarRequestHex);body[offset]=value;invalid.Add((body,20));}
            byte[] ordinary=Convert.FromHexString(CashAvatarRequestHex);ordinary[5]=255;ordinary[6]=0;invalid.Add((ordinary,20));
            foreach(var (body,error) in invalid)
            {
                await Send(socket,64,body,sequence);uint first=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(7));
                Check.Bytes(CashCartFailure(first,error),(await Expected(socket,1,64,sequence)).Body);
                await CashCartBarrier(socket,++sequence);Check.Equal(facts,CashCartFacts(path));Check.Equal(0,fixture.Account.Selected!.Gameplay.SpecialAssets.Items.Length);sequence++;
            }
        }
        string full=Path.Combine(Program.Work,"cash-avatar-full");Directory.CreateDirectory(full);await using var fullPath=await CommerceTestDatabase.CreateAsync();await SeedCashAvatar(fullPath,10000,120);
        await using var capacity=await Fixture.Create(full,fullPath,commerce:new CartCatalog(),avatars:new KnownAvatarCatalog());
        using var fullSocket=await capacity.Open();await Enter(fullSocket);string fullFacts=CashCartFacts(fullPath);
        await Send(fullSocket,64,CashAvatarMixedBody(),680);Check.Bytes(CashCartFailure(99,4),(await Expected(fullSocket,1,64,680)).Body);
        await CashCartBarrier(fullSocket,681);Check.Equal(fullFacts,CashCartFacts(fullPath));AssertCashAvatars(capacity.Account.Selected!.Gameplay.SpecialAssets,120);
        Check.Equal(0,LocalItemRules.All(await capacity.Store.ReadAssetsAsync(capacity.Account,default)).Length);
    }
    private static async Task CashAvatarRollbackTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-avatar-rollback");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();await SeedCashAvatar(path,10000);
        await using var fixture=await Fixture.Create(folder,path,commerce:new CartCatalog(),avatars:new KnownAvatarCatalog());using var socket=await fixture.Open();await Enter(socket);
        var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);string facts=CashCartFacts(path);
        Sql(path,"CREATE TRIGGER reject_avatar_mixed_second BEFORE INSERT ON local_item_assets FOR EACH ROW BEGIN IF NEW.location=0 AND NEW.slot=66 THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='avatar mixed rollback'; END IF; END");
        await Send(socket,64,CashAvatarMixedBody(),690);Check.Bytes(CashCartFailure(99,20),(await Expected(socket,1,64,690)).Body);
        await CashCartBarrier(socket,691);Check.Equal(facts,CashCartFacts(path));Check.Equal(0,fixture.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
        Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Sql(path,"DROP TRIGGER reject_avatar_mixed_second");
        var saved=await ReadCashAvatarPurchase(fixture,socket,CashAvatarMixedBody(),690,7016,6,1,true);
        Check.Equal(before.Revision+1,saved.Revision);Check.Equal(before.AccountRevision+1,saved.AccountRevision);
    }
}

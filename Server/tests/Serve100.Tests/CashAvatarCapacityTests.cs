using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CashAvatarCapacityTests
{
    private const string Definition="[name]\n`cargo display`\n[grade]\n1\n[rarity]\n2\n[stackable type]\n`[etc]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[impossible contents]\n`gift`\n[/impossible contents]\n";
    private static readonly uint[] Prices=Enumerable.Repeat(1980u,45).ToArray();
    private static string CatalogText=>"[item etc]\n"+string.Join("\n",LocalCashAvatarCapacityRules.Stages.Take(Prices.Length).Select((stage,i)=>
        $"{stage.Commodity} {stage.TemplateId} 1 0 0 {Prices[i]} `display` 0 0"))+"\n[/item etc]\n";
    private static Dictionary<uint,string> Definitions()=>LocalCashAvatarCapacityRules.Stages.ToDictionary(stage=>stage.TemplateId,_=>Definition);
    internal static ImmutableArray<LocalCashOffer> Offers=>LocalCashAvatarCapacityCatalog.Parse(CatalogText,Definitions());
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Avatar capacity MySQL cash service rollback immediate replay cold owner and maximum capacity",Storage);
        yield return("Avatar capacity real TCP64 immediate service has no coupon and projects saved capacity on replay and reconnect",CommerceIntegrationTests.AvatarCapacityTcp);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Avatar capacity forty-five native next stages strict payment source metadata and extra360 total480 wire",ResourcesAndWire);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF forty-five avatar-capacity cash services retain exact native source prices and stages",ActualResources);}

    private static Task ResourcesAndWire()
    {
        Check.Equal(45,Offers.Length);Check.Equal((ushort)8,Offers[0].TargetAvatarExpansion);
        Check.Equal((ushort)360,Offers[^1].TargetAvatarExpansion);
        foreach(string altered in new[]{CatalogText.Replace("2683901 1 0 0 1980","2683901 2 0 0 1980"),
            CatalogText.Replace("2683901 1 0 0 1980","2683901 1 1 0 1980"),CatalogText.Replace("2683901 1 0 0 1980","2683901 1 0 1 1980"),
            CatalogText.Replace("1980 `display` 0 0","1980 `display` 1 0"),CatalogText.Replace("1980 `display` 0 0","1980 `display` 0 1"),
            CatalogText.Replace("102644 2683901","102644 2683902"),CatalogText.Replace("1980 `display`","0 `display`"),
            CatalogText+"[discount list]\n102644 120\n[/discount list]\n",
            CatalogText+"[buy restrict item]\n9 102644 101 1 1\n[/buy restrict item]\n",
            CatalogText+"[buy only cera point]\n2683901\n[/buy only cera point]\n",
            CatalogText.Replace("[/item etc]","102644 2683901 1 0 0 1980 `duplicate` 0 0\n[/item etc]")})
            Check.Throws<InvalidDataException>(()=>LocalCashAvatarCapacityCatalog.Parse(altered,Definitions()));
        Check.Throws<InvalidDataException>(()=>LocalCashAvatarCapacityCatalog.Parse(CatalogText,Definitions(),"102644 1"));
        Check.Throws<InvalidDataException>(()=>LocalCashAvatarCapacityCatalog.Parse(CatalogText,Definitions(),coupons:"[coupon]\n1 2 102644\n[/coupon]\n"));
        foreach(string extra in new[]{"[usable period]\n7\n","[action type]\n`[unknown]`\n[/action type]\n","[required level]\n2\n"})
        {
            var definitions=Definitions();definitions[2683901]+=extra;
            Check.Throws<InvalidDataException>(()=>LocalCashAvatarCapacityCatalog.Parse(CatalogText,definitions));
        }
        var bad=Definitions();bad[2683901]=Definition.Replace("`[trade]`","`[account]`");
        Check.Throws<InvalidDataException>(()=>LocalCashAvatarCapacityCatalog.Parse(CatalogText,bad));
        Check.Equal(0,LocalCashAvatarCapacityCatalog.Parse("[item etc]\n[/item etc]\n",Definitions()).Length);
        Check.Bytes(Convert.FromHexString("0100000000"),LocalSpecialAssetsPackets.AvatarBag([]));
        Check.Bytes(Convert.FromHexString("0168000000"),LocalSpecialAssetsPackets.AvatarBag([],104));
        Check.Bytes(Convert.FromHexString("0168010000"),LocalSpecialAssetsPackets.AvatarBag([],360));
        Check.Bytes(Convert.FromHexString("0170010000"),LocalSpecialAssetsPackets.AvatarBag([],368));
        Check.Bytes(Convert.FromHexString("0108020000"),LocalSpecialAssetsPackets.AvatarBag([],520));
        Check.Throws<ProtocolException>(()=>LocalSpecialAssetsPackets.AvatarBag([],528));
        Check.Throws<ProtocolException>(()=>LocalSpecialAssetsPackets.AvatarBag([],7));
        var avatar=SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar,479);
        var view=Serve100.Host.LocalSpecialAssetsModule.ItemView(avatar);
        Check.Equal((ushort)479,BinaryPrimitives.ReadUInt16LittleEndian(LocalSpecialAssetsPackets.AvatarBag([view],360).AsSpan(5)));
        Check.Throws<ProtocolException>(()=>LocalSpecialAssetsPackets.AvatarBag([view],352));
        Check.Equal((ushort)479,LocalAvatarDyePackets.Read(Convert.FromHexString("4100DF01")).Avatar);
        Check.Throws<ProtocolException>(()=>LocalAvatarDyePackets.Read(Convert.FromHexString("4100E001")));
        return Task.CompletedTask;
    }

    internal sealed class Catalog:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>Offers.SingleOrDefault(offer=>offer.Commodity==commodity)
            ??throw new InvalidDataException("Unknown synthetic personal cargo service");
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter character,uint npc)=>throw new InvalidDataException();
        public uint SalePrice(uint template)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>throw new InvalidDataException();
    }
    internal sealed class NoPhysicalItems:ILocalItemTemplates
    {public LocalItemTemplate? Get(uint template)=>throw new InvalidOperationException("Avatar capacity service must not acquire its display template");}

    private static async Task Storage()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        Check.Equal((ushort)0,f.Account.Selected!.Gameplay.SpecialAssets.AvatarExpansion);
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:100000)),default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        foreach(var offer in Offers)
        {
            var stage=LocalCashAvatarCapacityRules.Stages.Single(stage=>stage.Commodity==offer.Commodity);
            var c=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with
                {SpecialAssets=f.Account.Selected!.Gameplay.SpecialAssets with {AvatarExpansion=stage.PreviousExpansion}}};
            var account=f.Account with {Selected=c,Characters=[c]};var plan=LocalCashAvatarCapacityRules.PlanPurchase(account,f.Assets,offer);
            Check.Equal(stage.Expansion,plan.Character.Gameplay.SpecialAssets.AvatarExpansion);Check.Equal(f.Assets.Cera-offer.Cera,plan.Assets.Cera);
            LocalCashAvatarCapacityRules.ValidateTransition(account,f.Assets,plan.Character,plan.Assets);
            foreach(var forged in new[]{plan.Assets with {Cera=f.Assets.Cera},plan.Assets with {Gold=f.Assets.Gold+1}})
                Check.Throws<InvalidDataException>(()=>LocalCashAvatarCapacityRules.ValidateTransition(account,f.Assets,plan.Character,forged));
            foreach(var altered in new[]{offer with {Count=2},offer with {TemplateId=0},offer with {TargetAvatarExpansion=0},
                offer with {TargetPersonalCargoCapacity=40},offer with {TargetAccountCargoCapacity=16},offer with {BonusItems=[new(10,1)]}})
                Check.Throws<InvalidDataException>(()=>LocalCashAvatarCapacityRules.PlanPurchase(account,f.Assets,altered));
        }
        var executor=new LocalCommerceExecutor(f.AssetsStore,new Catalog(),new NoPhysicalItems(),new FoundationExecutor());LocalCommerceReplay? replay=null;
        async Task<LocalCommerceOutcome> Buy(ushort sequence,LocalCashOffer offer)
        {
            var context=f.Context();if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var effect=await executor.ExecuteAsync(new LocalCashBuyCommand(sequence,offer.Commodity),context,default);
            using var prepared=effect.Prepared;var publication=prepared?.Success??effect;if(prepared?.Commit() is {} failure)publication=failure;
            var outcome=(LocalCommerceOutcome)publication.Outcome!;
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;replay=outcome.Replay;}
            return outcome;
        }
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(1,Offers[1])).Result);
        var first=await Buy(2,Offers[0]);Check.Equal(LocalCommerceStatus.CashBought,first.Result);Check.True(first.Grants.IsEmpty);
        Check.Equal((ushort)8,f.Account.Selected!.Gameplay.SpecialAssets.AvatarExpansion);Check.Equal(98020L,f.Assets.Cera);
        long revision=f.Assets.Revision;Check.Equal(LocalCommerceStatus.Replayed,(await Buy(2,Offers[0])).Result);Check.Equal(revision,f.Assets.Revision);
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(3,Offers[0])).Result);
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_avatar_capacity BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN
                IF JSON_EXTRACT(CONVERT(NEW.gameplay_json USING utf8mb4),'$.SpecialAssets.AvatarExpansion')=16 THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic avatar capacity rollback';
                END IF;
            END
            """);
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Buy(4,Offers[1])).Result);
        var saved=await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        Check.Equal((ushort)8,saved.Selected!.Gameplay.SpecialAssets.AvatarExpansion);Check.Equal(98020L,(await f.AssetsStore.ReadAssetsAsync(saved,default)).Cera);
        await f.ExecuteMySqlAsync("DROP TRIGGER reject_avatar_capacity");await f.Reconnect(Guid.NewGuid());replay=null;
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(2,Offers[0])).Result);
        foreach(var offer in Offers.Skip(1))Check.Equal(LocalCommerceStatus.CashBought,(await Buy(checked((ushort)offer.TargetAvatarExpansion),offer)).Result);
        Check.Equal((ushort)360,f.Account.Selected!.Gameplay.SpecialAssets.AvatarExpansion);Check.Equal(10900L,f.Assets.Cera);
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(999,Offers[^1])).Result);Check.Equal(0,LocalItemRules.All(f.Assets).Length);
        var grant=LocalGiftSpecialRewards.Avatar(new(SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar),
            ImmutableDictionary<byte,ushort>.Empty.Add(2,ushort.MaxValue)),2,DateTimeOffset.UtcNow);
        var profile=LocalSpecialAssetsRules.PlanGrant(f.Account.Selected!.Gameplay,[grant]);await f.Save(f.Account.Selected! with {Gameplay=profile});
        var source=f.Account.Selected!.Gameplay.SpecialAssets.Items.Single();
        var move=LocalSpecialMoveRules.Plan(f.Account,f.Account.Selected.Gameplay,
            new(10,1,0,source.Template.TemplateId,0,1,479,0,0,uint.MaxValue,0,0));
        await f.Save(f.Account.Selected! with {Gameplay=move.Next});await f.Reconnect(Guid.NewGuid());
        var restored=f.Account.Selected!.Gameplay.SpecialAssets;Check.Equal((ushort)360,restored.AvatarExpansion);
        Check.True(LocalSpecialAssetsRules.Same(source with {Slot=479},restored.Items.Single()));
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.Validate(restored with {AvatarExpansion=352}));
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(f.Account,f.Account.Selected.Gameplay,
            new(11,1,479,source.Template.TemplateId,0,1,480,0,0,uint.MaxValue,0,0)));
    }

    private static Task ActualResources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var index=provider.ReadIndex("stackable",1024*1024);var definitions=LocalCashAvatarCapacityRules.Stages.Take(Prices.Length).ToDictionary(stage=>stage.TemplateId,
            stage=>provider.ReadText(index.Entries[stage.TemplateId],1024*1024));
        var offers=LocalCashAvatarCapacityCatalog.Parse(provider.ReadCommerceText("etc/(r)cerashop.etc"),definitions,
            provider.ReadText("etc/chn_cerashop_multibonus.etc",1024*1024),provider.ReadText("etc/chn_coupon.etc",1024*1024));
        Check.Equal(45,offers.Length);
        foreach(var pair in offers.Select((offer,i)=>(offer,i)))
        {Check.Equal(Prices[pair.i],pair.offer.Cera);Check.Equal(LocalCashAvatarCapacityRules.Stages[pair.i].Expansion,pair.offer.TargetAvatarExpansion);}
        return Task.CompletedTask;
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task AvatarCapacityTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-avatar-capacity-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);Sql(path,"UPDATE local_entry_accounts SET cera=100000");
        await using var f=await Fixture.Create(folder,path,townMail:true,commerce:new CashAvatarCapacityTests.Catalog(),items:new CashAvatarCapacityTests.NoPhysicalItems());
        using(var socket=await f.Open())
        {
            Check.Bytes(Convert.FromHexString("0100000000"),await EnterAvatarCapacity(socket));
            byte[] request=new PacketWriter().U8(0).U8(0).U8(1).U8(0).U8(0).U8(255).U8(0).U32(102644).U8(0).U8(0).U32(0).U16(0).Bytes();
            await Send(socket,64,request,55);var ack=await Expected(socket,1,64,55);Check.Bytes(LocalCommercePackets.CashBought(102644),ack.Body);
            await Expected(socket,0,53,55);AssertMileageSnapshot((await Expected(socket,0,413,55)).Body);var bag=await Expected(socket,0,13,55);Check.Equal((byte)0,bag.Body[0]);
            var avatars=await Expected(socket,0,13,55);Check.Bytes(Convert.FromHexString("0108000000"),avatars.Body);
            long revision=f.Account.Selected!.Revision;
            await Send(socket,64,request,55);Check.Bytes(ack.Body,(await Expected(socket,1,64,55)).Body);await Expected(socket,0,53,55);AssertMileageSnapshot((await Expected(socket,0,413,55)).Body);
            Check.Bytes(bag.Body,(await Expected(socket,0,13,55)).Body);Check.Bytes(avatars.Body,(await Expected(socket,0,13,55)).Body);Check.Equal(revision,f.Account.Selected!.Revision);
            Check.Equal((ushort)8,f.Account.Selected!.Gameplay.SpecialAssets.AvatarExpansion);
            Check.Equal(98020L,(await f.Store.ReadAssetsAsync(f.Account,default)).Cera);Check.True(f.Account.Selected.Gameplay.SpecialAssets.Items.IsEmpty);
        }
        using var cold=await f.Open();Check.Bytes(Convert.FromHexString("0108000000"),await EnterAvatarCapacity(cold));
        Check.Equal((ushort)8,f.Account.Selected!.Gameplay.SpecialAssets.AvatarExpansion);Check.Equal(98020L,(await f.Store.ReadAssetsAsync(f.Account,default)).Cera);
    }
    private static async Task<byte[]> EnterAvatarCapacity(Socket socket)
    {
        await Send(socket,8,[255,255,2],1);await Expected(socket,0,2,1);await Send(socket,4,[0,0],10);await Until(socket,0,1378);
        await Send(socket,143,Convert.FromHexString("002400000001"),11);await Until(socket,0,13);
        await Expected(socket,0,14,11);await Expected(socket,0,53,11);AssertMileageSnapshot((await Expected(socket,0,413,11)).Body);await Expected(socket,0,13,11);
        var avatar=await Expected(socket,0,13,11);Check.Equal((byte)1,avatar.Body[0]);
        foreach(ushort opcode in new ushort[]{13,105,14,14,14})await Expected(socket,0,opcode,11);
        // This fixture has no mail, unlike the older shared town-mail fixture.
        Check.Bytes(new byte[6],(await Expected(socket,0,97,11)).Body);Check.Bytes([0,0],(await Expected(socket,0,99,11)).Body);
        await Send(socket,120,[],12);await Expected(socket,1,120,12);await Expected(socket,0,2,12);return avatar.Body;
    }
}

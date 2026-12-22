using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CashCargoTests
{
    private const string Definition="[name]\n`cargo display`\n[grade]\n1\n[rarity]\n2\n[stackable type]\n`[etc]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[all]`\n[/usable job]\n[minimum level]\n1\n[impossible contents]\n`gift`\n[/impossible contents]\n";
    private static readonly uint[] Prices=[120,240,480,960,1920,2100,2100,2250,2500,3000,4000,6000,9000,13000,18000];
    private static string CatalogText=>"[item etc]\n"+string.Join("\n",LocalCashCargoRules.Stages.Select((stage,i)=>
        $"{stage.Commodity} {stage.TemplateId} 1 0 0 {Prices[i]} `display` 0 0"))+"\n[/item etc]\n";
    private static Dictionary<uint,string> Definitions()=>LocalCashCargoRules.Stages.ToDictionary(stage=>stage.TemplateId,_=>Definition);
    internal static ImmutableArray<LocalCashOffer> Offers=>LocalCashCargoCatalog.Parse(CatalogText,Definitions());
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Personal cargo MySQL cash service rollback immediate replay cold owner and maximum capacity",Storage);
        yield return("Personal cargo real TCP64 immediate service has no coupon and projects saved capacity on replay and reconnect",CommerceIntegrationTests.PersonalCargoTcp);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Personal cargo fifteen native next stages strict payment source metadata and absolute264 wire",ResourcesAndWire);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF fifteen personal-cargo cash services retain exact native source prices and stages",ActualResources);}

    private static Task ResourcesAndWire()
    {
        Check.Equal(15,Offers.Length);Check.Equal((ushort)40,Offers[0].TargetPersonalCargoCapacity);
        const string initial="[item etc]\n100063 50 1 0 0 1 `display` 0 0\n[/item etc]\n";
        var firstDefinition=new Dictionary<uint,string>{{50,Definition}};
        Check.Equal(0,LocalCashCargoCatalog.Parse(initial,firstDefinition).Length);
        var first=LocalCashCargoCatalog.Parse(initial,firstDefinition,includeExtendedStages:true).Single();
        var (owner,seed)=AvatarServiceTestSeed.Empty();
        owner=owner with {Cera=1};
        var original=seed with {PersonalCargoCapacity=8,Cera=1};
        var expanded=LocalCashCargoRules.PlanPurchase(owner,original,first);
        Check.Equal((ushort)24,expanded.PersonalCargoCapacity);
        Check.Equal(0L,(long)expanded.Cera);
        Check.Equal(original.Items.Length,expanded.Items.Length);
        Check.Throws<InvalidDataException>(()=>LocalCashCargoRules.PlanPurchase(owner with {Cera=0},original with {Cera=0},first));
        Check.Throws<InvalidDataException>(()=>LocalCashCargoRules.PlanPurchase(owner,expanded with {Cera=1},first));
        Check.Throws<InvalidDataException>(()=>LocalCashCargoCatalog.Parse(initial.Replace("100063 50","100063 57"),firstDefinition,includeExtendedStages:true));
        Check.Equal((ushort)40,LocalCashCargoRules.PlanPurchase(owner with {Cera=120},expanded with {Cera=120},Offers[0]).PersonalCargoCapacity);
        Check.Equal((ushort)264,Offers[^1].TargetPersonalCargoCapacity);
        foreach(string altered in new[]{CatalogText.Replace("57 1 0 0 120","57 2 0 0 120"),
            CatalogText.Replace("57 1 0 0 120","57 1 1 0 120"),CatalogText.Replace("57 1 0 0 120","57 1 0 1 120"),
            CatalogText.Replace("120 `display` 0 0","120 `display` 1 0"),CatalogText.Replace("120 `display` 0 0","120 `display` 0 1"),
            CatalogText.Replace("100064 57","100064 58"),CatalogText.Replace("120 `display`","0 `display`"),
            CatalogText+"[discount list]\n100064 120\n[/discount list]\n",
            CatalogText+"[buy restrict item]\n9 100064 101 1 1\n[/buy restrict item]\n",
            CatalogText+"[buy only cera point]\n57\n[/buy only cera point]\n",
            CatalogText.Replace("[/item etc]","100064 57 1 0 0 120 `duplicate` 0 0\n[/item etc]")})
            Check.Throws<InvalidDataException>(()=>LocalCashCargoCatalog.Parse(altered,Definitions()));
        Check.Throws<InvalidDataException>(()=>LocalCashCargoCatalog.Parse(CatalogText,Definitions(),"100064 1"));
        Check.Throws<InvalidDataException>(()=>LocalCashCargoCatalog.Parse(CatalogText,Definitions(),coupons:"[coupon]\n1 2 100064\n[/coupon]\n"));
        foreach(string extra in new[]{"[usable period]\n7\n","[action type]\n`[unknown]`\n[/action type]\n","[required level]\n2\n"})
        {
            var definitions=Definitions();definitions[57]+=extra;
            Check.Throws<InvalidDataException>(()=>LocalCashCargoCatalog.Parse(CatalogText,definitions));
        }
        var bad=Definitions();bad[57]=Definition.Replace("`[trade]`","`[account]`");
        Check.Throws<InvalidDataException>(()=>LocalCashCargoCatalog.Parse(CatalogText,bad));
        Check.Equal(0,LocalCashCargoCatalog.Parse("[item etc]\n[/item etc]\n",Definitions()).Length);
        Check.Bytes(Convert.FromHexString("029800000000"),LocalAssetsPackets.Cargo(2,152,[]));
        Check.Bytes(Convert.FromHexString("020801000000"),LocalAssetsPackets.Cargo(2,264,[]));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.Cargo(2,265,[]));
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
    {public LocalItemTemplate? Get(uint template)=>throw new InvalidOperationException("Personal cargo service must not acquire its display template");}

    private static async Task Storage()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Cera:100000)),default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        Check.Equal((ushort)152,f.Assets.PersonalCargoCapacity);
        foreach(var offer in Offers)
        {
            var stage=LocalCashCargoRules.Stages.Single(stage=>stage.Commodity==offer.Commodity);
            var before=f.Assets with {PersonalCargoCapacity=stage.PreviousCapacity};
            var next=LocalCashCargoRules.PlanPurchase(f.Account,before,offer);
            Check.Equal(stage.Capacity,next.PersonalCargoCapacity);Check.Equal(before.Cera-offer.Cera,next.Cera);
            Check.True(LocalItemRules.SameAssets(before,next with {Cera=before.Cera,PersonalCargoCapacity=before.PersonalCargoCapacity}));
            LocalCashCargoRules.ValidateTransition(f.Account,before,f.Account.Selected!,next);
            foreach(var forged in new[]{next with {Cera=before.Cera},next with {Gold=before.Gold+1}})
                Check.Throws<InvalidDataException>(()=>LocalCashCargoRules.ValidateTransition(f.Account,before,f.Account.Selected!,forged));
            Check.Throws<InvalidDataException>(()=>LocalCashCargoRules.PlanPurchase(f.Account,before,offer with {Count=2}));
            Check.Throws<InvalidDataException>(()=>LocalCashCargoRules.PlanPurchase(f.Account,before,offer with {TemplateId=0}));
            Check.Throws<InvalidDataException>(()=>LocalCashCargoRules.PlanPurchase(f.Account,before,offer with {TargetPersonalCargoCapacity=0}));
            Check.Throws<InvalidDataException>(()=>LocalCashCargoRules.PlanPurchase(f.Account,before with {PersonalCargoCapacity=stage.Capacity},offer));
        }
        var executor=new LocalCommerceExecutor(f.AssetsStore,new Catalog(),new NoPhysicalItems(),new FoundationExecutor());
        LocalCommerceReplay? replay=null;
        async Task<LocalCommerceOutcome> Buy(ushort sequence,uint commodity)
        {
            var context=f.Context();if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var effect=await executor.ExecuteAsync(new LocalCashBuyCommand(sequence,commodity),context,default);
            using var prepared=effect.Prepared;var publication=prepared?.Success??effect;
            if(prepared?.Commit() is {} failure)publication=failure;
            var outcome=(LocalCommerceOutcome)publication.Outcome!;
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;replay=outcome.Replay;}
            return outcome;
        }
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(1,103663)).Result);
        var first=await Buy(2,103662);Check.Equal(LocalCommerceStatus.CashBought,first.Result);
        Check.Equal((ushort)168,f.Assets.PersonalCargoCapacity);Check.Equal(97500L,f.Assets.Cera);Check.True(first.Grants.IsEmpty);
        long revision=f.Assets.Revision;var again=await Buy(2,103662);Check.Equal(LocalCommerceStatus.Replayed,again.Result);Check.Equal(revision,f.Assets.Revision);
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(3,103662)).Result);
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_personal_capacity BEFORE UPDATE ON local_entry_characters FOR EACH ROW
            BEGIN
                IF NEW.personal_capacity_100=184 THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic cargo rollback';
                END IF;
            END
            """);
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Buy(4,103663)).Result);
        var restored=await f.AssetsStore.ReadAssetsAsync(f.Account,default);Check.Equal((ushort)168,restored.PersonalCargoCapacity);Check.Equal(97500L,restored.Cera);Check.Equal(revision,restored.Revision);
        await f.ExecuteMySqlAsync("DROP TRIGGER reject_personal_capacity");await f.Reconnect(Guid.NewGuid());replay=null;
        Check.Equal((ushort)168,f.Assets.PersonalCargoCapacity);Check.Equal(LocalCommerceStatus.Rejected,(await Buy(2,103662)).Result);
        foreach(var offer in Offers.Where(offer=>offer.TargetPersonalCargoCapacity>168))
            Check.Equal(LocalCommerceStatus.CashBought,(await Buy(checked((ushort)offer.TargetPersonalCargoCapacity),offer.Commodity)).Result);
        Check.Equal((ushort)264,f.Assets.PersonalCargoCapacity);Check.Equal(44500L,f.Assets.Cera);Check.Equal(0,LocalItemRules.All(f.Assets).Length);
        Check.Equal(LocalCommerceStatus.Rejected,(await Buy(999,104892)).Result);
        await f.Reconnect(Guid.NewGuid());Check.Equal((ushort)264,f.Assets.PersonalCargoCapacity);Check.Equal(44500L,f.Assets.Cera);
    }

    private static Task ActualResources()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var index=provider.ReadIndex("stackable",1024*1024);var definitions=LocalCashCargoRules.Stages.ToDictionary(stage=>stage.TemplateId,
            stage=>provider.ReadText(index.Entries[stage.TemplateId],1024*1024));
        var offers=LocalCashCargoCatalog.Parse(provider.ReadCommerceText("etc/(r)cerashop.etc"),definitions,
            provider.ReadText("etc/chn_cerashop_multibonus.etc",1024*1024),provider.ReadText("etc/chn_coupon.etc",1024*1024));
        Check.Equal(15,offers.Length);
        foreach(var pair in offers.Select((offer,i)=>(offer,i)))
        {Check.Equal(Prices[pair.i],pair.offer.Cera);Check.Equal(LocalCashCargoRules.Stages[pair.i].Capacity,pair.offer.TargetPersonalCargoCapacity);}
        return Task.CompletedTask;
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task PersonalCargoTcp()
    {
        string folder=Path.Combine(Program.Work,"cash-cargo-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        await using var path=await CommerceTestDatabase.CreateAsync();await Seed(path);Sql(path,"UPDATE local_entry_accounts SET cera=100000");
        await using var f=await Fixture.Create(folder,path,commerce:new CashCargoTests.Catalog(),items:new CashCargoTests.NoPhysicalItems());
        using(var socket=await f.Open())
        {
            await Enter(socket);
            byte[] request=new PacketWriter().U8(0).U8(0).U8(1).U8(0).U8(0).U8(255).U8(0).U32(103662).U8(0).U8(0).U32(0).U16(0).Bytes();
            await Send(socket,64,request,55);var ack=await Expected(socket,1,64,55);Check.Bytes(LocalCommercePackets.CashBought(103662),ack.Body);
            await Expected(socket,0,53,55);AssertMileageSnapshot((await Expected(socket,0,413,55)).Body);var bag=await Expected(socket,0,13,55);Check.Equal((byte)0,bag.Body[0]);Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(bag.Body.AsSpan(3)));
            var cargo=await Expected(socket,0,13,55);Check.Bytes(Convert.FromHexString("02A800000000"),cargo.Body);
            long revision=f.Account.Selected!.Revision;
            await Send(socket,64,request,55);Check.Bytes(ack.Body,(await Expected(socket,1,64,55)).Body);await Expected(socket,0,53,55);AssertMileageSnapshot((await Expected(socket,0,413,55)).Body);
            Check.Bytes(bag.Body,(await Expected(socket,0,13,55)).Body);Check.Bytes(cargo.Body,(await Expected(socket,0,13,55)).Body);Check.Equal(revision,f.Account.Selected!.Revision);
            var saved=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal((ushort)168,saved.PersonalCargoCapacity);Check.Equal(97500L,saved.Cera);Check.Equal(0,LocalItemRules.All(saved).Length);
        }
        using var cold=await f.Open();await Enter(cold);var restored=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.Equal((ushort)168,restored.PersonalCargoCapacity);Check.Equal(97500L,restored.Cera);
    }
}

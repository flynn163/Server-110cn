using System.Buffers.Binary;
using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Tests;
internal static partial class LocalQualityBoxTests
{
    private static readonly string Hash=new('A',64);
    // 2683895 declares `[usable equip type] [weapon]`; the two `[fixed probability kaleido]`
    // event boxes list every worn ordinary type but omit the title.
    private sealed class EventCatalog:ILocalQualityBoxCatalog
    {
        public LocalItemTemplate Weapon=new(1001,LocalItemKind.Weapon,9,64,12,1,100,1,1,Hash){WeaponQualification=LocalWeaponQualification.None};
        public LocalItemTemplate Armor=new(1002,LocalItemKind.Equipment,9,64,15,1,100,1,ushort.MaxValue,Hash){WornSlotIsNative=true};
        public LocalItemTemplate Title=new(1003,LocalItemKind.Equipment,9,64,13,1,100,1,ushort.MaxValue,Hash){WornSlotIsNative=true};
        public LocalItemTemplate WeaponBox=new(2683895,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public LocalItemTemplate Silver=new(490013009,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public LocalItemTemplate Gold=new(490013699,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        private LocalItemTemplate[] Boxes=>[WeaponBox,Silver,Gold];
        private LocalItemTemplate[] Gears=>[Weapon,Armor,Title];
        public LocalItemTemplate? Source(uint id)=>Boxes.SingleOrDefault(x=>x.TemplateId==id);
        public LocalItemTemplate? Target(uint id)=>Gears.SingleOrDefault(x=>x.TemplateId==id);
    }
    private sealed class Catalog:ILocalQualityBoxCatalog
    {
        public LocalItemTemplate Equipment=new(1001,LocalItemKind.Equipment,9,64,14,1,100,1,ushort.MaxValue,Hash){WornSlotIsNative=true};
        public LocalItemTemplate Material=new(15,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash);
        public LocalItemTemplate? Source(uint id)=>id==Material.TemplateId?Material:null;
        public LocalItemTemplate? Target(uint id)=>id==Equipment.TemplateId?Equipment:null;
        public LocalQualityBoxTargetFacts Facts=new(Hash,2,0,0);
        public LocalQualityBoxTargetFacts? TargetFacts(uint id)=>id==Equipment.TemplateId?Facts:null;
    }
    private sealed class MythicCatalog:ILocalQualityBoxCatalog
    {
        public LocalItemTemplate Equipment=new(1001,LocalItemKind.Equipment,9,64,14,1,100,100,ushort.MaxValue,Hash)
            {WornSlotIsNative=true,MythologyHash=Hash,MythologyOptions=3};
        public LocalItemTemplate Grade=new(15,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public LocalItemTemplate Box=new(490017880,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public LocalItemTemplate WeaponBox=new(2683895,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash){PvfGiftItem=true};
        public LocalItemTemplate? Source(uint id)=>id==Grade.TemplateId?Grade:id==WeaponBox.TemplateId?WeaponBox:null;
        public LocalItemTemplate? MythologySource(uint id)=>id==Box.TemplateId?Box:null;
        public LocalItemTemplate? Target(uint id)=>id==Equipment.TemplateId?Equipment:null;
        public LocalMythologyState? RerollMythology(LocalItemTemplate template,LocalMythologyState state,ushort slot,uint seed)
        {
            if(slot>=3)return null;
            var values=state.Bytes();values[slot]=(byte)(7+slot);
            return new(Hash,3,values[0],values[1],values[2]);
        }
        public LocalMythologyState? RerollAllMythology(LocalItemTemplate template,LocalMythologyState state,uint seed)=>new(Hash,3,7,8,9);
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B58 craft mythic instances follow template levels and reject mismatched profiles and tails",MythicLevels);
        yield return("110CN B58 craft level 105 mythic gear can be worn but a second mythic still cannot",MythicWear105);
        yield return("Quality81 native ten-byte request mythology1733 and native ACKs",Wire);
        yield return("Quality81 and mythology1733 mythic attribute reroll grade preservation and guards",Mythology);
        yield return("Quality81 legacy mythology target without variant metadata grade preservation",Legacy);
        yield return("Quality81 legacy special equipment durability template compatibility and preservation",LegacySpecialDurability);
        yield return("Mythology1733 ordinary quality box rerolls all attributes preserves grade and debits its own source",OrdinaryMythology);
        yield return("Quality81 event gold weapon silver and gold boxes target scope top grade",EventFamily);
        yield return("Quality81 event silver490709514 source declaration and mutation guards",EventVariantSource);
        yield return("Quality81 event silver490709514 grade scope rarity level and operation guards",EventVariantRules);
        yield return("Quality81 archer weapon restored from weapon table matches ArcherPermitted target",ArcherWeaponFromWeaponCompatibility);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("110CN B58 craft MySQL level 105 mythic reroll rollback commit and cold read",MythicStorage105);
        yield return("Weiyang quality box uses the real Selected owner and scopes replay to its temporary area",WeiyangTownUse);
        yield return("Quality81 exact seed mutation guards title and forged proof",Rules);
        yield return("Quality81 source debit and seed same SQL rollback replay and cold reconnect",Storage);
        yield return("Quality81 owner handler committed failure replay ACK then target snapshot",Handler);
        yield return("Quality81 master rarity and production qualifiers exact preserved options rollback cold restore",SpecialFamily);
        yield return("Quality81 gold special equipment target scope expiry last-source rollback and persistence",GoldFamily);
        yield return("Quality81 ordinary source rejects non-zero mode without asset changes",ModeGuard);
        yield return("Quality81 three event sources reject non-zero mode without asset changes",EventModeGuard);
        yield return("Quality81 mythology source accepts non-zero attribute ordinal and rejects out of range",MythologyMode);
        yield return("Mythology1733 and1826 host frame order ACK and failed-send replay",MythologyHost);
        yield return("Mythology1733 ordinary quality box SQL rollback host replay and cold restore",OrdinaryMythologyHost);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        var pvf=Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        var profile=Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if(File.Exists(pvf)&&File.Exists(profile))
            yield return("110CN B58 craft actual PVF level 105 mythic three and four option generation and C1733 reroll",()=>MythicResource105(pvf,profile));
        yield return("Actual100 quality and mythology sources full resource and target qualifiers",Actual);
        yield return("Actual100 quality silver490709514 source and level100 equipment preparation",ActualEventVariant);
        yield return("Actual100 metadata batch preserves serial sale quality mail and drop candidates at concurrency4 6 8",ActualMetadataBatch);
    }
    private static Task Wire()
    {
        var body=new byte[10];BinaryPrimitives.WriteUInt16LittleEndian(body,35);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),500000001);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6),69);
        var request=LocalQualityBoxPackets.Read(body);
        Check.Equal((ushort)35,request.TargetSlot);Check.Equal(500000001u,request.TargetTemplate);Check.Equal((ushort)69,request.SourceSlot);Check.Equal((ushort)0,request.Mode);
        body[8]=2;Check.Equal((ushort)2,LocalQualityBoxPackets.Read(body).Mode);
        Check.Bytes(Convert.FromHexString("014500020000000200"),LocalQualityBoxPackets.Accepted(69,2));
        Check.Bytes(Convert.FromHexString("001300"),LocalQualityBoxPackets.Rejected());
        Check.Bytes(Convert.FromHexString("01"),LocalQualityBoxPackets.MythologyAccepted());
        foreach(int length in new[]{0,4,8,9,11,12,16})Check.Throws<ProtocolException>(()=>LocalQualityBoxPackets.Read(new byte[length]));
        var mythology=LocalQualityBoxPackets.ReadMythology(Convert.FromHexString("23004500"));
        Check.Equal((ushort)35,mythology.TargetSlot);Check.Equal((ushort)69,mythology.SourceSlot);
        foreach(int length in new[]{0,1,3,5,8})Check.Throws<ProtocolException>(()=>LocalQualityBoxPackets.ReadMythology(new byte[length]));
        // The live client sent these exact five-byte bodies when the single-attribute box was
        // confirmed; its ordinal is zero-based (00 selects the first attribute).
        var single=LocalQualityBoxPackets.ReadMythologySingle(Convert.FromHexString("1A00030001"));
        Check.Equal((ushort)26,single.TargetSlot);Check.Equal((ushort)3,single.SourceSlot);Check.Equal((byte)1,single.Option);
        var first=LocalQualityBoxPackets.ReadMythologySingle(Convert.FromHexString("1A00030000"));
        Check.Equal((byte)0,first.Option);
        foreach(int length in new[]{0,1,3,4,6,9,10})Check.Throws<ProtocolException>(()=>LocalQualityBoxPackets.ReadMythologySingle(new byte[length]));
        return Task.CompletedTask;
    }
    private static LocalItemAsset Target(LocalAssetsSnapshot a)=>LocalItemRules.All(a).Single(x=>x.Template.TemplateId==1001);
    private static LocalItemAsset Source(LocalAssetsSnapshot a)=>LocalItemRules.All(a).Single(x=>LocalQualityBoxCatalog.SourceIds.Contains(x.Template.TemplateId));
    private static LocalQualityBoxCommand Request(LocalAssetsSnapshot a)=>new(81,Target(a).Slot,1001,Source(a).Slot,0);
    private static async Task<(QuestCinematicTests.Fixture F,Catalog C)> Create(uint material=15)
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            var c=new Catalog();c.Material=c.Material with {TemplateId=material};
            if(material==490000155){c.Material=c.Material with {StackLimit=1,PvfGiftItem=true,RelativeLifetimeSeconds=7*86400};c.Equipment=c.Equipment with {WornSlot=22};}
            var now=DateTimeOffset.UtcNow;
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(c.Equipment,1,now,8123),LocalGiftBoxRules.Grant(c.Material,material==490000155?1u:3u,now));
            using(var writer=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {writer.Commit();f.Account=writer.ProposedAccount;f.Assets=writer.ProposedAssets;}
            return(f,c);
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) PlanningInputs(byte level,params LocalAssetGrant[] grants)
    {
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character=new LocalCharacter(1,0,"Cinema",0,level,1,1,template.Stats,39,0,2000,240,5,0,template.SourceHash)
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]);
        var draft=LocalAssetsRules.PlanGrant(account,empty,grants);
        return(account,LocalItemRules.WithItems(draft,LocalItemRules.All(draft).Select(item=>item with {InstanceId=Guid.NewGuid()})));
    }
    private static async Task WeiyangTownUse()
    {
        var(f,c)=await Create();await using var fixture=f;
        await f.Save(f.Account.Selected! with {Level=100});
        await f.ExecuteMySqlAsync("UPDATE local_entry_accounts SET phase=2 WHERE account='local'");
        f.Account=f.Account with {Phase=LocalEntryPhase.Selected};
        var saved=LocalTownRules.Point(f.Account.Selected!);var request=Request(f.Assets);
        var executor=new LocalQualityBoxExecutor(f.AssetsStore,c,new FoundationExecutor(),draw:_=>321);
        LocalQualityBoxReplay? replay=null;
        foreach(ushort area in new ushort[]{0,1,2})
        {
            var context=f.Context();var modules=context.Snapshot.Modules!
                .SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(126,area,500,330,5)){SpecialChannelId=69});
            if(replay is not null)modules=modules.SetItem(typeof(LocalQualityBoxReplay),replay);
            context=context with {Snapshot=context.Snapshot with {Modules=modules}};
            var effect=await executor.ExecuteAsync(request,context,default);
            using var prepared=effect.Prepared;
            Check.True(prepared is not null,(effect.Outcome as LocalQualityBoxOutcome)?.Reason??"Missing channel quality write");
            Check.True(prepared!.Commit() is null);
            var result=(LocalQualityBoxOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalQualityBoxStatus.Used,result.Result);
            f.Account=result.Account;f.Assets=result.Assets!;replay=result.Replay;
            Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);Check.Equal(saved,LocalTownRules.Point(f.Account.Selected!));
            Check.Equal(322u,Target(f.Assets).Attributes.QualitySeed);
        }
        Check.True(!LocalItemRules.All(f.Assets).Any(row=>row.Template.TemplateId==c.Material.TemplateId));
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
    }

    private static async Task Rules()
    {
        var(f,c)=await Create();await using var fixture=f;var before=f.Assets;var target=Target(before);var request=Request(before);long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var plan=LocalQualityBoxRules.Plan(f.Account,before,request,c,now,98765);LocalQualityBoxRules.ValidatePlan(f.Account,before,plan);
        Check.Equal(98765u,Target(plan.Assets).Attributes.QualitySeed);Check.Equal(target.InstanceId,Target(plan.Assets).InstanceId);Check.Equal(2u,Source(plan.Assets).Count);
        Check.Equal(98765u,BinaryPrimitives.ReadUInt32LittleEndian(Target(plan.Assets).Raw119.AsSpan(6,4)));
        Check.Bytes(target.Raw119.Where((_,i)=>i<6||i>9).ToArray(),Target(plan.Assets).Raw119.Where((_,i)=>i<6||i>9).ToArray());
        foreach(var bad in new[]{request with {Mode=1},request with {TargetTemplate=1002},request with {TargetSlot=request.SourceSlot}})
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,bad,c,now,10));
        foreach(uint invalid in new[]{0u,999999998u,uint.MaxValue})Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,request,c,now,invalid));
        foreach(var forged in new[]{plan with {Assets=before},plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}},plan with {Target=Guid.NewGuid()}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var writer=await f.AssetsStore.PrepareQualityBoxAsync(f.Account,before,forged,default);});
        foreach(var attr in new[]{target.Attributes with {Locked=true},target.Attributes with {ExpiresAt=now+100},
            target.Attributes with {MagicSeal=new(new(1,20,30),null,null,0,1,new string('B',64))}})
        {
            var changed=target with {Attributes=attr};var a=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==target.InstanceId?changed:x));
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,a,request,c,now,10));
        }
        var optionState=new LocalMagicSealState(new(15,20,30),new(16,40,50),null,42,1,Hash);
        var optionTarget=target with {Attributes=target.Attributes with {MagicSeal=optionState}};
        var optionAssets=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==target.InstanceId?optionTarget:x));
        var qualityPlan=LocalQualityBoxRules.Plan(f.Account,optionAssets,request,c,now,10);
        LocalQualityBoxRules.ValidatePlan(f.Account,optionAssets,qualityPlan);
        Check.Equal(optionState,Target(qualityPlan.Assets).Attributes.MagicSeal!);Check.Equal(10u,Target(qualityPlan.Assets).Attributes.QualitySeed);
        // Native reference has no durability guard; zero durability still adjusts.
        var worn=target with {Attributes=target.Attributes with {Durability=0}};
        var wraw=worn.Raw119.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(wraw.AsSpan(11),0);worn=worn with {Raw119=wraw.ToImmutableArray()};
        var wornAssets=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==target.InstanceId?worn:x));
        Check.Equal(10u,Target(LocalQualityBoxRules.Plan(f.Account,wornAssets,request,c,now,10).Assets).Attributes.QualitySeed);
    }
    private static async Task Storage()
    {
        var(f,c)=await Create(897);await using var fixture=f;var before=f.Assets;var request=Request(before);var plan=LocalQualityBoxRules.Plan(f.Account,before,request,c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),1);
        using(var unused=await f.AssetsStore.PrepareQualityBoxAsync(f.Account,before,plan,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        await RejectQualityWrite(f,before,plan);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.AssetsStore.PrepareQualityBoxAsync(f.Account,before,plan with {Assets=plan.Assets with {Gold=9999999}},default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,plan.Character,plan.Assets,default);});
        var executor=new LocalQualityBoxExecutor(f.AssetsStore,c,new FoundationExecutor(),draw:_=>1);var effect=await executor.ExecuteAsync(request,f.Context(),default);
        using(var prepared=effect.Prepared!)
        {
            Check.True(prepared.Commit() is null);var success=(LocalQualityBoxOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalQualityBoxStatus.Used,success.Result);f.Account=success.Account;f.Assets=success.Assets!;
            var context=f.Context();context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalQualityBoxReplay),success.Replay!)}};
            var replay=await executor.ExecuteAsync(request,context,default);Check.Equal(LocalQualityBoxStatus.Replay,((LocalQualityBoxOutcome)replay.Outcome!).Result);Check.True(replay.Prepared is null);
        }
        Check.Equal(2u,Source(f.Assets).Count);var committed=Target(f.Assets);var old=f.Account;await f.Reconnect(Guid.NewGuid());
        var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadAssetsAsync(f.Account,default);
        Check.True(LocalItemRules.Same(committed,Target(restored)));Check.Equal(2u,Source(restored).Count);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var w=await cold.PrepareQualityBoxAsync(old,before,plan,default);});
    }
    private static async Task RejectQualityWrite(QuestCinematicTests.Fixture f,LocalAssetsSnapshot before,LocalQualityBoxPlan plan)
    {
        string facts=await f.ReadFactsAsync();
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_quality BEFORE UPDATE ON local_item_assets FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='quality rollback'
            """);
        bool rejected=false;
        try
        {
            using var write=await f.AssetsStore.PrepareQualityBoxAsync(f.Account,before,plan,default);
            write.Commit();
        }
        catch(LocalEntryPersistenceException error) when(error.InnerException is MySqlException sql)
        {
            Check.Equal("AssetsPrepare",error.Phase);Check.Equal(1644,sql.Number);Check.Equal("quality rollback",sql.Message);
            rejected=true;
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_quality");}
        Check.True(rejected,"Quality write did not reach its native item UPDATE fault");
        Check.Equal(facts,await f.ReadFactsAsync());
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
    }
    private static async Task SpecialFamily()
    {
        foreach(uint id in new uint[]{10150860,10150861,10150862,10150863,10150903,10302434})
        {
            var(f,c)=await Create(id);await using var fixture=f;long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();var before=f.Assets;var request=Request(before);
            byte rarity=LocalQualityBoxRules.RequiredRarity(id)!.Value;
            c.Facts=new(Hash,rarity,id==10302434?(byte)2:(byte)0,id==10302434?(byte)2:(byte)0);
            var plan=LocalQualityBoxRules.Plan(f.Account,before,request,c,now,12345);
            uint expected=id==10302434?12345u:999999998u;
            Check.Equal(expected,Target(plan.Assets).Attributes.QualitySeed);Check.Equal(2u,Source(plan.Assets).Count);
            Check.Bytes(Target(before).Raw119.Where((_,i)=>i<6||i>9).ToArray(),Target(plan.Assets).Raw119.Where((_,i)=>i<6||i>9).ToArray());
            var validFacts=c.Facts;
            foreach(var bad in new[]{validFacts with {Rarity=8},validFacts with {ResourceHash=new string('B',64)}})
            {c.Facts=bad;Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,request,c,now,12345));}
            if(id==10302434)
                foreach(var bad in new[]{validFacts with {CustomAbilityCount=0},validFacts with {CustomAbilityType=1},validFacts with {CustomAbilityType=3}})
                {c.Facts=bad;Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,request,c,now,12345));}
            c.Facts=validFacts;
            var original=Target(before);var equipment=c.Equipment;c.Equipment=equipment with {WornSlot=13};
            var titleAssets=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==original.InstanceId?x with {Template=c.Equipment}:x));
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,titleAssets,request,c,now,12345));c.Equipment=equipment;
            var seal=new LocalMagicSealState(new(15,20,30),new(16,40,50),null,42,1,Hash);
            var sealAssets=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==original.InstanceId?x with {Attributes=x.Attributes with {MagicSeal=seal}}:x));
            Check.Equal(seal,Target(LocalQualityBoxRules.Plan(f.Account,sealAssets,request,c,now,12345).Assets).Attributes.MagicSeal!);
            // Exercise both result policies through the real transactional writer and reload.
            if(id is not (10150860 or 10302434))continue;
            await RejectQualityWrite(f,before,plan);
            var forged=plan with {Assets=LocalItemRules.WithItems(plan.Assets,LocalItemRules.All(plan.Assets).Select(x=>x.InstanceId==original.InstanceId?original:x))};
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.AssetsStore.PrepareQualityBoxAsync(f.Account,before,forged,default);});
            using(var w=await f.AssetsStore.PrepareQualityBoxAsync(f.Account,before,plan,default)){w.Commit();f.Account=w.ProposedAccount;f.Assets=w.ProposedAssets;}
            var committed=f.Assets;await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();
            var restored=await cold.ReadAssetsAsync(f.Account,default);
            Check.True(LocalItemRules.SameAssets(committed,restored));
            Check.Equal(expected,Target(restored).Attributes.QualitySeed);Check.Equal(2u,Source(restored).Count);
        }
    }
    private static async Task GoldFamily()
    {
        var(f,c)=await Create(490000155);await using var fixture=f;var before=f.Assets;var request=Request(before);long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var source=Source(before);Check.Equal(1u,source.Count);Check.True(source.Attributes.ExpiresAt>now);
        var plan=LocalQualityBoxRules.Plan(f.Account,before,request,c,now,12345);
        Check.Equal(999999998u,Target(plan.Assets).Attributes.QualitySeed);Check.Equal(0u,plan.Result.Remaining);
        Check.True(!LocalItemRules.All(plan.Assets).Any(x=>x.InstanceId==source.InstanceId));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,request,c,source.Attributes.ExpiresAt!.Value,12345));
        c.Facts=c.Facts with {Rarity=7};Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,before,request,c,now,12345));c.Facts=c.Facts with {Rarity=2};
        var original=Target(before);var equipment=c.Equipment;
        foreach(ushort slot in new ushort[]{14,13,25,23})
        {
            c.Equipment=equipment with {WornSlot=slot};
            var changed=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==original.InstanceId?x with {Template=c.Equipment}:x));
            if(slot==23)Check.Equal(999999998u,Target(LocalQualityBoxRules.Plan(f.Account,changed,request,c,now,12345).Assets).Attributes.QualitySeed);
            else Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(f.Account,changed,request,c,now,12345));
        }
        c.Equipment=equipment;
        await RejectQualityWrite(f,before,plan);
        var executor=new LocalQualityBoxExecutor(f.AssetsStore,c,new FoundationExecutor(),clock:()=>now,draw:_=>1);
        var effect=await executor.ExecuteAsync(request,f.Context(),default);
        using(var prepared=effect.Prepared!)
        {
            Check.True(prepared.Commit() is null);var success=(LocalQualityBoxOutcome)prepared.Success.Outcome!;f.Account=success.Account;f.Assets=success.Assets!;
            var context=f.Context();context=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalQualityBoxReplay),success.Replay!)}};
            var replay=await executor.ExecuteAsync(request,context,default);Check.Equal(LocalQualityBoxStatus.Replay,((LocalQualityBoxOutcome)replay.Outcome!).Result);
        }
        var committed=f.Assets;await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();
        var restored=await cold.ReadAssetsAsync(f.Account,default);
        Check.True(LocalItemRules.SameAssets(committed,restored));
        Check.Equal(999999998u,Target(restored).Attributes.QualitySeed);Check.True(!LocalItemRules.All(restored).Any(x=>x.InstanceId==source.InstanceId));
    }
    private static LocalAssetGrant[] EventGrants(EventCatalog catalog,DateTimeOffset now)
        =>[LocalGiftBoxRules.Grant(catalog.Weapon,1,now,8123),LocalGiftBoxRules.Grant(catalog.Armor,1,now,8124),
            LocalGiftBoxRules.Grant(catalog.Title,1,now,8125),LocalGiftBoxRules.Grant(catalog.WeaponBox,2,now),
            LocalGiftBoxRules.Grant(catalog.Silver,2,now),LocalGiftBoxRules.Grant(catalog.Gold,2,now)];
    private static Task EventFamily()
    {
        var c=new EventCatalog();var now=DateTimeOffset.UtcNow;
        var (account,before)=PlanningInputs(22,EventGrants(c,now));
        long seconds=now.ToUnixTimeSeconds();var rows=LocalItemRules.All(before);
        // Only 2683895 restricts the target kind; both event boxes keep the title slot out of scope.
        foreach((uint box,uint gear,bool used) in new[]
        {
            (2683895u,1001u,true),(2683895u,1002u,false),
            (490013009u,1001u,true),(490013009u,1002u,true),(490013009u,1003u,false),
            (490013699u,1002u,true),(490013699u,1003u,false),
        })
        {
            var request=new LocalQualityBoxCommand(1,rows.Single(x=>x.Template.TemplateId==gear).Slot,gear,
                rows.Single(x=>x.Template.TemplateId==box).Slot,0);
            if(!used){Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(account,before,request,c,seconds,12345));continue;}
            var plan=LocalQualityBoxRules.Plan(account,before,request,c,seconds,12345);
            LocalQualityBoxRules.ValidatePlan(account,before,plan);
            Check.Equal(999999998u,LocalItemRules.All(plan.Assets).Single(x=>x.Template.TemplateId==gear).Attributes.QualitySeed);
            Check.Equal(1u,plan.Result.Remaining);
        }
        // The dedicated mythology opcodes belong to the mythology source alone; an event grade box
        // must not borrow them to reach equipment outside its own declared types.
        foreach(ushort opcode in new ushort[]{1733,1826})
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(account,before,
                new LocalQualityBoxCommand(2,rows.Single(x=>x.Template.TemplateId==1002).Slot,0,
                    rows.Single(x=>x.Template.TemplateId==2683895).Slot,0,opcode),c,seconds,12345));
        return Task.CompletedTask;
    }
    private static LocalItemAsset Item(LocalAssetsSnapshot a,uint template)=>LocalItemRules.All(a).Single(x=>x.Template.TemplateId==template);
    private static byte[] Body81(ushort target,uint template,ushort source,ushort mode)
    {
        var body=new byte[10];BinaryPrimitives.WriteUInt16LittleEndian(body,target);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),template);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6),source);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(8),mode);return body;
    }
    private static byte[] Body1733(ushort target,ushort source)
    {
        var body=new byte[4];BinaryPrimitives.WriteUInt16LittleEndian(body,target);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),source);return body;
    }
    private static byte[] Body1826(ushort target,ushort source,byte option)
    {
        var body=new byte[5];BinaryPrimitives.WriteUInt16LittleEndian(body,target);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),source);body[4]=option;return body;
    }
    private static WirePacket Client(ushort opcode,ushort sequence,byte[] body)
        =>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body),TransportKind.Game,PacketDirection.ClientToServer);
    private static async Task<GameSession> OwnerOf(QuestCinematicTests.Fixture f,ILocalQualityBoxCatalog c)
    {
        var owner=new GameSession(8,new Bootstrap(f,new LocalQualityBoxExecutor(f.AssetsStore,c,new FoundationExecutor(),draw:_=>9)));
        try{await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("QualityBoxBoot"));return owner;}
        catch{await owner.DisposeAsync();throw;}
    }
    private static async Task ModeGuard()
    {
        var(f,c)=await Create();await using var fixture=f;await using var owner=await OwnerOf(f,c);
        var handler=LocalQualityBoxModule.Routes([]).Single(x=>x.Key.Opcode==81).Value;
        var before=owner.Snapshot.Get<LocalAssetsSnapshot>()!;var target=Item(before,1001);var source=Source(before);var seed=target.Attributes.QualitySeed;
        foreach(ushort mode in new ushort[]{1,2})
        {
            var frames=new List<WirePacket>();
            var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            await handler.HandleAsync(Client(81,(ushort)(80+mode),Body81(target.Slot,1001,source.Slot,mode)),context,default);
            Check.Equal(1,frames.Count);Check.Equal((ushort)81,frames[0].Opcode);Check.Bytes(LocalQualityBoxPackets.Rejected(),frames[0].Body);
            var now=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(source.Count,Source(now).Count);Check.Equal(seed,Target(now).Attributes.QualitySeed);
        }
    }
    private static async Task EventModeGuard()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();var c=new EventCatalog();var now=DateTimeOffset.UtcNow;
        var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,EventGrants(c,now));
        using(var writer=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
        {writer.Commit();f.Account=writer.ProposedAccount;f.Assets=writer.ProposedAssets;}
        await using var owner=await OwnerOf(f,c);
        var handler=LocalQualityBoxModule.Routes([]).Single(x=>x.Key.Opcode==81).Value;
        var before=owner.Snapshot.Get<LocalAssetsSnapshot>()!;ushort sequence=90;
        foreach((uint box,uint gear) in new[]{(2683895u,1001u),(490013009u,1001u),(490013699u,1002u)})
            foreach(ushort mode in new ushort[]{1,2})
            {
                var frames=new List<WirePacket>();
                var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
                var source=Item(before,box);var target=Item(before,gear);
                await handler.HandleAsync(Client(81,sequence++,Body81(target.Slot,gear,source.Slot,mode)),context,default);
                Check.Equal(1,frames.Count);Check.Equal((ushort)81,frames[0].Opcode);Check.Bytes(LocalQualityBoxPackets.Rejected(),frames[0].Body);
                var after=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
                Check.Equal(source.Count,Item(after,box).Count);Check.Equal(target.Attributes.QualitySeed,Item(after,gear).Attributes.QualitySeed);
            }
    }
    private static LocalAssetGrant MythicGear(MythicCatalog catalog,DateTimeOffset now)
    {
        var state=new LocalMythologyState(Hash,3,1,2,3);
        var gear=LocalGiftBoxRules.Grant(catalog.Equipment,1,now,8123);
        var raw=gear.Raw119.ToArray();state.Bytes().CopyTo(raw,114);
        return gear with {Attributes=gear.Attributes with {Mythology=state},Raw119=raw.ToImmutableArray()};
    }
    private static Task MythicLevels()
    {
        var template=new MythicCatalog().Equipment;
        var state=new LocalMythologyState(Hash,3,1,2,3);
        foreach(byte level in new byte[]{99,100,105,110,111})
        {
            var gear=template with {MinimumLevel=level};
            Check.Equal(LocalItemRules.ValidTemplate(gear),LocalMythologyRules.Valid(gear,state));
        }
        var row=new LocalItemAsset(Guid.NewGuid(),template with {MinimumLevel=105},1,0,9,new(12345,100){Mythology=state},
            LocalMythologyRules.Raw(state),[]);
        Check.True(LocalMythologyRules.SupportedNew(row));
        foreach(var invalid in new[]{row with {Raw119=row.Raw119.SetItem(114,2)},
            row with {Template=row.Template with {MythologyHash=new string('B',64)}},
            row with {Template=row.Template with {MythologyOptions=4}},
            row with {Template=row.Template with {Kind=LocalItemKind.Weapon}},
            row with {Attributes=row.Attributes with {Mythology=null}}})
        {
            Check.False(LocalMythologyRules.SupportedNew(invalid));
            Check.Throws<InvalidDataException>(()=>LocalMythologyRules.Validate(invalid));
        }
        return Task.CompletedTask;
    }
    private static Task MythicWear105()
    {
        var c=new MythicCatalog();c.Equipment=c.Equipment with {MinimumLevel=105};
        var coat=MythicGear(c,DateTimeOffset.UtcNow);
        var shoulder=coat with {Template=coat.Template with {TemplateId=1002,WornSlot=15}};
        var (account,before)=PlanningInputs(110,coat,shoulder);
        var first=Target(before);
        var second=before.Items.Single(x=>x.Template.TemplateId==1002);
        var move=new LocalAssetMove(1,0,first.Slot,1001,1,3,14,0,0,uint.MaxValue,0,0);
        var worn=LocalAssetsRules.PlanContainerMove(account,before,move).Next;
        Check.True(LocalItemRules.Same(first with {Location=3,Slot=14},Target(worn)));
        var current=LocalAssetsRules.ProposedGameplayAccount(account,before,account.Selected!,worn);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanContainerMove(current,worn,
            new(2,0,second.Slot,1002,1,3,15,0,0,uint.MaxValue,0,0)));
        return Task.CompletedTask;
    }
    private static Task MythicResource105(string pvf,string profile)
    {
        using var provider=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var items=new LocalPvfItemTemplates(provider);
        uint[] ids=[100050897,100070728,100390336,100390337];
        items.Prepare(ids);
        var mythology=new LocalOculusBossEquipmentCatalog(provider,items);mythology.Prepare();
        var boxes=new LocalQualityBoxCatalog(provider);boxes.Prepare(ids,items,mythology);
        var now=DateTimeOffset.UtcNow;
        foreach(uint id in ids)
        {
            var gear=boxes.Target(id)!;
            Check.Equal((byte)105,gear.MinimumLevel);
            Check.Equal(id==100050897?(byte)3:(byte)4,gear.MythologyOptions);
            var state=mythology.CreateMythology(gear,_=>0)!;
            var grant=new LocalAssetGrant(gear,1,new(8123,gear.MaximumDurability){Mythology=state},LocalMythologyRules.Raw(state));
            var (account,before)=PlanningInputs(110,grant,LocalGiftBoxRules.Grant(boxes.Source(15)!,2,now));
            var target=before.Items.Single(x=>x.Template.TemplateId==id);
            var request=new LocalQualityBoxCommand(1,target.Slot,0,Source(before).Slot,0,1733);
            var plan=LocalQualityBoxRules.Plan(account,before,request,boxes,now.ToUnixTimeSeconds(),9);
            LocalQualityBoxRules.ValidatePlan(account,before,plan);
            var result=plan.Assets.Items.Single(x=>x.InstanceId==target.InstanceId);
            LocalMythologyRules.Validate(result);
            Check.Equal(target.Attributes.QualitySeed,result.Attributes.QualitySeed);
            Check.Equal(gear.MythologyOptions,result.Attributes.Mythology!.Count);
            Check.Equal(1u,Source(plan.Assets).Count);
        }
        return Task.CompletedTask;
    }
    private static async Task MythicStorage105()
    {
        var(f,c)=await MythicFixture(2,15,105);await using var fixture=f;
        var before=f.Assets;var target=Target(before);
        var request=new LocalQualityBoxCommand(1,target.Slot,0,Source(before).Slot,0,1733);
        var plan=LocalQualityBoxRules.Plan(f.Account,before,request,c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),9);
        using(await f.AssetsStore.PrepareQualityBoxAsync(f.Account,before,plan,default)){}
        Check.True(LocalItemRules.SameAssets(before,await (await f.ColdMySqlStoreAsync()).ReadAssetsAsync(f.Account,default)));
        using(var writer=await f.AssetsStore.PrepareQualityBoxAsync(f.Account,before,plan,default))
        {writer.Commit();f.Account=writer.ProposedAccount;f.Assets=writer.ProposedAssets;}
        await f.Reconnect(Guid.NewGuid());
        var saved=await (await f.ColdMySqlStoreAsync()).ReadAssetsAsync(f.Account,default);
        Check.True(LocalItemRules.Same(Target(plan.Assets),Target(saved)));
        Check.Equal(new LocalMythologyState(Hash,3,7,8,9),Target(saved).Attributes.Mythology);
        Check.Equal(1u,Source(saved).Count);
    }
    private static async Task<(QuestCinematicTests.Fixture F,MythicCatalog C)> MythicFixture(uint boxes,uint source=490017880,byte level=100)
    {
        var f=await QuestCinematicTests.Fixture.CreateMySql();
        try
        {
            await f.Save(f.Account.Selected! with {Level=level});
            var c=new MythicCatalog();var now=DateTimeOffset.UtcNow;
            c.Equipment=c.Equipment with {MinimumLevel=level};
            if(source!=490017880)c.Grade=c.Grade with {TemplateId=source};
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,MythicGear(c,now),LocalGiftBoxRules.Grant(source==490017880?c.Box:c.Grade,boxes,now));
            using(var writer=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {writer.Commit();f.Account=writer.ProposedAccount;f.Assets=writer.ProposedAssets;}
            return(f,c);
        }
        catch{await f.DisposeAsync();throw;}
    }
    private static async Task MythologyMode()
    {
        var(f,c)=await MythicFixture(2);await using var fixture=f;await using var owner=await OwnerOf(f,c);
        var handler=LocalQualityBoxModule.Routes([]).Single(x=>x.Key.Opcode==81).Value;
        var before=owner.Snapshot.Get<LocalAssetsSnapshot>()!;var target=Item(before,1001);var box=Item(before,490017880);
        var frames=new List<WirePacket>();
        var context=new RouteContext(owner,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        // On the mythology source the trailing U16 is the zero-based attribute ordinal, so mode1
        // rerolls only the second attribute and keeps the other two.
        await handler.HandleAsync(Client(81,20,Body81(target.Slot,1001,box.Slot,1)),context,default);
        Check.Equal(3,frames.Count);Check.Equal((ushort)14,frames[0].Opcode);Check.Equal((ushort)81,frames[1].Opcode);Check.Equal((ushort)14,frames[2].Opcode);
        Check.Bytes(LocalQualityBoxPackets.Accepted(box.Slot,1),frames[1].Body);
        var after=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(new LocalMythologyState(Hash,3,1,8,3),Item(after,1001).Attributes.Mythology);Check.Equal(1u,Item(after,490017880).Count);
        // An out-of-range ordinal is a normal rejection and must not consume the source.
        frames.Clear();
        await handler.HandleAsync(Client(81,21,Body81(target.Slot,1001,box.Slot,3)),context,default);
        Check.Equal(1,frames.Count);Check.Equal((ushort)81,frames[0].Opcode);Check.Bytes(LocalQualityBoxPackets.Rejected(),frames[0].Body);
        var rejected=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(1u,Item(rejected,490017880).Count);Check.Equal(new LocalMythologyState(Hash,3,1,8,3),Item(rejected,1001).Attributes.Mythology);
    }
    private static async Task MythologyHost()
    {
        var(f,c)=await MythicFixture(4);await using var fixture=f;await using var owner=await OwnerOf(f,c);
        var before=owner.Snapshot.Get<LocalAssetsSnapshot>()!;var target=Item(before,1001);var box=Item(before,490017880);
        uint remaining=4;
        foreach((ushort opcode,ushort sequence,byte[] body) in new[]
        {
            ((ushort)1826,(ushort)30,Body1826(target.Slot,box.Slot,1)),
            ((ushort)1733,(ushort)31,Body1733(target.Slot,box.Slot)),
        })
        {
            var handler=LocalQualityBoxModule.Routes([]).Single(x=>x.Key.Opcode==opcode).Value;
            var frames=new List<WirePacket>();bool fail=true;
            var context=new RouteContext(owner,(raw,_)=>{if(fail)throw new IOException("send failed");frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            var packet=Client(opcode,sequence,body);
            await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,context,default));
            // Submission commits before the frames are emitted, so a send failure leaves the store
            // and the session snapshot at the same revision with exactly one source debited.
            var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.True(LocalItemRules.SameAssets(owner.Snapshot.Get<LocalAssetsSnapshot>()!,await f.AssetsStore.ReadAssetsAsync(account,default)));
            remaining--;
            Check.Equal(remaining,Item(owner.Snapshot.Get<LocalAssetsSnapshot>()!,490017880).Count);
            fail=false;
            await handler.HandleAsync(packet,context,default);
            // The reset family refreshes the target first, then the debit, then its bare result byte.
            Check.Equal(3,frames.Count);Check.Equal((ushort)14,frames[0].Opcode);Check.Equal((ushort)14,frames[1].Opcode);Check.Equal(opcode,frames[2].Opcode);
            Check.Bytes(LocalQualityBoxPackets.MythologyAccepted(),frames[2].Body);
            // Replaying the committed request returns its ACK without a second debit.
            Check.Equal(remaining,Item(owner.Snapshot.Get<LocalAssetsSnapshot>()!,490017880).Count);
        }
        Check.Equal(new LocalMythologyState(Hash,3,7,8,9),Item(owner.Snapshot.Get<LocalAssetsSnapshot>()!,1001).Attributes.Mythology);
    }
    private static Task Mythology()
    {
        var c=new MythicCatalog();var now=DateTimeOffset.UtcNow;
        var (account,before)=PlanningInputs(100,MythicGear(c,now),
            LocalGiftBoxRules.Grant(c.Box,2,now),LocalGiftBoxRules.Grant(c.Grade,2,now),LocalGiftBoxRules.Grant(c.WeaponBox,2,now));
        var target=Target(before);
        var box=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==490017880);
        var gradeBox=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==15);
        var weaponBox=LocalItemRules.All(before).Single(x=>x.Template.TemplateId==2683895);
        long seconds=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var single=new LocalQualityBoxCommand(1,target.Slot,1001,box.Slot,0,81,1);
        var plan=LocalQualityBoxRules.Plan(account,before,single,c,seconds,9);
        LocalQualityBoxRules.ValidatePlan(account,before,plan);
        Check.Equal(new LocalMythologyState(Hash,3,1,8,3),Target(plan.Assets).Attributes.Mythology);
        Check.Equal(target.Attributes.QualitySeed,Target(plan.Assets).Attributes.QualitySeed);
        Check.Equal(1u,plan.Result.Remaining);
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(account,before,single with {Selection=3},c,seconds,9));
        var all=new LocalQualityBoxCommand(2,target.Slot,0,box.Slot,0,1733,0);
        var allPlan=LocalQualityBoxRules.Plan(account,before,all,c,seconds,9);
        LocalQualityBoxRules.ValidatePlan(account,before,allPlan);
        Check.Equal(new LocalMythologyState(Hash,3,7,8,9),Target(allPlan.Assets).Attributes.Mythology);
        Check.Equal(target.Attributes.QualitySeed,Target(allPlan.Assets).Attributes.QualitySeed);
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(account,before,all with {Selection=1},c,seconds,9));
        // Event boxes retain their declared target scope and cannot borrow mythology operations.
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(account,before,all with {SourceSlot=weaponBox.Slot},c,seconds,9));
        // The source's own target scope also applies to opcode81.
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(account,before,
            new LocalQualityBoxCommand(3,target.Slot,1001,weaponBox.Slot,0,81),c,seconds,9));
        // The dedicated1826 request carries no template and indexes the selected attribute from
        // zero; every unselected attribute keeps its committed value.
        var wire=new LocalQualityBoxCommand(6,target.Slot,0,box.Slot,0,1826,0);
        var wirePlan=LocalQualityBoxRules.Plan(account,before,wire,c,seconds,9);
        LocalQualityBoxRules.ValidatePlan(account,before,wirePlan);
        Check.Equal(new LocalMythologyState(Hash,3,7,2,3),Target(wirePlan.Assets).Attributes.Mythology);
        Check.Equal(target.Attributes.QualitySeed,Target(wirePlan.Assets).Attributes.QualitySeed);
        Check.Equal(new LocalMythologyState(Hash,3,1,8,3),Target(LocalQualityBoxRules.Plan(account,before,wire with {Selection=1},c,seconds,9).Assets).Attributes.Mythology);
        Check.Equal(new LocalMythologyState(Hash,3,1,2,9),Target(LocalQualityBoxRules.Plan(account,before,wire with {Selection=2},c,seconds,9).Assets).Attributes.Mythology);
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(account,before,wire with {Selection=3},c,seconds,9));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(account,before,wire with {TargetTemplate=1001},c,seconds,9));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(account,before,wire with {SourceSlot=gradeBox.Slot},c,seconds,9));
        // The ordinary grade box adjusts a mythic target's quality seed without touching its variants.
        var grade=new LocalQualityBoxCommand(4,target.Slot,1001,gradeBox.Slot,0,81,0);
        var gradePlan=LocalQualityBoxRules.Plan(account,before,grade,c,seconds,9);
        Check.Equal(new LocalMythologyState(Hash,3,1,2,3),Target(gradePlan.Assets).Attributes.Mythology);
        Check.Equal(9u,Target(gradePlan.Assets).Attributes.QualitySeed);
        // 1733 resets every declared variant and preserves the quality seed.
        var reset=new LocalQualityBoxCommand(5,target.Slot,0,box.Slot,0,1733,0);
        var resetPlan=LocalQualityBoxRules.Plan(account,before,reset,c,seconds,9);
        Check.Equal(new LocalMythologyState(Hash,3,7,8,9),Target(resetPlan.Assets).Attributes.Mythology);
        Check.Equal(target.Attributes.QualitySeed,Target(resetPlan.Assets).Attributes.QualitySeed);
        // Reinforcement and the mythology window coexist without erasing each other.
        var reinforced=LocalEquipmentCraftRules.WithAttributes(target,target.Attributes with {Reinforcement=5});
        var enhanced=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==target.InstanceId?reinforced:x));
        var enhancedPlan=LocalQualityBoxRules.Plan(account,enhanced,grade,c,seconds,9);
        Check.Equal((byte)5,Target(enhancedPlan.Assets).Attributes.Reinforcement);
        Check.Equal(new LocalMythologyState(Hash,3,1,2,3),Target(enhancedPlan.Assets).Attributes.Mythology);
        return Task.CompletedTask;
    }
    private static Task OrdinaryMythology()
    {
        foreach(uint source in new[]{15u,897u})
        {
            var c=new MythicCatalog();c.Grade=c.Grade with {TemplateId=source};var now=DateTimeOffset.UtcNow;
            var(account,before)=PlanningInputs(100,MythicGear(c,now),LocalGiftBoxRules.Grant(c.Grade,2,now));
            var target=Target(before);var box=Item(before,source);
            var request=new LocalQualityBoxCommand(1,target.Slot,0,box.Slot,0,1733);
            var plan=LocalQualityBoxRules.Plan(account,before,request,c,now.ToUnixTimeSeconds(),9);
            LocalQualityBoxRules.ValidatePlan(account,before,plan);
            Check.Equal(new LocalMythologyState(Hash,3,7,8,9),Target(plan.Assets).Attributes.Mythology);
            Check.Equal(target.Attributes.QualitySeed,Target(plan.Assets).Attributes.QualitySeed);
            Check.Equal(target.InstanceId,Target(plan.Assets).InstanceId);Check.Equal(1u,Item(plan.Assets,source).Count);
            Check.Bytes(target.Raw119.AsSpan(0,114).ToArray(),Target(plan.Assets).Raw119.AsSpan(0,114).ToArray());
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(account,before,request with {Opcode=1826},c,now.ToUnixTimeSeconds(),9));
            var plain=target with {Template=target.Template with {MythologyHash=null,MythologyOptions=0},Attributes=target.Attributes with {Mythology=null},Raw119=target.Raw119.SetItem(114,0).SetItem(115,0).SetItem(116,0)};
            var noOptions=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(row=>row.InstanceId==plain.InstanceId?plain:row));
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(account,noOptions,request,c,now.ToUnixTimeSeconds(),9));
        }
        return Task.CompletedTask;
    }
    private static async Task OrdinaryMythologyHost()
    {
        var(f,c)=await MythicFixture(2,15);await using var fixture=f;
        var before=f.Assets;var target=Target(before);var source=Item(before,15);
        var request=new LocalQualityBoxCommand(32,target.Slot,0,source.Slot,0,1733);
        var plan=LocalQualityBoxRules.Plan(f.Account,before,request,c,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),10);
        await RejectQualityWrite(f,before,plan);
        await using var owner=await OwnerOf(f,c);
        var handler=LocalQualityBoxModule.Routes([]).Single(x=>x.Key.Opcode==1733).Value;
        var frames=new List<WirePacket>();bool fail=true;
        var context=new RouteContext(owner,(raw,_)=>{if(fail)throw new IOException("send failed");frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        var packet=Client(1733,32,Body1733(target.Slot,source.Slot));
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,context,default));
        fail=false;await handler.HandleAsync(packet,context,default);
        Check.Equal(3,frames.Count);Check.Equal((ushort)14,frames[0].Opcode);Check.Equal((ushort)14,frames[1].Opcode);Check.Equal((ushort)1733,frames[2].Opcode);
        Check.Bytes(new byte[]{1},frames[2].Body);
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(1u,Item(committed,15).Count);Check.Equal(target.Attributes.QualitySeed,Target(committed).Attributes.QualitySeed);
        Check.Equal(new LocalMythologyState(Hash,3,7,8,9),Target(committed).Attributes.Mythology);
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=committed;
        await f.Reconnect(Guid.NewGuid());var cold=await f.ColdMySqlStoreAsync();var restored=await cold.ReadAssetsAsync(f.Account,default);
        Check.True(LocalItemRules.Same(Target(committed),Target(restored)));Check.Equal(1u,Item(restored,15).Count);
    }
    // Stored mythology equipment created before the variant metadata existed carries neither
    // MythologyHash nor an option count; the grade box must still accept it and leave it untouched.
    private static Task Legacy()
    {
        var c=new MythicCatalog();var now=DateTimeOffset.UtcNow;
        var saved=c.Equipment with {MythologyHash=null,MythologyOptions=0};
        var (account,before)=PlanningInputs(22,LocalGiftBoxRules.Grant(saved,1,now,8123),
            LocalGiftBoxRules.Grant(c.Grade,2,now));
        var request=Request(before);long seconds=now.ToUnixTimeSeconds();
        var plan=LocalQualityBoxRules.Plan(account,before,request,c,seconds,9);
        LocalQualityBoxRules.ValidatePlan(account,before,plan);
        Check.Equal(9u,Target(plan.Assets).Attributes.QualitySeed);
        Check.True(Target(plan.Assets).Attributes.Mythology is null);
        Check.True(Target(plan.Assets).Template.MythologyHash is null);
        // A stored variant identity that contradicts the declared profile is still rejected.
        var forged=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>
            x.InstanceId==Target(before).InstanceId?x with {Template=saved with {MythologyHash=new string('B',64)}}:x));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(account,forged,request,c,seconds,9));
        return Task.CompletedTask;
    }
    private static Task LegacySpecialDurability()
    {
        var now=DateTimeOffset.UtcNow;
        foreach(ushort slot in new ushort[]{19,20,21,22,23,25})
        {
            var c=new Catalog();c.Equipment=c.Equipment with {WornSlot=slot,MaximumDurability=0};
            var saved=c.Equipment with {MaximumDurability=45};
            var(account,before)=PlanningInputs(100,LocalGiftBoxRules.Grant(saved,1,now,8123),LocalGiftBoxRules.Grant(c.Material,2,now));
            var request=Request(before);var original=Target(before);
            var plan=LocalQualityBoxRules.Plan(account,before,request,c,now.ToUnixTimeSeconds(),9);
            LocalQualityBoxRules.ValidatePlan(account,before,plan);
            var expected=original with {Attributes=original.Attributes with {QualitySeed=9},
                Raw119=original.Raw119.SetItem(6,9).SetItem(7,0).SetItem(8,0).SetItem(9,0)};
            Check.True(LocalItemRules.Same(expected,Target(plan.Assets)));Check.Equal(1u,Source(plan.Assets).Count);
            foreach(var bad in new[]{saved with {MaximumDurability=44},saved with {ResourceHash=new string('B',64)},saved with {MinimumLevel=99}})
            {
                var changed=LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(x=>x.InstanceId==original.InstanceId?x with {Template=bad}:x));
                Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(account,changed,request,c,now.ToUnixTimeSeconds(),9));
            }
        }
        // Armour still requires the exact declared durability template.
        var armor=new Catalog();armor.Equipment=armor.Equipment with {MaximumDurability=0};
        var(a,b)=PlanningInputs(100,LocalGiftBoxRules.Grant(armor.Equipment with {MaximumDurability=45},1,now,8123),LocalGiftBoxRules.Grant(armor.Material,2,now));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxRules.Plan(a,b,Request(b),armor,now.ToUnixTimeSeconds(),9));
        return Task.CompletedTask;
    }
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):IModuleOutcome
    {public string Status=>"QualityBoxBoot";public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext context,CancellationToken token)=>c is ObserveFrameCommand {Name:"QualityBoxBoot"}
        ?ValueTask.FromResult(new CommandEffect("QualityBoxBoot",new Boot(f.Account,f.Assets))):inner.ExecuteAsync(c,context,token);}
    private static async Task Handler()
    {
        var(f,c)=await Create();await using var fixture=f;await using var owner=new GameSession(8,new Bootstrap(f,new LocalQualityBoxExecutor(f.AssetsStore,c,new FoundationExecutor(),draw:_=>9)));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("QualityBoxBoot"));var request=Request(f.Assets);
        var handler=LocalQualityBoxModule.Routes([]).Single(x=>x.Key.Opcode==81).Value;var frames=new List<WirePacket>();bool fail=true;
        var context=new RouteContext(owner,(raw,_)=>{if(fail)throw new IOException("send failed");frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
        byte[] body=new byte[10];BinaryPrimitives.WriteUInt16LittleEndian(body,request.TargetSlot);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),request.TargetTemplate);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(6),request.SourceSlot);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(8),request.Selection);
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,81,81,body),TransportKind.Game,PacketDirection.ClientToServer);
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,context,default));
        Check.Equal(2u,Source(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Count);fail=false;
        await handler.HandleAsync(packet,context,default);Check.Equal(3,frames.Count);Check.Equal((ushort)14,frames[0].Opcode);Check.Equal((ushort)81,frames[1].Opcode);Check.Equal((ushort)14,frames[2].Opcode);
        Check.Bytes(LocalQualityBoxPackets.Accepted(request.SourceSlot,2),frames[1].Body);
        Check.Equal(2u,Source(owner.Snapshot.Get<LocalAssetsSnapshot>()!).Count);
    }
    private static Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(pvf);items.Prepare([27601,101040585]);var catalog=new LocalQualityBoxCatalog(pvf);
        Check.Equal(2,catalog.Prepare([27601,101040585],items));Check.True(catalog.Source(15) is not null);Check.True(catalog.Source(897) is not null);Check.True(catalog.Source(14) is null);
        Check.Equal(LocalItemKind.Weapon,catalog.Target(27601)!.Kind);
        string path=pvf.ReadCommerceIndex("stackable").Entries[15];string text=pvf.ReadCommerceText(path),hash=pvf.Probe(path).Sha256;
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseSource(15,text+"\n[cool time]\n5000\n",hash));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseSource(15,text,Hash));
        string liberatedPath=pvf.ReadCommerceIndex("stackable").Entries[897],liberated=pvf.ReadCommerceText(liberatedPath),liberatedHash=pvf.Probe(liberatedPath).Sha256;
        Check.True(LocalQualityBoxCatalog.ParseSource(897,liberated,liberatedHash) is not null);
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseSource(897,liberated+"\n[need material]\n10015553 4\n[/need material]\n",liberatedHash));
        foreach(uint supported in LocalQualityBoxCatalog.SourceIds)
        {
            Check.True(catalog.Source(supported) is not null);
            string p=pvf.ReadCommerceIndex("stackable").Entries[supported],t=pvf.ReadCommerceText(p),h=pvf.Probe(p).Sha256;
            Check.True(LocalQualityBoxCatalog.ParseSource(supported,t,h) is not null);
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseSource(supported,t+"\n[cool time]\n5000\n",h));
        }
        Check.True(catalog.Source(490017880) is null);Check.True(catalog.MythologySource(490017880) is not null);
        string mythologyPath=pvf.ReadCommerceIndex("stackable").Entries[490017880],mythologyText=pvf.ReadCommerceText(mythologyPath),mythologyHash=pvf.Probe(mythologyPath).Sha256;
        Check.True(LocalQualityBoxCatalog.ParseMythologySource(mythologyText,mythologyHash) is not null);
        foreach(string bad in new[]{mythologyText.Replace("`[mythology kaleido]`","`[kaleido]`",StringComparison.Ordinal),
            mythologyText.Replace("490018223 100","490018223 10",StringComparison.Ordinal)})
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseMythologySource(bad,mythologyHash));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseMythologySource(mythologyText,Hash));
        var oculus=new LocalOculusBossEquipmentCatalog(pvf,items);oculus.Prepare();
        var mythicTemplate=items.PreparedTemplateIds.Select(id=>items.Get(id)!).Select(oculus.WithMythology)
            .FirstOrDefault(t=>t.MythologyHash is not null);
        Check.True(mythicTemplate is not null);
        var legacyMythic=mythicTemplate! with {MythologyHash=null,MythologyOptions=0};
        Check.True(items.IsMythology(legacyMythic));
        Check.True(!items.IsMythology(legacyMythic with {ResourceHash=Hash}));
        var initial=oculus.CreateMythology(mythicTemplate!,_=>0)!;Check.True(initial.Valid);
        var rerolled=oculus.RerollMythology(mythicTemplate!,initial,1,7)!;
        Check.True(rerolled.Valid);Check.Equal(initial.First,rerolled.First);Check.Equal(initial.Third,rerolled.Third);
        Check.Equal(rerolled,oculus.RerollMythology(mythicTemplate!,initial,1,7));
        Check.True(oculus.RerollAllMythology(mythicTemplate!,initial,7)!.Valid);
        var gold=catalog.Source(490000155)!;Check.Equal(1u,gold.StackLimit);Check.Equal(604800u,gold.RelativeLifetimeSeconds);Check.True(gold.PvfGiftItem);
        string goldPath=pvf.ReadCommerceIndex("stackable").Entries[490000155],goldText=pvf.ReadCommerceText(goldPath),goldHash=pvf.Probe(goldPath).Sha256;
        foreach(string bad in new[]{goldText.Replace("`[support]` `[magic stone]`","`[earring]`",StringComparison.Ordinal),goldText.Replace("[usable period]\n7","[usable period]\n0",StringComparison.Ordinal),
            goldText+"\n[except item index]\n1001\n[/except item index]\n"})
            Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseSource(490000155,bad,goldHash));
        string productionPath=pvf.ReadCommerceIndex("equipment").Entries[106030623];
        var production=LocalQualityBoxCatalog.ParseTargetFacts(pvf.ReadCommerceText(productionPath),pvf.Probe(productionPath).Sha256);
        Check.Equal((byte)4,production.Rarity);Check.Equal((byte)2,production.CustomAbilityCount);Check.Equal((byte)2,production.CustomAbilityType);
        Check.Equal((byte)2,LocalQualityBoxCatalog.ParseTargetFacts("[rarity]\n4\n[custom ability count]\n2\n[custom ability type]\n`epic production`\n",Hash).CustomAbilityType);
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseTargetFacts("[rarity]\n4\n[custom ability count]\n256\n",Hash));
        Check.Throws<InvalidDataException>(()=>LocalQualityBoxCatalog.ParseTargetFacts("[rarity]\n4\n[custom ability type]\n`epic production`\n[custom ability type]\n`warriors dungeon`\n",Hash));
        return Task.CompletedTask;
    }
    private sealed class ArcherCatalog(LocalItemTemplate source,LocalItemTemplate target):ILocalQualityBoxCatalog
    {
        public LocalItemTemplate? Source(uint id)=>id==source.TemplateId?source:null;
        public LocalItemTemplate? Target(uint id)=>id==target.TemplateId?target:null;
    }
    private static Task ArcherWeaponFromWeaponCompatibility()
    {
        var qualification=new LocalWeaponQualification(true,[new(16,35)]);
        var targetDef=new LocalItemTemplate(117000135,LocalItemKind.Weapon,9,64,12,1,45,105,ushort.MaxValue,Hash)
            {WeaponQualification=qualification,ArcherPermitted=true};
        var sourceDef=new LocalItemTemplate(15,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash);
        var catalog=new ArcherCatalog(sourceDef,targetDef);
        var owner=Guid.NewGuid();
        var weaponId=Guid.NewGuid();
        var equipped=new LocalEquippedWeapon(weaponId,117000135,840014705,45,45,105,ushort.MaxValue,Hash){Qualification=qualification};
        var raw=new byte[119];
        raw[10]=10;
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14),10349096);
        raw[19]=2;
        var attrs=new LocalItemAttributes(840014705,45,Reinforcement:10,AmplificationType:2,Enchantment:10349096)
            {Epic110Options=new(25,1264,1265,1266,1267,0,false,0)};
        var weaponRow=new LocalWeaponAsset(equipped,3,12,raw.ToImmutableArray(),attrs);
        // FromWeapon 还原的模板不含 DB 未持久化的 ArcherPermitted=true
        Check.True(!LocalItemRules.FromWeapon(weaponRow).Template.ArcherPermitted);
        var sourceRow=new LocalItemAsset(Guid.NewGuid(),sourceDef,5,0,65,new(0,0),new byte[119].ToImmutableArray(),[]);
        var character=new LocalCharacter(7,0,"缪斯",16,110,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,100,100,0,0,Hash,Weapon:equipped)
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalGameplayProfile.Empty.Progression with {Hp=100}}};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var assets=new LocalAssetsSnapshot(owner,1,7,1,[weaponRow]){Items=[sourceRow]};
        var cmd=new LocalQualityBoxCommand(1,12,117000135,65,0){TargetList=3};
        var plan=LocalQualityBoxRules.Plan(account,assets,cmd,catalog,1796470000,123456);
        Check.Equal(123456u,plan.Assets.Weapons.Single().Attributes!.QualitySeed);
        Check.Equal(4u,plan.Result.Remaining);
        return Task.CompletedTask;
    }
}

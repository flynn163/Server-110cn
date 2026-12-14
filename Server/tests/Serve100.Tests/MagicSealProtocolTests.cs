using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class MagicSealProtocolTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Magic seal independent command393 and inventory119 vectors preserve unrelated bytes",Vectors);
        yield return("Magic seal typed inventory cargo and actor projection survive movement",Projection);
        yield return("Magic seal change request replaces one option and charges the modification fee",Change);
    }
    private static Task Vectors()
    {
        var request=LocalMagicSealPackets.ReadUnseal(Convert.FromHexString("2000FFFF"));
        Check.Equal((ushort)32,request.EquipmentSlot);Check.Equal(ushort.MaxValue,request.ScrollSlot);
        Check.Throws<ProtocolException>(()=>LocalMagicSealPackets.ReadUnseal([32,0,255]));
        Check.Throws<ProtocolException>(()=>LocalMagicSealPackets.ReadUnseal([32,0,255,255,0]));
        var source=Enumerable.Range(0,119).Select(i=>(byte)i).ToArray();Array.Clear(source,0x47,16);
        var result=LocalMagicSealPackets.UnsealedCore(source,[new(15,20,25),new(41,30,35)],77);
        Check.Bytes(Convert.FromHexString("020F2900141E001923004DFF00000000"),result.AsSpan(0x47,16).ToArray());
        Check.Bytes(source.AsSpan(0,0x47).ToArray(),result.AsSpan(0,0x47).ToArray());Check.Bytes(source.AsSpan(0x57).ToArray(),result.AsSpan(0x57).ToArray());
        Check.Bytes(new byte[16],source.AsSpan(0x47,16).ToArray());
        Check.Throws<ProtocolException>(()=>LocalMagicSealPackets.UnsealedCore(result,[new(15,0,0)],0));
        Check.Throws<ProtocolException>(()=>LocalMagicSealPackets.UnsealedCore(source,[new(15,0,0),new(15,1,1)],0));
        Check.Throws<ProtocolException>(()=>LocalMagicSealPackets.UnsealedCore(source,[new(15,101,0)],0));
        return Task.CompletedTask;
    }
    private static Task Projection()
    {
        string hash=new('A',64);
        var row=new LocalItemAsset(Guid.NewGuid(),new(20,LocalItemKind.Weapon,9,64,12,1,45,1,ushort.MaxValue,hash),1,0,32,
            new LocalItemAttributes(123,45){MagicSeal=new(new(15,20,25),new(41,30,35),null,77,150,hash)},
            new byte[119].ToImmutableArray(),[]);
        var inventory=LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(row));
        Check.Bytes(Convert.FromHexString("020F2900141E001923004DFF00000000"),inventory.AsSpan(0x47,16).ToArray());
        var worn=row with {Location=3,Slot=12};var view=LocalAssetsModule.EquipmentView(worn);
        Check.Bytes(inventory.AsSpan(0x47,16).ToArray(),view.Raw119.AsSpan(0x47,16).ToArray());
        var cargo=LocalAssetsPackets.Cargo(2,152,[LocalAssetsModule.ItemView(row with {Location=2,Slot=0})]);
        // Cargo2 header is five bytes, followed by the independent 153-byte row and a trailing zero.
        Check.Bytes(inventory.AsSpan(0x47,16).ToArray(),cargo.AsSpan(5+0x47,16).ToArray());
        Check.True(!LocalItemRules.OrdinaryNew(row));
        string reinforcedHash=new('B',64);
        var reinforcedRaw=new byte[119];reinforcedRaw[10]=3;
        var reinforced=new LocalItemAsset(Guid.NewGuid(),new(20,LocalItemKind.Equipment,9,64,21,1,0,1,ushort.MaxValue,reinforcedHash){WornSlotIsNative=true},1,0,9,
            new LocalItemAttributes(1,0){Reinforcement=3},reinforcedRaw.ToImmutableArray(),[]);
        Check.True(LocalItemRules.MagicSealSource(reinforced));
        Check.True(!LocalItemRules.OrdinaryNew(reinforced));
        Check.True(!LocalItemRules.MagicSealSource(reinforced with {Attributes=reinforced.Attributes with {Reinforcement=1}}));
        LocalMagicSealRules.ValidateState(reinforced with {Attributes=reinforced.Attributes with {
            MagicSeal=new(new(15,20,25),null,null,77,80,reinforcedHash)}});
        return Task.CompletedTask;
    }
    private static Task Change()
    {
        var last=LocalMagicSealPackets.ReadChange(Client110MallGiftPackets.TrimFixedC2SPadding(429,Convert.FromHexString("24000000000000000000000000000000"),6));
        var first=LocalMagicSealPackets.ReadChange(Client110MallGiftPackets.TrimFixedC2SPadding(429,Convert.FromHexString("24000000000100000000000000000000"),6));
        Check.Equal((ushort)36,last.EquipmentSlot);Check.Equal((byte)0,last.OptionIndex);
        Check.Equal((byte)1,first.OptionIndex);
        var third=LocalMagicSealPackets.ReadChange(Convert.FromHexString("240000000002"));
        Check.Equal((byte)2,third.OptionIndex);
        Check.Throws<ProtocolException>(()=>LocalMagicSealPackets.ReadChange(Convert.FromHexString("240000010000")));
        string hash=new('A',64);
        var definition=new LocalMagicSealDefinition(20,hash,150,
            [new(1,1,2,2,10,40,[new(1,[new(15,1),new(16,1),new(25,0)])])],
            [new(1,10000),new(2,600),new(3,0)],[new(0.4,0.5,1)],300);
        var state=new LocalMagicSealState(new(15,20,25),new(16,10,12),null,77,150,hash);
        var owner=Guid.NewGuid();
        var character=new LocalCharacter(1,0,"Seal",0,20,0,1,new LocalCharacterStats(ImmutableDictionary<string,long>.Empty),1,0,0,0,0,0,new string('C',64));
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var template=new LocalItemTemplate(20,LocalItemKind.Equipment,9,64,21,1,0,1,ushort.MaxValue,hash){WornSlotIsNative=true};
        var item=new LocalItemAsset(Guid.NewGuid(),template,1,0,21,new LocalItemAttributes(1,0){MagicSeal=state},new byte[119].ToImmutableArray(),[]);
        var assets=new LocalAssetsSnapshot(owner,1,1,1,[]){Items=[item],Gold=1000};
        var next=LocalMagicSealRules.PlanChange(account,assets,new(9,21,0),new ChangeCatalog(definition),_=>0);
        var changed=LocalItemRules.All(next).Single().Attributes.MagicSeal??throw new InvalidDataException("Changed seal is absent");
        Check.Equal(700L,next.Gold);
        Check.Equal((byte)15,changed.First.Id);Check.Equal((byte)22,changed.First.FirstRatio);Check.Equal((byte)22,changed.First.SecondRatio);
        Check.Equal(new LocalMagicSealOption(16,10,12),changed.Second);Check.Equal(77,changed.Seed);Check.Equal(150u,changed.GoldCost);Check.Equal(300u,changed.LastChangeCost);
        var second=LocalMagicSealRules.PlanChange(account,assets,new(9,21,1),new ChangeCatalog(definition),_=>0).Items.Single().Attributes.MagicSeal!;
        Check.Equal(state.First,second.First);Check.Equal((byte)22,second.Second!.FirstRatio);
        var three=state with {Third=new LocalMagicSealOption(17,30,31)};
        var threeItem=item with {Attributes=item.Attributes with {MagicSeal=three}};
        var threeAssets=assets with {Items=[threeItem]};
        var changedThird=LocalMagicSealRules.PlanChange(account,threeAssets,new(9,21,2),new ChangeCatalog(definition with
        {
            Tiers=[new(1,1,1,3,10,40,[new(1,[new(15,1),new(16,1),new(17,1),new(18,1)])])]
        }),_=>0).Items.Single().Attributes.MagicSeal!;
        Check.Equal(three.First,changedThird.First);Check.Equal(three.Second,changedThird.Second);
        Check.Equal((byte)18,changedThird.Third!.Id);
        Check.Throws<InvalidDataException>(()=>LocalMagicSealRules.PlanChange(account,assets,new(9,21,2),new ChangeCatalog(definition),_=>0));
        Check.Throws<InvalidDataException>(()=>LocalMagicSealRules.PlanChange(account,assets with {Gold=299},new(9,21,0),new ChangeCatalog(definition),_=>0));
        return Task.CompletedTask;
    }
    private sealed class ChangeCatalog(LocalMagicSealDefinition definition) : ILocalMagicSealCatalog
    {
        public LocalMagicSealDefinition? GetMagicSeal(uint template)=>template==definition.TemplateId?definition:null;
    }
}

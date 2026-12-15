using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalTitleEnchantPacketTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Title enchant independent153 N13 N14 and Actor vectors retain both native U16 keys",RandomPair);
        yield return("Title enchant ordinary card replacement clears the pair in inventory worn and Actor bytes",CardReplacement);
    }
    private static LocalItemAsset Title(ushort option)
    {
        var template=new LocalItemTemplate(0x11223344,LocalItemKind.Equipment,9,64,13,1,45,1,ushort.MaxValue,new string('A',64))
            {WornSlotIsNative=true};
        var row=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,new(0x01234567,45,5,6,2,0x0908,Binding:1),
            new byte[119].ToImmutableArray(),[]);
        return LocalTitleEnchantCore.WithState(row,new(10012,option,new string('B',64)));
    }
    // Independent synthetic vectors: the native97/99 fields are manually LE,
    // never generated through the production title/core or packet encoders.
    // Legacy stored title durability 45 is projected as native zero.
    private static byte[] Row(string slot,string pair,string card="0000000000")=>Convert.FromHexString(
        slot+"443322116745230105000001"+card+"020809"+new string('0',130)+"06"+new string('0',18)+pair+new string('0',104));
    private static byte[] Actor(string pair,string card="0000000000")=>Convert.FromHexString(
        "0D443322116745230105000000000000"+card+"02080900000000000000000006000000000000000000"
        +(pair=="00000000"?"00000000":"04000000"+pair)+"0000000000000000000000000000000000000000000400000000000000");
    private static void Projection(LocalItemAsset row,string pair,string card="0000000000")
    {
        byte[] expected=Row("0900",pair,card);
        Check.Equal(153,expected.Length);
        var view=LocalAssetsModule.ItemView(row);
        Check.Bytes(Convert.FromHexString(pair),view.Raw119.AsSpan(97,4).ToArray());
        Check.Bytes(expected,LocalAssetsPackets.ItemRow(view));
        // Complete N13: list/expansion/count, gold row, coin row, source row.
        var bag=new byte[464];bag[3]=3;bag[158]=1;bag[160]=1;expected.CopyTo(bag,311);
        Check.Bytes(bag,LocalAssetsPackets.OrdinaryBag(0,0,[view]));
        var worn=row with {Location=3,Slot=13};
        byte[] wornRow=Row("0D00",pair,card);
        Check.Bytes(wornRow,LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(worn)));
        Check.Bytes(new byte[]{3,1,0}.Concat(wornRow).ToArray(),
            LocalAssetsPackets.OrdinaryWornUpdate(13,LocalAssetsModule.ItemView(worn)));
        byte[] actor=Actor(pair,card);
        Check.Equal(pair=="00000000"?76:80,actor.Length);
        Check.Bytes(actor,LocalEquipmentPackets.ActorRow(LocalAssetsModule.EquipmentView(worn)));
    }
    private static Task RandomPair()
    {
        Projection(Title(1),"1C270100");
        Projection(Title(174),"1C27AE00");
        return Task.CompletedTask;
    }
    private static Task CardReplacement()
    {
        var row=LocalTitleEnchantCore.WithoutState(Title(174));
        row=LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Enchantment=0x01020304,EnchantUpgradeCount=2});
        Check.True(row.Attributes.TitleEnchant is null);
        Projection(row,"00000000","0403020102");
        return Task.CompletedTask;
    }
}

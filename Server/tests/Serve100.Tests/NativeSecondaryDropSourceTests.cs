using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class NativeSecondaryDropSourceTests
{
    private const string Ordinary="""
        [drop prob count]
        2
        [drop prob]
        `default` 1 15 1000 0 16 200 2000 0 `extra` 1 15 500 0 16 200 800 0
        [dungeon difficulty drop bonusrate]
        1 1 1 1 1
        [/dungeon difficulty drop bonusrate]
        """;
    private const string Hell="""
        [drop prob count]
        2
        [dungeon difficulty drop prob]
        1 44 0 0 0 0 0 45 200 335 875 1000 1400 1000
        [basis of rarity dicision]
        2 0 599000 993000 993000 1000000 1000001 1000001 1000002
        """;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Secondary drop parser preserves named and hell probability rows",Parse);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return ("Actual PVF secondary drop sources preserve distinct native grammars",Actual);
    }

    private static Task Parse()
    {
        var ordinary=LocalDungeonSecondaryDropSource.Parse("etc/itemdropinfo_monseter_extra.etc",Ordinary,new string('A',64));
        Check.Equal("drop prob",ordinary.ProbabilityTag);Check.Equal(2,ordinary.DeclaredCount);
        Check.Equal(2,ordinary.Profiles.Length);Check.Equal("default",ordinary.Profiles[0].Name);
        Check.Equal((decimal)1000,ordinary.Profiles[0].Values[2]);
        var hell=LocalDungeonSecondaryDropSource.Parse("etc/itemdropinfo_monster_hell.etc",Hell,new string('B',64));
        Check.Equal("dungeon difficulty drop prob",hell.ProbabilityTag);Check.Equal(1,hell.Profiles.Length);
        Check.Equal((decimal)1400,hell.Profiles[0].Values[^2]);
        Check.Throws<InvalidDataException>(()=>LocalDungeonSecondaryDropSource.Parse([]));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSecondaryDropSource.Parse([
            ("etc/itemdropinfo_monseter_extra.etc",Ordinary,new string('A',64)),
            ("etc/itemdropinfo_monseter_extra.etc",Ordinary,new string('A',64))]));
        var first=LocalDungeonSecondaryDropSource.Parse([("etc/itemdropinfo_monster_hell.etc",Hell,new string('B',64)),
            ("etc/itemdropinfo_monseter_extra.etc",Ordinary,new string('A',64))]);
        var second=LocalDungeonSecondaryDropSource.Parse([("etc/itemdropinfo_monseter_extra.etc",Ordinary,new string('A',64)),
            ("etc/itemdropinfo_monster_hell.etc",Hell,new string('B',64))]);
        Check.True(first.Sources.Select(row=>row.Hash).SequenceEqual(second.Sources.Select(row=>row.Hash)));
        string signed="\n[item drop ref table]\n1 0 1 2 -1 3\n";
        var aligned=LocalDungeonSecondaryDropSource.Parse("etc/itemdropinfo_monster_hell.etc",Hell+signed,new string('B',64));
        Check.Equal(-1,aligned.ItemDropWindows[1].Down);
        Check.Throws<InvalidDataException>(()=>LocalDungeonSecondaryDropSource.Parse("etc/itemdropinfo_monseter_extra.etc",Ordinary+signed,new string('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSecondaryDropSource.Parse("etc/itemdropinfo_monster_hell.etc",Hell+signed.Replace("2 -1 3","2 1 -3"),new string('B',64)));
        Check.Throws<InvalidDataException>(()=>LocalDungeonSecondaryDropSource.Parse("etc/itemdropinfo_monster_hell.etc",Hell+signed.Replace("2 -1 3","2 -3 3"),new string('B',64)));
        return Task.CompletedTask;
    }

    private static Task Actual()
    {
        using var configuration=Serve100.Host.EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(configuration.PvfPath,configuration.ClientProfilePath);
        var source=LocalDungeonSecondaryDropSource.Prepare(resources);
        Check.Equal(LocalDungeonSecondaryDropSource.Paths.Length,source.Sources.Length);
        var extra=source.Sources.Single(row=>row.Path.EndsWith("monseter_extra.etc",StringComparison.Ordinal));
        Check.Equal(LocalDungeonSecondaryDropSource.SourceKind.MonsterExtra,extra.Kind);
        Check.True(extra.DeclaredCount==7&&extra.ProbabilityRows.Length==7&&extra.RarityThresholds.Length==32
            &&extra.ItemDropRefTable.Length==600&&extra.ItemDropWindows.Length==200
            &&extra.RarityControl.SequenceEqual(new[]{2,13,17,0,-5}));
        Check.Equal((byte)1,extra.ItemDropWindows[0].Level);
        Check.Equal(0,extra.ItemDropWindows[0].Down);
        Check.Equal((byte)3,extra.ItemDropWindows[0].Up);
        Check.Equal((byte)200,extra.ItemDropWindows[^1].Level);
        var hell=source.Sources.Single(row=>row.Path.EndsWith("monster_hell.etc",StringComparison.Ordinal));
        Check.Equal(LocalDungeonSecondaryDropSource.SourceKind.MonsterHell,hell.Kind);
        Check.Equal("dungeon difficulty drop prob",hell.ProbabilityTag);Check.True(hell.ProbabilityRows.Length==2&&hell.RarityThresholds.Length==16
            &&hell.ItemDropWindows.Length==200&&hell.RarityControl.SequenceEqual(new[]{2,13,17,0,-5}));
        var objectSource=source.Sources.Single(row=>row.Path.EndsWith("itemdropinfo_object.etc",StringComparison.Ordinal));
        Check.Equal(LocalDungeonSecondaryDropSource.SourceKind.Object,objectSource.Kind);
        Check.True(objectSource.ProbabilityRows.Length==4&&objectSource.MonsterBonus.Length==20
            &&objectSource.RarityControl.SequenceEqual(new[]{2,13,17,0,-5}));
        var tog=source.Sources.Single(row=>row.Path.EndsWith("togclearreward.etc",StringComparison.Ordinal));
        Check.Equal(LocalDungeonSecondaryDropSource.SourceKind.TowerClearReward,tog.Kind);
        Check.True(tog.TowerClearReward is not null&&tog.RarityControl.SequenceEqual(new[]{2,13,17,0,-5}));
        var control=source.Sources.Single(row=>row.Path.EndsWith("itemdropinfo_control.etc",StringComparison.Ordinal));
        Check.Equal(LocalDungeonSecondaryDropSource.SourceKind.Control,control.Kind);
        Check.True(control.Control is not null&&control.Control.GoldLevelRates.Length==400
            &&control.Control.EquipmentLevelControls.Length==1);
        var controls=control.Control!;
        Check.Equal((uint)0,controls.EquipmentLevelControls[0].MinimumLevel);
        Check.Equal((uint)1000,controls.EquipmentLevelControls[0].MaximumLevel);
        Check.True(controls.EquipmentLevelControls[0].Rates.SequenceEqual(new uint[]{1000,1000,1000,1000,1000}));
        Check.True(source.Sources.All(row=>row.Hash.Length==64));
        return Task.CompletedTask;
    }
}

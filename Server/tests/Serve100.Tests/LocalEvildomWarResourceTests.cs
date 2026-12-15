using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class LocalEvildomWarResourceTests
{
    private static readonly ushort[] ModeIds=[0,1,2,4,6];
    private static readonly uint[] FirstIds=[5416,5422,5436,100000225,100002670];
    private const string Map="[monster]\n42 1 0 100 200 0 1 1 `[fixed]` `[boss]`\n[/monster]\n";
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Evildom rare talisman box scopes its malformed account job label to the exact resource family",RareTalismanSource);
        yield return("Evildom resources freeze five modes complete rewards and raw source fields",Modes);
        yield return("Evildom resources materialize layers alternatives and directed warps without losing declarations",Maps);
        yield return("Evildom resources preserve root maze grammar and object clear declarations",RootMaze);
        yield return("Evildom resources reject duplicate modes malformed pools missing maps and invalid warps",Malformed);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Evildom PVF prepares five complete modes and thirty declared dungeons",Actual);}

    private static Task RareTalismanSource()
    {
        const string source="""
            [name]
            `Synthetic`
            [grade]
            1
            [rarity]
            3
            [usable job]
            `[account]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [weight]
            1
            [price]
            0
            [stackable type]
            `[legacy]` 0
            [action type]
            `[rune random box]` 1 1
            [/action type]
            [action usable place]
            `[village]`
            [/action usable place]
            """;
        string hash=new('A',64);var parsed=LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(10310785,false,source,hash);
        Check.Equal(ushort.MaxValue,parsed.UsableJobs);Check.Equal(hash,parsed.ResourceHash);Check.Equal((ushort)65,parsed.FirstBagSlot);
        Check.Equal(ushort.MaxValue,LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(10310787,false,
            source.Replace("`[rune random box]` 1 1","`[rune random box]` 0 1",StringComparison.Ordinal),hash).UsableJobs);
        string account=source.Replace("`[rune random box]` 1 1","`[rune random box]` 1 5",StringComparison.Ordinal);
        string trade=account.Replace("[attach type]\n`[account]`","[attach type]\n`[trade]`",StringComparison.Ordinal);
        Check.Equal(ushort.MaxValue,LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(490016754,false,account,hash).UsableJobs);
        Check.Equal(ushort.MaxValue,LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(490018313,false,account,hash).UsableJobs);
        Check.Equal(ushort.MaxValue,LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(490017224,false,trade,hash).UsableJobs);
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(490017224,false,account,hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(490016754,false,source,hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(10310784,false,source,hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(10310785,false,source.Replace("`[rune random box]` 1 1","`[rune random box]` 1 0",StringComparison.Ordinal),hash));
        return Task.CompletedTask;
    }

    private static Task Modes()
    {
        int reads=0;var catalog=Catalog(readMap:_=>{reads++;return Map;});
        Check.Equal(5,catalog.Prepare());Check.Equal(60,reads);
        Check.True(catalog.Modes.Select(value=>value.Mode).SequenceEqual(ModeIds));
        Check.True(catalog.Get(3) is null&&catalog.Get(ushort.MaxValue) is null);
        var rules=catalog.Rules;Check.Equal(30,(int)rules.NeedFatigue);Check.Equal(3000,rules.LimitTimeSeconds);
        Check.Equal(1,rules.DailyEntryLimit);Check.Equal(1,rules.WeeklyEntryLimit);Check.Equal(74,rules.MovieTime);
        Check.Equal(300,rules.DisconnectWaitTime);Check.Equal(10310974U,rules.DisconnectRetryItemId);
        Check.Equal(new LocalEvildomWarAreaPosition(67,1,891,291),rules.RecruitingArea);
        Check.Equal(new LocalEvildomWarAreaPosition(67,2,468,208),rules.WaitingArea);
        Check.Equal(2,rules.RewardGroups.Length);Check.True(rules.RewardGroups[0].Items[0].SequenceEqual(new[]{3,0,-1,0,9372}));
        Check.True(rules.RawSections.Single(value=>value.Name=="future raw rule").Values.SequenceEqual(new[]{-7,88}));
        Check.Equal(64,rules.SourceHash.Length);
        for(int at=0;at<5;at++)
        {
            var mode=catalog.Modes[at];Check.Equal((byte)(at<2?4:1),mode.MemberCount);
            Check.Equal((byte)(at==3?100:95),mode.MinimumLevel);Check.Equal(5,mode.Dungeons.Length);
            Check.True(mode.Dungeons.Select(value=>value.DungeonId).SequenceEqual(Enumerable.Range(0,5).Select(index=>FirstIds[at]+(uint)index)));
            Check.Equal(FirstIds[at]+5,mode.HiddenDungeon.DungeonId);Check.Equal(1000,mode.HiddenDungeon.HiddenRawValue!.Value);
            Check.True(mode.RewardGroupIds.SequenceEqual(new[]{0,6}));Check.True(mode.RewardPreviewItemIds.SequenceEqual(new uint[]{10315226,490017284}));
            foreach(var dungeon in mode.Dungeons.Append(mode.HiddenDungeon))
            {
                Check.Equal((byte)135,dungeon.Dungeon.BasisLevel);Check.Equal((ushort)0,dungeon.Dungeon.EntryFatigueCost);
                Check.Equal((ushort)0,dungeon.Dungeon.RoomFatigueCost);Check.True(!dungeon.Dungeon.UsesOrdinaryRewards&&!dungeon.Dungeon.UsesOrdinaryMonsterDrops);
                Check.Equal(64,dungeon.SourceHash.Length);Check.Equal(dungeon.SourceHash,dungeon.Dungeon.ResourceHash);
            }
        }
        Check.Equal(60,reads);return Task.CompletedTask;
    }

    private static Task Maps()
    {
        string dungeon=Dungeon().Replace("`map` 0 0 100 `boss` 1 0 101","`map` 0 0 100 `layered` 0 0 102 `boss` 1 0 101 103",StringComparison.Ordinal)
            +"\n[warp map condition]\n[source grid pos]\n0 0\n[dest grid pos]\n1 0\n[/warp map condition]\n";
        var prepared=Catalog(firstDungeon:dungeon).Get(0)!.Dungeons[0];
        Check.Equal(3,prepared.MapPlacements.Length);Check.True(prepared.MapPlacements[2].MapIds.SequenceEqual(new uint[]{101,103}));
        Check.True(prepared.MapVariants.Select(value=>value.Room.MapId).Order().SequenceEqual(new uint[]{100,101,102,103}));
        Check.Equal(1,prepared.Dungeon.Warps.Length);Check.Equal(new LocalDungeonWarp(0,0,1,0),prepared.Dungeon.Warps[0]);
        Check.True(prepared.MapVariants.Single(value=>value.Room.MapId==102).Room.Monsters is [{Code:42}]);
        Check.Equal((byte)4,prepared.MapVariants.Single(value=>value.Room.MapId==103).Room.Gates);
        Check.True(prepared.SourceText.Contains("`layered`",StringComparison.Ordinal));return Task.CompletedTask;
    }

    private static Task RootMaze()
    {
        string source=Dungeon().Replace("[maze info]\n","",StringComparison.Ordinal)
            +"\n[clear condition]\n[destroy object]\n109049759 1\n[/clear condition]\n[evildom war dungeon subtype]\n1\n[coin limit]\n4\n";
        var prepared=Catalog(firstDungeon:source,readMap:id=>id==101?Map+"\n[passive object]\n109049759 100 200 0\n[/passive object]\n":Map).Get(0)!.Dungeons[0];
        Check.True(prepared.UsesRootMazeGrammar);Check.Equal(source,prepared.SourceText);
        Check.Equal(1,prepared.DungeonSubtypeRaw!.Value);Check.Equal(4,prepared.SourceCoinLimit!.Value);
        Check.True(prepared.ClearConditionsRaw[0].Sections[0].Values.SequenceEqual(new[]{109049759,1}));
        Check.Equal(Map,prepared.MapVariants[0].SourceText);
        Check.Throws<InvalidDataException>(()=>Catalog(firstDungeon:source+"\n[size]\n2 1\n"));
        Check.Throws<InvalidDataException>(()=>Catalog(firstDungeon:source.Replace("[greed]\n`BE`\n","",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }

    private static Task Malformed()
    {
        Check.Throws<InvalidDataException>(()=>Catalog(rules:Rules().Replace("0 95","0 95 0 95",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Catalog(rules:Rules().Replace("3 0 -1 0 9372","3 0 -1 0",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Catalog(rules:Rules().Replace("0 0 6","0 99",StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>Catalog(rules:Rules()+"\n[need fatigue]\n30\n"));
        Check.Throws<InvalidDataException>(()=>Catalog(readMap:_=>throw new InvalidDataException("Missing map")));
        Check.Throws<InvalidDataException>(()=>Catalog(knownMonster:_=>false));
        Check.Throws<InvalidDataException>(()=>Catalog(firstDungeon:Dungeon()+"\n[warp map condition]\n[source grid pos]\n0 0\n[dest grid pos]\n5 0\n[/warp map condition]"));
        Check.Throws<InvalidDataException>(()=>Catalog(firstDungeon:Dungeon()+"\n[warp map condition]\n[source grid pos]\n0 0\n[dest grid pos]\n1 0\n"));
        Check.Throws<InvalidDataException>(()=>Catalog(firstDungeon:Dungeon().Replace("`boss` 1 0 101","`random` 1 0 101",StringComparison.Ordinal)));
        return Task.CompletedTask;
    }

    private static Task Actual()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data","Pvf","Script.pvf"),Path.Combine(Program.Root,"Data","Pvf","Client100Profile.json"));
        var catalog=new LocalEvildomWarCatalog(resources);Check.Equal(5,catalog.Prepare());
        Check.Equal(30,catalog.Modes.Sum(value=>value.Dungeons.Length+1));Check.Equal(6,catalog.Rules.RewardGroups.Length);
        Check.Equal(35,catalog.Rules.RewardGroups.Sum(value=>value.Items.Length));
        Check.Equal(10,catalog.Modes.SelectMany(mode=>mode.Dungeons.Append(mode.HiddenDungeon)).Count(d=>d.Dungeon.EvildomClearCondition is not null));
        Check.True(catalog.Modes.Select(value=>value.Mode).SequenceEqual(ModeIds));
        for(int at=0;at<5;at++)
        {
            var mode=catalog.Modes[at];Check.Equal((byte)(at==3?100:95),mode.MinimumLevel);
            Check.Equal((byte)(at<2?4:1),mode.MemberCount);Check.Equal(FirstIds[at]+5,mode.HiddenDungeon.DungeonId);
            Check.Equal(5,mode.Dungeons.Length);Check.Equal(1,mode.Dungeons.Count(value=>value.RawFlag==1));
            Check.True(mode.Dungeons.Any(value=>!value.Dungeon.Warps.IsEmpty));
            Check.True(mode.Dungeons.Append(mode.HiddenDungeon).All(value=>value.MapVariants.Length>=value.Dungeon.Rooms.Length));
        }
        return Task.CompletedTask;
    }

    private static LocalEvildomWarCatalog Catalog(string? rules=null,string? firstDungeon=null,Func<uint,string>? readMap=null,Func<uint,bool>? knownMonster=null)
        =>LocalEvildomWarCatalog.Parse(rules??Rules(),FirstIds.SelectMany(first=>Enumerable.Range(0,6).Select(index=>first+(uint)index))
            .ToDictionary(id=>id,id=>id==5416&&firstDungeon is not null?firstDungeon:Dungeon()),readMap??(_=>Map),knownMonster??(_=>true),_=>true);
    private static string Dungeon()=>"[minimum required level]\n95\n[basis level]\n135\n[designate dungeon difficulty]\n2\n[maze info]\n[size]\n2 1\n[greed]\n`BE`\n[map specification]\n`map` 0 0 100 `boss` 1 0 101\n[/map specification]\n[start map]\n0 0\n[/start map]\n[boss map]\n1 0\n[/boss map]\n";
    private static string Rules()
    {
        var result=new StringBuilder("[dungeon list]\n");
        for(int at=0;at<5;at++)for(int index=0;index<5;index++)result.Append($"{ModeIds[at]} {(index==0?1:0)} {FirstIds[at]+index} ");
        result.Append("\n[/dungeon list]\n[hidden dungeon]\n");for(int at=0;at<5;at++)result.Append($"{ModeIds[at]} {FirstIds[at]+5} 1000 ");
        result.Append("\n[/hidden dungeon]\n[party member count]\n0 4 1 4 2 1 4 1 6 1\n[/party member count]\n[limit level]\n0 95 1 95 2 95 4 100 6 95\n[/limit level]\n");
        result.Append("[recruiting area]\n67 1 891 291\n[waiting area]\n67 2 468 208\n[limit time]\n3000\n[incount dungeon index]\n5428\n[movie time]\n74\n[limit daily enter count]\n1\n[limit weekly enter count]\n1\n[need fatigue]\n30\n[disconnect wait time]\n300\n[disconnect retry item]\n10310974\n[sword dungeon buff rate]\n15\n[shield dungeon buff rate]\n15\n[challenge sword dungeon buff rate]\n30\n[challenge shield dungeon buff rate]\n30\n");
        result.Append("[reward group data info]\n[reward group items]\n0 3 0 -1 0 9372 3 1 10310788 1 500\n[/reward group items]\n[reward group items]\n6 0 1 10310783 4 5000\n[/reward group items]\n[/reward group data info]\n[reward datas]\n");
        foreach(ushort mode in ModeIds)result.Append($"[reward data list]\n{mode} 0 6\n[/reward data list]\n");
        result.Append("[/reward datas]\n[reward preview info]\n");foreach(ushort mode in ModeIds)result.Append($"[item info]\n{mode} 10315226 490017284\n");
        return result.Append("[/reward preview info]\n[future raw rule]\n-7 88\n").ToString();
    }
}

using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
namespace Serve100.Tests;
internal static partial class DungeonDropResourceTests
{
    internal static LocalDungeonDropCatalog ClassicHellBattleDrops(LocalDungeonDefinition ordinary,byte level,uint epic)
    {
        string hell="[drop prob count]\n1\n[dungeon difficulty drop prob]\n1 200 1000 1000 1000 1000 1000\n"
            +"[basis of rarity dicision]\n1 0 0 0 0 1000000 1000001 1000001 1000002\n"
            +"[item drop ref table]\n"+string.Join(" ",Enumerable.Range(1,level).Select(i=>$"{i} 0 1"))+"\n";
        var secondary=LocalDungeonSecondaryDropSource.Parse([("etc/itemdropinfo_monster_hell.etc",hell,DefinitionHash)]);
        string item=Equipment.Replace("\r\n","\n").Replace("[grade]\n5",$"[grade]\n{level}").Replace("[rarity]\n0","[rarity]\n4");
        return LocalDungeonDropCatalog.Parse(Common,NativeGround,[Candidate(100,Equipment),Candidate(epic,item)],[ordinary],secondary:secondary,isClient110:true);
    }
    private static Task ClassicHellDrops()
    {
        LocalDungeonSecondaryDropSource Source(int odds)=>LocalDungeonSecondaryDropSource.Parse([("etc/itemdropinfo_monster_hell.etc",
          $"[drop prob count]\n2\n[dungeon difficulty drop prob]\n1 4 0 0 0 0 0 5 5 {odds} {odds} {odds} {odds} {odds}\n"
          +"[basis of rarity dicision]\n2 0 0 0 0 1000000 1000001 1000001 1000002 0 1000000 1000000 1000000 1000000 1000001 1000001 1000002\n[item drop ref table]\n1 0 0 2 0 0 3 0 0 4 0 0 5 -1 3\n",DefinitionHash)]);
        var seed=Definition() with {HellDungeon=true};
        var room=seed.Start with {Monsters=[seed.Start.Monsters[0] with {HellPhase=1},seed.Start.Monsters[0] with {HellPhase=2},seed.Start.Monsters[0] with {HellPhase=2}]};
        LocalDungeonDefinition Active(char difficulty,byte rolls)=>LocalClassicHellRules.Activate(seed,
            new(new(3330,24,"ticket","classic",[]),0,0,room,2){FinalReward=new(2,31,difficulty,rolls,DefinitionHash)});
        var active=Active('A',8);
        var fixture=Equipment.Replace("\r\n","\n");
        var epic=fixture.Replace("[rarity]\n0","[rarity]\n4").Replace("[grade]\n5","[grade]\n6");
        var legendary=fixture.Replace("[rarity]\n0","[rarity]\n6").Replace("[grade]\n5","[grade]\n6");
        var blue=fixture.Replace("[rarity]\n0","[rarity]\n1").Replace("[grade]\n5","[grade]\n7");
        var candidates=new[]{Candidate(10,epic),Candidate(11,legendary),Candidate(12,epic.Replace("[creation rate]\n1","[creation rate]\n0")),Candidate(13,epic) with {Grade=8},Candidate(14,blue),Candidate(15,epic) with {Grade=5}};
        var catalog=LocalDungeonDropCatalog.Parse(Common,NativeGround,candidates,[seed],secondary:Source(1000),isClient110:true);
        Check.Equal(1,catalog.ClassicHellPoolCount(5,4));
        Check.Equal(1,catalog.ClassicHellPoolCount(5,6));
        var monster=room.Monsters[2];
        var fresh=Run(active);
        Check.True(LocalClassicHellRules.HasLivingEarlierPhase(fresh,room,404));
        Check.True(catalog.Roll(fresh,402,room.Monsters[0]).IsEmpty);
        Check.True(catalog.Roll(fresh,403,room.Monsters[1]).IsEmpty);
        Check.True(catalog.Roll(fresh,404,monster).IsEmpty);
        var beforeLast=fresh with {DeadActors=ImmutableHashSet.Create<ushort>(402,403)};
        Check.True(!LocalClassicHellRules.HasLivingEarlierPhase(beforeLast,room,404));
        var rewards=catalog.Roll(beforeLast,404,monster);
        Check.Equal(8,rewards.Length);
        foreach(var drop in rewards){Check.Equal(10U,drop.Template!.TemplateId);Check.True(drop.Durability>0);Check.Equal(drop.Template.MaximumDurability,drop.Durability);}
        Check.True(rewards.SequenceEqual(catalog.Roll(beforeLast,404,monster)));
        Check.True(catalog.Roll(beforeLast with {DeadActors=beforeLast.DeadActors.Add(404)},404,monster).IsEmpty);
        Check.Throws<InvalidDataException>(()=>catalog.Roll(beforeLast,405,monster));
        var b=Run(Active('B',6)) with {DeadActors=beforeLast.DeadActors};
        var bRewards=catalog.Roll(b,404,monster);Check.Equal(6,bRewards.Length);Check.True(bRewards.All(d=>d.Template!.TemplateId==14));
        Check.True(catalog.Roll(Run(Active('C',4)) with {DeadActors=beforeLast.DeadActors},404,monster).IsEmpty);
        Check.True(catalog.Roll(Run(Active('D',0)) with {DeadActors=beforeLast.DeadActors},404,monster).IsEmpty);
        var zeroOdds=LocalDungeonDropCatalog.Parse(Common,NativeGround,candidates,[seed],secondary:Source(0),isClient110:true);
        Check.True(zeroOdds.Roll(beforeLast,404,monster).IsEmpty);
        Check.True(catalog.Roll(Run(active with {DisableDrops=true}) with {DeadActors=beforeLast.DeadActors},404,monster).IsEmpty);
        var empty=LocalDungeonDropCatalog.Parse(Common,NativeGround,[Candidate(14,blue)],[seed],secondary:Source(1000),isClient110:true);
        Check.True(empty.Roll(beforeLast,404,monster).IsEmpty); // No reroll into blue when A's epic pool is empty.
        var party=beforeLast with {PartyMemberCount=4,SharedPartyGeneration=Guid.NewGuid()};
        Check.Equal(8,catalog.Roll(party,404,monster).Length);
        Check.True(catalog.Roll(party with {DeadActors=party.DeadActors.Add(404)},404,monster).IsEmpty);
        return Task.CompletedTask;
    }
}

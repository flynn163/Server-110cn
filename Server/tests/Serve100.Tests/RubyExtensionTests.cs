using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class RubyExtensionTests
{
    internal static LocalRubyResources Rules()=>new(new('B',64),[..Enumerable.Range(1,12).Select(i=>new LocalRubyTier(i*5,[new(10312271,100)]))],
        [new(20,100,[new(3,100)]),new(40,100,[new(3,100)]),new(60,100,[new(3,100)])],
        [..Enumerable.Range(1,60).Select(i=>new LocalRubyHiddenRate(i,i<6?0:100000,0))],
        [100000640,100000645,100000641,100000646,100000642,100000647,100000643,100000648,100000644,100000649,100000650],
        5000,10000,6,11,2,[new(0,6,60,[[new(10312271,100)]]),new(1,6,60,[[new(10312272,100)]]),new(2,6,60,[[new(10312273,100)]])],LocalRubyTreasure.BoxIds){Compound=CompoundRules()};
    internal static LocalRubyCompoundRules CompoundRules()=>new([new(10312271,34,1),new(10312272,120,100),new(10312273,270,500),new(10319994,-1,1500)],
        [new(2,3,1),new(3,5,2),new(3,5,2)],[0,10,11,35,36,65,66,90,91,100000]);
    internal sealed class Catalog(LocalRubyResources? rules=null):ILocalDungeonCatalog
    {
        public LocalRubyResources? RubyResources {get;}=rules??Rules();
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==180&&level>=100?LocalRubyCurse.Ids.AddRange(RubyResources!.HiddenIds):[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>null;
        public LocalDungeonDefinition? GetForCharacter(int gate,uint id,LocalCharacter c,uint hint,ImmutableArray<ushort> quests,byte difficulty,uint seed)
        {
            if(gate!=180||difficulty!=2||!LocalRubyCurse.Allowed(c))return null;
            LocalDungeonDefinition? definition;
            if(LocalRubyRoutes.Hidden(id))
            {
                string text="[minimum required level]\n100\n[basis level]\n135\n[designate dungeon difficulty]\n2\n[use fatigue only start dungeon]\n3\n[/use fatigue only start dungeon]\n"
                    +"[maze info]\n[size]\n4 1\n[greed]\n`BBFFFFEE`\n[map specification]\n`boss` 0 0 1000 `map` 1 0 1001 `map` 2 0 1002 `map` 3 0 1003\n[/map specification]\n[start map]\n3 0\n[/start map]\n[boss map]\n0 0\n[/boss map]";
                definition=LocalDungeonCatalog.ParseDefinition(id,text,map=>$"[monster]\n1 1 0 100 100 0 1 1 `[fixed]` `[{(map==1000?"boss":"normal")}]`\n[/monster]",_=>true,mainline:true);
            }
            else definition=RubyCurseTests.Catalog().GetForCharacter(gate,id,c,hint,quests,difficulty,seed);
            return definition is null?null:definition with {RubyResources=RubyResources,RubyFloor=definition.RubyFloor??new(0,0,0),UsesOrdinaryRewards=false};
        }
    }
    internal sealed class Templates:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>(LocalRubyTreasure.BoxIds.Contains(id)||id==10319994)?new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new('C',64)){PvfGiftItem=true}:null;
    }
    internal static byte[] Selection(params int[] slots)
    {
        var bytes=new byte[20];for(int i=0;i<5;i++)BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i*4),i<slots.Length?slots[i]:-1);return bytes;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Ruby treasure native1875 payload and1738 list preserve independent bounds and sentinels",Wire);
        yield return("Ruby composition materials quality and native result list use independent exact vectors",CompoundWire);
    }
    internal static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Ruby jumps hidden returns and earned boxes share real SQL rollback replay cold persistence and weekly allowance",LocalDungeonSettlementTests.RubyExtensions);
        yield return("Ruby composition real hidden clear SQL rollback replay cold recovery and subsequent claim",LocalDungeonSettlementTests.RubyCompound);
        yield return("Ruby composition real TCP publishes committed result before ACK and refuses a second material set",LocalDungeonSettlementTests.RubyCompoundTcp);
        yield return("Ruby treasure real TCP query claim bag update replay and empty exhausted list",LocalDungeonSettlementTests.RubyTreasureTcp);
        yield return("Ruby claims freeze visible sources across identical slot input rollback replay and cross-week expiry",LocalDungeonSettlementTests.RubyClaimViews);
        yield return("Ruby successive one-box visits claim slot zero five times without bypassing the weekly allowance",LocalDungeonSettlementTests.RubyClaimFiveVisits);
        yield return("Ruby v1 and v2 claim history preserves original grants and permits a v3 claim after reopening",LocalDungeonSettlementTests.RubyClaimHistory);
        yield return("Ruby unknown claim COMMIT retires its owner and cold recovery requires a fresh source view",LocalDungeonSettlementTests.RubyClaimUncertain);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Ruby eleven hidden routes and five intact boxes reuse complete existing gift pools",Actual);}
    private static Task Wire()
    {
        Check.True(LocalRubyPackets.ReadSelection(Convert.FromHexString("0000000003000000FFFFFFFFFFFFFFFFFFFFFFFF")).SequenceEqual(new[]{0,3}));
        Check.True(LocalRubyPackets.ReadSelection(Convert.FromHexString("FFFFFFFF00000000FFFFFFFF63000000FFFFFFFF")).SequenceEqual(new[]{0,99}));
        Check.True(LocalRubyPackets.ReadCompound(Convert.FromHexString("020000000000000003000000FFFFFFFFFFFFFFFFFFFFFFFF")).SequenceEqual(new[]{0,3}));
        Check.Bytes(Convert.FromHexString("01000000E7959D0000000000000300000000"),LocalRubyPackets.Treasury(new uint[]{10327527,uint.MaxValue},3));
        foreach(var body in new[]{new byte[19],Selection(0,0),Selection(100),new byte[37]})Check.Throws<ProtocolException>(()=>LocalRubyPackets.ReadSelection(body));
        foreach(var body in new[]{new byte[23],CompoundBody(0,0),CompoundBody(100),new byte[37]})Check.Throws<ProtocolException>(()=>LocalRubyPackets.ReadCompound(body));
        Check.Throws<ProtocolException>(()=>LocalRubyPackets.Treasury(new uint[101]));
        string box="[minimum level]\n1\n[usable job]\n`[account]`\n[/usable job]\n[attach type]\n`[account]`\n[stackable type]\n`[booster]` 0\n";
        Check.Equal(ushort.MaxValue,LocalPvfGiftItemTemplates.Parse(10312271,false,box,new('A',64)).UsableJobs);
        Check.Equal(ushort.MaxValue,LocalPvfGiftItemTemplates.Parse(10319994,false,box,new('A',64)).UsableJobs);
        Check.Equal(ushort.MaxValue,LocalPvfGiftItemTemplates.Parse(10312935,false,box,new('A',64)).UsableJobs);
        foreach(uint id in new uint[]{10318809,10318822,10323709,490017525,490017528,490710434})
            Check.Equal(ushort.MaxValue,LocalPvfGiftItemTemplates.Parse(id,false,box,new('A',64)).UsableJobs);
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(10318823,false,box,new('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(490710434,false,box.Replace("[attach type]\n`[account]`","[attach type]\n`[trade]`",StringComparison.Ordinal),new('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(9000,false,box,new('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(10312271,false,box.Replace("[attach type]\n`[account]`","[attach type]\n`[free]`",StringComparison.Ordinal),new('A',64)));
        return Task.CompletedTask;
    }
    internal static byte[] CompoundBody(params int[] slots)
    {
        var bytes=new byte[24];BinaryPrimitives.WriteUInt32LittleEndian(bytes,(uint)slots.Length);
        for(int i=0;i<5;i++)BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4+4*i),i<slots.Length?slots[i]:-1);return bytes;
    }
    private static Task CompoundWire()
    {
        var rules=CompoundRules();
        var counts=Enumerable.Range(0,1500).Select(sample=>LocalRubyCompound.Product(rules,0,[10312271,10312271],sample))
            .GroupBy(id=>id).ToDictionary(group=>group.Key,group=>group.Count());
        Check.Equal(204,counts[10312273]);Check.Equal(816,counts[10312272]);Check.Equal(480,counts[10312271]);
        Check.Equal(10312273U,LocalRubyCompound.Product(rules,0,[10312272,10312272,10312272],1079));
        Check.Equal(10312272U,LocalRubyCompound.Product(rules,0,[10312272,10312272,10312272],1080));
        Check.Equal(10319994U,LocalRubyCompound.Product(rules,1,[10312273,10312273,10312273],809));
        Check.Equal(10312273U,LocalRubyCompound.Product(rules,2,[10312273,10312273,10312273],810));
        foreach(var items in new ImmutableArray<uint>[]{[10312271],[10312271,10312271,10312271,10312271],[10312273,10312273],[10319994,10312271]})
            Check.Throws<InvalidDataException>(()=>LocalRubyCompound.Product(rules,0,items,0));
        Check.Throws<InvalidDataException>(()=>LocalRubyCompound.Product(rules,1,[10312271,10312271],0));
        Check.Throws<InvalidDataException>(()=>LocalRubyCompound.Product(rules,2,[10312274,10312271,10312271],0));
        Check.Bytes(Convert.FromHexString("010000007A789D0000000000000000000000"),LocalRubyPackets.Treasury(new uint[]{uint.MaxValue,uint.MaxValue,10319994}));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        string parameters=provider.ReadText("etc/curseofbloodyfruit/curseofbloodyfruitparameter.etc",1048576);
        var rules=LocalDungeonCatalog.ParseRubyRules(parameters);Check.Equal(12,rules.Prizes.Length);Check.Equal(60,rules.HiddenRates.Length);
        var dungeons=provider.ReadIndex("dungeon",1048576);var maps=provider.ReadIndex("map",1048576);var monsters=provider.ReadIndex("monster",1048576);
        var hidden=LocalDungeonCatalog.BuildRubyHidden(parameters,id=>provider.ReadText(dungeons.Entries[id],1048576),id=>provider.ReadDungeonMapText(maps.Entries[id],1048576),id=>monsters.Entries.ContainsKey(id));
        Check.Equal(11,hidden.Length);foreach(var definition in hidden){Check.Equal((ushort)3,definition.EntryFatigueCost);LocalMainlineDungeonCatalog.RequireReachable(definition);}
        Check.True(System.Text.Json.JsonSerializer.Serialize(rules.Compound)==System.Text.Json.JsonSerializer.Serialize(CompoundRules()));
        var gifts=new LocalPvfGiftBoxCatalog(provider);gifts.Prepare(rules.TreasureIds);
        var stackables=provider.ReadIndex("stackable",1048576);
        foreach(uint card in new uint[]{10320036,10320038,10320040})
        {
            string text=provider.ReadText(stackables.Entries[card],1048576);
            Check.Equal(card,LocalPvfGiftItemTemplates.Parse(card,false,text,new('A',64)).TemplateId);
            string changed=System.Text.RegularExpressions.Regex.Replace(text,@"(\[int data\]\s*)\d+","${1}999");
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(card,false,changed,new('A',64)));
        }
        foreach(uint id in rules.TreasureIds)
        {
            var gift=gifts.Get(id);Check.True(gift is {RandomUse:true},gifts.UnavailableReasons.GetValueOrDefault(id)??$"Missing intact Ruby box {id}");
            Check.True(gift!.RandomPools.All(pool=>pool.Entries.All(row=>row.Reward.UnavailableReason is null)),
                string.Join(';',gift.RandomPools.SelectMany(pool=>pool.Entries).Where(row=>row.Reward.UnavailableReason is not null).Select(row=>$"{id}/{row.Reward.TemplateId}: {row.Reward.UnavailableReason}")));
        }
        foreach(var gift in gifts.Definitions)
            Check.True(gift.RandomPools.All(pool=>pool.Entries.All(row=>row.Reward.UnavailableReason is null)),$"Nested Ruby box {gift.Template.TemplateId} has an unavailable outcome");
        return Task.CompletedTask;
    }
}

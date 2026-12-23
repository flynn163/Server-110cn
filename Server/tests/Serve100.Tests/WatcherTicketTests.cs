using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class WatcherTicketTests
{
    private const uint Stone=10312874,First=490709286,Second=490709331,Unlimited=490023670;
    private static readonly DateTimeOffset Now=new(2026,11,12,12,0,0,TimeSpan.FromHours(8));
    private static readonly uint[] Sources=[First,Second,490709243,490709378,490023357,490023471,490709597,490709467,490023591,490023643,Unlimited,490023038];
    private static string Hash(uint id)=>new(id==Stone?'A':id==First?'B':id==Second?'C':'D',64);
    private static LocalWatcherTickets Tickets=>new(27,new(Stone,Hash(Stone),false),
        [new(First,Hash(First),false),new(Second,Hash(Second),false),new(Unlimited,Hash(Unlimited),true)],new('E',64));
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B112 Watcher traded pass takes priority over ordinary stones",()=>TradedSource(First));
        yield return("110CN B112 Watcher traded reusable pass retains its receipt without a debit",()=>TradedSource(Unlimited));
        yield return("110CN B112 Watcher traded stones cover the exact fee",()=>TradedSource(Stone));
        yield return("110CN B112 Watcher invalid transfer counter cannot replace ordinary stones",()=>TradedSource(First,true));
        yield return("Watcher monthly gift pass retains exact expiration raw core and material-slot qualification",MonthlyGiftPass);
        yield return("Watcher reusable pass takes priority without any debit or input mutation",Reusable);
        yield return("Watcher finite passes follow resource order before stones and consume exactly one",Finite);
        yield return("Watcher normal stones span exact source UIDs in expiry and slot order",Stones);
        yield return("Watcher selection refuses insufficient locked expired warehouse closed-slot and foreign-hash sources",Refusals);
        yield return("Watcher ticket snapshots and complete three-column resource mappings reject malformed input",Resources);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Watcher twelve free-pass mappings freeze reusable flags and indexed raw hashes for both targets",Actual);}
    private static LocalItemAsset Item(uint id,uint count,ushort slot,long? expiry=null)
    {
        var template=new LocalItemTemplate(id,LocalItemKind.Stackable,id==Stone?(ushort)121:(ushort)65,id==Stone?(ushort)176:(ushort)120,
            ushort.MaxValue,999999,0,1,ushort.MaxValue,Hash(id)){WeaponQualification=LocalWeaponQualification.None,
                PvfGiftItem=expiry is not null,RelativeLifetimeSeconds=expiry is null?0u:86400u};
        byte[] raw=new byte[119];if(expiry is {} value)BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),checked((int)value));
        return new(Guid.NewGuid(),template,count,0,slot,new(0,0,ExpiresAt:expiry),raw.ToImmutableArray(),[]);
    }
    private static LocalAssetsSnapshot Assets(params LocalItemAsset[] rows)=>new(Guid.NewGuid(),1,1,0,[]){Items=rows.ToImmutableArray(),BagExpansion=0};
    private static bool Select(LocalAssetsSnapshot assets,out LocalWatcherTicketSelection selection)
        =>LocalWatcherTicketRules.TrySelect(assets,Tickets,Now,out selection);
    private static void Debit(LocalAssetDebit debit,LocalItemAsset source,uint count)
    {Check.Equal(source.InstanceId,debit.InstanceId);Check.Equal(count,debit.Count);Check.True(debit.Expected is not null&&LocalItemRules.Same(source,debit.Expected));}
    private static Task TradedSource(uint id,bool invalid=false)
    {
        var source=Item(id,id==Stone?27u:1u,id==Stone?(ushort)121:(ushort)65);
        source=source with {Template=source.Template with {TradePolicy=new(1,false,Hash(id))},
            Attributes=source.Attributes with {TradeState=new(invalid?2:1,1,false,Hash(id))}};
        var reserve=Item(Stone,27,122);
        var before=id==Stone?Assets(source):Assets(source,reserve);
        Check.True(Select(before,out var selected));
        if(id==Unlimited)
        {
            Check.True(selected.Debits.IsEmpty);
            Check.Equal(source.InstanceId,selected.ReusablePass!.InstanceId);
        }
        else Debit(selected.Debits.Single(),invalid?reserve:source,invalid||id==Stone?27u:1u);

        var policy=new LocalWatcherResources(Hash(Stone),Tickets,100000,300000,ImmutableDictionary<uint,int>.Empty,
            [new(109013261,0,150000),new(109013271,0,5500)]);
        var reward=new LocalWatcherReward(LocalWatcherRules.Policy,Hash(First),policy.Hash,999999,null,null);
        var definition=new LocalDungeonDefinition(LocalWatcherRules.Dungeon,100,0,0,0,new(0,0,1,[]))
            {Watcher=policy,WatcherReward=reward,ResourceHash=Hash(Second)};
        var run=new LocalDungeonState(before.Owner,1,1,LocalDungeonPhase.Ready,LocalWatcherRules.Gate,[],definition)
            {RunId=Guid.NewGuid()};
        var input=new LocalWatcherEntryInput(LocalWatcherRules.Policy,run.Owner,1,1,run.RunId,definition.Id,
            definition.ResourceHash,policy.Hash,0,0,Now.ToUnixTimeSeconds(),reward,selected);
        string key=LocalWatcherRules.EntryKey(run.RunId);
        var receipt=new LocalRewardReceipt(key,JsonSerializer.Serialize(input),"admitted",1);
        var after=before with {Revision=1,Items=before.Items.Where(row=>selected.Debits.All(d=>d.InstanceId!=row.InstanceId)).ToImmutableArray(),
            Receipts=before.Receipts.Add(key,receipt)};
        LocalWatcherRules.RequireEntry(after,run);
        return Task.CompletedTask;
    }
    private static Task MonthlyGiftPass()
    {
        // Synthetic UID with the independently inspected monthly pass source shape.
        const string hash="E4FA00C0F648353E27A371852AB253289B05C83CFEBFC2F2E44E22DA3A98A37E";
        const long expiry=1796076000;
        var template=new LocalItemTemplate(490709286,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,hash)
            {PvfGiftItem=true,FatigueTimeMonthlyDeletion=true,WeaponQualification=LocalWeaponQualification.None};
        byte[] raw=new byte[119];BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56),(int)expiry);
        var item=new LocalItemAsset(Guid.NewGuid(),template,135,0,126,new(0,0,ExpiresAt:expiry),raw.ToImmutableArray(),[]);
        var policy=Tickets with {Passes=[new(template.TemplateId,hash,false)]};var assets=Assets(item);
        Check.True(LocalItemRules.ValidTemplate(template)&&LocalItemRules.OrdinaryNew(item));
        Check.True(LocalWatcherTicketRules.TrySelect(assets,policy,DateTimeOffset.Parse("2026-11-12T12:00:00+08:00"),out var selection));
        Debit(selection.Debits.Single(),item,1);
        Check.True(!LocalWatcherTicketRules.TrySelect(assets,policy,DateTimeOffset.FromUnixTimeSeconds(expiry),out _));
        Check.True(!LocalWatcherTicketRules.TrySelect(Assets(item with {Raw119=new byte[119].ToImmutableArray()}),policy,
            DateTimeOffset.Parse("2026-11-12T12:00:00+08:00"),out _));return Task.CompletedTask;
    }
    private static Task Reusable()
    {
        var unlimited=Item(Unlimited,1,80);var assets=Assets(Item(First,3,65),Item(Stone,100,121),unlimited);
        string before=JsonSerializer.Serialize(assets);Check.True(Select(assets,out var selected));
        Check.True(selected.Debits.IsEmpty);Check.True(selected.ReusablePass is not null&&LocalItemRules.Same(unlimited,selected.ReusablePass));
        Check.Equal(before,JsonSerializer.Serialize(assets));return Task.CompletedTask;
    }
    private static Task Finite()
    {
        var first=Item(First,7,80);var second=Item(Second,2,65);
        Check.True(Select(Assets(second,Item(Stone,100,121),first),out var selected));
        Check.True(selected.ReusablePass is null);Check.Equal(1,selected.Debits.Length);Debit(selected.Debits[0],first,1);
        Check.True(Select(Assets(second,Item(Unlimited,1,81) with {Attributes=new(0,0,Locked:true)}),out selected));
        Debit(selected.Debits.Single(),second,1);return Task.CompletedTask;
    }
    private static Task Stones()
    {
        long expiry=Now.AddDays(1).ToUnixTimeSeconds();var earlier=Item(Stone,7,125,expiry);var later=Item(Stone,30,121,expiry+86400);
        var assets=Assets(later,earlier);string before=JsonSerializer.Serialize(assets);
        Check.True(Select(assets,out var selected));Check.Equal(2,selected.Debits.Length);Debit(selected.Debits[0],earlier,7);Debit(selected.Debits[1],later,20);
        var low=Item(Stone,10,121);var high=Item(Stone,20,125);Check.True(Select(Assets(high,low),out selected));
        Debit(selected.Debits[0],low,10);Debit(selected.Debits[1],high,17);Check.True(selected.ReusablePass is null);
        Check.Equal(before,JsonSerializer.Serialize(assets));return Task.CompletedTask;
    }
    private static Task Refusals()
    {
        var stone=Item(Stone,27,121);var pass=Item(First,1,65);
        foreach(var source in new[]{stone with {Count=26},stone with {Location=1},stone with {Slot=176},stone with {InstanceId=Guid.Empty},
            stone with {Attributes=stone.Attributes with {Locked=true}},Item(Stone,27,121,Now.ToUnixTimeSeconds()),
            stone with {Template=stone.Template with {ResourceHash=new('F',64)}},stone with {Template=stone.Template with {TemplateId=490018956}},
            pass with {Attributes=pass.Attributes with {Locked=true}},pass with {Location=1},Item(First,1,65,Now.ToUnixTimeSeconds()),
            pass with {Template=pass.Template with {ResourceHash=new('F',64)}}})
        {Check.True(!Select(Assets(source),out var result));Check.True(result.Debits.IsEmpty&&result.ReusablePass is null);}
        foreach(var invalid in new[]{Tickets with {Count=0},Tickets with {Count=18},Tickets with {Hash="bad"},
            Tickets with {Stone=Tickets.Stone with {Item=490018956}},Tickets with {Stone=Tickets.Stone with {Reusable=true}},
            Tickets with {Passes=Tickets.Passes.Add(Tickets.Passes[0])},Tickets with {Passes=default},
            Tickets with {Passes=[new(First,"bad",false)]}})
            Check.Throws<InvalidDataException>(()=>LocalWatcherTicketRules.TrySelect(Assets(stone),invalid,Now,out _));
        return Task.CompletedTask;
    }
    private static string Table=>"[watcher of crack freepass item]\n"+string.Join('\n',Sources.SelectMany(id=>new[]{
        $"100002511 {id} {(id==Unlimited?1:0)}",$"100002512 {id} {(id==Unlimited?1:0)}"}))+"\n[/watcher of crack freepass item]\n";
    private static Task Resources()
    {
        var tickets=LocalWatcherTicketCatalog.Parse(100002511,Table,new('A',64),Hash);
        Check.Equal(27u,tickets.Count);Check.Equal(new LocalWatcherPass(Stone,Hash(Stone),false),tickets.Stone);
        Check.True(tickets.Passes.Select(p=>p.Item).SequenceEqual(Sources));Check.Equal(Unlimited,tickets.Passes.Single(p=>p.Reusable).Item);
        Check.True(tickets.Hash.Length==64&&tickets.Hash.All(Uri.IsHexDigit));
        Check.True(tickets.Hash!=LocalWatcherTicketCatalog.Parse(100002511,Table,new('A',64),id=>id==First?new('F',64):Hash(id)).Hash);
        foreach(string invalid in new[]{Table.Replace("490709286 0","490709286 2"),Table.Replace("100002512","100002513"),
            Table.Replace("490023038","490709286"),Table.Replace("[/watcher of crack freepass item]",""),
            Table.Replace("100002512 490023038 0","")})
            Check.Throws<InvalidDataException>(()=>LocalWatcherTicketCatalog.Parse(100002511,invalid,new('A',64),Hash));
        Check.Throws<InvalidDataException>(()=>LocalWatcherTicketCatalog.Parse(3,Table,new('A',64),Hash));
        Check.Throws<InvalidDataException>(()=>LocalWatcherTicketCatalog.Parse(100002511,Table,"bad",Hash));
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var resources=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var index=resources.ReadIndex("stackable",1048576);
        foreach(uint dungeon in new uint[]{100002511,100002512})
        {
            var tickets=LocalWatcherTicketCatalog.Prepare(resources,dungeon);Check.Equal(27u,tickets.Count);Check.Equal(Stone,tickets.Stone.Item);
            Check.Equal(resources.Probe(index.Entries[Stone]).Sha256,tickets.Stone.ResourceHash);
            Check.Equal(12,tickets.Passes.Length);Check.True(tickets.Passes.Select(p=>p.Item).SequenceEqual(Sources));
            Check.Equal(Unlimited,tickets.Passes.Single(p=>p.Reusable).Item);
            foreach(var pass in tickets.Passes)Check.Equal(resources.Probe(index.Entries[pass.Item]).Sha256,pass.ResourceHash);
            Check.Equal(tickets,LocalWatcherTicketCatalog.Prepare(resources,dungeon) with {Passes=tickets.Passes});
        }
        Check.Throws<InvalidDataException>(()=>LocalWatcherTicketCatalog.Prepare(resources,3));return Task.CompletedTask;
    }
}

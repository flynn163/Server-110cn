using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class DungeonDropResourceTests
{
    internal static LocalDungeonDropCatalog FirstHuntCatalog(LocalDungeonDefinition definition,uint boss=0,uint named=0,
        string marker="[is named monster]\n1\n",bool extra=false,string? probabilities=null,
        IEnumerable<LocalDungeonDefinition>? definitions=null)
    {
        var candidate=Candidate(120,Equipment.Replace("\r\n","\n").Replace("[rarity]\n0","[rarity]\n1"));
        string ground=NativeGround.Replace("\r\n","\n");
        if(probabilities is not null)ground=ground.Replace("1 5 10000 10000 10000 10000 0",probabilities);
        string secondary=NativeGround.Replace("\r\n","\n").Replace("[item drop ref table]\n5 0 3",
            "[item drop ref table]\n1 0 0 2 0 0 3 0 0 4 0 0 5 0 3");
        var local=LocalMonsterTemplateDropCatalog.Parse(LocalDungeonNavigation.OrderedRooms(definition)
            .SelectMany(r=>r.Monsters).Select(m=>m.Code).Distinct().Select(code=>(code,marker)),[candidate.Template!]);
        return LocalDungeonDropCatalog.Parse(Common,ground+$"\n[first boss/named mob hunting]\n{boss} {named}\n",
            [candidate,StackCandidate()],definitions??[definition],monsterTemplates:local,
            secondary:extra?LocalDungeonSecondaryDropSource.Parse([("etc/itemdropinfo_monseter_extra.etc",secondary,DefinitionHash)]):null);
    }
    private sealed record HuntContext(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState Run)
    {
        internal LocalDungeonFirstHuntProof? Plan(LocalDungeonDropCatalog catalog,bool credited=true)
            =>LocalDungeonFirstHuntRules.Plan(Account,Assets,Run,Run.Room!,402,Run.Room!.Monsters[0],credited,catalog.FirstHuntPolicy);
        internal HuntContext Next(LocalDungeonDefinition? definition=null)
        {
            var def=definition??Run.Definition!;
            return this with {Run=Run with {RunId=Guid.NewGuid(),Definition=def,Room=def.Start}};
        }
    }
    private static HuntContext HuntFixture(uint code=109011603,byte type=0,byte difficulty=0)
    {
        var room=new LocalDungeonRoom(0,0,100,[new(code,5,type)]);
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room){Rooms=[room],Difficulty=difficulty,ResourceHash=DefinitionHash};
        var run=Run(definition);
        var character=new LocalCharacter(1,0,"FirstHunt",0,50,0,0,new(ImmutableDictionary<string,long>.Empty),0,0,0,0,0,0,DefinitionHash);
        var account=new LocalAccountSnapshot("local",run.Owner,run.Epoch,LocalEntryPhase.TownReady,[character],character);
        return new(account,new(run.Owner,run.Epoch,1,0,[]),run);
    }
    private static HuntContext HuntCommit(HuntContext context,LocalDungeonFirstHuntProof? proof,out LocalRewardReceipt receipt)
    {
        var run=context.Run;var room=run.Room!;byte[] body=new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(body,402);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),1);
        string input=LocalDungeonCombatRules.Input(context.Account,run,room,402,room.Monsters[0],new(402,1,[..body]),DefinitionHash,10);
        var result=new LocalDungeonDeathReceiptResult(402,10,true,false,LocalDungeonCombatRules.RoomMaps(room),0,[0,0,0,0]){FirstHunt=proof};
        long revision=context.Assets.Revision+1;
        receipt=new(LocalDungeonCombatRules.DeathKey(run,room,402),input,JsonSerializer.Serialize(result),revision);
        var assets=context.Assets with {Revision=revision,Receipts=context.Assets.Receipts.Add(receipt.Key,receipt)};
        assets=LocalDungeonFirstHuntRules.Attach(assets,receipt.Key,proof);
        assets=assets with {Receipts=assets.Receipts.ToImmutableDictionary(p=>p.Key,p=>p.Value.Revision==0?p.Value with {Revision=revision}:p.Value)};
        var character=context.Account.Selected! with {Revision=revision};
        var account=context.Account with {Selected=character,Characters=[character]};
        if(proof is not null)LocalDungeonFirstHuntRules.ValidateCommitted(assets,JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(input)!,result,receipt);
        return context with {Assets=assets,Account=account};
    }
    private static Task NativeNamedClassification()
    {
        foreach(var (text,expected) in new[]{("",false),("[is named monster]\n0\n",false),
            ("[is named monster]\n-7\n",true),("[is named monster]\n1\n[/is named monster]\n[is named monster]\n0\n",false),
            ("[is named monster]\n0\n[/is named monster]\n[is named monster]\n2\n",true)})
        {
            var source=LocalMonsterTemplateDropCatalog.Parse([(109011603U,text)],[]);
            Check.Equal(expected,source.IsNamed(109011603));Check.Equal(0,source.MonsterCount);Check.Equal(0,source.RowCount);
        }
        foreach(uint id in new uint[]{49999,50000,51000,51001,55999,56000,60000,60001})
        {
            var source=LocalMonsterTemplateDropCatalog.Parse([(id,"[is named monster]\n0\n")],[]);
            Check.Equal(id is >=50000 and <=51000 or >=56000 and <=60000,source.IsNamed(id));
        }
        foreach(string bad in new[]{"[is named monster]\n", "[is named monster]\n1 0\n","[is named monster]\n`true`\n"})
            Check.Throws<InvalidDataException>(()=>LocalMonsterTemplateDropCatalog.Parse([(1U,bad)],[]));
        var context=HuntFixture();
        foreach(string bad in new[]{"", "1", "1 1 1", "-1 1"})
            Check.Throws<InvalidDataException>(()=>LocalDungeonDropCatalog.Parse(Common,NativeGround+"\n[first boss/named mob hunting]\n"+bad,
                [Candidate()],[context.Run.Definition!]));
        return Task.CompletedTask;
    }
    private static Task FirstHuntAfterParty()
    {
        var context=HuntFixture(code:109015745,type:3);
        var catalog=FirstHuntCatalog(context.Run.Definition!,2,3);
        var history=HuntCommit(context,null,out var death);
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(death.Input)!;
        var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(death.Result)! with
            {DungeonCleared=true,ClearElapsedMilliseconds=79197};
        var peer=LocalDungeonSettlementTests.Report(402,2,0,(0x0111,1,50,1,0),(0x0111,2,100,2,0));
        input=input with {Body=Convert.ToBase64String(peer.CompleteBody.AsSpan())};
        death=death with {Input=JsonSerializer.Serialize(input),Result=JsonSerializer.Serialize(result)};
        var entry=new LocalDungeonSettlementReceiptInput(LocalDungeonSettlementRules.Version,input.OwnerGuid,input.Epoch,
            input.Character,input.RunId,input.Dungeon,input.MazeIndex,input.MapId,input.Actor,input.ResourceHash,
            result.ClearElapsedMilliseconds,result.Totals,Convert.ToBase64String(new byte[39]));
        string key=LocalDungeonSettlementRules.EntryKey(context.Run);
        HuntContext After(LocalDungeonSettlementReceiptInput? proof,LocalRewardReceipt prior)
        {
            var receipts=history.Assets.Receipts.SetItem(prior.Key,prior);
            if(proof is not null)
                receipts=receipts.Add(key,new(key,JsonSerializer.Serialize(proof),
                    JsonSerializer.Serialize(new LocalDungeonSettlementReceiptResult(entry.ElapsedMilliseconds,0,entry.MonsterExperienceTotals)),2));
            var character=history.Account.Selected! with {Revision=2};
            return (history with {Assets=history.Assets with {Revision=2,Receipts=receipts},
                Account=history.Account with {Selected=character,Characters=[character]}}).Next();
        }
        Check.Throws<InvalidDataException>(()=>After(null,death).Plan(catalog));
        Check.Throws<InvalidDataException>(()=>After(entry with {RunId=Guid.NewGuid()},death).Plan(catalog));
        Check.Throws<InvalidDataException>(()=>After(entry with {CharacterId=2},death).Plan(catalog));
        var other=LocalDungeonSettlementTests.Report(402,2,0,(0x0111,1,50,1,0));
        Check.Throws<InvalidDataException>(()=>After(entry,death with {Input=JsonSerializer.Serialize(input with
            {Body=Convert.ToBase64String(other.CompleteBody.AsSpan())})}).Plan(catalog));
        var solo=After(entry,death);
        for(int i=0;i<4;i++)
        {
            var proof=solo.Plan(catalog)!;
            Check.Equal(LocalDungeonHuntHistory.Seen,proof.History);
            Check.Equal(1u,proof.Multiplier);
            solo=HuntCommit(solo,proof,out _).Next();
        }
        return Task.CompletedTask;
    }
    private static Task FirstHuntHistory()
    {
        foreach(byte type in new byte[]{0,3})
        {
            var context=HuntFixture(type:type);var def=context.Run.Definition!;
            var higher=def with {Difficulty=1,MazeIndex=2,ResourceHash=new('B',64)};
            var catalog=FirstHuntCatalog(def,2,3,definitions:[def,higher]);
            var proof=context.Plan(catalog)!;Check.Equal(LocalDungeonHuntHistory.First,proof.History);
            Check.Equal(type==3?LocalDungeonHuntKind.Boss:LocalDungeonHuntKind.Named,proof.Kind);
            Check.Equal(type==3?2U:3U,proof.Multiplier);
            var committed=HuntCommit(context,proof,out var death);var repeated=committed.Next().Plan(catalog)!;
            Check.Equal(LocalDungeonHuntHistory.Seen,repeated.History);Check.Equal(1U,repeated.Multiplier);Check.Equal(death.Key,repeated.PreviousKey!);
            Check.Equal(2,committed.Assets.Receipts.Count);
            Check.Equal(LocalDungeonHuntHistory.First,committed.Next(higher).Plan(catalog)!.History);
            Check.True(context.Plan(catalog,false) is null);
            var many=context with {Run=context.Run with {PartyMemberCount=2}};Check.True(many.Plan(catalog) is null);
            Check.Throws<InvalidDataException>(()=>(context with {Account=context.Account with {Epoch=2}}).Plan(catalog));
            Check.Throws<InvalidDataException>(()=>(context with {Run=context.Run with {Owner=Guid.NewGuid()}}).Plan(catalog));
            Check.Throws<InvalidDataException>(()=>(context with {Run=context.Run with {RunId=Guid.Empty}}).Plan(catalog));
            Check.Throws<InvalidDataException>(()=>catalog.Plan(context.Run,402,def.Start.Monsters[0],context.Account.Selected!,proof with {History=(LocalDungeonHuntHistory)99}));
        }
        var ordinary=HuntFixture(code:1);var ordinaryCatalog=FirstHuntCatalog(ordinary.Run.Definition!,marker:"");
        var none=ordinary.Plan(ordinaryCatalog)!;Check.Equal(LocalDungeonHuntKind.None,none.Kind);Check.Equal(LocalDungeonHuntHistory.NotApplicable,none.History);
        Check.Equal(1,HuntCommit(ordinary,none,out _).Assets.Receipts.Count);
        var absent=LocalDungeonDropCatalog.Parse(Common,NativeGround,[Candidate()],[ordinary.Run.Definition!]);
        Check.True(ordinary.Plan(absent) is null);
        foreach(var monster in new[]{ordinary.Run.Room!.Monsters[0] with {Dummy=true},ordinary.Run.Room.Monsters[0] with {AiScriptIndex=0},
            ordinary.Run.Room.Monsters[0] with {BlocksRoom=false},ordinary.Run.Room.Monsters[0] with {HellPhase=1}})
        {
            Check.True(LocalDungeonFirstHuntRules.Plan(ordinary.Account,ordinary.Assets,ordinary.Run,ordinary.Run.Room!,
                402,monster,true,ordinaryCatalog.FirstHuntPolicy) is null);
        }
        var excludedDef=ordinary.Run.Definition! with {UsesOrdinaryMonsterDrops=false};
        Check.True(ordinary.Next(excludedDef).Plan(FirstHuntCatalog(excludedDef)) is null);
        var clearDisabledDef=ordinary.Run.Definition! with {UsesOrdinaryRewards=false};
        Check.Equal(LocalDungeonHuntHistory.First,ordinary.Next(clearDisabledDef).Plan(FirstHuntCatalog(clearDisabledDef))!.History);
        var disabledDef=ordinary.Run.Definition! with {DisableDrops=true};
        Check.Equal(LocalDungeonHuntHistory.First,ordinary.Next(disabledDef).Plan(FirstHuntCatalog(disabledDef))!.History);
        return Task.CompletedTask;
    }
    private static Task FirstHuntLegacyHistory()
    {
        foreach(var (code,type,history) in new[]{(101U,(byte)3,LocalDungeonHuntHistory.Seen),
            (50000U,(byte)0,LocalDungeonHuntHistory.Seen),(109011603U,(byte)0,LocalDungeonHuntHistory.Unknown)})
        {
            var context=HuntFixture(code,type);var catalog=FirstHuntCatalog(context.Run.Definition!,4,5);
            var legacy=HuntCommit(context,null,out var death);string oldInput=death.Input,oldResult=death.Result;
            var proof=legacy.Next().Plan(catalog)!;Check.Equal(history,proof.History);Check.Equal(1U,proof.Multiplier);
            var upgraded=HuntCommit(legacy.Next(),proof,out _);Check.Equal(oldInput,upgraded.Assets.Receipts[death.Key].Input);
            Check.Equal(oldResult,upgraded.Assets.Receipts[death.Key].Result);
            Check.Equal(LocalDungeonHuntHistory.Seen,upgraded.Next().Plan(catalog)!.History);
            var changed=context.Run.Definition! with {ResourceHash=new('B',64)};
            Check.Equal(LocalDungeonHuntHistory.Unknown,legacy.Next(changed).Plan(FirstHuntCatalog(changed,4,5))!.History);
        }
        // A source hash shared by selectable difficulties cannot identify an old death's difficulty.
        var selectable=HuntFixture(type:3);var selected=selectable.Run.Definition! with {SelectableDifficulties=[0,1,2]};
        selectable=selectable.Next(selected);var selectedCatalog=FirstHuntCatalog(selected,2,3);
        var old=HuntCommit(selectable,null,out _);
        Check.Equal(LocalDungeonHuntHistory.Unknown,old.Next(selected with {Difficulty=1}).Plan(selectedCatalog)!.History);
        var modern=HuntCommit(selectable,selectable.Plan(selectedCatalog),out _);
        Check.Equal(LocalDungeonHuntHistory.First,modern.Next(selected with {Difficulty=1}).Plan(selectedCatalog)!.History);
        return Task.CompletedTask;
    }
    private static Task FirstHuntIntegrity()
    {
        var context=HuntFixture();var catalog=FirstHuntCatalog(context.Run.Definition!);var proof=context.Plan(catalog)!;
        var committed=HuntCommit(context,proof,out var death);string key=LocalDungeonFirstHuntRules.IndexKey(proof.Kind,proof.Code,proof.Difficulty);
        var marker=committed.Assets.Receipts[key];
        foreach(var bad in new[]{marker with {Revision=marker.Revision+1},marker with {Result="changed"},
            marker with {Input=marker.Input.Replace("\"Digest\":\"","\"Digest\":\"0",StringComparison.Ordinal)},
            marker with {Input=marker.Input.Replace(death.Key,"dungeon-death:missing",StringComparison.Ordinal)}})
        {
            var corrupt=committed with {Assets=committed.Assets with {Receipts=committed.Assets.Receipts.SetItem(key,bad)}};
            Check.Throws<InvalidDataException>(()=>corrupt.Next().Plan(catalog));
        }
        var missing=committed with {Assets=committed.Assets with {Receipts=committed.Assets.Receipts.Remove(key)}};
        Check.Throws<InvalidDataException>(()=>missing.Next().Plan(catalog));
        var legacy=HuntCommit(context,null,out var legacyDeath);var migration=legacy.Next();
        var legacyInput=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(legacyDeath.Input)!;
        var otherPlayer=LocalDungeonSettlementTests.Report(402,ushort.MaxValue,0,(0x0111,2,69991,6,0));
        var wrongOwner=legacyDeath with {Input=JsonSerializer.Serialize(legacyInput with {
            Body=Convert.ToBase64String(otherPlayer.CompleteBody.AsSpan())})};
        var foreignHistory=legacy with {Assets=legacy.Assets with {Receipts=legacy.Assets.Receipts.SetItem(wrongOwner.Key,wrongOwner)}};
        Check.Throws<InvalidDataException>(()=>foreignHistory.Next().Plan(catalog));
        var migrated=HuntCommit(migration,migration.Plan(catalog),out _);
        var missingDependency=migrated with {Assets=migrated.Assets with {Receipts=migrated.Assets.Receipts.Remove(legacyDeath.Key)}};
        Check.Throws<InvalidDataException>(()=>missingDependency.Next().Plan(catalog));
        var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(death.Result)!;
        var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(death.Input)!;
        Check.Throws<InvalidDataException>(()=>LocalDungeonFirstHuntRules.ValidateCommitted(committed.Assets,input,result with {FirstHunt=proof with {Multiplier=2,PreviousKey=death.Key}},death));
        return Task.CompletedTask;
    }
    private static Task FirstHuntSampling()
    {
        var context=HuntFixture();var definition=context.Run.Definition!;var monster=definition.Start.Monsters[0];
        var zero=FirstHuntCatalog(definition);var first=context.Plan(zero)!;
        var seen=HuntCommit(context,first,out _).Next().Plan(zero)!;
        for(uint seed=0;seed<24;seed++)
        {
            var run=context.Run with {Seed=seed};
            var before=zero.Plan(run,402,monster,context.Account.Selected!,first);
            var after=zero.Plan(run,402,monster,context.Account.Selected!,seen);
            Check.Equal(1,before.Rewards.Count(r=>r.IsGold));Check.Equal(1,after.Rewards.Count(r=>r.IsGold));
            Check.Equal(0,before.Rewards.Count(r=>r.Template?.Kind==LocalItemKind.Weapon));
            Check.Equal(1,after.Rewards.Count(r=>r.Template?.Kind==LocalItemKind.Weapon));
            Check.Equal(before.Rewards.Count(r=>r.Template?.Kind==LocalItemKind.Stackable),after.Rewards.Count(r=>r.Template?.Kind==LocalItemKind.Stackable));
        }
        var normal=FirstHuntCatalog(definition,1,1);var doubleRate=FirstHuntCatalog(definition,2,2,probabilities:"1 5 0 0 5000 0 0");
        var boost=context.Plan(doubleRate)!;
        for(uint seed=0;seed<24;seed++)Check.Equal(1,doubleRate.Plan(context.Run with {Seed=seed},402,monster,context.Account.Selected!,boost).Rewards.Length);
        var extra=FirstHuntCatalog(definition,extra:true);var extraProof=context.Plan(extra)!;
        Check.Equal(1,extra.Plan(context.Run,402,monster,context.Account.Selected!,extraProof).Rewards.Count(r=>r.Template?.Kind==LocalItemKind.Weapon));
        Check.Equal(LocalDungeonHuntHistory.Seen,HuntCommit(context,extraProof,out _).Next().Plan(extra)!.History);
        var restricted=FirstHuntCatalog(definition,marker:"[is named monster]\n1\n[drop restriction]\n`item`\n");
        var restrictedProof=context.Plan(restricted)!;
        Check.True(restricted.Plan(context.Run,402,monster,context.Account.Selected!,restrictedProof).Rewards.All(r=>r.IsGold));
        Check.Equal(LocalDungeonHuntHistory.Seen,HuntCommit(context,restrictedProof,out _).Next().Plan(restricted)!.History);
        Check.True(normal.Hash!=zero.Hash);return Task.CompletedTask;
    }

    private static Task FirstHuntTargetedHistory()
    {
        var target=HuntFixture();var context=target;
        for(uint code=1000;code<1256;code++)
        {
            var room=context.Run.Room! with {Monsters=[new(code,5,0)]};
            var definition=context.Run.Definition! with {Start=room,Rooms=[room]};
            context=HuntCommit(context.Next(definition),null,out _);
        }
        target=target with {Account=context.Account,Assets=context.Assets};
        var catalog=FirstHuntCatalog(target.Run.Definition!);
        Check.Equal(LocalDungeonHuntHistory.First,target.Plan(catalog)!.History);
        long allocated=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<8;i++)Check.Equal(LocalDungeonHuntHistory.First,target.Plan(catalog)!.History);
        allocated=GC.GetAllocatedBytesForCurrentThread()-allocated;
        Console.WriteLine($"FIRST_HUNT_TARGETED unrelatedDeaths=256 lookups=8 allocatedBytes={allocated}");
        Check.True(allocated<256*1024,"Warm first-hunt planning must not decode unrelated historical deaths.");
        var unrelated=context.Assets.Receipts.Values.First();
        allocated=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<8;i++)
        {
            target=target with {Assets=LocalReceiptChanges.Add(target.Assets,unrelated with {Key="dungeon-death:incremental:"+i,Revision=0})};
            Check.Equal(LocalDungeonHuntHistory.First,target.Plan(catalog)!.History);
        }
        allocated=GC.GetAllocatedBytesForCurrentThread()-allocated;
        Console.WriteLine($"FIRST_HUNT_INCREMENTAL unrelatedDeaths=256 changedRoots=8 allocatedBytes={allocated}");
        Check.True(allocated<256*1024,"Receipt append must advance the historical index without rebuilding its cold history.");
        // The acceleration is only a reference index. A new root with malformed
        // history must still preserve the old conservative rejection contract.
        var malformed=new LocalRewardReceipt("dungeon-death:broken","{","{}",context.Assets.Revision);
        var changed=target with {Assets=target.Assets with {Receipts=target.Assets.Receipts.Add(malformed.Key,malformed)}};
        Check.Throws<InvalidDataException>(()=>changed.Plan(catalog));
        return Task.CompletedTask;
    }
}

using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// The dark knight's combination bar is owned by the client: it edits the six
/// chains and uploads them with C2S class1/500. This server used to drop that
/// upload, so every re-projection fell back to the PVF preset and the player
/// watched steps they never learned reappear. Covers the captured upload shape,
/// its framing rejections, and the projection preference.
/// </summary>
internal static class LocalComboChainTests
{
    private static readonly string Hash=new('A',64);
    // Real client capture (49 bytes): commit 0, six groups, one trailing byte.
    private const string Capture=
        "00067600042E0008004D006B0077000305006C007000780003400041001800790002140032007A00013A007B00013A0000";

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Combination upload decodes the captured client body with or without its trailing byte",Decode);
        yield return("Combination upload rejects truncated, zero-group and oversized bodies",Malformed);
        yield return("Combination projection prefers the uploaded chains over the trimmed preset",Projection);
        yield return("Combination upload drops the steps the character cannot use",Cleaning);
    }

    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Combination C500 saves only learned active steps to MySQL and survives replay and cold read",Persistence);
    }

    private static async Task Persistence()
    {
        var bootstrap=new Bootstrap();
        await using var owner=new GameSession(8,bootstrap);
        await using var f=await QuestCinematicTests.Fixture.CreateMySql(owner.Id);
        var profile=f.Account.Selected!.Gameplay with {Skills=[new(46,2,14),new(77,1,102),new(118,1,0)]};
        string json=Convert.ToHexString(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(profile));
        await f.ExecuteMySqlAsync("UPDATE local_entry_characters SET job=9, gameplay_json=0x"+json);
        await f.Reconnect(owner.Id);
        var initial=f.Account.Selected!;
        bootstrap.Fixture=f;
        bootstrap.Executor=new LocalSkillsExecutor(f.AssetsStore,new ActiveCatalog(),new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor());
        await owner.SubmitAsync(new ObserveFrameCommand("ComboBootstrap"));
        var handler=LocalSkillsModule.Routes([]).Single(route=>route.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,500)).Value;
        var context=new RouteContext(owner,(_,_)=>throw new InvalidOperationException("C500 upload unexpectedly emitted an ACK"),(_,_)=>ValueTask.CompletedTask);
        var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,500,50,false,Convert.FromHexString(Capture),[]);
        string initialFacts=await f.ReadFactsAsync();

        await f.ExecuteMySqlAsync("CREATE TRIGGER fail_combo_save BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='combo rollback'");
        try
        {
            Check.Equal("LocalComboChainsPersistenceFailure",(await handler.HandleAsync(packet,context,default)).Outcome);
            Check.True(owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.ComboChains is null);
            Check.Equal(initialFacts,await f.ReadFactsAsync());
        }
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_combo_save");}

        Check.Equal("LocalComboChainsComboChainsSaved",(await handler.HandleAsync(packet,context,default)).Outcome);
        var committed=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        Check.Equal(initial.Revision+1,committed.Revision);
        string savedFacts=await f.ReadFactsAsync();
        Check.True(savedFacts!=initialFacts);
        Check.Equal("LocalComboChainsUnchanged",(await handler.HandleAsync(packet with {Sequence=51},context,default)).Outcome);
        Check.Equal(committed.Revision,owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
        Check.Equal(savedFacts,await f.ReadFactsAsync());

        await f.Reconnect(Guid.NewGuid());
        var cold=await f.ColdMySqlStoreAsync();
        var loaded=(await cold.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Selected!;
        Check.Equal(committed.Revision,loaded.Revision);
        Check.True(loaded.Gameplay.Skills.SequenceEqual(initial.Gameplay.Skills));
        Check.Equal(initial.Gameplay.Progression.Sp,loaded.Gameplay.Progression.Sp);
        Check.Equal(initial.Gameplay.Progression.Tp,loaded.Gameplay.Progression.Tp);
        var chains=loaded.Gameplay.ComboChains!.Value;
        Check.True(chains.Select(g=>g.RootSkillId).SequenceEqual(new ushort[]{118,119,120,121,122,123}));
        Check.True(chains[0].ChildSkillIds.SequenceEqual(new ushort[]{46}) && chains.Skip(1).All(g=>g.ChildSkillIds.IsEmpty));
        var projection=LocalSkillsModule.ComboProjection(loaded,new ComboCatalog()).Single();
        Check.Bytes(LocalComboPackets.Combinations([new(118,[46]),new(119,[]),new(120,[]),new(121,[]),new(122,[]),new(123,[])],LocalComboPackets.TrimMarker),projection.Body);
    }

    private sealed record Seed(QuestCinematicTests.Fixture Fixture):IModuleOutcome
    {
        public string Status=>"SyntheticOnly";
        public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets];
    }
    private sealed class Bootstrap:ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture {get;set;}=null!;
        public ICommandExecutor Executor {get;set;}=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"ComboBootstrap"}
                ?ValueTask.FromResult(new CommandEffect("SyntheticOnly",new Seed(Fixture)))
                :Executor.ExecuteAsync(command,context,token);
    }

    private static Task Decode()
    {
        var groups=LocalComboPackets.ReadChains(Convert.FromHexString(Capture));
        Check.Equal(6,groups.Length);
        Check.Equal((ushort)118,groups[0].RootSkillId);
        Check.True(groups[0].ChildSkillIds.SequenceEqual(new ushort[]{46,8,77,107}));
        Check.Equal((ushort)119,groups[1].RootSkillId);
        Check.True(groups[1].ChildSkillIds.SequenceEqual(new ushort[]{5,108,112}));
        Check.True(groups[4].ChildSkillIds.SequenceEqual(new ushort[]{58}));
        Check.Equal((ushort)123,groups[5].RootSkillId);
        var exact=LocalComboPackets.ReadChains(Convert.FromHexString(Capture[..^2]));
        Check.True(exact.Zip(groups).All(pair=>pair.First.RootSkillId==pair.Second.RootSkillId
            && pair.First.ChildSkillIds.SequenceEqual(pair.Second.ChildSkillIds)));
        return Task.CompletedTask;
    }

    private static Task Malformed()
    {
        foreach(string body in new[]{"00","0000","0007","0001760007","0001760001","0001"})
            Check.Throws<ProtocolException>(()=>LocalComboPackets.ReadChains(Convert.FromHexString(body)));
        return Task.CompletedTask;
    }

    private static Task Projection()
    {
        var catalog=new ComboCatalog();
        var character=new LocalCharacter(1,0,"combo",9,20,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,Hash);
        var learned=character with {Gameplay=new([new(46,1,14),new(8,1,15)],LocalProgressionState.Empty,LocalQuestState.Empty,true)};
        // No upload yet: the preset is trimmed to the two owned steps.
        var trimmed=LocalSkillsModule.ComboProjection(learned,catalog);
        Check.Equal(1,trimmed.Length);
        Check.True(trimmed[0].Body.SequenceEqual(LocalComboPackets.Combinations(
            [new(118,[46,8]),new(119,[])],LocalComboPackets.TrimMarker)));
        // Once the client uploads, its own sequence wins verbatim.
        var uploaded=learned with {Gameplay=learned.Gameplay with {ComboChains=[new(118,[8,46]),new(119,[])]}};
        var authoritative=LocalSkillsModule.ComboProjection(uploaded,catalog);
        Check.True(authoritative[0].Body.SequenceEqual(LocalComboPackets.Combinations(
            [new(118,[8,46]),new(119,[])],LocalComboPackets.TrimMarker)));
        var reset=uploaded with {Gameplay=uploaded.Gameplay with {Skills=[new(46,1,14)]}};
        Check.Bytes(LocalComboPackets.Combinations([new(118,[46]),new(119,[])],LocalComboPackets.TrimMarker),
            LocalSkillsModule.ComboProjection(reset,catalog).Single().Body);
        // The first town projection creates the bar with the raw preset commit
        // frame, followed by the authoritative trimmed copy.
        var rebuilt=LocalSkillsModule.ComboProjection(learned,catalog,rebuild:true);
        Check.Equal(2,rebuilt.Length);
        Check.Equal(LocalComboPackets.CommitMarker,rebuilt[0].Body[0]);
        Check.Equal(LocalComboPackets.TrimMarker,rebuilt[1].Body[0]);
        Check.True(rebuilt[1].Body.SequenceEqual(trimmed[0].Body));
        // Once a C500 arrangement has been saved, town/channel entry must not
        // emit the PVF commit frame again or the client rebuilds and re-uploads
        // the PVF tail, permanently replacing the player's arrangement.
        var savedEntry=LocalSkillsModule.ComboProjection(uploaded,catalog,rebuild:true);
        Check.Equal(1,savedEntry.Length);
        Check.Equal(LocalComboPackets.TrimMarker,savedEntry[0].Body[0]);
        Check.True(savedEntry[0].Body.SequenceEqual(authoritative[0].Body));
        // The upload lives in the character's gameplay JSON, so the field has to
        // survive a plain System.Text.Json round trip (the store uses defaults).
        var json=System.Text.Json.JsonSerializer.Serialize(uploaded.Gameplay);
        var restored=System.Text.Json.JsonSerializer.Deserialize<LocalGameplayProfile>(json)!;
        Check.True(restored.ComboChains is {} round&&round.Length==2
            &&round[0].RootSkillId==118&&round[0].ChildSkillIds.SequenceEqual(new ushort[]{8,46}));
        // A profile saved before this field existed reads back with no chains.
        Check.True(System.Text.Json.JsonSerializer.Deserialize<LocalGameplayProfile>(
            System.Text.Json.JsonSerializer.Serialize(learned.Gameplay))!.ComboChains is null);
        var migrated=LocalSkillCombinations.RestoreRootSlots([new(46,1,0),new(8,1,14),new(118,1,103),new(119,1,1)],catalog.ComboPreset(9));
        Check.True(migrated.Select(row=>row.Slot).SequenceEqual(new ushort[]{15,14,0,1}));
        Check.True(migrated==LocalSkillCombinations.RestoreRootSlots(migrated,catalog.ComboPreset(9)));
        // Every other profession publishes nothing at all.
        Check.Equal(0,LocalSkillsModule.ComboProjection(learned with {Job=1},catalog).Length);
        return Task.CompletedTask;
    }

    private static Task Cleaning()
    {
        ImmutableArray<LocalLearnedSkill> learned=[new(5,1,13),new(8,2,15),new(46,1,14),new(77,1,16),new(107,1,17)];
        // The exact arrangement the live character had: all four steps owned.
        var kept=LocalSkillCombinations.Clean([new(118,[46,77,107])],learned,null,9);
        Check.True(kept[0].ChildSkillIds.SequenceEqual(new ushort[]{46,77,107}));
        // A step the character never learned leaves the chain instead of failing
        // the whole upload (68 and 82 are the PVF tail this server used to leak).
        var stale=LocalSkillCombinations.Clean([new(118,[46,68,77,107,82])],learned,null,9);
        Check.True(stale[0].ChildSkillIds.SequenceEqual(new ushort[]{46,77,107}));
        // Cleaning only looks at ownership and the active flag; it never filters
        // on the id itself, so an owned low id stays where the client put it.
        var basics=LocalSkillCombinations.Clean([new(118,[5,8,46,77])],learned,null,9);
        Check.True(basics[0].ChildSkillIds.SequenceEqual(new ushort[]{5,8,46,77}));
        // The client keeps its own order; cleaning may not sort anything.
        var reordered=LocalSkillCombinations.Clean([new(118,[107,46])],learned,null,9);
        Check.True(reordered[0].ChildSkillIds.SequenceEqual(new ushort[]{107,46}));
        // A root nothing was learned for keeps its slot but loses every step.
        var empty=LocalSkillCombinations.Clean([new(122,[31])],learned,null,9);
        Check.Equal((ushort)122,empty[0].RootSkillId);
        Check.Equal(0,empty[0].ChildSkillIds.Length);
        // A catalog that resolves the skill also drops the passive ones. A
        // catalog that resolves nothing leaves the step alone rather than
        // guessing, which is what keeps the synthetic rule-test catalogs working.
        var mixed=LocalSkillCombinations.Clean([new(118,[46,77])],learned,new ActiveCatalog(),9);
        Check.True(mixed[0].ChildSkillIds.SequenceEqual(new ushort[]{46}));
        return Task.CompletedTask;
    }

    /// <summary>Resolves 46 as an active skill and 77 as a passive one.</summary>
    internal sealed class ActiveCatalog : ILocalSkillCatalog
    {
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public LocalSkillDefinition? Get(byte job,ushort id)=>id switch
        {
            46=>new(46,true,1,0,[],[],[],[],[],[],[],0,Hash,true),
            77=>new(77,false,1,0,[],[],[],[],[],[],[],0,Hash,true),
            _=>null
        };
    }

    private sealed class ComboCatalog : ILocalSkillCatalog
    {
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
        public LocalSkillDefinition? Get(byte job,ushort id)=>null;
        public LocalComboPreset? ComboPreset(byte job)=>job==9?new([new(118,[46,8,77,107,68,82]),new(119,[5,108])]):null;
    }
}

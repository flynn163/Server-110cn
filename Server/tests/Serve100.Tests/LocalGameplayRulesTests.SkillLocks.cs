using System.Text.Json;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    private static async Task SkillCommandLockTransaction()
    {
        await using var seeded=await Seed("LOCKS",true,LocalSkillBuilds.InitializeDuel(SlotProfile()));
        var store=seeded.Store;var account=seeded.Account;
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Selected! with {Level=50}},false,default))
        {write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var executor=new LocalSkillsExecutor(store,new SlotSkillsCatalog(),new ProgressionCatalog(),new FoundationExecutor());
        bool duel=false;
        CommandContext Current()
        {
            var context=Context(account,assets);
            return duel?context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.FreeDuel,true,new(10,0,500,300,5)))}}:context;
        }
        string initial=Facts();
        var abandoned=await executor.ExecuteAsync(new LocalSkillCommandLockCommand(Locks(10)),Current(),default);
        Check.True(abandoned.Prepared is not null);abandoned.Prepared!.Dispose();Check.Equal(initial,Facts());
        Sql("CREATE TRIGGER fail_skill_lock BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NOT (NEW.gameplay_json <=> OLD.gameplay_json) THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='lock rollback'; END IF; END");
        await Apply(Locks(10),LocalGameplayStatus.PersistenceFailure);Check.Equal(initial,Facts());
        Sql("DROP TRIGGER fail_skill_lock");
        await Apply(Locks(10));Check.Bytes(Locks(10).ToArray(),account.Selected!.Gameplay.CommandLocks!.Value.ToArray());
        Check.True(account.Selected!.Gameplay.DuelSkills!.CommandLocks is null);
        string locked=Facts();await Apply(Locks(10),LocalGameplayStatus.Unchanged);Check.Equal(locked,Facts());
        await Apply([1,2],LocalGameplayStatus.Rejected);Check.Equal(locked,Facts());
        duel=true;await Apply(Locks(11));
        Check.Bytes(Locks(11).ToArray(),account.Selected!.Gameplay.DuelSkills!.CommandLocks!.Value.ToArray());
        Check.Bytes(Locks(10).ToArray(),account.Selected!.Gameplay.CommandLocks!.Value.ToArray());
        await Apply(Locks());Check.Bytes(Locks().ToArray(),account.Selected!.Gameplay.DuelSkills!.CommandLocks!.Value.ToArray());
        await Apply(Locks(11));
        var stale=Current();string persisted=Facts();
        await store.ReleaseOwnerAsync(account.OwnerGuid,default);
        var reopened=await seeded.ReopenAsync();await reopened.InitializeLocalEntryAsync(default);
        using(var login=await reopened.PrepareLoginAsync(Guid.NewGuid(),default))
        {
            login.Commit();var restored=login.Proposed.Characters.Single().Gameplay;
            Check.Bytes(Locks(10).ToArray(),restored.CommandLocks!.Value.ToArray());
            Check.Bytes(Locks(11).ToArray(),restored.DuelSkills!.CommandLocks!.Value.ToArray());
        }
        var expired=await executor.ExecuteAsync(new LocalSkillCommandLockCommand(Locks()),stale,default);
        Check.True(expired.Prepared is null);Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)expired.Outcome!).Result);
        Check.Equal(persisted,Facts());
        async Task Apply(ImmutableArray<byte> value,LocalGameplayStatus expected=LocalGameplayStatus.SkillCommandLocked)
        {
            var effect=await executor.ExecuteAsync(new LocalSkillCommandLockCommand(value),Current(),default);
            if(expected!=LocalGameplayStatus.SkillCommandLocked)Check.True(effect.Prepared is null);
            var outcome=Commit(effect);Check.Equal(expected,outcome.Result);
            if(outcome.Apply){account=outcome.Account;assets=outcome.Assets!;}
        }
        void Sql(string statement)
        {
            using var db=seeded.Open();
            using var cmd=db.CreateCommand();cmd.CommandText=statement;cmd.ExecuteNonQuery();
        }
        string Facts()
        {
            using var db=seeded.Open();
            using var cmd=db.CreateCommand();cmd.CommandText="SELECT revision,gameplay_json,stats_json,gold,coin,(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id) FROM local_entry_characters";
            using var reader=cmd.ExecuteReader();Check.True(reader.Read());var values=new object[reader.FieldCount];reader.GetValues(values);return JsonSerializer.Serialize(values);
        }
    }
    private static ImmutableArray<byte> Locks(ushort id=ushort.MaxValue)
    {
        var bytes=new byte[512];Array.Fill(bytes,(byte)255,256,256);
        bytes[256]=(byte)id;bytes[257]=(byte)(id>>8);
        return bytes.ToImmutableArray();
    }
    private static Task SkillCommandLockRules()
    {
        var catalog=new SlotSkillsCatalog();var original=SlotProfile();
        var wire=new byte[516];wire[1]=2;Locks(10).CopyTo(wire,4);
        Check.Bytes(Locks(10).ToArray(),LocalSkillsPackets.ReadCommandLocks(wire));
        Check.Bytes(wire,LocalSkillsPackets.CommandLocks(Locks(10).ToArray()));
        wire[0]=1;Check.Throws<ProtocolException>(()=>LocalSkillsPackets.ReadCommandLocks(wire));
        foreach(int length in new[]{0,512,515,517})Check.Throws<ProtocolException>(()=>LocalSkillsPackets.ReadCommandLocks(new byte[length]));
        var locked=LocalSkillCommandLocks.Save(original,Locks(10));
        Check.True(original.CommandLocks is null);Check.Equal(original.Progression,locked.Progression);
        Check.True(ReferenceEquals(locked,LocalSkillCommandLocks.Save(locked,Locks(10))));
        foreach(var invalid in new ImmutableArray<byte>[] {default,[],[1,2]})
            Check.Throws<InvalidDataException>(()=>LocalSkillCommandLocks.Save(locked,invalid));
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillCommandLocks.Save(locked with {Initialized=false},Locks()));
        var moved=locked with {Skills=LocalSkillsRules.SwapSlots(0,locked,1,8,13,catalog)};
        var trained=LocalSkillsRules.Train(0,10,moved,new(0,0,[new(10,1,false)]),catalog);
        var reset=LocalSkillResetRules.Reset(0,10,moved with {Skills=trained.Skills,Progression=moved.Progression with {Sp=trained.Sp}},0,catalog);
        var afterReset=moved with {Skills=reset.Skills,Progression=moved.Progression with {Sp=reset.Sp}};
        Check.Bytes(Locks(10).ToArray(),afterReset.CommandLocks!.Value.ToArray());
        var both=LocalSkillBuilds.InitializeDuel(locked);
        var duel=LocalSkillCommandLocks.Save(LocalSkillBuilds.ForDuel(both),Locks(11));
        both=LocalSkillBuilds.SaveDuel(both,duel);
        var roundtrip=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(both))!;
        Check.Bytes(Locks(10).ToArray(),roundtrip.CommandLocks!.Value.ToArray());
        Check.Bytes(Locks(11).ToArray(),roundtrip.DuelSkills!.CommandLocks!.Value.ToArray());
        Check.True(!JsonSerializer.Serialize(original).Contains("CommandLocks",StringComparison.Ordinal));
        var legacy=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(original))!;
        Check.True(legacy.CommandLocks is null);LocalSkillBuilds.Validate(legacy);
        Check.Throws<InvalidDataException>(()=>LocalSkillBuilds.Validate(both with {DuelSkills=both.DuelSkills! with {CommandLocks=[1]}}));
        return Task.CompletedTask;
    }
    private static Task SkillAdditionalDataRules()
    {
        var original=SlotProfile();
        var data=new byte[Client110SkillsMailPackets.SkillAdditionalDataBytes];
        data[0]=0x2A;data[1]=0x00;data[2]=1;data[3]=0;
        data[4]=0x3B;data[5]=0x01;data[6]=0;data[7]=0;
        Check.Bytes(data,Client110SkillsMailPackets.ReadSkillAdditionalData(data));
        Check.Bytes(data,Client110SkillsMailPackets.SkillAdditionalDataNotice(data));
        foreach(int length in new[]{0,19,21})
        {
            Check.Throws<ProtocolException>(()=>Client110SkillsMailPackets.ReadSkillAdditionalData(new byte[length]));
            Check.Throws<ProtocolException>(()=>Client110SkillsMailPackets.SkillAdditionalDataNotice(new byte[length]));
        }
        var saved=LocalSkillAdditionalData.Save(original,[..data]);
        Check.True(original.SkillAdditionalData is null);
        Check.Bytes(data,saved.SkillAdditionalData!.Value.ToArray());
        Check.True(ReferenceEquals(saved,LocalSkillAdditionalData.Save(saved,[..data])));
        foreach(var invalid in new ImmutableArray<byte>[]{default,[],[1,2]})
            Check.Throws<InvalidDataException>(()=>LocalSkillAdditionalData.Save(saved,invalid));
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillAdditionalData.Save(saved with {Initialized=false},[..data]));
        var roundtrip=JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(saved))!;
        Check.Bytes(data,roundtrip.SkillAdditionalData!.Value.ToArray());
        LocalSkillBuilds.Validate(roundtrip);
        Check.True(!JsonSerializer.Serialize(original).Contains("SkillAdditionalData",StringComparison.Ordinal));
        return Task.CompletedTask;
    }
}

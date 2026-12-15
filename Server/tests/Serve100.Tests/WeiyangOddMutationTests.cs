using System.Collections.Immutable;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class WeiyangOddMutationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Weiyang odd craft mutation freezes complete instances and exact materials wallet receipt",Compound);
        yield return ("Weiyang odd seal mutation retains uid holes raw detail and rejects stale or forged plans",SealAndReject);
        yield return ("Weiyang odd compound and seal debit eligible stacks when the first material match is locked",LockedMaterialAnchor);
        yield return ("Weiyang odd sealing accepts fragmented materials and keeps every debit in its bounded receipt",FragmentedSeal);
        yield return ("Weiyang odd executor publishes only committed complete prepared proof and replays without draws",Executor);
        yield return ("Weiyang confirmed special channel crafts jade while preserving its Selected phase and saved town",ChannelCraft);
    }
    private sealed class Fixture:ILocalWeiyangOddCatalog,ILocalWeiyangAssetCatalog,ILocalItemTemplates
    {
        public LocalAccountSnapshot Account;public LocalAssetsSnapshot Assets;public readonly LocalWeiyangOddPlanner Planner;
        public uint SealCost=2;
        private readonly LocalWeiyangOddSource _source=new("synthetic",new('A',64));
        public Fixture()
        {
            var owner=Guid.NewGuid();var gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100,Mp=100}};
            var character=new LocalCharacter(1,0,"未央",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),125,0,500,330,0,0,new('A',64)){Gameplay=gameplay};
            Account=new("local",owner,1,LocalEntryPhase.TownReady,[character],character);Planner=new(this);
            LocalItemAsset Odd(ushort slot)=>new(Guid.NewGuid(),Get(100)!,1,47,slot,new(1,0,Binding:1){WeiyangOdd=new(new(6,1,0))},ImmutableArray.Create(new byte[119]).SetItem(13,1),[]);
            var material=new LocalItemAsset(Guid.NewGuid(),Get(11)!,20,0,121,new(0,0),ImmutableArray.Create(new byte[119]),[]);
            Assets=new(owner,1,1,0,[]){Items=[Odd(0),Odd(1),material],Gold=20000};
        }
        public LocalItemTemplate? Get(uint id)=>id switch
        {
            100=>new(id,LocalItemKind.WeiyangOdd,0,99,ushort.MaxValue,1,0,1,ushort.MaxValue,_source.Hash){WeaponQualification=LocalWeaponQualification.None,Weiyang=new(0,2,"[sealing]")},
            11=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,_source.Hash),_=>null
        };
        public LocalWeiyangOddTemplate? GetTemplate(uint id)=>id==100?new(id,0,2,"[sealing]",["[real]"],_source):null;
        public LocalWeiyangOddOptionDefinition? GetOption(string key,string slot)=>key=="skill attack bonus amplify"&&slot=="[real]"?new(key,slot,[-30,30,0,0,1,300001117,0],_source):null;
        public LocalWeiyangOddOptionResources GetOptionResources()=>new(10,1500,new Dictionary<(string,string),LocalWeiyangOddOptionDefinition>{{("skill attack bonus amplify","[real]"),GetOption("skill attack bonus amplify","[real]")!}}.ToImmutableDictionary(),_source);
        public LocalWeiyangOddFloorPool? GetFloorPool(int floor)=>floor==18?new(18,new Dictionary<string,ImmutableArray<LocalWeiyangOddOptionBand>>{{"[real]",[new("skill attack bonus amplify",-1,1,1)]}}.ToImmutableDictionary(),new([0,1000000],[]),_source):null;
        public LocalWeiyangOddCompoundResources GetCompoundResources()=>new([new("odd real","rare",[new(11,2)],[new(11,1),new(0,5000)])],
            [new("rarity",["rare","rare"],[1,0,0,0]),new("trade",["seal","seal"],[0,1,0])],[],[],[new(100,"seal",1,[])],[],[],[],[],[],_source);
        public LocalWeiyangOddSealResources GetSealResources()=>new([new("odd real",11,new Dictionary<string,uint>{{"skill attack bonus amplify",SealCost}}.ToImmutableDictionary())],[],_source);
        public LocalWeiyangOddDisjointResources GetDisjointResources()=>new([new("odd real","rare",new(11,3))],_source);
        public LocalWeiyangOddCraftCommand Command(LocalWeiyangOddOperation operation=LocalWeiyangOddOperation.Compound,byte mode=0)
        {
            bool compound=operation==LocalWeiyangOddOperation.Compound;var body=new byte[compound?34:25];int offset=13;
            if(compound)body[offset++]=mode;
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset),0);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset+4),100);offset+=8;
            if(compound){BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset),1);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset+4),100);offset+=8;}
            BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset),121);
            return new(1,operation,mode,0,100,compound?1:-1,compound?100u:0u,121,ImmutableArray.Create(body));
        }
    }
    private static Task Compound()
    {
        var f=new Fixture();var command=f.Command();var recipe=LocalWeiyangOddMutationRules.CreateRecipe(f.Account,f.Assets,command,f.Planner,_=>0);
        var plan=LocalWeiyangOddMutationRules.Plan(f.Account,f.Assets,command,recipe,f.Planner,f,f);
        Check.Equal(2,plan.Sources.Length);Check.Equal(3,plan.Debits.Length);Check.Equal(0L,plan.Wallet.Gold);
        var result=plan.Assets.Items.Single(r=>r.Location==47);Check.Equal(Guid.Empty,result.InstanceId);Check.Equal((ushort)0,plan.ResultSlot);Check.Equal((byte)1,result.Attributes.Binding);
        Check.Equal(recipe.State,result.Attributes.WeiyangOdd);Check.Equal(1u,result.Attributes.QualitySeed);Check.True(result.Detail.IsEmpty);
        Check.True(result.Raw119.Select((b,i)=>i==13?b==1:b==0).All(v=>v));Check.Equal(16u,plan.Assets.Items.Single(r=>r.Location==0).Count);
        Check.True(f.Assets.Items.Take(2).All(old=>plan.Assets.Items.All(r=>r.InstanceId!=old.InstanceId)));Check.True(plan.Assets.Receipts.ContainsKey(plan.Receipt.Key));
        Check.Equal(0L,plan.Receipt.Revision);Check.True(plan.Receipt.Grants.IsEmpty);
        LocalAssetsRules.ValidateGameplayPlan(f.Account,f.Assets,plan.Character,LocalWeiyangAssetRules.Restore(f.Assets,plan.Assets));

        LocalWeiyangOddMutationRules.Validate(f.Account,f.Assets,plan,f.Planner,f,f);
        LocalWeiyangOddMutationRules.Validate(f.Account,f.Assets,JsonSerializer.Deserialize<LocalWeiyangOddMutationPlan>(JsonSerializer.Serialize(plan))!,f.Planner,f,f);
        var mixed=f.Command(mode:1);var paid=LocalWeiyangOddMutationRules.Plan(f.Account,f.Assets,mixed,LocalWeiyangOddMutationRules.CreateRecipe(f.Account,f.Assets,mixed,f.Planner,_=>0),f.Planner,f,f);
        Check.Equal(-10000L,paid.Wallet.Gold);Check.Equal(10000L,paid.Assets.Gold);Check.Equal(18u,paid.Assets.Items.Single(r=>r.Location==0).Count);
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOddMutationRules.Plan(f.Account,f.Assets with {Gold=9999},mixed,paid.Recipe,f.Planner,f,f));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOddMutationRules.Validate(f.Account,f.Assets,plan with {Assets=plan.Assets with {Gold=1}},f.Planner,f,f));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOddMutationRules.Validate(f.Account,f.Assets,plan with {Debits=plan.Debits.SetItem(0,plan.Debits[0] with {Count=1})},f.Planner,f,f));
        return Task.CompletedTask;
    }
    private static Task SealAndReject()
    {
        var f=new Fixture();var old=f.Assets.Items[0];old=old with {Attributes=old.Attributes with {Binding=0,WeiyangOdd=new(null,new(6,1,0))},Raw119=old.Raw119.SetItem(13,0)};f.Assets=f.Assets with {Items=f.Assets.Items.SetItem(0,old)};
        var command=f.Command(LocalWeiyangOddOperation.Seal);var recipe=LocalWeiyangOddMutationRules.CreateRecipe(f.Account,f.Assets,command,f.Planner,_=>throw new InvalidOperationException("Seal must not draw"));
        var plan=LocalWeiyangOddMutationRules.Plan(f.Account,f.Assets,command,recipe,f.Planner,f,f);var changed=plan.Assets.Items.Single(r=>r.InstanceId==old.InstanceId);
        Check.Equal(old.InstanceId,changed.InstanceId);Check.Equal(old.Attributes.WeiyangOdd,changed.Attributes.WeiyangOdd);Check.Equal((byte)1,changed.Attributes.Binding);
        Check.True(old.Raw119.SetItem(13,1).SequenceEqual(changed.Raw119));Check.True(old.Detail.SequenceEqual(changed.Detail));LocalWeiyangOddMutationRules.Validate(f.Account,f.Assets,plan,f.Planner,f,f);
        Check.Equal(0L,plan.Receipt.Revision);Check.True(plan.Receipt.Grants.IsEmpty);
        LocalAssetsRules.ValidateGameplayPlan(f.Account,f.Assets,plan.Character,LocalWeiyangAssetRules.Restore(f.Assets,plan.Assets));

        Check.Throws<InvalidDataException>(()=>LocalWeiyangOddMutationRules.CreateRecipe(f.Account,f.Assets,f.Command(mode:2),f.Planner,_=>0));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOddMutationRules.CreateRecipe(f.Account,f.Assets,f.Command() with {Body=f.Command().Body.SetItem(13,1)},f.Planner,_=>0));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOddMutationRules.CreateRecipe(f.Account,f.Assets,f.Command() with {Body=f.Command().Body.SetItem(18,101)},f.Planner,_=>0));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOddMutationRules.CreateRecipe(f.Account,f.Assets,command with {Body=command.Body.SetItem(21,122)},f.Planner,_=>0));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOddMutationRules.Plan(f.Account,f.Assets,command with {MaterialSlot=-1},recipe,f.Planner,f,f));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOddMutationRules.Plan(f.Account,f.Assets,command with {MaterialSlot=120},recipe,f.Planner,f,f));
        var locked=f.Assets with {Items=f.Assets.Items.SetItem(0,old with {Attributes=old.Attributes with {Locked=true}})};
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOddMutationRules.Validate(f.Account,locked,plan,f.Planner,f,f));
        var changedBody=command with {Body=command.Body.SetItem(0,1)};Check.Throws<InvalidDataException>(()=>LocalWeiyangOddMutationRules.Validate(f.Account,f.Assets,plan with {Command=changedBody},f.Planner,f,f));
        Check.Throws<InvalidDataException>(()=>LocalWeiyangOddMutationRules.Validate(f.Account,f.Assets,plan with {Sources=plan.Sources.SetItem(0,old with {Detail=[1]})},f.Planner,f,f));
        return Task.CompletedTask;
    }
    private static Task LockedMaterialAnchor()
    {
        foreach(var operation in new[]{LocalWeiyangOddOperation.Compound,LocalWeiyangOddOperation.Seal})
        {
            var f=new Fixture();
            var first=f.Assets.Items[0];
            if(operation==LocalWeiyangOddOperation.Seal)
                first=first with {Attributes=first.Attributes with {Binding=0},Raw119=first.Raw119.SetItem(13,0)};
            var stock=f.Assets.Items[2];
            var locked=stock with {Attributes=stock.Attributes with {Locked=true}};
            var prefix=stock with {Slot=122,InstanceId=Guid.NewGuid(),Count=1};
            var last=stock with {Slot=123,InstanceId=Guid.NewGuid()};
            var before=f.Assets with {Items=[first,f.Assets.Items[1],locked,prefix,last]};
            var command=f.Command(operation);
            var recipe=LocalWeiyangOddMutationRules.CreateRecipe(f.Account,before,command,f.Planner,_=>0);
            var plan=LocalWeiyangOddMutationRules.Plan(f.Account,before,command,recipe,f.Planner,f,f);
            Check.True(LocalItemRules.Same(locked,plan.Assets.Items.Single(r=>r.InstanceId==locked.InstanceId)));
            var debits=plan.Debits.Where(d=>d.Expected!.Location==0).ToArray();
            Check.Equal(2,debits.Length);
            Check.Equal(prefix.InstanceId,debits[0].InstanceId);
            Check.Equal(1u,debits[0].Count);
            Check.Equal(last.InstanceId,debits[1].InstanceId);
            Check.Equal(recipe.Costs.Single().Count-1,debits[1].Count);
            LocalWeiyangOddMutationRules.Validate(f.Account,before,plan,f.Planner,f,f);
            var shortStock=before with {Items=before.Items.Remove(last)};
            Check.Throws<InvalidDataException>(()=>LocalWeiyangOddMutationRules.Plan(f.Account,shortStock,command,recipe,f.Planner,f,f));
        }
        return Task.CompletedTask;
    }

    private static Task FragmentedSeal()
    {
        VerifyFragmentedSeal(50,compressed:false);
        // The full material tab crosses the receipt threshold with ordinary stacks.
        VerifyFragmentedSeal(56,compressed:true);
        return Task.CompletedTask;
    }

    private static void VerifyFragmentedSeal(uint materialCount,bool compressed)
    {
        var f=new Fixture{SealCost=materialCount};
        var odd=f.Assets.Items[0];
        odd=odd with {Attributes=odd.Attributes with {Binding=0},Raw119=odd.Raw119.SetItem(13,0)};
        var stack=f.Assets.Items[2];
        var stacks=Enumerable.Range(121,(int)materialCount).Select(slot=>stack with {Slot=(ushort)slot,Count=1,InstanceId=Guid.NewGuid()}).ToArray();
        var before=f.Assets with {Items=[odd,..stacks]};
        var command=f.Command(LocalWeiyangOddOperation.Seal);
        var recipe=LocalWeiyangOddMutationRules.CreateRecipe(f.Account,before,command,f.Planner,_=>0);
        var plan=LocalWeiyangOddMutationRules.Plan(f.Account,before,command,recipe,f.Planner,f,f);
        Check.Equal(odd.InstanceId,plan.Assets.Items.Single().InstanceId);
        Check.True(plan.Debits.Select(d=>d.InstanceId).SequenceEqual(stacks.Select(s=>s.InstanceId)));
        Check.True(plan.Receipt.Input.Length<=65536);
        using var wrapper=JsonDocument.Parse(plan.Receipt.Input);
        var expected=JsonSerializer.SerializeToElement(new{Command=command,Recipe=recipe,Sources=plan.Sources,Debits=plan.Debits,Wallet=plan.Wallet});
        if(!compressed)
        {
            Check.True(JsonElement.DeepEquals(expected,wrapper.RootElement));
        }
        else
        {
            Check.Equal("BrotliJson/v1",wrapper.RootElement.GetProperty("ProofEncoding").GetString());
            using var encoded=new MemoryStream(wrapper.RootElement.GetProperty("FrozenProof").GetBytesFromBase64());
            using var decoder=new BrotliStream(encoded,CompressionMode.Decompress);
            using var decoded=new MemoryStream();decoder.CopyTo(decoded);
            Check.Equal(decoded.Length,wrapper.RootElement.GetProperty("DecodedLength").GetInt64());
            using var receipt=JsonDocument.Parse(decoded.ToArray());
            Check.True(JsonElement.DeepEquals(expected,receipt.RootElement));
        }
        LocalWeiyangOddMutationRules.Validate(f.Account,before,plan,f.Planner,f,f);
    }

    private sealed class Store(Fixture fixture):ILocalAssetsStore
    {
        public LocalAccountSnapshot Account=fixture.Account;public LocalAssetsSnapshot Assets=fixture.Assets;public int Prepares,Commits,Disposes;public bool Rollback,Forge,Uncertain;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot account,CancellationToken token)=>Task.FromResult(Assets);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalAssetsSnapshot n,CancellationToken t)=>throw new InvalidDataException("Generic write must not be used");
        public ValueTask<IPreparedLocalAssetsWrite> PrepareWeiyangOddAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalWeiyangOddMutationPlan p,LocalWeiyangOddPlanner odd,ILocalWeiyangAssetCatalog assets,ILocalItemTemplates materials,CancellationToken token)
        {LocalWeiyangOddMutationRules.Validate(a,b,p,odd,assets,materials);Prepares++;return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Write(this,a,b,p));}
        private sealed class Write:IPreparedLocalAssetsWrite
        {
            private readonly Store _store;public LocalAccountSnapshot ProposedAccount{get;}public LocalAssetsSnapshot ProposedAssets{get;}
            public Write(Store store,LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalWeiyangOddMutationPlan plan)
            {
                _store=store;var rows=plan.Assets.Items.Select(r=>r.InstanceId==Guid.Empty?r with {InstanceId=Guid.NewGuid()}:r).ToImmutableArray();
                var materialized=plan.Assets with {Items=rows,Revision=before.Revision+1};
                var receipt=plan.Receipt with {Revision=before.Revision+1,Grants=LocalAssetMutations.Granted(before,materialized)};
                ProposedAssets=materialized with {Receipts=materialized.Receipts.SetItem(receipt.Key,receipt)};
                if(store.Forge)ProposedAssets=ProposedAssets with {Gold=ProposedAssets.Gold+1};
                ProposedAccount=LocalAssetsRules.ProposedGameplayAccount(account,before,plan.Character,ProposedAssets);
            }
            public void Commit(){_store.Commits++;if(_store.Uncertain)throw new IOException("Unknown commit outcome");if(_store.Rollback)throw new LocalEntryPersistenceException("Synthetic",new IOException("rolled back"));_store.Account=ProposedAccount;_store.Assets=ProposedAssets;}
            public void Dispose()=>_store.Disposes++;
        }
    }
    private static async Task ChannelCraft()
    {
        var f=new Fixture();f.Account=f.Account with {Phase=LocalEntryPhase.Selected};var store=new Store(f);
        var executor=new LocalWeiyangOddExecutor(store,f.Planner,f,f,new FoundationExecutor(),_=>0);
        var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(126,2,500,330,0)){SpecialChannelId=69};
        CommandContext Context(LocalChannelState scene)=>new(store.Account.OwnerGuid,new(true,0,null,
            new IModuleState[]{store.Account,store.Assets,scene}.ToImmutableDictionary(s=>s.GetType())));
        foreach(var invalid in new[]{channel with {Ready=false},channel with {PendingPlacement=true},
            channel with {SpecialChannelId=67},channel with {Position=channel.Position! with {Area=0}}})
        {
            var rejected=await executor.ExecuteAsync(f.Command(),Context(invalid),default);
            Check.True(rejected.Prepared is null);Check.Equal(0,store.Prepares);
        }
        var effect=await executor.ExecuteAsync(f.Command(),Context(channel),default);
        Check.True(effect.Prepared is not null,(effect.Outcome as LocalWeiyangOddOutcome)?.Reason??"Channel jade crafting did not prepare");
        using var write=effect.Prepared!;Check.True(write.Commit() is null);
        var outcome=(LocalWeiyangOddOutcome)write.Success.Outcome!;
        Check.Equal(LocalEntryPhase.Selected,outcome.Account.Phase);
        Check.Equal(f.Account.Selected!.Town,outcome.Account.Selected!.Town);Check.Equal(f.Account.Selected.Area,outcome.Account.Selected.Area);
        Check.Equal((ushort)0,outcome.ResultSlot!.Value);Check.Equal(1,store.Commits);
    }
    private static async Task Executor()
    {
        var f=new Fixture();var store=new Store(f);int draws=0;var executor=new LocalWeiyangOddExecutor(store,f.Planner,f,f,new FoundationExecutor(),n=>{draws++;return 0;});
        CommandContext Context(params IModuleState[] extra)=>new(store.Account.OwnerGuid,new(true,0,null,new IModuleState[]{store.Account,store.Assets}.Concat(extra).ToImmutableDictionary(s=>s.GetType())));
        var command=f.Command();var effect=await executor.ExecuteAsync(command,Context(),default);Check.True(effect.Prepared is not null);Check.Equal(0,store.Commits);Check.Equal(3,store.Assets.Items.Length);
        var prepared=effect.Prepared!;Check.True(prepared.Commit() is null);var success=(LocalWeiyangOddOutcome)prepared.Success.Outcome!;prepared.Dispose();Check.True(success.Apply);Check.True(success.ResultSlot.HasValue);Check.True(success.Assets!.Items.All(r=>r.InstanceId!=Guid.Empty));
        Check.Equal(success.Assets.Revision,success.Receipt!.Revision);Check.True(success.Receipt.Grants.Single().InstanceId!=Guid.Empty);
        int used=draws;var replay=await executor.ExecuteAsync(command,Context(success.Replay!),default);Check.Equal(used,draws);Check.Equal(1,store.Prepares);Check.True(replay.Prepared is null);Check.Equal(success.ResultSlot,((LocalWeiyangOddOutcome)replay.Outcome!).ResultSlot);
        var rollbackFixture=new Fixture();var failedStore=new Store(rollbackFixture){Rollback=true};var failed=new LocalWeiyangOddExecutor(failedStore,rollbackFixture.Planner,rollbackFixture,rollbackFixture,new FoundationExecutor(),_=>0);
        var failedContext=new CommandContext(failedStore.Account.OwnerGuid,new(true,0,null,new IModuleState[]{failedStore.Account,failedStore.Assets}.ToImmutableDictionary(s=>s.GetType())));
        var pending=await failed.ExecuteAsync(rollbackFixture.Command(),failedContext,default);var rolled=pending.Prepared!.Commit();Check.True(rolled is not null);Check.True(!((LocalWeiyangOddOutcome)rolled!.Outcome!).Apply);pending.Prepared.Dispose();Check.Equal(3,failedStore.Assets.Items.Length);
        failedStore.Rollback=false;failedStore.Forge=true;Check.True((await failed.ExecuteAsync(rollbackFixture.Command(),failedContext,default)).Prepared is null);
        failedStore.Forge=false;failedStore.Uncertain=true;
        var unknown=await failed.ExecuteAsync(rollbackFixture.Command(),failedContext,default);
        Check.Throws<IOException>(()=>unknown.Prepared!.Commit());unknown.Prepared!.Dispose();
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        await Check.ThrowsAsync<OperationCanceledException>(()=>failed.ExecuteAsync(rollbackFixture.Command(),failedContext,cancelled.Token).AsTask());
        var retired=await failed.ExecuteAsync(rollbackFixture.Command(),failedContext with {SessionId=Guid.NewGuid()},default);
        Check.True(((LocalWeiyangOddOutcome)retired.Outcome!).LeaseLost);

    }
}

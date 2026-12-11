using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class DungeonCommerceTests
{
    private sealed class PetArtifactCommerce : ILocalCommerceCatalog
    {
        public void RequireNpc(LocalCharacter character, uint npc)
        {
            if (npc != 100001747) throw new InvalidDataException("Wrong synthetic disassembler");
        }

        public IReadOnlyDictionary<uint, uint> PetArtifactDisassemblyRewards(LocalSpecialTemplate template)
            => template.TemplateId == 63501 && template.ResourceHash == Hash
                ? new Dictionary<uint, uint> { [10] = 2 }
                : throw new InvalidDataException("Missing synthetic pet equipment recipe");
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => throw new NotSupportedException();
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new NotSupportedException();
        public uint SalePrice(uint template) => throw new NotSupportedException();
    }

    private static async Task PetArtifactDisassembly()
    {
        var f = await Create(settle: false);
        f.Modules = f.Modules.Remove(typeof(LocalDungeonState))
            .SetItem(typeof(LocalChannelState), new LocalChannelState(LocalChannelKind.Town, true));
        f.Commerce = new(f.Store, new PetArtifactCommerce(), new Items(), new FoundationExecutor());

        var specialTemplate = new LocalSpecialTemplate(63501, LocalSpecialItemKind.PetArtifact, 27, 45, 1, ushort.MaxValue, Hash);
        var grant = new LocalSpecialAssetGrant(specialTemplate, new(1234567, 45),
            new byte[153].ToImmutableArray(), Artifact: new(Guid.Empty, 27));
        var petGrants = Enumerable.Repeat(grant, 22).ToImmutableArray();
        var previous = f.Account.Selected!;
        var character = previous with { Gameplay = LocalSpecialAssetsRules.PlanGrant(previous.Gameplay, petGrants) };
        var planned = LocalAssetMutations.PlanChange(f.Account, f.Assets, [], [], new(), nextCharacter: character);
        using (var write = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, character, planned, default))
        {
            write.Commit();
            f.Modules = f.Modules.SetItem(typeof(LocalAccountSnapshot), write.ProposedAccount)
                .SetItem(typeof(LocalAssetsSnapshot), write.ProposedAssets);
        }

        character = f.Account.Selected!;
        var special = character.Gameplay.SpecialAssets;
        var locked = special.Items.Single(row => row.Slot == 181);
        character = character with { Gameplay = character.Gameplay with
            { SpecialAssets = special with { Items = special.Items.Replace(locked, locked with { Attributes = locked.Attributes with { Locked = true } }) } } };
        planned = LocalAssetMutations.PlanChange(f.Account, f.Assets, [], [], new(), nextCharacter: character);
        using (var write = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, character, planned, default))
        {
            write.Commit();
            f.Modules = f.Modules.SetItem(typeof(LocalAccountSnapshot), write.ProposedAccount)
                .SetItem(typeof(LocalAssetsSnapshot), write.ProposedAssets);
        }

        var request = new LocalDisassembleCommand(91, 7, ushort.MaxValue, 100001747,
            Enumerable.Range(160, 21).Select(slot => (ushort)slot).ToImmutableArray()) { AllowClient110PetArtifacts = true };
        string saved = Facts(f.Database);
        var original = f.Account.Selected!.Gameplay.SpecialAssets.Items;
        async Task AssertRejected(LocalDisassembleCommand command)
        {
            var failed = await f.Commerce.ExecuteAsync(command, new(f.Account.OwnerGuid, new(true, 0, null, f.Modules)), default);
            using var prepared = failed.Prepared;
            Check.True(prepared is null);
            Check.True(failed.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.Rejected });
            Check.Equal(saved, Facts(f.Database));
            Check.True(original.SequenceEqual(f.Account.Selected!.Gameplay.SpecialAssets.Items));
        }

        await AssertRejected(request with { AllowClient110PetArtifacts = false });
        await AssertRejected(request with { Slots = [160, 160] });
        await AssertRejected(request with { Slots = [160, 183] });
        await AssertRejected(request with { Slots = [160, 216] });
        await AssertRejected(request with { Slots = [160, 181] });
        await AssertRejected(request with { Npc = 30 });
        await AssertRejected(request with { Tool = 5 });

        Sql(f.Database, "CREATE TRIGGER reject_pet_disassembly BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'pet disassembly rollback'); END;");
        try
        {
            var failed = await f.Commerce.ExecuteAsync(request, new(f.Account.OwnerGuid, new(true, 0, null, f.Modules)), default);
            Check.True(failed.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.PersistenceFailure });
            Check.Equal(saved, Facts(f.Database));
            Check.True(original.SequenceEqual(f.Account.Selected!.Gameplay.SpecialAssets.Items));
        }
        finally
        {
            Sql(f.Database, "DROP TRIGGER reject_pet_disassembly");
        }

        var result = (LocalCommerceOutcome)f.Apply(await f.Commerce.ExecuteAsync(request,
            new(f.Account.OwnerGuid, new(true, 0, null, f.Modules)), default)).Outcome!;
        Check.True(result.Result == LocalCommerceStatus.Disassembled, result.Reason ?? "");
        Check.Equal(original[^1].InstanceId, f.Account.Selected!.Gameplay.SpecialAssets.Items.Single().InstanceId);
        Check.Equal(42L, result.Grants.Sum(row => (long)row.Granted));

        var replay = (LocalCommerceOutcome)f.Apply(await f.Commerce.ExecuteAsync(request,
            new(f.Account.OwnerGuid, new(true, 0, null, f.Modules)), default)).Outcome!;
        Check.Equal(LocalCommerceStatus.Replayed, replay.Result);
        Check.Equal(42L, LocalItemRules.All(f.Assets).Where(row => row.Template.TemplateId == 10).Sum(row => (long)row.Count));
    }
    private static async Task DelilahDisassembly()
    {
        foreach(bool shared in new[]{false,true})
        {
            var f=await Create();
            var scene=Prepare(role:"`[simple shop]` 1000 `[disjoint item]` 0",client110:true);
            f.Commerce=new(f.Store,new Catalog(disassemblyScene:scene),new Items(),new FoundationExecutor());
            var run=shared?f.Run with {SharedPartyGeneration=Guid.NewGuid()}:f.Run;
            f.Modules=f.Modules.SetItem(typeof(LocalDungeonState),run)
                .SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town,true));
            var executor=new LocalPartyDungeonGuardExecutor(f.Commerce);
            var request=new LocalDisassembleCommand(91,0,ushort.MaxValue,1000,[9,10]);
            var before=f.Assets;var modules=f.Modules;string saved=Facts(f.Database);
            foreach(var invalid in new[]{run with {DungeonCleared=false},run with {Phase=LocalDungeonPhase.Loading},
                run with {InitializedRooms=[]},run with {DeadActors=[]},run with {Room=run.Room! with {MapId=999}},
                run with {Owner=Guid.NewGuid()}})
            {
                // A stale/unloaded Ready run may legitimately fall back to an
                // admitted town. These probes isolate dungeon permission by
                // withholding town admission rather than rejecting that contract.
                var invalidContext=f.Context(run:invalid);
                invalidContext=invalidContext with {Snapshot=invalidContext.Snapshot with
                    {Modules=invalidContext.Snapshot.Modules!.SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.Town,false))}};
                await Reject(request,invalidContext);
            }
            await Reject(request with {Npc=30},f.Context());
            await Reject(request with {Tool=1},f.Context());
            await Reject(request,f.Context(recovery:new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,run.RunId)));
            if(shared)
            {
                var stale=f.Modules.SetItem(typeof(LocalChannelState),new LocalChannelState(LocalChannelKind.SpecialLobby,false));
                await Reject(request,new(f.Account.OwnerGuid,new(true,0,null,stale)));
            }
            // A valid shop is insufficient when the NPC lacks its disassembly role.
            f.Commerce=new(f.Store,new Catalog(disassemblyScene:Prepare(client110:true)),new Items(),new FoundationExecutor());
            var noRole=await f.Commerce.ExecuteAsync(request,f.Context(),default);
            Check.Equal(LocalCommerceStatus.Rejected,((LocalCommerceOutcome)noRole.Outcome!).Result);
            Check.Equal(saved,Facts(f.Database));
            f.Commerce=new(f.Store,new Catalog(disassemblyScene:scene),new Items(),new FoundationExecutor());
            executor=new(f.Commerce);
            Sql(f.Database,"CREATE TRIGGER reject_delilah_disassembly BEFORE DELETE ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'delilah disassembly rollback'); END;");
            try
            {
                var failure=await executor.ExecuteAsync(request,f.Context(),default);
                Check.Equal(LocalCommerceStatus.PersistenceFailure,((LocalCommerceOutcome)failure.Outcome!).Result);
                Check.Equal(saved,Facts(f.Database));Check.True(ReferenceEquals(modules,f.Modules));
            }
            finally {Sql(f.Database,"DROP TRIGGER reject_delilah_disassembly");}
            var success=(LocalCommerceOutcome)f.Apply(await executor.ExecuteAsync(request,f.Context(),default)).Outcome!;
            Check.Equal(LocalCommerceStatus.Disassembled,success.Result);
            Check.True(LocalItemRules.All(f.Assets).All(row=>row.Template.TemplateId!=20));
            Check.Equal(4U,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==10).Count);
            Check.Equal(before.Gold,f.Assets.Gold);Check.Equal(before.Cera,f.Assets.Cera);
            Check.True(ReferenceEquals(run,f.Run),"Disassembly replaced the dungeon run snapshot; shared="+shared);
            Check.True(ReferenceEquals(modules[typeof(LocalDungeonSettlementState)],f.Settlement),"Disassembly replaced the settlement snapshot; shared="+shared);
            saved=Facts(f.Database);
            var replay=(LocalCommerceOutcome)f.Apply(await executor.ExecuteAsync(request,f.Context(),default)).Outcome!;
            Check.Equal(LocalCommerceStatus.Replayed,replay.Result);Check.Equal(saved,Facts(f.Database));
            await Reject(request,f.Context(run:run with {DungeonCleared=false}));
            var cold=new SqliteStateStore(f.Database);await cold.InitializeLocalEntryAsync(default);
            var readback=await cold.ReadAssetsAsync(f.Account,default);
            Check.True(LocalItemRules.SameAssets(f.Assets,readback),"Delilah committed assets differ after cold read; shared="+shared);

            async Task Reject(LocalDisassembleCommand command,CommandContext context)
            {
                var effect=await executor.ExecuteAsync(command,context,default);
                using var prepared=effect.Prepared;
                Check.True(prepared is null,"Expected no prepared write for a rejected dungeon scope; got "+prepared?.Success.Outcome?.Status);
                Check.True(effect.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected},
                    "Expected commerce rejection; got "+(effect.Outcome?.Status??"no immediate outcome"));
                Check.Equal(saved,Facts(f.Database));
            }
        }
    }
}

using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalPartyDungeonPersonalActionsTests
{
    // Called from real ordinary, guild, Exile and Purgatory admission fixtures.
    public static async Task Verify(GameSession session)
    {
        var snapshot=session.Snapshot;var run=snapshot.Get<LocalDungeonState>()!;
        Check.True(run.SharedPartyGeneration!=Guid.Empty&&run.Phase==LocalDungeonPhase.Ready);
        var probe=new Probe();var guard=new LocalPartyDungeonGuardExecutor(probe);
        SessionCommand[] commands=[new LocalSkillMaterialConsumeCommand(1,0,0,1,[new(2,367,3037,1)]),
            new LocalEquipmentMaterialConsumeCommand(2,0,0,0,[new(3,367,3037,1)]),
            new LocalPotionUseCommand(3,65,0,0,100),new LocalSpecialAssetsReadCommand(),new LocalEquipmentDurabilityCommand(4,12),
            new LocalAssetsMoveCommand(new(5,0,9,20,1,0,10,0,0,uint.MaxValue,0,0)),
            new LocalInventoryDiscardCommand(6,0,0,0,[new(1,9,20,1)])];
        byte[] body = new byte[20];
        body[0] = 1;
        var pickup = new LocalDungeonPickupCommand(1, [..body]);
        var batch = new LocalDungeonPickupBatchCommand([pickup]);
        if (run.ExileEntry is not null || run.BlackPurgatoryEntry is not null)
        {
            commands = [..commands, pickup, batch];
            var loading = snapshot with { Modules = snapshot.Modules!.SetItem(typeof(LocalDungeonState),
                run with { Phase = LocalDungeonPhase.Loading }) };
            var lobby = snapshot.Get<LocalChannelState>()!;
            var swapped = snapshot with { Modules = snapshot.Modules!.SetItem(typeof(LocalChannelState),
                lobby with { SpecialChannelId = (ushort)(lobby.SpecialChannelId == 72 ? 73 : 72) }) };
            var staleRun = snapshot with { Modules = snapshot.Modules!.SetItem(typeof(LocalDungeonState),
                run with { RunId = Guid.NewGuid() }) };
            foreach (var invalid in new[] { loading, swapped, staleRun })
            {
                Check.Equal("Rejected", (await guard.ExecuteAsync(pickup, new(session.Id, invalid), default)).Outcome!.Status);
                Check.Equal("Rejected", (await guard.ExecuteAsync(batch, new(session.Id, invalid), default)).Outcome!.Status);
            }
        }
        else
        {
            // Ordinary and guild party loot must still go through their shared coordinator.
            Check.Equal("Rejected", (await guard.ExecuteAsync(pickup, new(session.Id, snapshot), default)).Outcome!.Status);
            Check.Equal("Rejected", (await guard.ExecuteAsync(batch, new(session.Id, snapshot), default)).Outcome!.Status);
        }
        foreach(var command in commands)
            Check.Equal("PersonalOwnerReached",(await guard.ExecuteAsync(command,new(session.Id,snapshot),default)).Name);
        Check.Equal(commands.Length,probe.Calls);
        var channel=snapshot.Get<LocalChannelState>()!;
        var stale=snapshot with {Modules=snapshot.Modules!.SetItem(typeof(LocalDungeonState),run with {Owner=Guid.NewGuid()})};
        var wrongChannel=snapshot with {Modules=snapshot.Modules!.SetItem(typeof(LocalChannelState),
            channel with {Kind=channel.Kind==LocalChannelKind.Town?LocalChannelKind.SpecialLobby:LocalChannelKind.Town})};
        foreach(var invalid in new[]{stale,wrongChannel})
            foreach(var command in commands)
            {
                var effect=await guard.ExecuteAsync(command,new(session.Id,invalid),default);
                Check.Equal("Rejected",effect.Outcome!.Status);Check.True(effect.Prepared is null&&effect.Outcome.StateChanges.IsEmpty);
            }
        Check.Equal(commands.Length,probe.Calls);
        LocalDungeonState? missingProof=run.GuildParty is not null?run with {GuildParty=null}
            :run.ExileEntry is not null?run with {ExileEntry=null}:run.BlackPurgatoryEntry is not null?run with {BlackPurgatoryEntry=null}:null;
        if(missingProof is not null)
            foreach(var command in commands)
            {
                var invalid=snapshot with {Modules=snapshot.Modules!.SetItem(typeof(LocalDungeonState),missingProof)};
                Check.Equal("Rejected",(await guard.ExecuteAsync(command,new(session.Id,invalid),default)).Outcome!.Status);
            }
        Check.Equal(commands.Length,probe.Calls);
        foreach(var command in new SessionCommand[]{new LocalDungeonMoveCommand(1,0),new LocalDungeonDeathCommand(402,1,[]),new LocalDungeonFreeCardCommand()})
            Check.Equal("Rejected",(await guard.ExecuteAsync(command,new(session.Id,snapshot),default)).Outcome!.Status);
        Check.Equal(commands.Length,probe.Calls);Check.True(ReferenceEquals(run,session.Snapshot.Get<LocalDungeonState>()));
    }
    public static async Task PersonalMaterialPickup(GameSession player, LocalPartyDungeonCoordinatorTests.MemoryStore store)
    {
        // Use the admitted member's snapshot, with a frozen personal drop and its matching death receipt.
        var snapshot = player.Snapshot;
        var account = snapshot.Get<LocalAccountSnapshot>()!;
        var assets = store.Accounts[account.Account].Assets;
        var run = snapshot.Get<LocalDungeonState>()!;
        var room = run.Room!;
        ushort actor = LocalDungeonNavigation.ActorBase(run);
        var material = new LocalItemTemplate(121, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, new('A', 64));
        ImmutableArray<LocalDungeonDropReward> rewards = [new(0, material)];
        var proof = LocalAwakeningMaterialDropRules.CreateProof("", new('D', 64), 0, rewards);
        var drops = LocalDungeonDropRules.Freeze(run, room, actor, run.CharacterId, rewards, DateTimeOffset.UtcNow);
        var drop = drops.Single();
        run = run with { DeadActors = run.DeadActors.Add(actor), GroundDrops = run.GroundDrops.Add(drop.ObjectKey, drop) };
        byte[] death = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(death, actor);
        BinaryPrimitives.WriteUInt16LittleEndian(death.AsSpan(4), run.CharacterId);
        var command = new LocalDungeonDeathCommand(actor, run.CharacterId, [..death]);
        string input = LocalDungeonCombatRules.Input(account, run, room, actor, room.Monsters[0], command, new('E', 64), 0);
        string result = System.Text.Json.JsonSerializer.Serialize(new LocalDungeonDeathReceiptResult(actor, 0, false, false,
            LocalDungeonCombatRules.RoomMaps(room), 0, [0,0,0,0])
            { Drops = drops, MaterialPolicy = proof, DropRuleHash = LocalAwakeningMaterialDropRules.CombineHash("", proof.MaterialHash) });
        var receipt = new LocalRewardReceipt(drop.DeathKey, input, result, assets.Revision);
        assets = assets with { Receipts = assets.Receipts.Add(receipt.Key, receipt) };
        snapshot = snapshot with { Modules = snapshot.Modules!.SetItem(typeof(LocalDungeonState), run)
            .SetItem(typeof(LocalAssetsSnapshot), assets) };
        byte[] body = new byte[20];
        var wire = Client110DungeonModule.WireDrop110(drop);
        Check.True(wire.ObjectKey is > 0 and < ushort.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(body, wire.ObjectKey);
        var request = Client110DungeonPackets.ReadGroundPickup(body);
        Check.True(!Client110DungeonModule.IsStaleClient110SceneSlot(run, request));
        var pickup = Client110DungeonModule.ResolvePickupCommand110(run, request);
        Check.Equal(drop.ObjectKey, pickup.ObjectKey);
        var capture = new LocalPartyDungeonPlanningStore(store);
        var guard = new LocalPartyDungeonGuardExecutor(new LocalDungeonPickupExecutor(capture, new FoundationExecutor()));
        var effect = await guard.ExecuteAsync(new LocalDungeonPickupBatchCommand([pickup, pickup]), new(player.Id, snapshot), default);
        using var prepared = effect.Prepared;
        var batch = (LocalDungeonPickupBatchOutcome)(prepared?.Success ?? effect).Outcome!;
        Check.True(batch.Items[0].Result == LocalDungeonPickupStatus.Accepted, batch.Items[0].Reason ?? "Personal pickup failed");
        Check.Equal(LocalDungeonPickupStatus.Replay, batch.Items[1].Result);
        Check.Equal(1u, capture.Plan!.Assets.Items.Single(row => row.Template.TemplateId == material.TemplateId).Count);
        Check.True(!batch.Run.GroundDrops.ContainsKey(drop.ObjectKey));
        Check.True(Client110DungeonModule.IsStaleClient110SceneSlot(batch.Run, request));
    }
    private sealed class Probe:ICommandExecutor
    {
        public int Calls {get;private set;}
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {Calls++;return ValueTask.FromResult(new CommandEffect("PersonalOwnerReached"));}
    }
}

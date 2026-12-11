using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class Client110FarmingSideQuestTests
{
    private static async Task ActualLosChestCumulativeQuest(string pvf, string profile)
    {
        using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var quests = new LocalQuestCatalog(provider); quests.Prepare([8723]);
        var quest = quests.Get(8723)!;
        Check.Equal(LocalQuestKind.HuntMonster, quest.Kind);
        Check.True(quest.Data.SequenceEqual([100000177, -1, 107002223, 5, 100000176, -1, 109010704, 5]));
        Check.True(quest.Required.Single().SequenceEqual([(ushort)12184]));
        var dungeons = provider.ReadIndex("dungeon", 8 << 20).Entries;
        var maps = provider.ReadIndex("map", 8 << 20).Entries;
        var monsters = provider.ReadIndex("monster", 8 << 20).Entries;
        foreach (byte difficulty in new byte[] {1, 2})
        {
            await using var fixture = await QuestCinematicTests.Fixture.CreateMySql(catalog: quests);
            var character = fixture.Account.Selected!;
            await fixture.Save(character with {Level = 100, Gameplay = character.Gameplay with {Quests = LocalQuestState.Empty with
                {Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(8723, LocalQuestsRules.InitialActive(quest)),
                    Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(12143, 1).Add(12184, 1)}}});
            var run = LocalDungeonState.Empty;
            var settlement = LocalDungeonSettlementState.Empty;
            CommandContext Context() => new(fixture.Account.OwnerGuid, new(true, 0, null, ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), fixture.Account).Add(typeof(LocalAssetsSnapshot), fixture.Assets)
                .Add(typeof(LocalDungeonState), run).Add(typeof(LocalDungeonSettlementState), settlement)));
            IModuleOutcome Publish(CommandEffect effect)
            {
                using var prepared = effect.Prepared;
                var publication = prepared?.Success ?? effect;
                Check.True(prepared?.Commit() is null);
                foreach (var state in publication.Outcome!.StateChanges)
                    switch (state)
                    {
                        case LocalAccountSnapshot account: fixture.Account = account; break;
                        case LocalAssetsSnapshot assets: fixture.Assets = assets; break;
                        case LocalDungeonState changed: run = changed; break;
                        case LocalDungeonSettlementState changed: settlement = changed; break;
                    }
                return publication.Outcome;
            }
            var combat = new LocalDungeonCombatExecutor(fixture.AssetsStore, quests, new LocalGameplayRulesTests.ProgressionCatalog(),
                new Experience(), new FoundationExecutor(), true);
            var resultExecutor = new LocalDungeonSettlementExecutor(fixture.EntryStore, fixture.AssetsStore, new FoundationExecutor());
            async Task Kill(LocalDungeonRoom room, ushort actor)
            {
                run = run with {Room = room, InitializedRooms = run.InitializedRooms.Add((room.X, room.Y))};
                // Independently synthesized observed shape: C39 has one positive
                // 0211 player row. The real reports belong to private receipts.
                byte[] body = new byte[88]; BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), fixture.Account.Selected!.Id);
                body[30] = 1; BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(31), 0x111);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(33), fixture.Account.Selected.Id);
                BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(35), 1000);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(43), 1);
                var command = new LocalDungeonDeathCommand(actor, fixture.Account.Selected.Id, body.ToImmutableArray());
                var death = (LocalDungeonCombatOutcome)Publish(await combat.ExecuteAsync(command, Context(), default));
                Check.True(death.Result == LocalDungeonCombatStatus.Accepted, death.Reason ?? "Cumulative quest death was rejected");
                var active = fixture.Account.Selected!.Gameplay.Quests.Active[8723];
                long revision = fixture.Assets.Revision;
                var replay = (LocalDungeonCombatOutcome)Publish(await combat.ExecuteAsync(command, Context(), default));
                Check.Equal(LocalDungeonCombatStatus.Replay, replay.Result);
                Check.Equal(revision, fixture.Assets.Revision);
                Check.Equal(active, fixture.Account.Selected!.Gameplay.Quests.Active[8723]);
            }
            foreach (uint dungeon in new uint[] {100000176, 100000177})
            {
                var definition = LocalDungeonCatalog.ParseDefinition(dungeon, provider.ReadText(dungeons[dungeon], 8 << 20),
                    map => provider.ReadDungeonMapText(maps[map], 8 << 20), code => monsters.ContainsKey(code), 0, true)!
                    .SelectDifficulty(difficulty)!;
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    run = new(fixture.Account.OwnerGuid, fixture.Account.Epoch, fixture.Account.Selected!.Id,
                        LocalDungeonPhase.Ready, 184, [dungeon], definition)
                        {RunId = Guid.NewGuid(), Room = definition.Start, RewardLevel = 100};
                    settlement = LocalDungeonSettlementState.Empty;
                    var boss = definition.Rooms.Single(room => room.X == definition.BossX && room.Y == definition.BossY);
                    if (dungeon == 100000177)
                    {
                        foreach (uint code in new uint[] {107002218, 107002220})
                        {
                            var named = definition.Rooms.Single(room => room.Monsters.Any(monster => monster.Code == code));
                            int index = Enumerable.Range(0, named.Monsters.Length).Single(i => named.Monsters[i].Code == code);
                            await Kill(named, checked((ushort)(LocalDungeonNavigation.ActorBase(run with {Room = named}) + index)));
                        }
                        boss = LocalDungeonNavigation.PrepareMemoryLandBossRoom(run, boss);
                    }
                    uint expectedCode = dungeon == 100000176 ? 109010704u : 107002223u;
                    int bossIndex = Enumerable.Range(0, boss.Monsters.Length).Single(i => boss.Monsters[i].Code == expectedCode);
                    ushort bossActor = checked((ushort)(LocalDungeonNavigation.ActorBase(run with {Room = boss}) + bossIndex));
                    Check.True(LocalQuestsRules.HasPendingMonsterKillInRoom(fixture.Account.Selected!, quests, run, boss));
                    await Kill(boss, bossActor);
                    Check.True(run.DungeonCleared && run.ClearedRooms.Contains((boss.X, boss.Y)),
                        $"Q8723 D{dungeon}/difficulty{difficulty} kill{attempt + 1} must settle independently of remaining kills");
                    var expected = dungeon == 100000176 ? new uint[] {5, (uint)(4 - attempt)} : new uint[] {(uint)(4 - attempt), 0};
                    Check.True(fixture.Account.Selected!.Gameplay.Quests.Active[8723].Remaining.SequenceEqual(expected));
                    string deathKey = LocalDungeonCombatRules.DeathKey(run, boss, bossActor);
                    var savedDeath = JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(fixture.Assets.Receipts[deathKey].Result)!;
                    Check.True(savedDeath.RoomCleared && savedDeath.DungeonCleared);
                    var confirmation = new byte[39]; BinaryPrimitives.WriteUInt16LittleEndian(confirmation, fixture.Account.Selected.Id);
                    BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2), bossActor);
                    var entered = (LocalDungeonSettlementOutcome)Publish(await resultExecutor.ExecuteAsync(new LocalDungeonBossConfirmationCommand(
                        bossActor, fixture.Account.Selected.Id, confirmation.ToImmutableArray()), Context(), default));
                    Check.True(entered.Result == LocalDungeonSettlementStatus.Entered, entered.Reason ?? "Q8723 settlement was rejected");
                    var completed = (LocalDungeonSettlementOutcome)Publish(await resultExecutor.ExecuteAsync(LocalDungeonSettlementTests.Play(), Context(), default));
                    Check.True(completed.Result == LocalDungeonSettlementStatus.Completed, completed.Reason ?? "Q8723 result was rejected");
                    var cold = await fixture.ColdMySqlStoreAsync();
                    fixture.Account = await cold.ReadLocalEntryAsync(fixture.Account.OwnerGuid, fixture.Account.Epoch, default);
                    fixture.Assets = await cold.ReadAssetsAsync(fixture.Account, default);
                    Check.True(fixture.Account.Selected!.Gameplay.Quests.Active[8723].Remaining.SequenceEqual(expected));
                    Check.True(fixture.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(run)));
                }
            }
        }
    }
}

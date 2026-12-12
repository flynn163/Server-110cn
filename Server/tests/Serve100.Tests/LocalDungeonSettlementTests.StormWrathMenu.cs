using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private sealed class StormMenuClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    }

    private static async Task StormWrathMenuAfterLayout()
    {
        var clock = new StormMenuClock();
        var scenarios = new (uint Dungeon, uint Materials, ushort Fatigue, byte? Notice)[]
        {
            (100003295, 30, 20, 9), (100003296, 30, 20, 9), (100003297, 30, 20, 9),
            (100003295, 29, 20, 5), (100003295, 30, 0, 1), (3, 30, 20, null)
        };
        foreach (var scenario in scenarios)
        {
            await using var session = new GameSession(8, new FoundationExecutor());
            await using var f = await Seed("storm-menu", owner: session.Id, dungeonId: scenario.Dungeon);
            f.Run = f.Run with { Definition = f.Run.Definition! with
            {
                MaterialEntryCost = new LocalMaterialEntryCost(10327283, 30, "金绿柱石", "风暴逆鳞（普通）", [10348513])
            } };
            var material = new LocalItemTemplate(10327283, LocalItemKind.Stackable, 121, 176,
                ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, new string('B', 64));
            await SaveAssets(f, LocalAssetMutations.PlanChange(f.Account, f.Assets, [],
                [new(material, scenario.Materials, new(0, 0))], new()));
            await Kill(f, 402);
            await Kill(f, 403);
            await Execute(f, Boss(), timeProvider: clock);
            await Execute(f, Play(), rewards: new CardRewards(), timeProvider: clock);
            var character = f.Account.Selected!;
            character = character with { Gameplay = character.Gameplay with { Progression = character.Gameplay.Progression with
                { Fatigue = scenario.Fatigue, FatigueDay = LocalProgressionRules.DayKey(clock.GetUtcNow()) } } };
            using (var write = await f.Store.PrepareGameplayChangeAsync(f.Account, f.Assets, character, f.Assets, default))
            { write.Commit(); f.Account = write.ProposedAccount; f.Assets = write.ProposedAssets; }

            await Execute(f, new LocalDungeonCardScrollCommand(), timeProvider: clock);
            string receipts = JsonSerializer.Serialize(f.Assets.Receipts);
            long revision = f.Assets.Revision;
            Guid runId = f.Run.RunId;
            var sent = new List<WirePacket>();
            var context = new RouteContext(session, (frame, _) =>
            {
                sent.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };

            for (ushort sequence = 1; sequence <= 2; sequence++)
            {
                var command = new LocalDungeonCardLayoutCommand { Client110Bridge = true };
                var layout = await Execute(f, command, timeProvider: clock);
                Check.Equal(LocalDungeonSettlementStatus.Layout, layout.Result);
                sent.Clear();
                await Client110DungeonModule.ProjectSettlementAsync(Packet(70, [], sequence), command,
                    layout, context, null, default);
                Check.True(sent.Count == 2,
                    $"Dungeon {scenario.Dungeon} C70 must refresh menu after ACK70 without relying on C1426");
                Check.Equal((byte)1, sent[0].Class);
                Check.Equal((ushort)70, sent[0].Opcode);
                Check.Equal(17, sent[0].Body.Length);
                // The 110 bridge also refreshes eligibility for the ordinary control dungeon.
                Check.Equal((byte)0, sent[1].Class);
                Check.Equal((ushort)261, sent[1].Opcode);
                Check.Bytes([scenario.Notice ?? (byte)9], sent[1].Body);
                Check.Equal(revision, f.Assets.Revision);
                Check.Equal(receipts, JsonSerializer.Serialize(f.Assets.Receipts));
                Check.True(f.Settlement!.LayoutSent && f.Settlement.ExitOption is null);
                Check.Equal(runId, f.Run.RunId);
            }
            if (!scenario.Notice.HasValue)
            {
                var legacy = await Execute(f, new LocalDungeonCardLayoutCommand(), timeProvider: clock);
                Check.Equal(LocalDungeonSettlementStatus.Layout, legacy.Result);
                Check.True(legacy.Rechallenge is null);
            }
            for (byte option = 0; option <= 3; option++)
            {
                var command = new LocalDungeonSettlementExitCommand(2, option, ImmutableArray.Create<byte>(2, option, 1));
                var preview = await Execute(f, command, timeProvider: clock);
                Check.Equal(LocalDungeonSettlementStatus.ChoicePreview, preview.Result);
                sent.Clear();
                await Client110DungeonModule.ProjectSettlementAsync(Packet(72, [2, option, 1], 3), command,
                    preview, context, null, default);
                Check.Equal(1, sent.Count);
                Check.Bytes([1, 2, option], sent[0].Body);
                Check.True(f.Settlement!.ExitOption is null);
                Check.Equal(runId, f.Run.RunId);
                Check.Equal(revision, f.Assets.Revision);
                Check.Equal(receipts, JsonSerializer.Serialize(f.Assets.Receipts));
            }
            var exit = await Execute(f, new LocalDungeonSettlementExitCommand(1, 2, [1, 2, 1]), timeProvider: clock);
            Check.Equal(LocalDungeonSettlementStatus.Exited, exit.Result);
            Check.Equal(LocalDungeonPhase.Idle, f.Run.Phase);
            Check.Equal(scenario.Materials, LocalItemRules.All(f.Assets).Single(row => row.Template.TemplateId == 10327283).Count);
        }

        static WirePacket Packet(ushort opcode, byte[] body, ushort sequence)
            => PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, sequence, body),
                TransportKind.Game, PacketDirection.ClientToServer);
    }
}

using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110FateTownTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Fate N108 adds the prepared event once without hiding other activities", Visibility);
        yield return ("110CN Fate introductions preserve account gold and require an open event, 100+ and the proper NPC town", Introductions);
        yield return ("110CN Fate C36 validates both NPC routes, keeps failures connected and replays without a second save", Travel);
    }

    private sealed class Catalog : ILocalFateCatalog
    {
        public LocalFateDefinition? Definition { get; set; }
    }

    private sealed class Quests(Catalog catalog, params LocalQuestDefinition[] rows) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => rows.SingleOrDefault(q => q.Id == id);
        public ImmutableArray<LocalQuestDefinition> All => [.. rows];
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
        public bool Client110FateReady => catalog.Definition is { EventId: 4171, ArchivedEventReactivated: true };
    }

    private static Task Visibility()
    {
        var catalog = new Catalog();
        ushort[] other = [776, 640, 621, 642];
        ushort[] all = [.. other, 4171];
        Check.True(Client110FateTown.OpenEventIds(other, catalog).SequenceEqual(other));
        Check.True(Client110FateTown.OpenEventIds(all, null).SequenceEqual(other));
        var definition = FateRulesTests.Definition();
        catalog.Definition = definition with { ArchivedEventReactivated = false };
        Check.True(Client110FateTown.OpenEventIds(other, catalog).SequenceEqual(other));
        catalog.Definition = definition;
        Check.True(Client110FateTown.OpenEventIds(other, catalog).SequenceEqual(all));
        Check.True(Client110FateTown.OpenEventIds(all, catalog).SequenceEqual(all));
        var body = Client110FestivalItemsPackets.EventVisibility108(Client110FateTown.OpenEventIds(other, catalog));
        Check.Equal((ushort)all.Length, BinaryPrimitives.ReadUInt16LittleEndian(body));
        for (int i = 0; i < all.Length; i++)
            Check.Equal(all[i], BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2 + 15 * i)));
        return Task.CompletedTask;
    }

    private static LocalCharacter Actor(byte level, params ushort[] cleared)
    {
        var actor = TownRouteCatalogTests.Character(level, cleared) with { Town = 38, Area = 1, X = 450, Y = 234 };
        return actor with { Gameplay = actor.Gameplay with
        {
            Initialized = true,
            Tutorial = new(777, new('A', 64), LocalTownRules.Point(actor), true)
        }};
    }

    private static Task Introductions()
    {
        var catalog = new Catalog();
        var first = LocalQuestCatalog.Parse(8884, FateIntroductionTests.Source(8884), true, true);
        var second = LocalQuestCatalog.Parse(8885, FateIntroductionTests.Source(8885), true, true);
        var quests = new Quests(catalog, first, second);
        var assets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, 1, 0, []);
        var actor = Actor(110);
        foreach (var q in quests.All)
        {
            Check.True(q is { AccountShared: true, FateIntroduction: true, HiddenFromNpc: false, GoldAward: 100 });
            Check.Equal(0u, new LocalQuestCatalog(null!).ExperienceReward(q, 110));
        }
        Check.True(Client110QuestsCommerceModule.BuildAvailableQuestIds(actor, quests).Length == 0);
        catalog.Definition = FateRulesTests.Definition();
        Check.True(Client110QuestsCommerceModule.BuildAvailableQuestIds(Actor(99), quests).Length == 0);
        foreach (byte level in new byte[] { 100, 110 })
            Check.True(Client110QuestsCommerceModule.BuildAvailableQuestIds(Actor(level), quests) is [8884]);
        Check.True(LocalQuestsRules.AcceptanceIssue(actor, second, new Quests(catalog, second)) is not null);
        var a = LocalQuestsRules.Accept(actor, assets, first, quests);
        Check.Throws<InvalidDataException>(() => LocalQuestsRules.Trigger(a with { Area = 0 }, assets, first, 0, 0, quests));
        a = LocalQuestsRules.Trigger(a, assets, first, 0, 0, quests);
        Check.Equal(0u, LocalQuestsRules.Remaining(a, assets, first, quests));
        var shared = LocalAccountQuestRules.ApplyToCharacter(actor, ImmutableSortedSet.Create<ushort>(8884));
        Check.True(Client110QuestsCommerceModule.BuildAvailableQuestIds(shared, quests) is [8885]);
        var b = LocalQuestsRules.Accept(shared, assets, second, quests);
        Check.Throws<InvalidDataException>(() => LocalQuestsRules.Trigger(b, assets, second, 0, 0, quests));
        b = b with { Town = 135, Area = 0 };
        Check.Throws<InvalidDataException>(() => LocalQuestsRules.Trigger(b, assets, second, 0, 0, quests, LocalDungeonState.Empty));
        b = LocalQuestsRules.Trigger(b, assets, second, 0x20, 0, quests);
        Check.Equal(0u, LocalQuestsRules.Remaining(b, assets, second, quests));
        var malformed = LocalQuestCatalog.Parse(8884, FateIntroductionTests.Source(8884).Replace("100 10000", "99 10000"), true, true);
        Check.True(malformed.HasUnsupportedEligibility && !malformed.FateIntroduction);
        return Task.CompletedTask;
    }

    private static byte[] Move(uint town, uint area, ushort x, ushort y, uint from, ushort previousArea,
        uint npc, byte dir = 5, byte extra = 0, byte kind = 0)
        => new PacketWriter().U32(town).U32(area).U16(x).U16(y).U8(dir)
            .U32(from).U16(previousArea).U32(npc).U8(extra).U8(kind).Bytes();

    private static async Task Travel()
    {
        const uint npc = 400001286;
        var definition = FateRulesTests.Definition();
        var catalog = new Catalog { Definition = definition };
        var routes = new Client110NightmareTownRoutes(new LocalFateTownRoutes(TownEpisodeTests.Catalog(), catalog), true);
        var camp = definition.Town.Camp;
        var home = definition.Town.Seria;
        Check.False(routes.AllowsNpcTransition(home, camp, Actor(99, 8884), npc));
        Check.False(routes.AllowsNpcTransition(home, camp, Actor(110), npc));
        Check.True(routes.AllowsNpcTransition(home, camp, Actor(100, 8884), npc));
        var ordinary = Move(181, 0, 451, 210, 38, 1, Client110NightmareTownRoutes.LibraryNpcId);
        Check.False(Client110FateTown.IsCampTravel(Client110EntryPackets.ReadTownChangeRequest(ordinary)));

        var store = new FateLoginTests.Store(Actor(110, 8884));
        await using var session = new GameSession(8, new LocalEntryExecutor(store, new LocalEntryTests.SyntheticTemplates(), routes));
        var frames = new List<WirePacket>();
        var context = new RouteContext(session, (frame, _) =>
        {
            frames.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true, Client110Fate = catalog, NativeChannelInformation = true, NativeChannelInformationPreSent = true
        };
        using var module = new LocalEntryModule(store, [], () => 10019);
        var handlers = module.Routes(client110Bridge: true).Where(row => row.Key.Transport == TransportKind.Game)
            .ToDictionary(row => row.Key.Opcode, row => row.Value);
        await module.OpenedAsync(TransportKind.Game, context, default);
        await handlers[1].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1, 1, false, [1], []), context, default);
        Check.True(frames[0] is { Class: 0, Opcode: 108 } && frames[1] is { Class: 1, Opcode: 1 });
        int count = BinaryPrimitives.ReadUInt16LittleEndian(frames[0].Body);
        Check.Equal((ushort)4171, BinaryPrimitives.ReadUInt16LittleEndian(frames[0].Body.AsSpan(2 + (count - 1) * 15)));
        await session.SubmitAsync(new LocalListCommand());
        await session.SubmitAsync(new LocalSelectCommand(0));
        await session.SubmitAsync(new LocalTownSyncCommand());
        Check.Equal(LocalEntryPhase.TownReady, store.Current.Phase);

        ushort sequence = 1;
        var entering = Move(135, 0, 454, 207, 38, 1, npc);
        var returning = Move(uint.MaxValue, uint.MaxValue, 0, 0, 135, 0, 0);
        catalog.Definition = null;
        await CheckMove(entering, null);
        catalog.Definition = definition;
        foreach (var invalid in new[]
        {
            Move(135, 0, 454, 207, 38, 1, 400001285), Move(135, 0, 455, 207, 38, 1, npc),
            Move(135, 0, 454, 207, 38, 0, npc), Move(135, 0, 454, 207, 38, 1, npc, extra: 1),
            Move(135, 0, 454, 207, 38, 1, npc, kind: 5), returning
        }) await CheckMove(invalid, null);
        await CheckMove(entering, camp);
        await CheckMove(entering, camp, replay: true);
        await CheckMove(Move(uint.MaxValue, uint.MaxValue, 1, 0, 135, 0, 0), null);
        await CheckMove(Move(38, 1, 492, 258, 135, 0, npc), null);
        await CheckMove(Move(38, 1, 492, 258, 135, 0, 0, dir: 2), null);
        await CheckMove(returning, home);
        await CheckMove(returning, home, replay: true);
        await CheckMove(entering, camp);
        await CheckMove(Move(38, 1, 492, 258, 135, 0, 0), new(38, 1, 492, 258, 5));
        Check.True(session.Snapshot.Active);

        async Task CheckMove(byte[] body, LocalTownPoint? target, bool replay = false)
        {
            frames.Clear();
            var before = store.Current;
            await handlers[36].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 36,
                ++sequence, false, body, []), context, default);
            if (target is null)
            {
                Check.True(ReferenceEquals(before, store.Current));
                Check.True(frames.Single() is { Class: 1, Opcode: 36, Body.Length: 11 } rejection && rejection.Body[0] == 0);
                return;
            }
            var selected = store.Current.Selected!;
            Check.Equal(before.Selected!.Revision + (replay ? 0 : 1), selected.Revision);
            Check.Equal(target, LocalTownRules.Point(selected));
            Check.True(frames is [{ Class: 0, Opcode: 23, Body.Length: 16 }, { Class: 0, Opcode: 24, Body.Length: 19 }]);
            Check.Equal((uint)target.Town, BinaryPrimitives.ReadUInt32LittleEndian(frames[0].Body.AsSpan(2)));
            Check.Equal((uint)target.Area, BinaryPrimitives.ReadUInt32LittleEndian(frames[1].Body.AsSpan(4)));
        }
    }
}

using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class TownTransitionTests
{
    internal static IEnumerable<(string, Func<Task>)> CatalogCases()
    {
        yield return ("Town regional Seria doors actual PVF TCP street disconnect reselection room reconnect and canonical return", RegionalDoorRoundTrips);
        yield return ("Town catalog real TCP Sky Castle high-town roads and nonzero room source survive repeat and reconnect", CatalogRoadsAndRoom);
        yield return ("Town catalog real TCP missing quest and ordinary gate refusals preserve connection and durable position", CatalogRefusals);
        yield return ("Town catalog real TCP Wuling menu return and reconnect preserve the prior high-town complete origin", CatalogWulingReturn);
        yield return ("Town catalog Moonlight warp real TCP rejection success repeat and reconnect preserve durable position", CatalogMoonlightWarp);
        yield return ("Town catalog airship captain room return real TCP replay reconnect and1418 preserve the complete origin", AirshipRoomRoundTrip);
        yield return ("110CN captain imported room production C36 and1418 preserve origin across rejection rollback replay and cold read", Client110AirshipImportedRoom);
        yield return ("Town airship reserved destination refuses in place and keeps the TCP session alive", AirshipReservedDestination);
        yield return ("Town transport real TCP dock and board reject forged points persist replay and reconnect", TransportMenuRoundTrip);
        yield return ("Town regional login real TCP normal exit cold reconnect and1418 use four regional exit anchors instead of logout coordinates",RegionalLoginRoundTrip);
        yield return ("Town login centers a saved room position and normalizes legacy return while centered selection preserves revision",LegacyRoomLogin);
        yield return ("Town login clears obsolete coordinates when regional and default exits are locked and1418 refuses",LockedLoginExit);
        yield return ("Town regional login MySQL prepare and definite pre-COMMIT rollback preserve original area and complete return tuple",RegionalLoginRollback);
    }
    private static async Task RegionalDoorRoundTrips()
    {
        using var config = EffectiveConfiguration.Load(Program.Root);
        using var resources = new PvfResourceProvider(config.PvfPath, config.ClientProfilePath);
        var routes = new LocalTownRoutes(resources);
        var room = routes.RoomEntryPoint;
        await using var fixture = await Fixture.Create(townRoutes: routes);
        ushort id;
        using (var client = await Open(fixture)) id = await CreateReady(client, "REGIONDOOR");
        await Check.Eventually(() => fixture.Server.ActiveConnections == 0);

        // Door-walking coordinates and directions intentionally differ from
        // the street arrival markers. Neither may become the return landing.
        foreach (var (door, street, arrival, quests) in new (LocalTownPoint, LocalTownPoint, LocalTownPoint, ushort[])[]
        {
            (new(45, 1, 316, 189, 7), new(45, 1, 500, 240, 7), new(45, 1, 315, 188, 5), []),
            (new(54, 0, 1051, 463, 1), new(54, 0, 1200, 510, 1), new(54, 0, 1050, 462, 5), [5936]),
            (new(54, 1, 1051, 463, 7), new(54, 1, 1200, 510, 7), new(54, 1, 1050, 462, 5), [5936]),
            (new(54, 1, 1052, 464, 1), new(54, 1, 1200, 510, 1), new(54, 1, 1050, 462, 5), [5936, 6045]),
            (new(60, 1, 1242, 140, 7), new(60, 1, 1400, 250, 7), new(60, 1, 1241, 139, 5), [6201, 6212]),
            (new(92, 0, 808, 161, 1), new(92, 0, 1000, 250, 1), new(92, 0, 807, 160, 5), [12353, 12363])
        })
        {
            var actor = LocalTownResourceTests.ConnectionCharacter(100, quests) with { Town = door.Town, Area = door.Area };
            Check.True(routes.AllowsTransition(actor, door, room), $"Missing Seria entrance at {door.Town}/{door.Area}");
            Check.True(!routes.AllowsTransition(actor, room, door), "A saved return does not create a public reverse road");
            await SeedTownCharacter(fixture, id, 100, street, quests);
            // An old complete tuple must not override the actual street door.
            await Sql(fixture.Database, $"UPDATE local_entry_characters SET return_town={street.Town},return_area={street.Area},return_x={street.X},return_y={street.Y},return_direction={street.Direction} WHERE id={id}");
            using (var client = await Open(fixture))
            {
                await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
                await AssertReturnPoint(fixture, arrival);
                await LocalEntryTests.Send(client, 1418, [], 810);
                await ReadRoomReturn(client, 810, id, arrival.X, arrival.Y, arrival.Town, arrival.Area, arrival.Direction);
                await LocalEntryTests.Send(client, 35, LocalEntryTests.Position(street.X, street.Y, 8, 100), 811);
                await Heartbeat(client, 812);
                var standing = LocalTownRules.Point(fixture.State.Selected!);
                Check.Equal(street.X, standing.X); Check.Equal(street.Y, standing.Y);
            }
            // This disconnect is on the actual street, away from its door.
            await Check.Eventually(() => fixture.Server.ActiveConnections == 0);
            using (var client = await Open(fixture))
            {
                await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
                await AssertReturnPoint(fixture, arrival);
                await LocalEntryTests.Send(client, 1418, [], 813);
                await ReadRoomReturn(client, 813, id, arrival.X, arrival.Y, arrival.Town, arrival.Area, arrival.Direction);

                // Returning to character selection uses the same durable path.
                await LocalEntryTests.Send(client, 35, LocalEntryTests.Position(street.X, street.Y, 8, 100), 814);
                await Heartbeat(client, 815);
                await LocalEntryTests.Send(client, 7, [], 816);
                Check.Bytes([1], (await LocalEntryTests.ReadExpected(client, 1, 7, 816)).Body);
                LocalEntryTests.AssertRoster(await LocalEntryTests.ReadExpected(client, 0, 2, 816), 1, "REGIONDOOR");
                Check.Equal(LocalEntryPhase.CharacterList, fixture.State.Phase); Check.True(fixture.State.Selected is null);
                await LocalEntryTests.List(client, 817); await EnterTown(client, 820, id, state: 0);
                await AssertReturnPoint(fixture, arrival);
                await LocalEntryTests.Send(client, 1418, [], 823);
                await ReadRoomReturn(client, 823, id, arrival.X, arrival.Y, arrival.Town, arrival.Area, arrival.Direction);

                await LocalEntryTests.Send(client, 35, LocalEntryTests.Position(door.X, door.Y, 8, 100), 824);
                await Heartbeat(client, 825);
                long revision = fixture.State.Selected!.Revision;
                int beforeEnter = fixture.Boundary.SuccessfulSaveCommits;
                byte[] enter = TownBody(x: room.X, y: room.Y, previousTown: door.Town, previousArea: (byte)door.Area);
                for (ushort sequence = 826; sequence <= 827; sequence++)
                {
                    await LocalEntryTests.Send(client, 36, enter, sequence);
                    await ReadAreaAndTown(client, sequence, id, room.Town, room.Area, room.X, room.Y, room.Direction);
                    await AssertCharacter(fixture, room.Town, room.Area, room.X, room.Y, room.Direction, revision + 1);
                    await AssertReturnPoint(fixture, arrival);
                    Check.Equal(beforeEnter + 1, fixture.Boundary.SuccessfulSaveCommits);
                }
                // C36 leaving the room must use the same canonical landing as
                // C1418, ignoring the client's outdoor coordinates and facing.
                await RefusedTownChange(fixture, client, TownBody(area: 0, x: 433, y: 311, direction: 7,
                    previousTown: room.Town, previousArea: (byte)room.Area), 828);
                byte[] leave = TownBody(town: arrival.Town, area: (byte)arrival.Area, x: street.X, y: street.Y,
                    direction: door.Direction, previousTown: room.Town, previousArea: (byte)room.Area);
                int beforeLeave = fixture.Boundary.SuccessfulSaveCommits;
                for (ushort sequence = 830; sequence <= 831; sequence++)
                {
                    await LocalEntryTests.Send(client, 36, leave, sequence);
                    await ReadAreaAndTown(client, sequence, id, arrival.Town, arrival.Area, arrival.X, arrival.Y, arrival.Direction);
                    await AssertCharacter(fixture, arrival.Town, arrival.Area, arrival.X, arrival.Y, arrival.Direction, revision + 2);
                    Check.Equal(beforeLeave + 1, fixture.Boundary.SuccessfulSaveCommits);
                }
                await LocalEntryTests.Send(client, 36, enter, 832);
                await ReadAreaAndTown(client, 832, id, room.Town, room.Area, room.X, room.Y, room.Direction);
                int beforeReturn = fixture.Boundary.SuccessfulSaveCommits;
                for (ushort sequence = 833; sequence <= 834; sequence++)
                {
                    await LocalEntryTests.Send(client, 1418, [], sequence);
                    await ReadRoomReturn(client, sequence, id, arrival.X, arrival.Y, arrival.Town, arrival.Area, arrival.Direction);
                    await AssertCharacter(fixture, arrival.Town, arrival.Area, arrival.X, arrival.Y, arrival.Direction, revision + 4);
                    Check.Equal(beforeReturn + 1, fixture.Boundary.SuccessfulSaveCommits);
                }
                await LocalEntryTests.Send(client, 36, enter, 835);
                await ReadAreaAndTown(client, 835, id, room.Town, room.Area, room.X, room.Y, room.Direction);
                await LocalEntryTests.Send(client, 35, LocalEntryTests.Position((ushort)(room.X + 90), (ushort)(room.Y + 20), 8, 100), 836);
                await Heartbeat(client, 837);
            }
            await Check.Eventually(() => fixture.Server.ActiveConnections == 0);
            using (var client = await Open(fixture))
            {
                await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
                await AssertReturnPoint(fixture, arrival);
                Check.Equal(room, LocalTownRules.Point(fixture.State.Selected!));
                await LocalEntryTests.Send(client, 1418, [], 838);
                await ReadRoomReturn(client, 838, id, arrival.X, arrival.Y, arrival.Town, arrival.Area, arrival.Direction);
                var cold = await fixture.ReadColdAccount();
                Check.Equal(arrival, LocalTownRules.Point(cold.Selected!)); Check.Equal(arrival, cold.Selected!.RoomReturnPoint);
            }
            await Check.Eventually(() => fixture.Server.ActiveConnections == 0);
        }
        await RegionalOrdinaryDoorRoundTrips();
    }

    private static async Task RegionalOrdinaryDoorRoundTrips()
    {
        // Known directed roads and explicit street geometry isolate ordinary
        // same-town area changes from quest-dependent menu transport.
        await using var f = await Fixture.Create(townRoutes: TownRouteCatalogTests.CatalogRoutes()); ushort id;
        using (var initial = await Open(f)) { id = await CreateReady(initial, "REGIONROAD"); }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        await SeedTownCharacter(f, id, 17, new(40, 3, 901, 377, 7), 3159, 3161);
        using var client = await Open(f); await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
        await LocalEntryTests.Send(client, 1418, [], 840); await ReadRoomReturn(client, 840, id, 501, 211, town: 40, area: 3);
        ushort sequence = 841;
        foreach (var (destination, arrival, sourceArea) in new (LocalTownPoint, LocalTownPoint, byte)[]
        {
            (new(40, 7, 780, 250, 6), new(40, 7, 770, 240, 5), 3),
            (new(40, 3, 620, 230, 1), new(40, 3, 501, 211, 5), 7)
        })
        {
            await LocalEntryTests.Send(client, 36, TownBody(town: destination.Town, area: (byte)destination.Area, x: destination.X, y: destination.Y,
                direction: destination.Direction, previousTown: 40, previousArea: sourceArea), sequence);
            await ReadAreaAndTown(client, sequence++, id, destination.Town, destination.Area, destination.X, destination.Y, destination.Direction);
            await AssertReturnPoint(f, arrival);
            await LocalEntryTests.Send(client, 36, TownBody(previousTown: destination.Town, previousArea: (byte)destination.Area), sequence);
            await ReadAreaAndTown(client, sequence++, id, 38, 1, 450, 234, 5); await AssertReturnPoint(f, arrival);
            await LocalEntryTests.Send(client, 1418, [], sequence);
            await ReadRoomReturn(client, sequence++, id, arrival.X, arrival.Y, arrival.Town, arrival.Area, arrival.Direction);
            var cold = await f.ReadColdAccount(); Check.Equal(arrival, LocalTownRules.Point(cold.Selected!));
        }
    }

    private static async Task RegionalLoginRoundTrip()
    {
        await using var f=await Fixture.Create(townRoutes:TownRouteCatalogTests.LoginRegionRoutes());ushort id;
        using(var initial=await Open(f)){id=await CreateReady(initial,"REGIONLOGIN");}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        foreach(var (origin,exit) in new (LocalTownPoint,LocalTownPoint)[]{
            (new(11,2,734,251,7),new(11,0,433,311,5)),(new(39,5,615,322,1),new(39,0,434,312,5)),
            (new(40,4,811,283,6),new(40,0,435,313,5)),(new(115,0,599,244,2),new(115,1,436,314,5))})
        {
            await SeedTownCharacter(f,id,100,origin);
            using(var client=await Open(f))
            {
                await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);await AssertReturnPoint(f,exit);
                await LocalEntryTests.Send(client,1418,[],800);await ReadRoomReturn(client,800,id,exit.X,exit.Y,town:exit.Town,area:exit.Area,direction:exit.Direction);
                await LocalEntryTests.Send(client,3,[0],801);Check.Bytes([1,0,0,0,0],(await LocalEntryTests.ReadExpected(client,1,3,801)).Body);
            }
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
            long revision;
            using(var client=await Open(f))
            {
                await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);await AssertReturnPoint(f,exit);
                var cold=await f.ReadColdAccount();
                Check.Equal((ushort)38,cold.Selected!.Town);Check.Equal((ushort)1,cold.Selected.Area);Check.Equal(exit,cold.Selected.RoomReturnPoint);
                revision=f.State.Selected!.Revision;await Heartbeat(client,802);
            }
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
            using(var client=await Open(f))
            {
                await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
                Check.Equal(revision,f.State.Selected!.Revision);await AssertReturnPoint(f,exit);
                await LocalEntryTests.Send(client,1418,[],803);await ReadRoomReturn(client,803,id,exit.X,exit.Y,town:exit.Town,area:exit.Area,direction:exit.Direction);
            }
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
        }
    }
    private static async Task LegacyRoomLogin()
    {
        await using var f=await Fixture.Create(townRoutes:TownRouteCatalogTests.LoginRegionRoutes());ushort id;
        using(var initial=await Open(f)){id=await CreateReady(initial,"LEGACYROOM");}
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        await SeedTownCharacter(f,id,100,new(38,1,501,280,6));
        await Sql(f.Database,$"UPDATE local_entry_characters SET return_town=11,return_area=2,return_x=734,return_y=251,return_direction=7 WHERE id={id}");
        long revision;
        using(var client=await Open(f))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
            await AssertReturnPoint(f,new(11,0,433,311,5));revision=f.State.Selected!.Revision;
            Check.Equal(1L,revision);
            var cold=await f.ReadColdAccount();
            Check.Equal(new LocalTownPoint(11,0,433,311,5),cold.Selected!.RoomReturnPoint);
            Check.Equal(new LocalTownPoint(38,1,450,234,5),LocalTownRules.Point(cold.Selected));
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var client=await Open(f))
        {
            await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
            Check.Equal(revision,f.State.Selected!.Revision);
            await LocalEntryTests.Send(client,1418,[],804);await ReadRoomReturn(client,804,id,433,311,town:11,area:0);
        }
    }

    private static async Task LockedLoginExit()
    {
        foreach(bool inRoom in new[]{false,true})
        {
            await using var f=await Fixture.Create(townRoutes:TownRouteCatalogTests.LoginRegionRoutes(lockedExit:true));ushort id;
            using(var initial=await Open(f)){id=await CreateReady(initial,"LOCKEDEXIT");}
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
            await SeedTownCharacter(f,id,100,inRoom?new(38,1,450,234,5):new(11,2,734,251,7));
            await Sql(f.Database,$"UPDATE local_entry_characters SET return_town=11,return_area=2,return_x=734,return_y=251,return_direction=7 WHERE id={id}");
            using var client=await Open(f);await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);
            Check.Equal<LocalTownPoint?>(null,f.State.Selected!.RoomReturnPoint);
            Check.Equal(1L,await Scalar(f.Database,"SELECT count(*) FROM local_entry_characters WHERE return_town IS NULL AND return_area IS NULL AND return_x IS NULL AND return_y IS NULL AND return_direction IS NULL"));
            string rows=await CharacterRows(f.Database);
            await LocalEntryTests.Send(client,1418,[],805);Check.Bytes([0,0],(await LocalEntryTests.ReadExpected(client,1,1418,805)).Body);
            await Heartbeat(client,806);Check.Equal(rows,await CharacterRows(f.Database));
        }
    }

    private static async Task RegionalLoginRollback()
    {
        foreach(bool legacyRoom in new[]{false,true})
        foreach(string failure in new[]{"Prepare","Commit"})
        {
            await using var f=await Fixture.Create(townRoutes:TownRouteCatalogTests.LoginRegionRoutes());ushort id;
            using(var initial=await Open(f)){id=await CreateReady(initial,"REGIONFAIL");}
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
            var origin=new LocalTownPoint(11,2,734,251,7);await SeedTownCharacter(f,id,100,legacyRoom?new(38,1,450,234,5):origin);
            if(legacyRoom)await Sql(f.Database,$"UPDATE local_entry_characters SET return_town=11,return_area=2,return_x=734,return_y=251,return_direction=7 WHERE id={id}");
            string rows=await CharacterRows(f.Database);
            using(var client=await Open(f))
            {
                await LocalEntryTests.List(client);
                await InstallWriteFault(f.Database,f.Boundary.CommitFault,failure,"NEW.town=38 AND NEW.area=1");
                await LocalEntryTests.Send(client,4,[0,0],2);await Eof(client);
            }
            await Check.Eventually(()=>f.Server.ActiveConnections==0);
            Check.Equal(rows,await CharacterRows(f.Database));
            Check.True(f.Sink.Traces.Any(t=>t.Outcome=="LocalEntryPersistenceFailure" && t.Detail!.Contains(failure,StringComparison.Ordinal)));
            if(failure=="Commit")await AssertCommitDiscarded(f.Database,f.Boundary.CommitFault);
            else await Sql(f.Database,"DROP TRIGGER fail_town_write");
            using(var client=await Open(f)){await LocalEntryTests.List(client);await EnterTown(client,2,id,state:0);await AssertReturnPoint(f,new(11,0,433,311,5));}
            if(failure=="Commit")Check.Equal(1L,await Scalar(f.Database,"SELECT COUNT(*) FROM town_fault_witness"));
        }
    }

    private static async Task CatalogMoonlightWarp()
    {
        await using var f = await Fixture.Create(townRoutes: TownRouteCatalogTests.CatalogWarpRoutes()); ushort id;
        using (var initial = await Open(f)) { id = await CreateReady(initial, "MOONLIGHT"); }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        await SeedTownCharacter(f, id, 40, new(38, 0, 650, 210, 7), 3156);
        using (var client = await Open(f))
        {
            await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
            await RefusedTownChange(f, client, WarpBody(39, 2, 555, 209, 5), 370);
            await RefusedTownChange(f, client, WarpBody(39, 2, 499, 209, 6), 372);
            await RefusedTownChange(f, client, WarpBody(39, 2, 499, 209, 0), 374);
            // Observed 2026-10-16 request body; only framing/account are synthetic.
            byte[] body = Convert.FromHexString("2700000002F301D100052600000001000000000005");
            await LocalEntryTests.Send(client, 36, body, 376);
            await ReadAreaAndTown(client, 376, id, 39, 2, 499, 209, 5);
            await AssertCharacter(f, 39, 2, 499, 209, 5, 2);
            int commits = f.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client, 36, body, 377);
            await ReadAreaAndTown(client, 377, id, 39, 2, 499, 209, 5);
            Check.Equal(commits, f.Boundary.SuccessfulSaveCommits);
            await AssertReturnPoint(f, new(38, 0, 433, 311, 5));
            await Heartbeat(client, 378);
            Check.Equal(0, f.Sink.Traces.Count(t => t.Outcome == "Sent" && t.Class == 1 && t.Opcode == 36
                && Sequence(t.Raw) is 376 or 377));
        }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        using var reconnected = await Open(f);
        await LocalEntryTests.List(reconnected);
        await EnterTown(reconnected, 2, id, state: 0);
        await AssertCharacter(f, 38, 1, 450, 234, 5, 3);await AssertReturnPoint(f,new(38,0,433,311,5));
        await Heartbeat(reconnected, 379);
    }

    private static async Task CatalogRoadsAndRoom()
    {
        await using var f = await Fixture.Create(townRoutes: TownRouteCatalogTests.CatalogRoutes()); ushort id;
        using (var initial = await Open(f)) { id = await CreateReady(initial, "CATALOGROAD"); }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        await SeedTownCharacter(f, id, 17, new(40, 3, 501, 211, 2), 3159, 3161);
        using (var client = await Open(f))
        {
            await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
            await AssertReturnPoint(f,new(40,3,501,211,5));
            await LocalEntryTests.Send(client,1418,[],298);await ReadRoomReturn(client,298,id,501,211,town:40,area:3);
            await AssertCharacter(f, 40, 3, 501, 211, 5, 2);
            byte[] toSky = TownBody(town: 40, area: 7, x: 780, y: 250, direction: 6, previousTown: 40, previousArea: 3);
            await LocalEntryTests.Send(client, 36, toSky, 300); await ReadAreaAndTown(client, 300, id, 40, 7, 780, 250, 6);
            await AssertCharacter(f, 40, 7, 780, 250, 6, 3);
            var selected = f.State.Selected; string rows = await CharacterRows(f.Database); int commits = f.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client, 36, toSky, 301); await ReadAreaAndTown(client, 301, id, 40, 7, 780, 250, 6);
            Check.True(ReferenceEquals(selected, f.State.Selected)); Check.Equal(rows, await CharacterRows(f.Database)); Check.Equal(commits, f.Boundary.SuccessfulSaveCommits);
            await LocalEntryTests.Send(client, 36, TownBody(town: 40, area: 3, x: 620, y: 230, direction: 1, previousTown: 40, previousArea: 7), 302);
            await ReadAreaAndTown(client, 302, id, 40, 3, 620, 230, 1); await AssertCharacter(f, 40, 3, 620, 230, 1, 4);
            await LocalEntryTests.Send(client, 36, toSky, 303); await ReadAreaAndTown(client, 303, id, 40, 7, 780, 250, 6);
            await LocalEntryTests.Send(client, 36, TownBody(town: 115, area: 54, x: 812, y: 347, direction: 7, previousTown: 40, previousArea: 7), 304);
            await ReadAreaAndTown(client, 304, id, 115, 54, 812, 347, 7); await AssertCharacter(f, 115, 54, 812, 347, 7, 6);
            await LocalEntryTests.Send(client, 36, TownBody(x: 873, y: 253, previousTown: 115, previousArea: 54), 305);
            await ReadAreaAndTown(client, 305, id, 38, 1, 873, 253, 5); await AssertCharacter(f, 38, 1, 873, 253, 5, 7);
            await AssertReturnPoint(f, new(115, 54, 812, 347, 5));
            await LocalEntryTests.Send(client, 1418, [], 306); await ReadRoomReturn(client, 306, id, 812, 347, town: 115, area: 54);
            await AssertCharacter(f, 115, 54, 812, 347, 5, 8);
            rows = await CharacterRows(f.Database); commits = f.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client, 1418, [], 307); await ReadRoomReturn(client, 307, id, 812, 347, town: 115, area: 54);
            Check.Equal(rows, await CharacterRows(f.Database)); Check.Equal(commits, f.Boundary.SuccessfulSaveCommits); await Heartbeat(client, 308);
        }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        using (var client = await Open(f))
        {
            // Selection evaluates this saved nonzero area and its completed
            // quest. The room's default tuple is not the saved return point.
            await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
            await AssertCharacter(f, 38, 1, 450, 234, 5, 9); await AssertReturnPoint(f, new(115, 54, 812, 347, 5));
            Check.Equal((byte)1, f.State.Selected!.Gameplay.Quests.Cleared[3161]);
            await LocalEntryTests.Send(client, 1418, [], 309); await ReadRoomReturn(client, 309, id, 812, 347, town: 115, area: 54);
            await AssertCharacter(f, 115, 54, 812, 347, 5, 10); await Heartbeat(client, 310);
        }
    }

    private static async Task CatalogRefusals()
    {
        await using var f = await Fixture.Create(townRoutes: TownRouteCatalogTests.CatalogRoutes()); ushort id;
        using (var initial = await Open(f)) { id = await CreateReady(initial, "CATALOGDENY"); }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        await SeedTownCharacter(f, id, 17, new(40, 3, 501, 211, 2), 3159);
        using (var client = await Open(f))
        {
            await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
            await LocalEntryTests.Send(client,1418,[],318);await ReadRoomReturn(client,318,id,501,211,town:40,area:3);
            await RefusedTownChange(f, client, TownBody(town: 40, area: 7, previousTown: 40, previousArea: 3), 320);
            await RefusedTownChange(f, client, TownBody(town: 255, area: 0, previousTown: 40, previousArea: 3), 322);
            await AssertCharacter(f, 40, 3, 501, 211, 5, 2);
            await LocalEntryTests.Send(client, 36, TownBody(area: 0, x: 440, y: 320, direction: 6, previousTown: 40, previousArea: 3), 324);
            await ReadAreaAndTown(client, 324, id, 38, 0, 440, 320, 6); await AssertCharacter(f, 38, 0, 440, 320, 6, 3);
        }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        await SeedTownCharacter(f, id, 17, new(115, 0, 600, 400, 2), 3159);
        using (var client = await Open(f))
        {
            // Login and ordinary roads share the street's explicit door.
            await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
            await AssertCharacter(f,38,1,450,234,5,4);await AssertReturnPoint(f,new(115,0,600,400,5));
            await LocalEntryTests.Send(client, 1418, [], 326);
            await ReadRoomReturn(client,326,id,600,400,town:115,area:0);
            await AssertCharacter(f,115,0,600,400,5,5);
            var selected = f.State.Selected; string rows = await CharacterRows(f.Database); int commits = f.Boundary.SuccessfulSaveCommits;
            await LocalEntryTests.Send(client,1418,[],327);await ReadRoomReturn(client,327,id,600,400,town:115,area:0);
            Check.True(ReferenceEquals(selected, f.State.Selected)); Check.Equal(rows, await CharacterRows(f.Database)); Check.Equal(commits, f.Boundary.SuccessfulSaveCommits);
            await RefusedTownChange(f, client, TownBody(previousTown: 115, previousArea: 1), 328);
            await LocalEntryTests.Send(client, 36, TownBody(town: 40, area: 3, x: 550, y: 210, direction: 1, previousTown: 115), 330);
            await ReadAreaAndTown(client, 330, id, 40, 3, 550, 210, 1); await AssertCharacter(f, 40, 3, 550, 210, 1, 6);
            await AssertReturnPoint(f, new(40, 3, 501, 211, 5));
            await Heartbeat(client, 331);
        }
    }

    private static async Task CatalogWulingReturn()
    {
        await using var f = await Fixture.Create(townRoutes: TownRouteCatalogTests.CatalogWarpRoutes()); ushort id;
        using (var initial = await Open(f)) { id = await CreateReady(initial, "CATALOGWARP"); }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        var origin = new LocalTownPoint(115, 54, 812, 347, 5);
        await SeedTownCharacter(f, id, 17, origin, 3161, 8927);
        using (var client = await Open(f))
        {
            await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
            await AssertCharacter(f, 38, 1, 450, 234, 5, 1); await AssertReturnPoint(f, origin);
            await RefusedTownChange(f, client, WarpBody(38, 0, 598, 241, 5), 350);
            await RefusedTownChange(f, client, TownBody(town: 117, area: 1, x: 898, y: 255, previousArea: 1), 352);
            await LocalEntryTests.Send(client, 36, WarpBody(117, 1, 898, 255, 5), 354);
            await ReadAreaAndTown(client, 354, id, 117, 1, 898, 255, 5); await AssertCharacter(f, 117, 1, 898, 255, 5, 2);
            await AssertReturnPoint(f, origin);
            await LocalEntryTests.Send(client, 36, TownBody(previousTown: 117, previousArea: 1), 355);
            await ReadAreaAndTown(client, 355, id, 38, 1, 450, 234, 5); await AssertCharacter(f, 38, 1, 450, 234, 5, 3);
            await AssertReturnPoint(f, origin);
            await LocalEntryTests.Send(client, 1418, [], 356); await ReadRoomReturn(client, 356, id, origin.X, origin.Y, town: origin.Town, area: origin.Area, direction: origin.Direction);
            await AssertCharacter(f, 115, 54, 812, 347, 5, 4); await AssertReturnPoint(f, origin);
            await LocalEntryTests.Send(client, 36, TownBody(previousTown: 115, previousArea: 54), 357);
            await ReadAreaAndTown(client, 357, id, 38, 1, 450, 234, 5);
            await LocalEntryTests.Send(client, 36, WarpBody(117, 1, 800, 250, 5), 358);
            await ReadAreaAndTown(client, 358, id, 117, 1, 800, 250, 5); await AssertCharacter(f, 117, 1, 800, 250, 5, 6);
            await AssertReturnPoint(f, origin); await Heartbeat(client, 359);
        }
        await Check.Eventually(() => f.Server.ActiveConnections == 0);
        using (var client = await Open(f))
        {
            await LocalEntryTests.List(client); await EnterTown(client, 2, id, state: 0);
            await AssertCharacter(f, 38, 1, 450, 234, 5, 7); await AssertReturnPoint(f, origin);
            await LocalEntryTests.Send(client, 1418, [], 360); await ReadRoomReturn(client, 360, id, origin.X, origin.Y, town: origin.Town, area: origin.Area, direction: origin.Direction);
            await AssertCharacter(f, 115, 54, 812, 347, 5, 8); await AssertReturnPoint(f, origin); await Heartbeat(client, 361);
        }
    }
}

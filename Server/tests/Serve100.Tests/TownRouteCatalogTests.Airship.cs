using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class TownRouteCatalogTests
{
    private const string AirshipMenu = "[teleport area option]\n`dock` 574 395 0 0 `airship` 1783 300 0 0\n[/teleport area option]\n";

    internal static LocalTownRoutes AirshipRoomRoutes(string? menu = null, bool returnTuple = true, bool importedClient110Room = false)
    {
        var f = new CatalogFixture();
        f.Add(76, 0, "airship", menu ?? AirshipMenu, Permission("[need level]\n95\n" + Quests("need quest", 12121)));
        if (returnTuple) f.Maps[CatalogFixture.Path("seria_room")] = Ordinary("858 103 30 300 38 0", "433 311 0 0 76 0", "433 311 0 0 -1 -1");
        if (importedClient110Room)
            f.Maps[CatalogFixture.Path("seria_room")] = "[import script]\n`Common/Gate_Seria.map`\n[is seria room warp]\n1\n";
        return LocalTownRoutes.ParseCatalog(f.Towns, f.Maps, isClient110: importedClient110Room);
    }

    private static Task AirshipRoomQualifications()
    {
        var routes = AirshipRoomRoutes(); var actor = Character(100, 12121);
        var origin = Point(76, 0, 2258, 295); var target = Point(38, 1, 450, 210);
        Check.True(routes.AllowsTransition(actor, origin, target));
        Check.True(routes.RecordsRoomReturnFrom(76, 0));
        Check.Equal(routes.RoomEntryPoint,routes.RoomEntry(actor with { Town = 76, Area = 0 }));
        Check.True(!routes.AllowsTransition(actor with { Level = 94 }, origin, target));
        Check.True(!routes.AllowsTransition(Character(100), origin, target));
        foreach (var denied in new[] { target with { X = 449 }, target with { Y = 211 }, target with { Direction = 7 }, target with { Area = 0 } })
            Check.True(!routes.AllowsTransition(actor, origin, denied));
        Check.True(!routes.AllowsTransition(actor, origin with { Area = 1 }, target));
        foreach (var invalid in new[] { "", AirshipMenu.Replace("`airship`", "`unknown`"), AirshipMenu + AirshipMenu,
            AirshipMenu.Replace("[/teleport area option]", ""), AirshipMenu.Replace("1783", "32768"),
            AirshipMenu.Replace("1783", "999999999999999999"), AirshipMenu.Replace("300 0 0", "300 1 0") })
            Check.True(!AirshipRoomRoutes(invalid).AllowsTransition(actor, origin, target));
        Check.True(!AirshipRoomRoutes(returnTuple: false).AllowsTransition(actor, origin, target));
        Check.True(!routes.AllowsSeriaWarp(actor, origin, target, 5) && !routes.AllowsSeriaWarp(actor, origin, target, 6));
        // The matched110 room has no static76 row. Its imported exit must
        // preserve the captain route and complete return tuple together.
        var imported = AirshipRoomRoutes(returnTuple: false, importedClient110Room: true);
        Check.Equal(target, imported.ResolveTransition(actor, origin, target));
        var standing = actor with {Town=76,Area=0,X=origin.X,Y=origin.Y,Direction=origin.Direction};
        Check.Equal(origin, imported.RoomReturnAfterTravel(standing, target));
        Check.Equal(origin, imported.RoomReturnPoint(standing with {Town=38,Area=1,RoomReturnPoint=origin}));
        Check.True(!imported.AllowsTransition(actor with {Level=94}, origin, target));
        Check.True(!imported.AllowsTransition(Character(100), origin, target));
        Check.True(!imported.AllowsTransition(actor, origin, target with {X=451}));
        Check.True(!AirshipRoomRoutes(menu: "", importedClient110Room: true).AllowsTransition(actor, origin, target));
        Check.True(!imported.AllowsTransition(actor, origin with {Town=77}, target));
        return Task.CompletedTask;
    }
}

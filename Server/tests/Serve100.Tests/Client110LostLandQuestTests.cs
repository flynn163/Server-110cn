using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110LostLandQuestTests
{
    private const ushort QuestId = 13610;
    private const uint DungeonId = 4000;
    private const uint Medeia = 59807;
    private const uint TargetMap = 11224;
    private const int Gate = 101;
    private static string PvfPath => Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? @"C:\Games\110CN\110CN\Script.pvf";
    private static string ProfilePath => Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")
        ?? @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Lost Land box rolls a full-weight special item and misses the empty remainder", LostLandBoxRoll);
        yield return ("110CN Lost Land small monsters roll the crystal of their area", LostLandAreaCrystal);
        yield return ("110CN Lost Land material shop opens in a cleared room before the dungeon is finished", LostLandMaterialShopRoom);
        yield return ("110CN Lost Land shop C21 rejects town and unrelated cleared rooms before debiting", () => LostLandShopScene(false));
        yield return ("110CN Lost Land shop C22 rejects town and unrelated cleared rooms before selling", () => LostLandShopScene(true));
        yield return ("110CN Lost Land shop purchase proof requires its own placed dungeon merchant", LostLandShopProof);
        yield return ("110CN Lost Land shop C21 refuses an explicit conflicting NPC before asset access", () => LostLandWrongMerchant(false));
        yield return ("110CN Lost Land shop C22 refuses an explicit conflicting NPC before asset access", () => LostLandWrongMerchant(true));
        yield return ("110CN Lost Land riding potions transform only inside an allowed forest room", LostLandRidingPotion);
        if (File.Exists(PvfPath) && File.Exists(ProfilePath))
            yield return ("110CN actual quest 13610 reaches Medeia through the native Lost Land doors", FollowNativeDoors);
        if (File.Exists(LocalPvf) && File.Exists(LocalProfile))
        {
            yield return ("110CN Lost Land dungeon 4000 binds box item tables including the blue crystal", LostLandBoxTables);
            yield return ("110CN Lost Land minotaur shop sells the goblin potion for ten red crystals", LostLandMaterialShopOffer);
            yield return ("110CN Lost Land hidden box seals a live stackable into the room", LostLandLiveSeal);
        }
    }

    private static string LocalPvf => @"D:\DNF\110CN\DNF_SEASON4_OB_V34.3.1.2_Full\Script.pvf";
    private static string LocalProfile => @"D:\repo\110cn\Server\Data\Client110Profile.json";

    private static Task LostLandBoxRoll()
    {
        var crystal = new LocalItemTemplate(10092845, LocalItemKind.Stackable, 3, 344, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, new string('A', 64))
            { WeaponQualification = LocalWeaponQualification.None };
        Check.True(LocalItemRules.ValidTemplate(crystal));
        var room = new LocalDungeonRoom(4, 2, 11228, [])
        {
            PassiveObjectCodes = [37224],
            LostLandObjectDrops = [new LocalLostLandObjectDrop(37224, [0, 1])]
        };
        var definition = new LocalDungeonDefinition(DungeonId, 25, 0, 1, 9, room)
        {
            LostLandItemTables =
            [
                new LocalLostLandItemTable(0, [new LocalLostLandItemRow(10092845, 10000)]),
                new LocalLostLandItemTable(1, [new LocalLostLandItemRow(10092845, 1)])
            ],
            LostLandDropHash = new string('B', 64),
            ResourceHash = new string('C', 64)
        };
        var run = LocalDungeonState.Empty with { Definition = definition, Room = room, RunId = Guid.Parse("11111111-1111-1111-1111-111111111111") };
        var rewards = LocalLostLandObjectDrops.Roll(run, room, 37224, id => id == 10092845 ? crystal : null);
        var sealedRoom = LocalLostLandObjectDrops.SealRoom(run, room, 1, id => id == 10092845 ? crystal : null);
        var sealedAgain = LocalLostLandObjectDrops.SealRoom(sealedRoom, room, 1, id => id == 10092845 ? crystal : null);
        Check.True(sealedRoom.GroundDrops.Count >= 1);
        Check.Equal(sealedRoom.GroundDrops.Count, sealedAgain.GroundDrops.Count);
        Check.True(sealedRoom.GroundDrops.Values.All(drop => LocalLostLandObjectDrops.IsBoxDrop(drop) && drop.ObjectKey >> 16 == 37224));
        Check.Equal(10092845u, rewards[0].Template!.TemplateId);
        Check.Equal(1u, rewards[0].StackCount);
        int second = LocalLostLandObjectDrops.Basis(run.RunId, room.X, room.Y, 37224, 1);
        Check.Equal(second == 0 ? 2 : 1, rewards.Length);
        return Task.CompletedTask;
    }

    private static Task LostLandAreaCrystal()
    {
        Check.Equal(LocalLostLandObjectDrops.BlueCrystal, LocalLostLandObjectDrops.CrystalItem(11200));
        Check.Equal(LocalLostLandObjectDrops.BlueCrystal, LocalLostLandObjectDrops.CrystalItem(11251));
        Check.Equal(LocalLostLandObjectDrops.BlueCrystal, LocalLostLandObjectDrops.CrystalItem(11214));
        Check.Equal(LocalLostLandObjectDrops.RedCrystal, LocalLostLandObjectDrops.CrystalItem(11204));
        Check.Equal(LocalLostLandObjectDrops.RedCrystal, LocalLostLandObjectDrops.CrystalItem(38030));
        Check.Equal(LocalLostLandObjectDrops.WhiteCrystal, LocalLostLandObjectDrops.CrystalItem(38000));
        Check.Equal(LocalLostLandObjectDrops.BlackCrystal, LocalLostLandObjectDrops.CrystalItem(38050));
        Check.Equal(LocalLostLandObjectDrops.GoldCrystal, LocalLostLandObjectDrops.CrystalItem(11224));
        Check.Equal(LocalLostLandObjectDrops.RainbowCrystal, LocalLostLandObjectDrops.CrystalItem(11247));
        Check.True(LocalLostLandObjectDrops.CrystalItem(1) is null);
        var crystal = new LocalItemTemplate(LocalLostLandObjectDrops.BlueCrystal, LocalItemKind.Stackable, 3, 344, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, new string('A', 64))
            { WeaponQualification = LocalWeaponQualification.None };
        var monster = new LocalDungeonMonster(69639, 30, 0);
        var room = new LocalDungeonRoom(9, 6, 11200, [monster]);
        var definition = new LocalDungeonDefinition(DungeonId, 25, 0, 1, 9, room)
            { ResourceHash = new string('C', 64) };
        int hits = 0;
        for (uint seed = 1; seed <= 200; seed++)
        {
            var run = LocalDungeonState.Empty with
            {
                Definition = definition,
                Room = room,
                RunId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
                Seed = seed
            };
            ushort actor = LocalDungeonNavigation.ActorBase(run);
            if (LocalLostLandObjectDrops.RollSmallMonsterCrystal(run, actor, monster, crystal) is not null)
                hits++;
            Check.True(LocalLostLandObjectDrops.RollSmallMonsterCrystal(
                run, actor, monster with { Type = 3 }, crystal) is null);
        }
        Check.True(hits is >= 40 and <= 90);
        return Task.CompletedTask;
    }

    private static Task LostLandMaterialShopRoom()
    {
        Check.True(LocalDungeonCommerceRules.IsLostLandMaterialShop(1054, 1006));
        Check.True(!LocalDungeonCommerceRules.IsLostLandMaterialShop(1000, 1000));
        var owner = Guid.NewGuid();
        var progression = new LocalProgressionState(0, 0, 0, 0, 0, 0, 0, 1, 1);
        var character = new LocalCharacter(1, 0, "Shop", 0, 25, 0, 1, new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 38, 0, 0, 0, 0, 0, new string('A', 64))
        {
            Gameplay = new LocalGameplayProfile([], progression, LocalQuestState.Empty, true)
        };
        var account = new LocalAccountSnapshot("local", owner, 1, LocalEntryPhase.TownReady, [character], character);
        var room = new LocalDungeonRoom(0, 1, 38039, []) { NpcTemplates = ImmutableHashSet.Create(1054u, 1000u) };
        var definition = new LocalDungeonDefinition(DungeonId, 1, 0, 9, 1, room) { ResourceHash = new string('C', 64) };
        var run = new LocalDungeonState(owner, 1, 1, LocalDungeonPhase.Ready, 0, [DungeonId], definition, 1)
        {
            RunId = Guid.NewGuid(),
            Room = room,
            InitializedRooms = ImmutableHashSet.Create(((byte)0, (byte)1))
        };
        Check.True(LocalDungeonCommerceRules.CurrentRoom(account, run) is null);
        Check.True(ReferenceEquals(room, LocalDungeonCommerceRules.PlacedShopRoom(account, run, null, 1054)));
        Check.True(LocalDungeonCommerceRules.PlacedShopRoom(account, run, null, 1000) is null);
        var blocked = room with { Monsters = [new LocalDungeonMonster(1, 1, 0)] };
        var blockedDefinition = definition with { Start = blocked };
        var blockedRun = run with { Definition = blockedDefinition, Room = blocked };
        Check.True(LocalDungeonCommerceRules.PlacedShopRoom(account, blockedRun, null, 1054) is null);
        var otherDungeon = run with { Definition = definition with { Id = 6 } };
        Check.True(LocalDungeonCommerceRules.PlacedShopRoom(account, otherDungeon, null, 1054) is null);
        var rebound = LocalDungeonCommerceRules.BindLostLandShop(new LocalNpcBuyCommand(1, 10092741, 1, 0, 1006));
        Check.True(rebound is LocalNpcBuyCommand { Npc: 1054, Shop: 1006, Template: 10092741 });
        return Task.CompletedTask;
    }

    private static LocalCommerceCatalog LostLandCatalog() => CommerceTests.FixtureCatalog(
        budgetPolicy:ResourceBudgetPolicy.Client110, change:(texts,indices) =>
        {
            foreach (var (shop,npc) in new[] { (1005,1051), (1006,1054), (1007,1052) })
            {
                string path=$"itemshop/{shop}.shp";
                ((Dictionary<long,string>)indices["itemshop"])[shop]=path;
                texts[path]=texts["itemshop/local.shp"].Replace("[NPC]\n1",$"[NPC]\n{npc}");
            }
            ((Dictionary<long,string>)indices["stackable"])[11]="stackable/payment.stk";
            texts["stackable/payment.stk"]="[stackable type]\n`[material]` 0\n[attach type]\n`[account]`\n[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stack limit]\n1000\n";
            texts["stackable/local.stk"]=texts["stackable/local.stk"].Replace("[price]\n5\n","")
                +"[/usable job]\n[need material]\n11 10\n[/need material]\n";
        });

    private sealed class NoShopAccess : ILocalAssetsStore, ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id) => throw new InvalidOperationException("Invalid shop reached inventory templates");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => throw new InvalidOperationException("Invalid shop reached asset storage");
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,
            LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => throw new InvalidOperationException("Invalid shop reached an asset write");
    }

    private static async Task LostLandShopScene(bool sale)
    {
        var store=new NoShopAccess();
        var executor=new LocalCommerceExecutor(store,LostLandCatalog(),store,new FoundationExecutor());
        var (account,_,run)=RidingScene(38039,10,dungeon:6);
        var room=run.Room! with { NpcTemplates=ImmutableHashSet.Create(1051u,1054u,1052u) };
        var foreign=run with { Room=room,Definition=run.Definition! with { Start=room },
            DungeonCleared=true,ClearedRooms=run.InitializedRooms };
        Check.True(LocalDungeonCommerceRules.CurrentRoom(account,foreign) is not null);
        var town=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account);
        foreach(var states in new[]{town,town.Add(typeof(LocalDungeonState),foreign)})
        foreach(uint shop in new uint[]{1005,1006,1007})
        foreach(uint npc in new[]{0u,LocalDungeonCommerceRules.LostLandShopNpc(shop)})
        {
            LocalCommerceCommand input=sale ? new LocalSellCommand(1,npc,shop,[new(0,65,1)]) : new LocalNpcBuyCommand(1,10,1,npc,shop);
            var effect=await executor.ExecuteAsync(input,new CommandContext(account.OwnerGuid,new(true,0,null,states)),default);
            Check.True(effect.Prepared is null && effect.Outcome is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
        }
    }

    private static async Task LostLandWrongMerchant(bool sale)
    {
        var store = new NoShopAccess();
        var executor = new LocalCommerceExecutor(store, LostLandCatalog(), store, new FoundationExecutor());
        var (account, _, run) = RidingScene(38039, 10);
        foreach (uint shop in new uint[] { 1005, 1006, 1007 })
        {
            uint merchant = LocalDungeonCommerceRules.LostLandShopNpc(shop);
            uint wrong = LocalDungeonCommerceRules.LostLandShopNpc(shop == 1007 ? 1005u : shop + 1);
            var room = run.Room! with { NpcTemplates = ImmutableHashSet.Create(merchant, wrong) };
            var placed = run with { Room = room, Definition = run.Definition! with { Start = room } };
            Check.True(LocalDungeonCommerceRules.PlacedShopRoom(account, placed, null, merchant) is not null);
            var states = ImmutableDictionary<Type, IModuleState>.Empty
                .Add(typeof(LocalAccountSnapshot), account).Add(typeof(LocalDungeonState), placed);
            LocalCommerceCommand command = sale
                ? new LocalSellCommand(1, wrong, shop, [new(0, 65, 1)])
                : new LocalNpcBuyCommand(1, 10, 1, wrong, shop);
            var result = await executor.ExecuteAsync(command, new CommandContext(account.OwnerGuid, new(true, 0, null, states)), default);
            Check.True(result.Prepared is null && result.Outcome is LocalCommerceOutcome { Result: LocalCommerceStatus.Rejected });
        }
    }

    private static Task LostLandShopProof()
    {
        var catalog=LostLandCatalog();
        var (account,_,run)=RidingScene(38039,10);
        var room=run.Room! with { NpcTemplates=ImmutableHashSet.Create(1054u) };
        run=run with { Room=room,Definition=run.Definition! with { Start=room } };
        var proof=new LocalNpcPurchaseProof(new(1,10,1,1054,1006),NpcPurchaseTests.Now,0);
        var offer=LocalNpcPurchaseRules.Resolve(account,proof with { Dungeon=run },catalog);
        Check.Equal(new LocalNpcMaterialCost(11,10),offer.Materials.Single());
        var sale=(LocalSellCommand)LocalDungeonCommerceRules.BindLostLandShop(new LocalSellCommand(2,0,1006,[new(0,65,1)]));
        Check.Equal(1054u,sale.Npc);
        catalog.RequireDungeonShop(account.Selected!,run.Definition!,room,sale.Npc,sale.Shop);
        var foreign=run with { Definition=run.Definition! with { Id=6 },DungeonCleared=true,ClearedRooms=run.InitializedRooms };
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Resolve(account,proof with { Dungeon=foreign },catalog));
        Check.Throws<InvalidDataException>(() => LocalNpcPurchaseRules.Resolve(account,proof,catalog));
        Check.Throws<InvalidDataException>(() => catalog.RequireSale(account.Selected!,1054,1006));
        Check.Throws<InvalidDataException>(() => catalog.ResolveNpc(account.Selected!,0,1006,10));
        return Task.CompletedTask;
    }

    private static Task LostLandRidingPotion()
    {
        const string script = """
            [stackable type]
            	`[waste]`
            	0
            [usable job]
            	`[all]`
            [minimum level]
            	1
            [cool time]
            	10000
            [action type]
            	`[riding]`
            	69665	50000
            [/action type]
            [action usable place]
            	`[dungeon]`
            [/action usable place]
            [need material]
            	10092845	10
            [/need material]
            [action disable map]
            	11200	38045
            [/action disable map]
            [action usable dungeon]
            	4000
            [/action usable dungeon]
            """;
        var definition = LocalRidingPotionRules.TryParse(10092741, script);
        Check.True(definition is { FormId: 69665, DurationMilliseconds: 50000, CooldownMilliseconds: 10000 });
        Check.True(definition!.Dungeons.Contains(4000) && definition.DisabledMaps.Contains(11200) && definition.DisabledMaps.Contains(38045));
        Check.True(LocalRidingPotionRules.TryParse(1, "[action type]\n`[add fatigue]`\n10\n") is null);
        string root = @"D:\DNF\110CN\DNF_SEASON4_OB_V34.3.1.2_Full\script\stackable\10092001";
        if (File.Exists(Path.Combine(root, "10092741.stk")) && File.Exists(Path.Combine(root, "10092764.stk")))
        {
            var goblin = LocalRidingPotionRules.TryParse(10092741, File.ReadAllText(Path.Combine(root, "10092741.stk")));
            var minotaur = LocalRidingPotionRules.TryParse(10092764, File.ReadAllText(Path.Combine(root, "10092764.stk")));
            Check.True(goblin is { FormId: 69665, DurationMilliseconds: 50000 } && goblin.Dungeons.SetEquals([4000u]));
            Check.True(minotaur is { FormId: 69666, DurationMilliseconds: 50000 } && minotaur.DisabledMaps.Contains(38045)
                && !minotaur.DisabledMaps.Contains(38039));
        }
        const long now = 1_700_000_000_000;
        var (account, assets, run) = RidingScene(38039, 10092741);
        var use = new LocalRidingPotionUseCommand(1, 76, 0, 0, 101);
        var (character, nextAssets) = LocalRidingPotionRules.Plan(account, assets, use, definition, now, run, null);
        Check.True(!nextAssets.Items.Any(item => item.Slot == 76));
        Check.Equal(now + 10000, character.Gameplay.PotionCooldowns["item:10092741"]);
        var cooled = account with
        {
            Selected = character,
            Characters = [character]
        };
        ExpectRidingReject(() => LocalRidingPotionRules.Plan(cooled, assets, use, definition, now + 1, run, null), "Potion cooldown has not elapsed");
        var (blockedAccount, blockedAssets, blockedRun) = RidingScene(11200, 10092741);
        ExpectRidingReject(() => LocalRidingPotionRules.Plan(blockedAccount, blockedAssets, use, definition, now, blockedRun, null), "Riding potion cannot be used in this area");
        var (otherAccount, otherAssets, otherRun) = RidingScene(38039, 10092741, dungeon: 6);
        ExpectRidingReject(() => LocalRidingPotionRules.Plan(otherAccount, otherAssets, use, definition, now, otherRun, null), "Riding potion cannot be used in this dungeon");
        ExpectRidingReject(() => LocalRidingPotionRules.Plan(account, assets, use, definition, now, null, null), "Riding potion requires a loaded dungeon");
        return Task.CompletedTask;
    }

    private static void ExpectRidingReject(Action act, string reason)
    {
        try
        {
            act();
            Check.True(false, reason);
        }
        catch (InvalidDataException ex)
        {
            Check.Equal(reason, ex.Message);
        }
    }

    private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, LocalDungeonState Run) RidingScene(uint map, uint templateId, uint dungeon = DungeonId)
    {
        var owner = Guid.NewGuid();
        var progression = new LocalProgressionState(0, 0, 0, 0, 0, 0, 0, 1, 1);
        var character = new LocalCharacter(1, 0, "Rider", 0, 25, 0, 1, new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 38, 0, 0, 0, 0, 0, new string('A', 64))
        {
            Gameplay = new LocalGameplayProfile([], progression, LocalQuestState.Empty, true)
        };
        var account = new LocalAccountSnapshot("local", owner, 1, LocalEntryPhase.TownReady, [character], character);
        var room = new LocalDungeonRoom(0, 1, map, []);
        var definition = new LocalDungeonDefinition(dungeon, 1, 0, 9, 1, room) { ResourceHash = new string('C', 64) };
        var run = new LocalDungeonState(owner, 1, 1, LocalDungeonPhase.Ready, 0, [dungeon], definition, 1)
        {
            RunId = Guid.NewGuid(),
            Room = room,
            InitializedRooms = ImmutableHashSet.Create(((byte)0, (byte)1))
        };
        var template = new LocalItemTemplate(templateId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, new string('B', 64))
        {
            WeaponQualification = LocalWeaponQualification.None
        };
        var item = new LocalItemAsset(Guid.NewGuid(), template, 1, 0, 76, new LocalItemAttributes(0, 0), new byte[119].ToImmutableArray(), []);
        var assets = new LocalAssetsSnapshot(owner, 1, 1, 1, []) { Items = [item] };
        return (account, assets, run);
    }

    private static Task LostLandMaterialShopOffer()
    {
        string cache = Path.Combine(Program.Work, "cache-lost-land-shop-" + Guid.NewGuid().ToString("N"));
        string sourceHash;
        using (var archive = File.OpenRead(LocalPvf))
            sourceHash = Convert.ToHexString(SHA256.HashData(archive));
        using var provider = new PvfResourceProvider(LocalPvf, LocalProfile, cache, sourceHash, budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog = new LocalCommerceCatalog(provider);
        catalog.Prepare();
        var character = new LocalCharacter(1, 0, "Shop", 0, 25, 0, 1, new LocalCharacterStats(ImmutableDictionary<string, long>.Empty), 38, 0, 0, 0, 0, 0, new string('A', 64));
        var room = new LocalDungeonRoom(0, 1, 38039, []) { NpcTemplates = ImmutableHashSet.Create(1054u) };
        var definition = new LocalDungeonDefinition(DungeonId, 1, 0, 9, 1, room) { ResourceHash = new string('C', 64) };
        var offer = catalog.ResolveDungeonNpc(character, definition, room, 1054, 1006, 10092741);
        Check.Equal(0u, offer.UnitPrice);
        Check.Equal(1, offer.Materials.Length);
        Check.Equal(10092845u, offer.Materials[0].TemplateId);
        Check.Equal(10u, offer.Materials[0].Count);
        Check.True(offer.Purchase is not null);
        return Task.CompletedTask;
    }

    private static Task LostLandBoxTables()
    {
        string root = @"D:\DNF\110CN\DNF_SEASON4_OB_V34.3.1.2_Full\script";
        string dungeon = File.ReadAllText(Path.Combine(root, @"dungeon\fun_test\fun_test2.dgn"));
        var tables = LocalDungeonCatalog.ParseLostLandItemTables(dungeon);
        Check.True(LocalDungeonCatalog.LostLandDropHash(dungeon).Length == 64);
        Check.True(tables.Single(table => table.Index == 0).Rows.Any(row => row.ItemId == 10092845));
        Check.True(tables.Single(table => table.Index == 1).Rows.Any(row => row.ItemId == 10092845));
        Check.True(tables.Where(table => table.Index >= 2).All(table => table.Rows.All(row => row.ItemId != 10092845)));
        var room = new LocalDungeonRoom(0, 0, 11228, []);
        var jungle = LocalDungeonCatalog.AttachLostLandObjects(room, File.ReadAllText(Path.Combine(root, @"map\forgotten_land_jungle\forgotten_land_jungle9.map")), tables);
        Check.True(jungle.LostLandObjectDrops.Any(drop => drop.Code == 37224 && drop.TableIndexes.Contains(0)));
        Check.True(LocalLostLandObjectDrops.BoxTables(jungle).SequenceEqual([0, 1, 2]));
        Check.True(jungle.PassiveObjectCodes.Contains(37224u));
        var hidden = LocalDungeonCatalog.AttachLostLandObjects(room, File.ReadAllText(Path.Combine(root, @"map\forgotten_land_Hiden\forgotten_land_Hiden1.map")), tables);
        Check.Equal(2, hidden.LostLandObjectDrops.Count(drop => drop.Code == 37224));
        Check.True(hidden.LostLandObjectDrops.Select(drop => drop.ObjectIndex).SequenceEqual([0, 1]));
        var shared = LocalDungeonCatalog.AttachLostLandObjects(room, File.ReadAllText(Path.Combine(root, @"map\forgotten_land\forgotten_land_2.map")), tables);
        Check.Equal(1, shared.LostLandObjectDrops.Count(drop => drop.Code == 37271));
        var listed = new Dictionary<uint, string>();
        string[] list = File.ReadAllLines(Path.Combine(root, @"list\map.lst"));
        for (int i = 0; i + 1 < list.Length; i++)
            if (uint.TryParse(list[i].Trim(), out uint listedId) && list[i + 1].Trim().StartsWith('`'))
                listed[listedId] = list[i + 1].Trim().Trim('`');
        int attached = 0;
        foreach (System.Text.RegularExpressions.Match block in System.Text.RegularExpressions.Regex.Matches(dungeon, @"\[map specification\](.*?)\[/map specification\]", System.Text.RegularExpressions.RegexOptions.Singleline))
            foreach (System.Text.RegularExpressions.Match row in System.Text.RegularExpressions.Regex.Matches(block.Groups[1].Value, @"(?m)^\s*\d+\s+\d+\s+(\d+)"))
            {
                uint mapId = uint.Parse(row.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                string mapText = File.ReadAllText(Path.Combine(root, listed[mapId].Replace('/', Path.DirectorySeparatorChar)));
                LocalDungeonCatalog.AttachLostLandObjects(room, mapText, tables);
                attached++;
            }
        Check.True(attached >= 86);
        return Task.CompletedTask;
    }

    private static Task LostLandLiveSeal()
    {
        const int budget = 8 * 1024 * 1024;
        string cache = Path.Combine(Program.Work, "cache-lost-land-seal-" + Guid.NewGuid().ToString("N"));
        string sourceHash;
        using (var archive = File.OpenRead(LocalPvf))
            sourceHash = Convert.ToHexString(SHA256.HashData(archive));
        using var provider = new PvfResourceProvider(LocalPvf, LocalProfile, cache, sourceHash,
            budgetPolicy: ResourceBudgetPolicy.Client110);
        var texts = new CommerceResourceTexts(provider);
        string? crystalPath = texts.TryResolve("stackable", 10092845);
        Check.True(crystalPath is not null, "stackable index has no 10092845");
        string crystalText = texts.Text(crystalPath!);
        LocalItemTemplate parsed;
        try
        {
            parsed = LocalPvfItemTemplates.Parse(10092845, false, crystalText, new string('A', 64), isClient110: true);
        }
        catch (Exception ex)
        {
            Check.True(false, "Parse 10092845: " + ex.GetType().Name + " " + ex.Message);
            return Task.CompletedTask;
        }
        Check.True(LocalItemRules.ValidTemplate(parsed), "Parsed blue crystal is not a valid stackable");
        var items = new LocalPvfItemTemplates(provider);
        var live = items.Get(10092845);
        Check.True(live is not null, "Get(10092845) returned null after a successful parse");

        var dungeons = provider.ReadIndex("dungeon", budget);
        var maps = provider.ReadIndex("map", budget);
        var monsters = provider.ReadIndex("monster", budget);
        Check.True(dungeons.Entries.TryGetValue(DungeonId, out string? dungeonPath), "dungeon 4000 is not indexed");
        string dungeonText = provider.ReadText(dungeonPath!, budget);
        var definition = LocalDungeonCatalog.ParseDefinition(DungeonId, dungeonText,
            map => maps.Entries.TryGetValue(map, out string? mapPath)
                ? provider.ReadDungeonMapText(mapPath, budget)
                : throw new InvalidDataException("Lost Land map is not indexed: " + map),
            code => monsters.Entries.ContainsKey(code),
            isClient110: true);
        Check.True(definition is not null && !definition.LostLandItemTables.IsDefaultOrEmpty, "Live dungeon 4000 has no special item tables");
        var hidden = definition!.Rooms.Single(room => room.MapId == 11214);
        Check.True(hidden.LostLandObjectDrops.Count(drop => drop.Code == 37224) == 2, "Live map 11214 is missing both boxes");
        var run = LocalDungeonState.Empty with
        {
            Definition = definition,
            Room = hidden,
            RunId = Guid.Parse("22222222-2222-2222-2222-222222222222")
        };
        var sealedRoom = LocalLostLandObjectDrops.SealRoom(run, hidden, 1, items.Get);
        Check.True(sealedRoom.GroundDrops.Count >= 1,
            "Live seal produced no ground drops from " + hidden.LostLandObjectDrops.Length + " objects and "
            + definition.LostLandItemTables.Length + " tables");
        return Task.CompletedTask;
    }

    private static async Task FollowNativeDoors()
    {
        string cache = Path.Combine(Program.Work, "cache-lost-land-" + Guid.NewGuid().ToString("N"));
        string sourceHash;
        using (var archive = File.OpenRead(PvfPath))
            sourceHash = Convert.ToHexString(SHA256.HashData(archive));
        using var provider = new PvfResourceProvider(PvfPath, ProfilePath, cache, sourceHash,
            budgetPolicy: ResourceBudgetPolicy.Client110);
        var quests = new LocalQuestCatalog(provider);
        quests.Prepare([13610, 13613]);
        var towns = new LocalTownRoutes(provider);
        Check.Equal(Gate, towns.DungeonGate(40, 0).GetValueOrDefault());
        var catalog = new LocalDungeonCatalog(provider, quests);
        var quest = quests.Get(QuestId)!;
        Check.True(quest is { Kind: LocalQuestKind.HuntEnemy, UnsupportedReason: null });
        await using var fixture = await QuestCinematicTests.Fixture.Create("110-lost-land-13610", catalog: quests);
        await fixture.Position(40, 0, 657, 242);
        var character = fixture.Account.Selected! with { Level = quest.MinimumLevel };
        await fixture.Save(character with
        {
            Gameplay = character.Gameplay with
            {
                Quests = LocalQuestState.Empty with { Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(13613, 1) }
            }
        });
        await fixture.Apply(new LocalQuestAcceptCommand(QuestId), LocalGameplayStatus.Accepted);
        var selected = catalog.GetForCharacter(Gate, DungeonId, fixture.Account.Selected!, 0, [], 0);
        Check.True(selected is { MazeIndex: 0, EntryFatigueCost: 0, RoomFatigueCost: 0, AllowMoveWithLivingMonsters: true });
        Check.Equal(11200u, selected!.Start.MapId);
        Check.Equal(((byte)1, (byte)9), (selected.BossX, selected.BossY));
        provider.FlushPreparationCache();
        using (var warmProvider = new PvfResourceProvider(PvfPath, ProfilePath, cache, sourceHash,
            budgetPolicy: ResourceBudgetPolicy.Client110))
        {
            var warmQuests = new LocalQuestCatalog(warmProvider);
            warmQuests.Prepare([13610, 13613]);
            long hitsBefore = warmProvider.PreparationCacheInfo.Hits;
            var warmCatalog = new LocalDungeonCatalog(warmProvider, warmQuests);
            var warmed = warmCatalog.GetForCharacter(Gate, DungeonId, fixture.Account.Selected!, 0, [], 0);
            Check.True(warmed is { EntryFatigueCost: 0, RoomFatigueCost: 0 });
            Check.Equal(86, warmed!.Rooms.Length);
            Check.Equal(selected.ResourceHash, warmed.ResourceHash);
            Check.True(warmProvider.PreparationCacheInfo.Hits > hitsBefore, "The second catalog did not use the flushed preparation cache");
        }

        var progression = new LocalProgressionCatalog(provider);
        progression.Prepare([0]);
        var navigation = new LocalDungeonExecutor(fixture.EntryStore, towns, catalog,
            new FoundationExecutor(), fixture.AssetsStore, quests, true);
        var combat = new LocalDungeonCombatExecutor(fixture.AssetsStore, quests, progression,
            new ZeroExperience(), new FoundationExecutor(), enabled: true);
        var items = new LocalPvfItemTemplates(provider);
        var claim = new LocalQuestsExecutor(fixture.AssetsStore, quests, progression, items.Get,
            new FoundationExecutor(), delegatedCombat: true);
        LocalDungeonState run = LocalDungeonState.Empty;
        CommandContext Context() => new(fixture.Account.OwnerGuid, new(true, 0, null,
            ImmutableDictionary<Type, IModuleState>.Empty.Add(typeof(LocalAccountSnapshot), fixture.Account)
                .Add(typeof(LocalAssetsSnapshot), fixture.Assets).Add(typeof(LocalDungeonState), run)));
        IModuleOutcome Apply(CommandEffect effect)
        {
            using var prepared = effect.Prepared;
            Check.True(prepared?.Commit() is null);
            var outcome = (prepared?.Success ?? effect).Outcome!;
            foreach (var state in outcome.StateChanges)
            {
                if (state is LocalDungeonState changedRun) run = changedRun;
                if (state is LocalAccountSnapshot account) fixture.Account = account;
                if (state is LocalAssetsSnapshot assets) fixture.Assets = assets;
            }
            return outcome;
        }
        async Task Navigate(SessionCommand command, LocalDungeonStatus expected)
        {
            var outcome = (LocalDungeonOutcome)Apply(await navigation.ExecuteAsync(command, Context(), default));
            Check.True(outcome.Result == expected, $"{command}: expected {expected}, got {outcome.Result} ({outcome.Reason})");
        }
        uint Remaining() => LocalQuestsRules.Remaining(fixture.Account.Selected!, fixture.Assets, quest, quests, inDungeon: true);
        var fatigue = fixture.Account.Selected!.Gameplay.Progression.Fatigue;
        await Navigate(new LocalDungeonSelectCommand(DungeonId), LocalDungeonStatus.SelectorOpened);
        await Navigate(new LocalDungeonEnterCommand(DungeonId, true, QuestId), LocalDungeonStatus.EntryStarted);
        await Navigate(new LocalDungeonLoadedCommand(), LocalDungeonStatus.Loaded);
        Check.Equal(11200u, run.Scene!.MapId);
        var runId = run.RunId;
        var startTime = run.StartedAtTimestamp;
        Check.True(startTime > 0);
        Check.Equal(1u, Remaining());
        await Navigate(new LocalDungeonMoveCommand(2, 0), LocalDungeonStatus.Rejected);
        Check.Equal(11200u, run.Scene.MapId);
        (byte X, byte Y)[] doors =
        [
            (8, 6), (8, 7), (7, 7), (6, 7), (6, 6), (5, 6), (5, 5), (4, 5),
            (4, 4), (4, 3), (4, 2), (4, 1), (4, 0), (3, 0), (2, 0)
        ];
        foreach (var door in doors)
        {
            await Navigate(new LocalDungeonMoveCommand(door.X, door.Y), LocalDungeonStatus.RoomStarted);
            await Navigate(new LocalDungeonLoadedCommand(), LocalDungeonStatus.Loaded);
            Check.Equal(door, (run.Scene!.X, run.Scene.Y));
            Check.Equal(runId, run.RunId);
            Check.Equal(startTime, run.StartedAtTimestamp);
            Check.Equal(fatigue, fixture.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.True(!run.DungeonCleared);
            Check.Equal(1u, Remaining());
        }

        var room = run.Scene!;
        Check.Equal(TargetMap, room.MapId);
        int index = room.Monsters.IndexOf(room.Monsters.Single(actor => actor.Code == Medeia));
        uint actorId = checked((uint)(LocalDungeonNavigation.ActorBase(run with { Room = room }) + index));
        ushort owner = fixture.Account.Selected!.Id;
        byte[] body = new byte[74];
        BinaryPrimitives.WriteUInt32LittleEndian(body, actorId);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), owner);
        var death = new LocalDungeonDeathCommand(actorId, owner, body.ToImmutableArray());
        var killed = (LocalDungeonCombatOutcome)Apply(await combat.ExecuteAsync(death, Context(), default));
        Check.True(killed.Result == LocalDungeonCombatStatus.Accepted && killed.QuestChanged, killed.Reason ?? "Medeia did not progress the quest");
        Check.True(!killed.DungeonClearCommitted);
        Check.Equal(startTime, run.StartedAtTimestamp);
        Check.Equal(0u, Remaining());
        var repeated = await combat.ExecuteAsync(death, Context(), default);
        using var replay = repeated.Prepared;
        Check.True(replay is null);
        Check.Equal(0u, Remaining());

        var completed = (LocalGameplayOutcome)Apply(await claim.ExecuteAsync(new LocalQuestCompleteCommand(QuestId), Context(), default));
        Check.True(completed.Result == LocalGameplayStatus.Completed, completed.Reason ?? "Q13610 turn-in failed");
        Check.Equal((byte)1, fixture.Account.Selected!.Gameplay.Quests.Cleared.GetValueOrDefault(QuestId));
    }

    private sealed class ZeroExperience : ILocalDungeonExperienceCatalog
    {
        public string Hash { get; } = new('A', 64);
        public uint Reward(uint monsterLevel, uint characterLevel, uint type, decimal multiplier) => 0;
    }
}

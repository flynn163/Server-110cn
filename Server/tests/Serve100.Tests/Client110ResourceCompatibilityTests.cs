using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110ResourceCompatibilityTests
{
    private static readonly string SampleHash = new('A', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Dungeon Noire/WhiteNight cinematic layers propagate isClient110 AIC tag while keeping 100-cap strict",
            NoireAndWhiteNightCinematicAicLayerPropagation);
        yield return ("110CN Mileage & BattlePass experience resources accept [icon marks] and skip single unsupported items only on Client110",
            MileageAndBattlePassIconMarksAndPerItemSkip);
        yield return ("110CN Archer sbow legacy required skill 35 parses via 32-bit job mask and preserves strict job/token checks",
            ArcherSbowLegacySkill35AndStrictFamilyCheck);
        yield return ("110CN Rune synthesis skips official skillIndex errata and Archer rows while keeping 100-cap strict",
            RuneSynthesisClient110SkipsErrataAndArcherWhileKeeping100Strict);
        yield return ("110CN Equipment texture skips one-way groups and allows optional [change material] cost block only on Client110",
            EquipmentTextureClient110OneWayGroupAndChangeMaterialCost);
        yield return ("110CN Host C707 remote fatigue-mileage UI shop 400001265 projects empty 6-table counts while unknown NPC stays rejected",
            ShopPurchaseCountC707RemoteFatigueMileageNpc400001265);
        yield return ("110CN 2023 Labor/Summer/Autumn packages, sub-boxes, collect boxes (#14/#15/#16), NPC paths and shops stay isolated from 100-cap",
            Festival2023PackagesBoxesCollectBoxesAndNpcShopsContract);
        yield return ("110CN 2023 Labor/Summer/Autumn multi-buy rewards match official tiers and tails",
            Festival2023MultiBuyRewardsMatchOfficialTiersAndTails);
        yield return ("110CN Archer cash package 490713193 and nested cash package 490713194 open from GM and legacy templates",
            ArcherCashPackage490713193AndNestedPackageOpenContract);
        yield return ("110CN cloud audit fixes: C5 padded create options, 490033768 empty duplicate categories, Danjin box TradePolicy alignment and 490033836 Storm Wrath reset ticket",
            CloudAudit20261207FixesContract);
        yield return ("110CN raid ticket boxes: duplicate [value] (Siroco/Ozma gold boxes), selection [raid booster item], [upgrade ticket group no] and [variable need material] stay isolated from 100-cap",
            RaidTicketBoxes110CompatibilityContract);
    }

    private static Task NoireAndWhiteNightCinematicAicLayerPropagation()
    {
        // White Night (dungeon 24, maze 2, map 53480 -> layered 53501 with [cinematic] AIC rows)
        const string whiteNightDgn = """
[minimum required level]
1
[basis level]
20
[experience increasing point]
1
[maze info]
[size]
1 1
[greed]
`A`
[start map]
0 0
[/start map]
[boss map]
0 0
[/boss map]
[map specification]
`map` 0 0 1000
[/map specification]
[maze info]
[size]
1 1
[greed]
`A`
[start map]
0 0
[/start map]
[boss map]
0 0
[/boss map]
[map specification]
`map` 0 0 1000
[/map specification]
[maze info]
[quest connection]
0 3204 -1
[size]
1 1
[greed]
`A`
[start map]
0 0
[/start map]
[boss map]
0 0
[/boss map]
[map specification]
`map` 0 0 53480
`layered` 0 0 53501
[/map specification]
""";
        const string baseMap53480 = """
[monster]
[/monster]
""";
        const string cinematicLayer53501 = """
[ai character]
55423 100 200 0 `[character]` `[cinematic]` `[normal]` 1 0
2010 150 200 0 `[character]` `[cinematic]` `[normal]` 1 0
[/ai character]
""";
        string ReadWhiteNightMap(uint mapId) => mapId switch
        {
            53480 => baseMap53480,
            53501 => cinematicLayer53501,
            _ => throw new InvalidDataException("Unexpected map " + mapId)
        };

        Check.Throws<InvalidDataException>(() => LocalDungeonCatalog.ParseDefinition(
            24, whiteNightDgn, ReadWhiteNightMap, static _ => true, mazeIndex: 2, mainline: true,
            knownAic: static code => code is 55423 or 2010, isClient110: false));

        var parsedWhiteNight = LocalDungeonCatalog.ParseDefinition(
            24, whiteNightDgn, ReadWhiteNightMap, static _ => true, mazeIndex: 2, mainline: true,
            knownAic: static code => code is 55423 or 2010, isClient110: true)!;
        Check.True(parsedWhiteNight.Start.CinematicLayer is not null, "White Night cinematic layer must be prepared");
        Check.Equal(2, parsedWhiteNight.Start.CinematicLayer!.Companions.Length);
        Check.Equal(55423u, parsedWhiteNight.Start.CinematicLayer.Companions[0].Code);
        Check.Equal(2010u, parsedWhiteNight.Start.CinematicLayer.Companions[1].Code);

        // Noire (dungeon 239, maze 2, x=5 y=0 map 70168 -> layered 70171 with [cinematic] AIC 6517)
        const string noireDgn = """
[minimum required level]
1
[basis level]
50
[experience increasing point]
1
[maze info]
[size]
1 1
[greed]
`A`
[start map]
0 0
[/start map]
[boss map]
0 0
[/boss map]
[map specification]
`map` 0 0 1000
[/map specification]
[maze info]
[size]
1 1
[greed]
`A`
[start map]
0 0
[/start map]
[boss map]
0 0
[/boss map]
[map specification]
`map` 0 0 1000
[/map specification]
[maze info]
[quest connection]
0 3275 -1
[size]
6 1
[greed]
`B` `C` `C` `C` `C` `D`
[start map]
0 0
[/start map]
[boss map]
5 0
[/boss map]
[map specification]
`map` 0 0 70163
`map` 1 0 70164
`map` 2 0 70165
`map` 3 0 70166
`map` 4 0 70167
`boss` 5 0 70168
`layered` 5 0 70171
[/map specification]
""";
        const string noireBase70168 = """
[monster]
70150 1 0 300 200 0 1 1 `[fixed]` `[dummy]` `[boss]`
[/monster]
""";
        const string noireLayer70171 = """
[monster]
70150 1 0 300 200 0 1 1 `[fixed]` `[boss]`
[/monster]
[ai character]
6517 200 200 0 `[character]` `[cinematic]` `[normal]` 1 0
[/ai character]
""";
        string ReadNoireMap(uint mapId) => mapId switch
        {
            70168 => noireBase70168,
            70171 => noireLayer70171,
            _ => "[monster]\n[/monster]\n"
        };

        Check.Throws<InvalidDataException>(() => LocalDungeonCatalog.ParseDefinition(
            239, noireDgn, ReadNoireMap, static code => code == 70150, mazeIndex: 2, mainline: true,
            knownAic: static code => code == 6517, isClient110: false));

        var parsedNoire = LocalDungeonCatalog.ParseDefinition(
            239, noireDgn, ReadNoireMap, static code => code == 70150, mazeIndex: 2, mainline: true,
            knownAic: static code => code == 6517, isClient110: true)!;
        var bossRoom = parsedNoire.Rooms.Single(r => r.X == 5 && r.Y == 0);
        Check.True(bossRoom.CinematicLayer is not null, "Noire cinematic layer must be prepared");
        Check.Equal(1, bossRoom.CinematicLayer!.Companions.Length);
        Check.Equal(6517u, bossRoom.CinematicLayer.Companions[0].Code);
        return Task.CompletedTask;
    }

    private static Task MileageAndBattlePassIconMarksAndPerItemSkip()
    {
        const string mileageValid110 = """
[name]
`[每周]100积分礼袋`
[minimum level]
1
[usable job]
`[all]`
[/usable job]
[attach type]
`[account]`
[stackable type]
`[waste]` 0
[icon]
`Item/stackable/cash_cn_2.img` 597
[icon marks]
`Item/IconMark.img` 347
[/icon marks]
[item group name]
`etc`
[cool time]
1000
[action type]
`[add mileage]` 100
[/action type]
[action usable place]
`[village]` `[seria room]`
[/action usable place]
[use action packet]
1
[impossible contents]
`ban redeemitem`
[/impossible contents]
[daily delete item]
1
""";
        const string mileageUnsupported110 = """
[name]
`异常积分道具`
[minimum level]
1
[usable job]
`[all]`
[/usable job]
[attach type]
`[trade]`
[stackable type]
`[waste]` 0
[action type]
`[add mileage]` 50
[/action type]
[action usable place]
`[village]`
[/action usable place]
[use action packet]
1
""";
        Check.Throws<InvalidDataException>(() => LocalMileageResources.Parse(490714118, mileageValid110, SampleHash, isClient110: false));
        Check.Throws<InvalidDataException>(() => LocalMileageResources.Parse(490714118, mileageValid110.Replace("[/icon marks]\n", ""), SampleHash, isClient110: true));
        var parsedMileage = LocalMileageResources.Parse(490714118, mileageValid110, SampleHash, isClient110: true);
        Check.Equal(100, parsedMileage.Amount);
        Check.True(parsedMileage.Template.DailyDeletion);

        var mileageTexts = new CommerceResourceTexts(
            new Dictionary<string, string>
            {
                ["stackable/490714118.stk"] = mileageValid110,
                ["stackable/490714119.stk"] = mileageUnsupported110
            },
            new Dictionary<string, IReadOnlyDictionary<long, string>>
            {
                ["stackable"] = new Dictionary<long, string>
                {
                    [490714118] = "stackable/490714118.stk",
                    [490714119] = "stackable/490714119.stk"
                }
            });
        var mileageStrict = new LocalMileageResources(mileageTexts);
        Check.Throws<InvalidDataException>(() => mileageStrict.Prepare([490714118u, 490714119u], isClient110: false));
        var mileage110 = new LocalMileageResources(mileageTexts);
        Check.Equal(1, mileage110.Prepare([490714118u, 490714119u], isClient110: true));
        Check.True(mileage110.GetMileageItem(490714118) is not null);
        Check.True(mileage110.GetMileageItem(490714119) is null);

        const string bpValid110 = """
[name]
`[助力]阿拉德探险日志 (50)`
[minimum level]
1
[usable job]
`[all]`
[/usable job]
[attach type]
`[account]`
[stackable type]
`[waste]` 0
[icon]
`Item/stackable/cash_cn_2.img` 320
[icon marks]
`Item/IconMark.img` 342
[/icon marks]
[purchase limit]
`account` `weekly` 1
[/purchase limit]
[need material]
10001 5
[/need material]
[use action packet]
1
[action type]
`[battle pass exp up]` 50
[/action type]
[action usable place]
`[village]` `[seria room]` `[dont use assult]`
[/action usable place]
[stack limit]
1
[impossible contents]
`ban redeemitem`
[/impossible contents]
[daily delete item]
1
""";
        const string bpUnsupported110 = """
[name]
`异常探险日志`
[minimum level]
1
[usable job]
`[all]`
[/usable job]
[attach type]
`[account]`
[stackable type]
`[waste]` 0
[unknown battlepass tag]
1
[use action packet]
1
[action type]
`[battle pass exp up]` 10
[/action type]
[action usable place]
`[village]`
[/action usable place]
""";
        Check.Throws<InvalidDataException>(() => LocalBattlePassExperienceResources.Parse(490709596, bpValid110, SampleHash, isClient110: false));
        Check.Throws<InvalidDataException>(() => LocalBattlePassExperienceResources.Parse(490709596, bpValid110.Replace("[/icon marks]\n", ""), SampleHash, isClient110: true));
        var parsedBp = LocalBattlePassExperienceResources.Parse(490709596, bpValid110, SampleHash, isClient110: true);
        Check.Equal(50, parsedBp.Amount);
        Check.True(parsedBp.Template.DailyDeletion);

        var bpTexts = new CommerceResourceTexts(
            new Dictionary<string, string>
            {
                ["stackable/490709596.stk"] = bpValid110,
                ["stackable/490709597.stk"] = bpUnsupported110
            },
            new Dictionary<string, IReadOnlyDictionary<long, string>>
            {
                ["stackable"] = new Dictionary<long, string>
                {
                    [490709596] = "stackable/490709596.stk",
                    [490709597] = "stackable/490709597.stk"
                }
            });
        var bpStrict = new LocalBattlePassExperienceResources(bpTexts);
        Check.Throws<InvalidDataException>(() => bpStrict.Prepare([490709596u, 490709597u], isClient110: false));
        var bp110 = new LocalBattlePassExperienceResources(bpTexts);
        Check.Equal(1, bp110.Prepare([490709596u, 490709597u], isClient110: true));
        Check.True(bp110.GetBattlePassExperienceItem(490709596) is not null);
        Check.True(bp110.GetBattlePassExperienceItem(490709597) is null);
        return Task.CompletedTask;
    }

    private static Task ArcherSbowLegacySkill35AndStrictFamilyCheck()
    {
        const string archerSbow = """
[name]
`妖歌曼舞`
[grade]
106
[rarity]
4
[usable job]
`[archer]`
[/usable job]
[attach type]
`[trade]`
[minimum level]
100
[equipment type]
`[weapon]` 24
[durability]
45
[item group name]
`sbow`
[required skill]
35
""";
        LocalItemRequirementToken[] skill35Tokens =
        [
            new(3, 0, "[required skill]"),
            new(0, 35)
        ];

        var template = LocalGhentSpecialRewardCatalog.ParseTemplate(117000125, true, archerSbow, SampleHash, skill35Tokens);
        Check.Equal(117000125u, template.TemplateId);
        Check.Equal(LocalItemKind.Weapon, template.Kind);
        Check.Equal(ushort.MaxValue, template.UsableJobs);
        Check.True(LocalItemRules.ValidTemplate(template), "Parsed Archer sbow template must pass LocalItemRules.ValidTemplate");

        // Strict negative regressions:
        // 1) Non-Archer job cannot use skill 35
        Check.Throws<InvalidDataException>(() => LocalPvfItemTemplates.Parse(
            117000125, true, archerSbow.Replace("`[archer]`", "`[swordman]`"), SampleHash, skill35Tokens));
        // 2) Archer cannot use swordman skill 33
        Check.Throws<InvalidDataException>(() => LocalPvfItemTemplates.Parse(
            117000125, true, archerSbow.Replace("[required skill]\n35", "[required skill]\n33"), SampleHash,
            [new(3, 0, "[required skill]"), new(0, 33)]));
        // 3) Missing native I32 token still rejected
        Check.Throws<InvalidDataException>(() => LocalPvfItemTemplates.Parse(
            117000125, true, archerSbow, SampleHash, tokens: null));
        // 4) Mismatched native I32 token still rejected
        Check.Throws<InvalidDataException>(() => LocalPvfItemTemplates.Parse(
            117000125, true, archerSbow, SampleHash, [new(3, 0, "[required skill]"), new(0, 34)]));
        return Task.CompletedTask;
    }

    private static Task RuneSynthesisClient110SkipsErrataAndArcherWhileKeeping100Strict()
    {
        static string Talisman(string job, int grow, int skill, int rarity = 3, bool exile = false)
            => $"[name]\n`Talisman`\n[equipment type]\n`[talisman]` 16\n[grade]\n97\n[rarity]\n{rarity}\n[minimum level]\n{(exile ? 100 : 95)}\n"
               + $"[usable job]\n`[{job}]`\n[/usable job]\n[useable growtype]\n{grow}\n[/useable growtype]\n[rune skillIndex]\n{skill}\n[attach type]\n`[trade]`\n"
               + (exile ? "[talisman group]\n`exile`\n" : "");

        static string Stone(string job, int grow, int skill, string camp, int rarity)
            => $"[name]\n`Stone`\n[stackable type]\n`[rune]` 0\n[attach type]\n`[trade]`\n[grade]\n95\n[rarity]\n{rarity}\n"
               + $"[minimum level]\n{(rarity == 3 ? 100 : 95)}\n[usable job]\n`[{job}]`\n[/usable job]\n"
               + $"[usable first growtype]\n{grow}\n[/usable first growtype]\n[rune skillIndex]\n{skill}\n"
               + $"[rune option]\n`{camp}` {rarity}\n[equipment parameter]\n[skill data up]\n`[{job}]` {skill} `[all]` `[skill attack data]` 0 `%` 5\n[/skill data up]\n[/equipment parameter]\n";

        string[] camps = ["terracotta", "circlemage", "guardians", "antiquitylibrary", "secondpact"];
        var texts = new Dictionary<string, string>();
        var equIndex = new Dictionary<long, string>();
        var stkIndex = new Dictionary<long, string>();

        // Valid swordman talisman row (2 candidates)
        texts["equipment/100400001.equ"] = Talisman("swordman", 1, 9, rarity: 2);
        texts["equipment/100400002.equ"] = Talisman("swordman", 1, 9, rarity: 3);
        equIndex[100400001] = "equipment/100400001.equ";
        equIndex[100400002] = "equipment/100400002.equ";

        // Official 110CN errata row: runebook says at gunner grow 2 skill 406, while 100401144 has skill 71
        texts["equipment/100400074.equ"] = Talisman("at gunner", 2, 406, rarity: 2);
        texts["equipment/100400379.equ"] = Talisman("at gunner", 2, 406, rarity: 3);
        texts["equipment/100400717.equ"] = Talisman("at gunner", 2, 406, rarity: 2, exile: true);
        texts["equipment/100401144.equ"] = Talisman("at gunner", 2, 71, rarity: 3, exile: true);
        equIndex[100400074] = "equipment/100400074.equ";
        equIndex[100400379] = "equipment/100400379.equ";
        equIndex[100400717] = "equipment/100400717.equ";
        equIndex[100401144] = "equipment/100401144.equ";

        // 20 valid swordman rune stones (5 camps * 4 rarities)
        var swordmanStoneIds = new List<long>();
        long nextStoneId = 10310001;
        foreach (string camp in camps)
        {
            for (int rarity = 0; rarity <= 3; rarity++)
            {
                long id = nextStoneId++;
                string path = $"stackable/{id}.stk";
                texts[path] = Stone("swordman", 1, 9, camp, rarity);
                stkIndex[id] = path;
                swordmanStoneIds.Add(id);
            }
        }
        var archerStoneIds = Enumerable.Range(10320001, 20).Select(x => (long)x).ToList();

        texts["etc/runebook.etc"] =
            "[talisman skill info]\n`[swordman]` 1 9 100400001 100400002\n[/talisman skill info]\n"
            + "[talisman skill info]\n`[at gunner]` 2 406 100400074 100400379 100400717 100401144\n[/talisman skill info]\n"
            + "[talisman skill info]\n`[archer]` 1 50 100401491 100401484 100401472 100401473\n[/talisman skill info]\n"
            + $"[rune skill info]\n`[swordman]` 1 9 {string.Join(' ', swordmanStoneIds)}\n[/rune skill info]\n"
            + $"[rune skill info]\n`[archer]` 1 50 {string.Join(' ', archerStoneIds)}\n[/rune skill info]\n";

        var resources = new CommerceResourceTexts(
            texts,
            new Dictionary<string, IReadOnlyDictionary<long, string>>
            {
                ["equipment"] = equIndex,
                ["stackable"] = stkIndex
            });

        // 100-cap strict mode must reject errata / archer rows
        var strictCatalog = new LocalRuneGiftCatalog(resources);
        Check.Throws<InvalidDataException>(() => strictCatalog.PrepareSynthesisCandidates(isClient110: false));

        // 110CN mode skips the single mismatched 100401144 and Archer rows, keeping 5 valid talismans + 20 valid stones
        var client110Catalog = new LocalRuneGiftCatalog(resources);
        var candidates = client110Catalog.PrepareSynthesisCandidates(isClient110: true);
        Check.Equal(25, candidates.Length);
        Check.True(candidates.Any(c => c.TemplateId == 100400001));
        Check.True(candidates.Any(c => c.TemplateId == 100400074));
        Check.True(!candidates.Any(c => c.TemplateId == 100401144), "Mismatched skillIndex errata candidate must be skipped");
        Check.True(!candidates.Any(c => c.TemplateId == 100401491), "Archer talisman row must be skipped");
        Check.Equal(20, candidates.Count(c => c.Group == 0));
        return Task.CompletedTask;
    }

    private static Task EquipmentTextureClient110OneWayGroupAndChangeMaterialCost()
    {
        const string validGroup = "[group]\n[input]\n100\n[output]\n100 101 102 103 104\n[/output]\n[/group]\n";
        const string oneWayGroup = "[group]\n[input]\n100051155\n[output]\n100050927 100060769 100070710 100080733 100090535\n[/output]\n[/group]\n";
        string costs100 = string.Concat(Enumerable.Range(0, 5).Select(index =>
            $"[cost]\n[texture]\n{index}\n[material]\n0 500000 {3137 + index} 80 10327281 250\n[/material]\n[/cost]\n"));
        string costs110 = string.Concat(Enumerable.Range(0, 5).Select(index =>
            $"[cost]\n[texture]\n{index}\n[material]\n0 500000 {3137 + index} 80 10327281 250\n[/material]\n[change material]\n2 10099775 1\n[/change material]\n[/cost]\n"));

        // 100-cap strict rejects both one-way group and [change material]
        Check.Throws<InvalidDataException>(() => LocalEquipmentCraftCatalog.ParseTextureRules(validGroup + oneWayGroup + costs100, SampleHash));
        Check.Throws<InvalidDataException>(() => LocalEquipmentCraftCatalog.ParseTextureRules(validGroup + costs110, SampleHash));

        // 110CN accepts [change material] and skips one-way group while preserving valid bidirectional groups
        var parsed = LocalEquipmentCraftCatalog.ParseTextureRules(validGroup + oneWayGroup + costs110, SampleHash, isClient110: true);
        Check.Equal(1, parsed.Groups.Count);
        Check.True(parsed.Groups.ContainsKey(100));
        Check.True(!parsed.Groups.ContainsKey(100051155));
        Check.Equal(5, parsed.Costs.Count);
        Check.Equal(500000L, parsed.Costs[0].Gold);
        Check.Equal(80u, parsed.Costs[0].Materials[3137]);
        Check.Equal(250u, parsed.Costs[0].Materials[10327281]);

        // Unclosed [change material] or unknown extra cost field still rejected even in 110CN
        Check.Throws<InvalidDataException>(() => LocalEquipmentCraftCatalog.ParseTextureRules(
            validGroup + costs110.Replace("[/change material]\n", ""), SampleHash, isClient110: true));
        return Task.CompletedTask;
    }

    private sealed class RejectShopQueryExecutor(LocalAccountSnapshot account) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is LocalFateExchangeQueryCommand)
            {
                return ValueTask.FromResult(new CommandEffect(
                    "LocalCommerce",
                    new LocalFateExchangeQueryOutcome(
                        LocalFateExchangeQueryStatus.Rejected,
                        account,
                        [],
                        "NPC has no visible qualified shop in the current area/story phase")));
            }
            return ValueTask.FromResult(new CommandEffect("Noop"));
        }
    }

    private static async Task ShopPurchaseCountC707RemoteFatigueMileageNpc400001265()
    {
        var character = new LocalCharacter(
            1, 0, "SERIA", 0, 110, 1700000000u, 1,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty),
            38, 1, 561, 234, 5, 3, SampleHash);
        await using var session = new GameSession(8, new RejectShopQueryExecutor(
            new LocalAccountSnapshot("local", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [character], character)));

        var sent = new List<WirePacket>();
        var records = new List<(string Outcome, string? Detail)>();
        var context = new RouteContext(
            session,
            (raw, _) =>
            {
                sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (outcome, detail) =>
            {
                records.Add((outcome, detail));
                return ValueTask.CompletedTask;
            })
        {
            Client110Bridge = true
        };

        var registry = new RouteRegistry(Client110MallGiftModule.Routes([]));
        Check.True(registry.TryGet(new(
            TransportKind.Game,
            PacketDirection.ClientToServer,
            LocalEntryPackets.RequestClass,
            Client110MallGiftPackets.ShopPurchaseCountOpcode), out var handler),
            "ShopPurchaseCount route must be registered");

        // 1) Remote 110CN Fatigue-Mileage UI shop (400001265) -> empty 25B 6-table ACK707, not Rejected
        byte[] body400001265 = new PacketWriter(4).U32(400001265u).Bytes();
        var pkt400001265 = PacketCodec.Decode(
            PacketCodec.EncodeGame(PacketDirection.ClientToServer, LocalEntryPackets.RequestClass,
                Client110MallGiftPackets.ShopPurchaseCountOpcode, 36, body400001265),
            TransportKind.Game, PacketDirection.ClientToServer);
        var resRemote = await handler.HandleAsync(pkt400001265, context, CancellationToken.None);
        Check.Equal("Client110ShopPurchaseCountRemoteEmpty", resRemote.Outcome);
        Check.Equal(1, sent.Count);
        Check.Equal(Client110MallGiftPackets.ShopPurchaseCountOpcode, sent[0].Opcode);
        Check.Equal(Client110MallGiftPackets.ShopPurchaseCountEmptyBytes, sent[0].Body.Length);
        Check.Equal((byte)1, sent[0].Body[0]);
        for (int t = 0; t < 6; t++)
            Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(sent[0].Body.AsSpan(1 + t * 4, 4)));

        // 2) Any other unplaced/remote NPC safely returns empty 6-table purchase counts to avoid locking UI
        sent.Clear();
        byte[] bodyUnknown = new PacketWriter(4).U32(999999u).Bytes();
        var pktUnknown = PacketCodec.Decode(
            PacketCodec.EncodeGame(PacketDirection.ClientToServer, LocalEntryPackets.RequestClass,
                Client110MallGiftPackets.ShopPurchaseCountOpcode, 37, bodyUnknown),
            TransportKind.Game, PacketDirection.ClientToServer);
        var resUnknown = await handler.HandleAsync(pktUnknown, context, CancellationToken.None);
        Check.Equal("Client110ShopPurchaseCountRemoteEmpty", resUnknown.Outcome);
        Check.Equal(1, sent.Count);
        Check.Equal(25, sent[0].Body.Length);
        Check.Equal((byte)1, sent[0].Body[0]);
    }

    private static Task Festival2023PackagesBoxesCollectBoxesAndNpcShopsContract()
    {
        // 1) festival_catalog_110.json includes 2023 Labor/Summer/Autumn/Ultraman packages, events and Box#14/15/16
        var festCatalog = Client110FestivalCatalog.LoadFromDirectory(Path.Combine(Program.Root, "Data", "110CN"));
        foreach (uint pkgId in new uint[] { 490713141u, 490713193u, 490713345u, 490713631u, 490713787u, 490713788u, 490712740u, 490712744u, 490712747u, 490712686u, 490713430u, 490713657u, 490713666u, 490713644u })
            Check.True(festCatalog.IsSpringPackageAllowed(pkgId), $"2023 festival package {pkgId} must be whitelisted");
        Check.True(!festCatalog.IsSpringPackageAllowed(490712743u), "Legacy Guilty Gear draft tier-4 box 490712743 must not be whitelisted");
        Check.True(!festCatalog.IsSpringPackageAllowed(490712746u), "Legacy Guilty Gear draft tier-6 box 490712746 must not be whitelisted");
        foreach (byte boxId in new byte[] { 10, 11, 14, 15, 16 })
            Check.True(festCatalog.IsCollectBoxEnabled(boxId), $"Collect box {boxId} must be enabled in festival_catalog_110.json");
        var activeEvents = festCatalog.GetActiveEventIds();
        foreach (ushort ev in new ushort[] { 2677, 2682, 428, 4123, 349, 389, 2696, 2693, 426, 10006 })
        {
            // Expired campaigns stay in the package catalog but are not advertised at login.
            var campaign = festCatalog.EnabledEvents.Single(entry => entry.EventId == ev);
            Check.True(!campaign.Enabled && !activeEvents.Contains(ev), $"Retired campaign {ev} became visible");
        }

        // 2) CollectBoxCatalog unlocks #14/#15/#16 only on Client110 while keeping 100-cap restricted to #10/#11
        const string collectBoxText = """
[collect box info]
[index]
10
[item position info]
1 1 490708100 8
[UI Back Image]
`interface2/CollectBox/chn_2021Newyear.img` 0
[/collect box info]
[collect box info]
[index]
14
[item position info]
1 1 490712236 8
[UI Back Image]
`interface2/CollectBox/230112_NewyearPKG.img` 0
[/collect box info]
[collect box info]
[index]
15
[item position info]
1 1 490713369 10
[UI Back Image]
`interface2/CollectBox/230706_WaterBoomPKG.img` 0
[/collect box info]
[collect box info]
[index]
16
[item position info]
1 1 490714306 12
[UI Back Image]
`interface2/CollectBox/240111_2024newyear.img` 0
[/collect box info]
""";
        var boxes100 = LocalCollectBoxCatalog.Parse(collectBoxText, isClient110: false);
        Check.True(boxes100.Single(b => b.Index == 10).Enabled);
        Check.True(!boxes100.Single(b => b.Index == 14).Enabled);
        Check.True(!boxes100.Single(b => b.Index == 15).Enabled);
        Check.True(!boxes100.Single(b => b.Index == 16).Enabled);

        var boxes110 = LocalCollectBoxCatalog.Parse(collectBoxText, isClient110: true);
        Check.True(boxes110.Single(b => b.Index == 10).Enabled);
        Check.True(boxes110.Single(b => b.Index == 14).Enabled);
        Check.True(boxes110.Single(b => b.Index == 15).Enabled);
        Check.True(boxes110.Single(b => b.Index == 16).Enabled);

        // 3) 2023 Gift boxes: broadcast-only mystery box (490712686), Archer possible job box (490713314),
        //    duplicate [trade limit] box (490712447), and 105 epic selection box (490029305/490031431)
        var rewardTpl = new LocalItemTemplate(490712695u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, SampleHash)
        { PvfGiftItem = true, WeaponQualification = LocalWeaponQualification.None };
        LocalGiftBoxReward ResolveDummy(uint tid, uint count, string? reason) => new(tid, count, rewardTpl with { TemplateId = tid }, reason);

        const string mysteryBox2023 = """
[name]
`缘定永恒宝物神秘礼盒`
[usable job]
`[all]`
[/usable job]
[attach type]
`[free]`
[minimum level]
1
[stackable type]
`[booster]` 0
[booster info]
[stackable]
1 490712695 10000 2
[/stackable]
[stackable]
1 490712696 5000 1 490712707 5000 1
[/stackable]
[/booster info]
[booster message show item]
490712707
[/booster message show item]
[confirm to use item]
`祝贺%s获得了%s！`
""";
        var mysteryTpl = new LocalItemTemplate(490712686u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, SampleHash)
        { PvfGiftItem = true, WeaponQualification = LocalWeaponQualification.None };
        var parsedMystery110 = LocalPvfGiftBoxCatalog.Parse(mysteryTpl, mysteryBox2023, ResolveDummy, null, isClient110: true);
        Check.True(parsedMystery110.RandomUse && parsedMystery110.RandomPools.Length == 2);
        Check.Throws<InvalidDataException>(() => LocalPvfGiftBoxCatalog.Parse(mysteryTpl, mysteryBox2023, ResolveDummy, null, isClient110: false));

        const string archerTitleBox2023 = """
[name]
`永恒挚爱称号礼盒`
[usable job]
`[archer]`
[/usable job]
[attach type]
`[account]`
[minimum level]
1
[stackable type]
`[booster selection]` 0
[booster category num]
1 0
[booster selection num]
1
[booster select category]
0 0
[etc]
400330471 1
[/etc]
[/booster select category]
[possible job and grow type]
`[archer]` 1
[/possible job and grow type]
[hide booster info]
1
""";
        var archerTitleTpl = mysteryTpl with { TemplateId = 490713314u };
        Check.Equal(1, LocalPvfGiftBoxCatalog.Parse(archerTitleTpl, archerTitleBox2023, ResolveDummy, null, isClient110: true).SelectionCount);
        Check.Throws<InvalidDataException>(() => LocalPvfGiftBoxCatalog.Parse(archerTitleTpl, archerTitleBox2023, ResolveDummy, null, isClient110: false));

        const string dupTradeLimitBox = """
[name]
`三觉装扮自选礼盒`
[usable job]
`[all]`
[/usable job]
[trade limit]
1 `[account]`
[minimum level]
1
[stackable type]
`[booster selection]` 0
[trade limit]
1 `[account]`
[booster category num]
1 0
[booster selection num]
1
[booster select category]
0 0
[etc]
490712215 1
[/etc]
[/booster select category]
""";
        var dupTpl = LocalPvfItemTemplates.ParseGm(490712447u, false, dupTradeLimitBox, SampleHash)!;
        Check.Equal(1, LocalPvfGiftBoxCatalog.Parse(dupTpl, dupTradeLimitBox, ResolveDummy, null, isClient110: true).SelectionCount);
        Check.True(LocalPvfInventoryDiscard.Parse(dupTpl, dupTradeLimitBox, isClient110: true) is not null);
        Check.Throws<InvalidDataException>(() => LocalPvfInventoryDiscard.Parse(dupTpl, dupTradeLimitBox, isClient110: false));

        string epicSelection105Box = """
[name]
`105级史诗装备自选礼盒`
[usable job]
`[all]`
[/usable job]
[attach type]
`[account]`
[minimum level]
1
[stackable type]
`[booster selection]` 0
[action type]
`[create random option level]` 251 4 8
[/action type]
[fix upgrade]
10
[booster category num]
1 1
[booster selection num]
1
[booster select category]
0 0
[booster equipment grade]
5
[equipment]
100051140 1
[/equipment]
[/booster select category]
""".Replace("251 4 8", "251 4 8 ");
        var epicBoxTpl = mysteryTpl with { TemplateId = 490029305u };
        Check.Equal(1, LocalPvfGiftBoxCatalog.Parse(epicBoxTpl, epicSelection105Box, ResolveDummy, null, isClient110: true).SelectionCount);
        Check.Throws<InvalidDataException>(() => LocalPvfGiftBoxCatalog.Parse(epicBoxTpl, epicSelection105Box, ResolveDummy, null, isClient110: false));

        // 4) ParseGm preserves CashPackage=true on 110CN [usable cera package] Archer editions (e.g. 490713193)
        const string archerPkgText = """
[name]
`缘定永恒礼包 (弓箭手)`
[usable job]
`[archer]`
[/usable job]
[attach type]
`[account]`
[minimum level]
1
[stackable type]
`[usable cera package]` 0
[package data]
490713312 1
[/package data]
""";
        var archerPkgTpl = LocalPvfItemTemplates.ParseGm(490713193u, false, archerPkgText, SampleHash)!;
        Check.True(archerPkgTpl.CashPackage && !archerPkgTpl.PvfGiftItem && archerPkgTpl.ArcherPermitted);

        // 5) TownResourcePathResolver preserves Live/Event and Contents roots for npc/itemshop;
        //    TownCommerceVisibility & LocalPvfNpcShopCatalog gate 2023 events and 110CN shop tags behind isClient110
        Check.True(TownResourcePathResolver.TryNormalize("Live/Event/Chn/2023/0615_15th_Town/NPC/400001469_Town.npc", "npc", ".npc", out string normNpc));
        Check.Equal("Live/Event/Chn/2023/0615_15th_Town/NPC/400001469_Town.npc", normNpc);
        Check.True(TownResourcePathResolver.TryNormalize("Contents/2023/CodeNameGaeBolg/Npc/100001848.npc", "npc", ".npc", out string normContentNpc));
        Check.Equal("Contents/2023/CodeNameGaeBolg/Npc/100001848.npc", normContentNpc);
        Check.True(TownResourcePathResolver.TryNormalize("Live/Event/Chn/2023/1221_FindingSnacks/Itemshop/400001494.shp", "itemshop", ".shp", out string normShop));
        Check.Equal("Live/Event/Chn/2023/1221_FindingSnacks/Itemshop/400001494.shp", normShop);

        const string ggNpcScript = "[open visible event]\n2677\n";
        Check.Equal(TownCommerceVisibility.NpcActivityStatus.Inactive, TownCommerceVisibility.EvaluateNpcActivity(ggNpcScript, isClient110: false).Status);
        Check.Equal(TownCommerceVisibility.NpcActivityStatus.Unrestricted, TownCommerceVisibility.EvaluateNpcActivity(ggNpcScript, isClient110: true).Status);

        const string snackShopScript = """
[NPC]
400001510
[type]
`[etc shop]`
[not check npc area]
1
[npc role name]
`shop`
[sell info]
[item list]
490032729
[/item list]
[/sell info]
""";
        Check.True(LocalPvfNpcShopCatalog.ParseProducts(snackShopScript, 0, isClient110: true).Contains(490032729));
        Check.Throws<InvalidDataException>(() => LocalPvfNpcShopCatalog.ParseProducts(snackShopScript, 0, isClient110: false));

        return Task.CompletedTask;
    }

    private static Task Festival2023MultiBuyRewardsMatchOfficialTiersAndTails()
    {
        const string unitRates = "[repair cost rate by upgrade level]\n" +
            "1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 " +
            "1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 " +
            "1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1 1\n" +
            "[/repair cost rate by upgrade level]\n";
        const string boxStk = "[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[free]`\n[minimum level]\n1\n[stackable type]\n`[booster]` 0\n[stack limit]\n1000\n";
        const string materialTokenStk = "[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n[minimum level]\n1\n[stackable type]\n`[material]` 0\n[stack in account common item inventory]\n";
        const string pkgStk = "[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n[minimum level]\n1\n[stackable type]\n`[usable cera package]` 0\n[package data]\n490712686 1\n[/package data]\n";
        const string goldLimits = "[gold limit from level]\n0 500\n1 500\n2 500\n3 500\n4 500\n5 500\n6 500\n7 500\n8 500\n9 500\n10 500\n" +
            "11 500\n12 500\n13 500\n14 500\n15 500\n16 500\n17 500\n18 500\n19 500\n20 500\n" +
            "21 500\n22 500\n23 500\n24 500\n25 500\n26 500\n27 500\n28 500\n29 500\n30 500\n" +
            "31 500\n32 500\n33 500\n34 500\n35 500\n36 500\n37 500\n38 500\n39 500\n40 500\n" +
            "41 500\n42 500\n43 500\n44 500\n45 500\n46 500\n47 500\n48 500\n49 500\n50 500\n" +
            "51 500\n52 500\n53 500\n54 500\n55 500\n56 500\n57 500\n58 500\n59 500\n60 500\n" +
            "61 500\n62 500\n63 500\n64 500\n65 500\n66 500\n67 500\n68 500\n69 500\n70 500\n" +
            "71 500\n72 500\n73 500\n74 500\n75 500\n76 500\n77 500\n78 500\n79 500\n80 500\n" +
            "81 500\n82 500\n83 500\n84 500\n85 500\n86 500\n87 500\n88 500\n89 500\n90 500\n" +
            "91 500\n92 500\n93 500\n94 500\n95 500\n96 500\n97 500\n98 500\n99 500\n100 500\n[/gold limit from level]\n";

        var stackableIds = new uint[]
        {
            10u, 11u,
            490713141u, 490713193u, 490713345u, 490713631u,
            490712740u, 490712741u, 490712742u, 490712743u, 490712744u, 490712745u, 490712746u, 490712747u, 490712686u,
            490713430u,
            490713657u, 490713658u, 490713659u, 490713660u, 490713661u, 490713662u, 490713663u, 490713664u, 490713665u, 490713666u, 490713644u
        };
        var entries = new List<(string Path, byte[] Body, int Type)>
        {
            ("list/equipment.lst", System.Text.Encoding.ASCII.GetBytes("20 `equipment/main.equ`\n"), 0),
            ("equipment/main.equ", System.Text.Encoding.ASCII.GetBytes("[value]\n100\n[grade]\n10\n[durability]\n45\n[rarity]\n0\n[repair price]\n30\n"), 0),
            ("list/stackable.lst", System.Text.Encoding.ASCII.GetBytes(string.Join('\n', stackableIds.Select(id => $"{id} `stackable/s_{id}.stk`")) + "\n"), 0),
            ("list/town.lst", System.Text.Encoding.ASCII.GetBytes("38 `town/local.twn`\n"), 0),
            ("town/local.twn", System.Text.Encoding.ASCII.GetBytes("[area]\n0 `local.map`\n[/area]\n"), 0),
            ("map/local.map", System.Text.Encoding.ASCII.GetBytes("[NPC]\n1 `[left]` 100 100 0\n[/NPC]\n"), 0),
            ("list/npc.lst", System.Text.Encoding.ASCII.GetBytes("1 `npc/local.npc`\n"), 0),
            ("npc/local.npc", System.Text.Encoding.ASCII.GetBytes("[role]\n`[disjoint item]` 0\n[/role]\n"), 0),
            ("list/itemshop.lst", System.Text.Encoding.ASCII.GetBytes("1 `itemshop/local.shp`\n"), 0),
            ("list/quest.lst", System.Text.Encoding.ASCII.GetBytes("1 `quest/local.qst`\n"), 0),
            ("quest/local.qst", System.Text.Encoding.ASCII.GetBytes("\n"), 0),
            ("etc/(r)cerashop.etc", System.Text.Encoding.ASCII.GetBytes(
                "[recoveryitem]\n99 999 3 0 0 7 `unsupported` 0 0\n[/recoveryitem]\n" +
                "[package]\n" +
                "900001 490713141 0 0 26800 `labor2023` 0 0 -1 -1 0\n" +
                "900002 490713193 0 0 26800 `labor2023_archer` 0 0 -1 -1 0\n" +
                "900003 490713345 0 0 27800 `summer2023` 0 0 -1 -1 0\n" +
                "900004 490713631 0 0 33800 `autumn2023` 0 0 -1 -1 0\n" +
                "[/package]\n"), 0),
            ("etc/chn_coupon.etc", System.Text.Encoding.ASCII.GetBytes("\n"), 0),
            ("etc/chn_cerashop_multibonus.etc", System.Text.Encoding.ASCII.GetBytes("\n"), 0),
            ("equipment/pricetable.tbl", System.Text.Encoding.ASCII.GetBytes("[rate]\n200\n[repair cost]\n0.5\n"), 0),
            ("etc/upgrade.etc", System.Text.Encoding.ASCII.GetBytes(unitRates), 0),
            ("etc/amplifyupgrade.etc", System.Text.Encoding.ASCII.GetBytes(unitRates), 0),
            ("etc/disjoint.etc", System.Text.Encoding.ASCII.GetBytes(
                "[cube creation const]\n100 2\n[cube index]\n`[no element]` 10\n[/cube index]\n[additional result]\n1 11\n[additional result const]\n1 1 100 0\n"), 0),
            ("etc/goldlimitbylevel.etc", System.Text.Encoding.ASCII.GetBytes(goldLimits), 0)
        };
        foreach (uint id in stackableIds)
        {
            string body = id switch
            {
                490713141u or 490713193u or 490713345u or 490713631u => pkgStk,
                490713644u => materialTokenStk,
                _ => boxStk
            };
            entries.Add(($"stackable/s_{id}.stk", System.Text.Encoding.ASCII.GetBytes(body), 0));
        }

        string pvfPath = ResourceCacheTests.Write("festival-2023-multibuy", entries.ToArray());
        using var provider = new PvfResourceProvider(pvfPath, null, null, null, true, ResourceBudgetPolicy.Client110);
        var commerce = new LocalCommerceCatalog(provider);
        commerce.Prepare();

        var buyer = new LocalCharacter(1, 0, "Tester", 0, 110, 0, 0, new(ImmutableDictionary<string, long>.Empty), 38, 0, 0, 0, 0, 0, "");

        // 1) 2023 耕耘 (490713141 / 490713193): 第 1~6 套官方礼盒（第 4 套 490712744、第 6 套 490712747）+ 第 7 套起每套 1 个 490712686
        var mainOffer = commerce.ResolveCash(buyer, 900001u);
        var archerOffer = commerce.ResolveCash(buyer, 900002u);
        Check.True(mainOffer.FestivalBonus is not null, "490713141 must attach 2023 labor festival bonus");
        Check.True(archerOffer.FestivalBonus is not null, "490713193 must attach 2023 labor festival bonus");
        Check.True(LocalFestivalPurchaseBonusRules.Same(mainOffer.FestivalBonus!, archerOffer.FestivalBonus!));
        Check.Equal(20235u, mainOffer.FestivalBonus!.Campaign);
        Check.True(commerce.Client110CashTemplates.Any(t => t.TemplateId == 490712686u), "490712686 mystery box must be preloaded in Client110CashTemplates");

        uint[] expectedLabor = [490712740u, 490712741u, 490712742u, 490712744u, 490712745u, 490712747u, 490712686u, 490712686u];
        var purchases = ImmutableDictionary<uint, LocalCashPurchaseCount>.Empty;
        for (int i = 0; i < expectedLabor.Length; i++)
        {
            var (counter, nextCount, rewards) = LocalFestivalPurchaseBonusRules.Advance(mainOffer.FestivalBonus!, purchases);
            purchases = purchases.SetItem(counter, nextCount);
            Check.Equal((uint)(i + 1), nextCount.Count);
            Check.Equal(1, rewards.Length);
            Check.Equal(expectedLabor[i], rewards[0].TemplateId);
            Check.Equal(1u, rewards[0].Count);
        }

        // 2) 2023 夏日 (490713345): 仅首购送 490713430，第 2 套起无额外阶梯礼盒（游乐券在礼包内容物中）
        var summerOffer = commerce.ResolveCash(buyer, 900003u);
        Check.True(summerOffer.FestivalBonus is not null && summerOffer.FestivalBonus.Campaign == 20237u);
        var (sCounter1, sCount1, sRewards1) = LocalFestivalPurchaseBonusRules.Advance(summerOffer.FestivalBonus!, purchases);
        purchases = purchases.SetItem(sCounter1, sCount1);
        Check.Equal(1, sRewards1.Length);
        Check.Equal(490713430u, sRewards1[0].TemplateId);
        Check.Equal(1u, sRewards1[0].Count);
        var (_, sCount2, sRewards2) = LocalFestivalPurchaseBonusRules.Advance(summerOffer.FestivalBonus!, purchases);
        Check.Equal(2u, sCount2.Count);
        Check.Equal(0, sRewards2.Length);

        // 3) 2023 金秋 (490713631): 第 1~10 套 490713657..490713666 + 第 11 套起每套固定 100 个金秋花篮特别凭证 490713644
        var autumnOffer = commerce.ResolveCash(buyer, 900004u);
        Check.True(autumnOffer.FestivalBonus is not null && autumnOffer.FestivalBonus.Campaign == 20239u);
        var autumnTokenTpl = commerce.Client110CashTemplates.SingleOrDefault(t => t.TemplateId == 490713644u);
        Check.True(autumnTokenTpl is not null, "490713644 autumn special voucher must be preloaded in Client110CashTemplates");
        Check.True(autumnTokenTpl!.AccountCommonInventory && autumnTokenTpl.FirstBagSlot == 121 && autumnTokenTpl.LastBagSlot == 176 && autumnTokenTpl.StackLimit >= 100);

        (uint TemplateId, uint Count)[] expectedAutumn =
        [
            (490713657u, 1u), (490713658u, 1u), (490713659u, 1u), (490713660u, 1u), (490713661u, 1u),
            (490713662u, 1u), (490713663u, 1u), (490713664u, 1u), (490713665u, 1u), (490713666u, 1u),
            (490713644u, 100u), (490713644u, 100u)
        ];
        for (int i = 0; i < expectedAutumn.Length; i++)
        {
            var (counter, nextCount, rewards) = LocalFestivalPurchaseBonusRules.Advance(autumnOffer.FestivalBonus!, purchases);
            purchases = purchases.SetItem(counter, nextCount);
            Check.Equal((uint)(i + 1), nextCount.Count);
            Check.Equal(1, rewards.Length);
            Check.Equal(expectedAutumn[i].TemplateId, rewards[0].TemplateId);
            Check.Equal(expectedAutumn[i].Count, rewards[0].Count);
        }

        return Task.CompletedTask;
    }

    private static Task ArcherCashPackage490713193AndNestedPackageOpenContract()
    {
        const string archerPkgText = """
[name]
`缘定永恒礼包 (弓箭手)`
[usable job]
`[archer]`
[/usable job]
[attach type]
`[account]`
[minimum level]
1
[stackable type]
`[usable cera package]` 0
[package data]
490713312 1
[/package data]
""";
        const string nestedPkgText = """
[name]
`缘定永恒预约礼包 (弓箭手)`
[usable job]
`[all]`
[/usable job]
[attach type]
`[account]`
[minimum level]
1
[stackable type]
`[usable cera package]` 0
[package data]
490712443 1
[/package data]
""";
        const string childPkgText = """
[name]
`嵌套子礼包`
[usable job]
`[all]`
[/usable job]
[attach type]
`[account]`
[minimum level]
1
[stackable type]
`[usable cera package]` 0
[package data]
490713312 1
[/package data]
""";
        const string rewardStk = "[name]\n`不渝誓约婚礼装扮套装 (弓箭手) 自选礼盒`\n[usable job]\n`[archer]`\n[/usable job]\n[minimum level]\n1\n[stackable type]\n`[booster selection]` 0\n";

        var entries = new (string Path, byte[] Body, int Type)[]
        {
            ("list/stackable.lst", System.Text.Encoding.UTF8.GetBytes("490713193 `stackable/cash/chn_490713193.stk`\n490713194 `stackable/cash/chn_490713194.stk`\n490712443 `stackable/cash/chn_490712443.stk`\n490713312 `stackable/cash/chn_490713312.stk`\n"), 0),
            ("stackable/cash/chn_490713193.stk", System.Text.Encoding.UTF8.GetBytes(archerPkgText), 0),
            ("stackable/cash/chn_490713194.stk", System.Text.Encoding.UTF8.GetBytes(nestedPkgText), 0),
            ("stackable/cash/chn_490712443.stk", System.Text.Encoding.UTF8.GetBytes(childPkgText), 0),
            ("stackable/cash/chn_490713312.stk", System.Text.Encoding.UTF8.GetBytes(rewardStk), 0)
        };
        string pvfPath = ResourceCacheTests.Write("archer-cash-pkg-490713193", entries);
        using var provider = new PvfResourceProvider(pvfPath, null, null, null, true, ResourceBudgetPolicy.Client110);
        var commerce = new LocalCommerceCatalog(provider);
        var offer193 = commerce.EnsureCashPackage(490713193u) ?? throw new InvalidDataException("490713193 offer missing");
        var offer194 = commerce.EnsureCashPackage(490713194u) ?? throw new InvalidDataException("490713194 offer missing");

        Check.True(offer193.Template.CashPackage && offer193.Template.ArcherPermitted && offer193.Template.StackLimit == uint.MaxValue);
        Check.True(offer194.Contents.Single().Template.CashPackageReward, "Nested cash package reward must set CashPackageReward=true");

        var gm193 = LocalPvfItemTemplates.ParseGm(490713193u, false, archerPkgText, offer193.Template.ResourceHash)!;
        var gm194 = LocalPvfItemTemplates.ParseGm(490713194u, false, nestedPkgText, offer194.Template.ResourceHash)!;
        var legacy193 = offer193.Template with { StackLimit = 1000u, ArcherPermitted = false, WeaponQualification = LocalWeaponQualification.Unknown };
        Check.True(LocalItemRules.SameBoxSourceTemplate(gm193, offer193.Template));
        Check.True(LocalItemRules.SameBoxSourceTemplate(legacy193, offer193.Template));
        Check.True(LocalItemRules.SameBoxSourceTemplate(gm194, offer194.Template));

        var archerChar = new LocalCharacter(
            Id: 1, StorageSlot: 0, Name: "ArcherTest", Job: 16, Level: 110,
            Created: 1700000000, Revision: 1, Stats: new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats,
            Town: 38, Area: 0, X: 450, Y: 234, Direction: 0, State: 3, StoredResourceHash: SampleHash);
        var archerAccount = new LocalAccountSnapshot("local", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [archerChar], archerChar);
        var now = DateTimeOffset.FromUnixTimeSeconds(1800000000);

        foreach (var (tpl, offer, expectedReward) in new[]
        {
            (gm193, offer193, 490713312u),
            (legacy193, offer193, 490713312u),
            (gm194, offer194, 490712443u)
        })
        {
            var src = new LocalItemAsset(Guid.NewGuid(), tpl, 1, 0, 65, new(0, 0), [.. new byte[119]], []);
            var before = new LocalAssetsSnapshot(archerAccount.OwnerGuid, 1, archerChar.Id, archerChar.Revision, []) { Items = [src] };
            var after = LocalCashPackageRules.Open(archerAccount, before, 65, offer, now);
            Check.True(LocalItemRules.All(after).Any(r => r.Template.TemplateId == expectedReward && r.Count == 1));
        }

        return Task.CompletedTask;
    }

    private static Task CloudAudit20261207FixesContract()
    {
        // 1. C5 create options: 12..19B with zero block padding accepted; malformed or >19B rejected.
        foreach (int len in new[] { 12, 13, 15, 17, 19 })
        {
            byte[] opts = new byte[len];
            opts[6] = 0xFF;
            opts[8] = 3; // growType
            opts[9] = 2; // eventCreateMode
            Check.True(Client110EntryPackets.IsSupportedCreateOptions(16, opts), $"110CN C5 options length {len} must be accepted");
            Check.Equal((byte)3, Client110EntryPackets.ReadCreateGrowType(16, opts));
            Check.Equal((byte)2, Client110EntryPackets.ReadCreateEventMode(16, opts));
        }
        byte[] tooLong = new byte[20];
        tooLong[6] = 0xFF;
        Check.False(Client110EntryPackets.IsSupportedCreateOptions(16, tooLong), "20B C5 options must stay rejected");
        byte[] nonZeroPad = new byte[15];
        nonZeroPad[6] = 0xFF;
        nonZeroPad[12] = 1;
        Check.False(Client110EntryPackets.IsSupportedCreateOptions(16, nonZeroPad), "Non-zero tail padding must stay rejected");

        // 2. 490033768-style selection box with duplicate empty placeholder categories on Client110.
        const string armorEquip = """
[name]
`成长型史诗上衣`
[grade]
1
[rarity]
4
[usable job]
`[all]`
[/usable job]
[attach type]
`[trade]`
[minimum level]
1
[equipment type]
`[coat]` 14
[durability]
35
""";
        const string duplicateEmptyBox = """
[name]
`成长型史诗防具套装礼盒`
[grade]
1
[rarity]
4
[usable job]
`[all]`
[/usable job]
[attach type]
`[trade]`
[minimum level]
1
[stackable type]
`[booster selection]` 0
[recommand mark booster]
1
[set disjoint instance type]
[default select auto job and growType]
1
[booster category num]
2 17 5
[booster selection num]
0
[booster select category]
0 0
[booster equipment grade]
5
[equipment]
400120348 1
[/equipment]
[/booster select category]
[booster select category]
16 2
[/booster select category]
[booster select category]
16 2
[/booster select category]
""";
        const string duplicateNonEmptyBox = """
[name]
`非法重复非空礼盒`
[grade]
1
[rarity]
4
[usable job]
`[all]`
[/usable job]
[attach type]
`[trade]`
[minimum level]
1
[stackable type]
`[booster selection]` 0
[booster category num]
2 17 5
[booster selection num]
0
[booster select category]
0 0
[equipment]
400120348 1
[/equipment]
[/booster select category]
[booster select category]
0 0
[equipment]
400120348 1
[/equipment]
[/booster select category]
""";
        const string danjinBox490711293 = """
[name]
`+11 装备强化券随机礼盒`
[grade]
1
[rarity]
3
[usable job]
`[all]`
[/usable job]
[minimum level]
1
[stackable type]
`[booster]` 0
[fatiguetime monthly delete]
[trade limit]
1 `[account]`
[stack limit]
1000
[booster info]
[etc]
1 490711299 10000 1
[/etc]
[/booster info]
[hide booster info]
1
[trade only auction]
""";
        const string danjinReward490711299 = """
[name]
`+11 装备强化券`
[grade]
1
[rarity]
3
[usable job]
`[all]`
[/usable job]
[minimum level]
1
[stackable type]
`[waste]` 0
[stack limit]
1000
""";
        const string danjinJar490711263 = """
[name]
`土罐的经典袖珍罐`
[grade]
1
[rarity]
3
[usable job]
`[all]`
[/usable job]
[attach type]
`[account]`
[minimum level]
1
[stackable type]
`[new lucky box]` 1
[action type]
`[danjin jar lucky box]`
[/action type]
[action usable place]
`[seria room]` `[village]` `[dont use assult]`
[/action usable place]
[stack limit]
1000
""";
        const string danjinEvt = """
[lucky box result grade random]
`new lucky box` `grade b` 98100 `grade a` 1500 `grade s` 400
[/lucky box result grade random]
[goods item pool]
490711299 1 100000
[/goods item pool]
[result item group]
[result grade]
`grade b`
[item list]
490711293 1 100000 0
[/item list]
[/result item group]
[result item group]
[result grade]
`grade a`
[item list]
490711293 1 100000 0
[/item list]
[/result item group]
[result item group]
[result grade]
`grade s`
[item list]
490711293 1 100000 0
[/item list]
[/result item group]
""";
        const string stormTicket490033836 = """
[name]
`风暴逆鳞 (每周) 追加入场券`
[grade]
1
[rarity]
3
[usable job]
`[all]`
[/usable job]
[attach type]
`[trade]`
[minimum level]
1
[stackable type]
`[waste]` 0
[expiration date]
`2024-03-07 06:00:00`
[action type]
`[outrage of storm add reward count]`
[/action type]
[stack limit]
1000
[impossible contents]
`ban redeemitem`
[/impossible contents]
[action usable place]
`[seria room]` `[village]` `[dont use assult]`
[/action usable place]
""";
        var entries = new (string Path, byte[] Body, int Type)[]
        {
            ("list/equipment.lst", System.Text.Encoding.UTF8.GetBytes("400120348 `equipment/armor/coat_400120348.equ`\n"), 0),
            ("equipment/armor/coat_400120348.equ", System.Text.Encoding.UTF8.GetBytes(armorEquip), 0),
            ("list/stackable.lst", System.Text.Encoding.UTF8.GetBytes(
                "490033768 `stackable/490033001/chn_490033768.stk`\n" +
                "490033769 `stackable/490033001/chn_490033769.stk`\n" +
                "490711263 `stackable/cash/chn_490711263.stk`\n" +
                "490711293 `stackable/cash/chn_490711293.stk`\n" +
                "490711299 `stackable/cash/chn_490711299.stk`\n" +
                "490033836 `stackable/490033001/chn_490033836.stk`\n"), 0),
            ("stackable/490033001/chn_490033768.stk", System.Text.Encoding.UTF8.GetBytes(duplicateEmptyBox), 0),
            ("stackable/490033001/chn_490033769.stk", System.Text.Encoding.UTF8.GetBytes(duplicateNonEmptyBox), 0),
            ("stackable/cash/chn_490711263.stk", System.Text.Encoding.UTF8.GetBytes(danjinJar490711263), 0),
            ("stackable/cash/chn_490711293.stk", System.Text.Encoding.UTF8.GetBytes(danjinBox490711293), 0),
            ("stackable/cash/chn_490711299.stk", System.Text.Encoding.UTF8.GetBytes(danjinReward490711299), 0),
            ("stackable/490033001/chn_490033836.stk", System.Text.Encoding.UTF8.GetBytes(stormTicket490033836), 0),
            (LocalPvfAncientHeroLuckyBoxCatalog.Client110ConfigurationPath, System.Text.Encoding.UTF8.GetBytes(danjinEvt), 0)
        };
        string pvfPath = ResourceCacheTests.Write("cloud-audit-20261207-fixes", entries);
        bool prevDisableFixed = LocalFixedExpirationPolicy.DisableFixedExpirations;
        LocalFixedExpirationPolicy.DisableFixedExpirations = true;
        try
        {
            using var provider110 = new PvfResourceProvider(pvfPath, null, null, null, true, ResourceBudgetPolicy.Client110);
            var gb110 = new LocalPvfGiftBoxCatalog(provider110);
            gb110.Prepare([490033768u, 490033769u, 490711293u]);
            var box768 = gb110.Get(490033768u) ?? throw new InvalidDataException("490033768 must parse on Client110");
            Check.True(box768.Categories.Any(c => c.Index == 0 && c.SubIndex == 0 && c.Rewards.Any(r => r.TemplateId == 400120348u)));
            Check.True(gb110.Get(490033769u) is null, "Duplicate non-empty category coordinates must still be rejected on Client110");

            // 100-cap must keep strict duplicate category check even for empty blocks.
            using var provider100 = new PvfResourceProvider(pvfPath, null, null, null, true);
            var gb100 = new LocalPvfGiftBoxCatalog(provider100);
            gb100.Prepare([490033768u]);
            Check.True(gb100.Get(490033768u) is null, "100-cap must still reject duplicate empty category coordinates");

            // 3. Danjin jar 490711293 reward template matches gift box definition with TradePolicy intact.
            var lucky = new LocalPvfAncientHeroLuckyBoxCatalog(provider110);
            Check.Equal(1, lucky.Prepare([490711263u]));
            var luckyTpl293 = lucky.Templates.Single(t => t.TemplateId == 490711293u);
            var giftBox293 = gb110.Get(490711293u) ?? throw new InvalidDataException("490711293 gift box missing");
            Check.True(luckyTpl293.TradePolicy is { Limit: 1, AccountAfterTrade: true });
            Check.True(giftBox293.Template.TradePolicy is { Limit: 1, AccountAfterTrade: true });
            Check.True(LocalItemRules.SameBoxSourceTemplate(luckyTpl293, giftBox293.Template));
            Check.True(LocalItemRules.SameBoxSourceTemplate(luckyTpl293 with { TradePolicy = null }, giftBox293.Template));

            var now = DateTimeOffset.FromUnixTimeSeconds(1800000000);
            long week = LocalOculusEntryRules.Periods(now).Week;
            var baseCh = new LocalCharacter(
                Id: 1, StorageSlot: 0, Name: "StormTester", Job: 0, Level: 110,
                Created: 1700000000, Revision: 5, Stats: new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats,
                Town: 38, Area: 0, X: 450, Y: 234, Direction: 0, State: 3, StoredResourceHash: SampleHash);
            var ch = baseCh with
            {
                Gameplay = baseCh.Gameplay with
                {
                    Initialized = true,
                    Progression = baseCh.Gameplay.Progression with { Hp = 1000, Mp = 1000 }
                }
            };
            var account = new LocalAccountSnapshot("local", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [ch], ch);

            var grant293 = LocalGiftBoxRules.Grant(luckyTpl293, 1, now);
            var asset293 = new LocalItemAsset(Guid.NewGuid(), grant293.Template, 1, 0, 65, grant293.Attributes, grant293.Raw119, []);
            var before293 = new LocalAssetsSnapshot(account.OwnerGuid, 1, ch.Id, ch.Revision, []) { Items = [asset293] };
            var plan293 = LocalGiftBoxRules.Plan(account, before293, 65, [], giftBox293, now);
            Check.True(plan293.Rewards.Any(r => r.TemplateId == 490711299u));

            // 4. Storm's Wrath weekly extra entry ticket 490033836 (C507 action=334).
            var itemTemplates = new LocalPvfItemTemplates(provider110);
            var potionDef = itemTemplates.GetPotion(490033836u)
                ?? throw new InvalidDataException("490033836 Storm's Wrath reset ticket must resolve on-demand");
            Check.True(potionDef.StormWrathWeeklyReset);
            var ticketGrant = LocalGiftBoxRules.Grant(potionDef.AcquisitionTemplate!, 2, now);
            var ticketAsset = new LocalItemAsset(Guid.NewGuid(), ticketGrant.Template, 2, 0, 66, ticketGrant.Attributes, ticketGrant.Raw119, []);
            var beforeReset = new LocalAssetsSnapshot(account.OwnerGuid, 1, ch.Id, ch.Revision, []) { Items = [ticketAsset] };
            var useCmd = new LocalPotionUseCommand(1, 66, 0, 0, 490033836u, 0)
            {
                Action507 = new(LocalStormWrathWeeklyRules.ExtraEntryTicketAction507, 0, 0)
            };

            // Must reject when character has not claimed weekly reward yet.
            bool rejectedBeforeClaim = false;
            try { LocalPotionRules.Plan(account, beforeReset, useCmd, potionDef, now.ToUnixTimeMilliseconds()); }
            catch (InvalidDataException ex) when (ex.Message.Contains("风暴逆鳞", StringComparison.Ordinal)) { rejectedBeforeClaim = true; }
            Check.True(rejectedBeforeClaim, "Storm's Wrath reset ticket must reject characters without weekly clear");

            // Bound + Cleared -> reset removes Cleared, preserves Bound, allows 0-fatigue re-entry and second clear receipt without key collision.
            var clearedAccount = account with { Adventure = account.Adventure with { StormWrathWeek = new(week, [ch.Id], [ch.Id]) } };
            var resetPlan = LocalPotionRules.Plan(clearedAccount, beforeReset, useCmd, potionDef, now.ToUnixTimeMilliseconds());
            var proposedAssets = resetPlan.Assets with { Revision = beforeReset.Revision + 1 };
            var proposedAccount = LocalAssetsRules.ProposedGameplayAccount(clearedAccount, beforeReset, resetPlan.Character, proposedAssets);
            Check.True(proposedAccount.Adventure.StormWrathWeek is { } afterReset
                && afterReset.Week == week
                && afterReset.Bound.Contains(ch.Id)
                && !afterReset.Cleared.Contains(ch.Id), "Reset ticket must clear weekly reward lock while retaining bound slot");
            Check.Equal(1u, LocalItemRules.All(proposedAssets).Single(i => i.Slot == 66).Count);

            var (admittedWeek, fatigueCost) = LocalStormWrathWeeklyRules.Admission(proposedAccount, now);
            Check.Equal(week, admittedWeek);
            Check.Equal((ushort)0, fatigueCost);

            // Simulate a second clear in the same week when the legacy primary clear key already exists.
            var firstClearKey = $"storm-wrath-weekly:{week}:clear";
            var withFirstClear = proposedAssets with
            {
                Receipts = proposedAssets.Receipts.SetItem(firstClearKey, new(firstClearKey, "{}", "cleared") { NoAssetGrants = true })
            };
            var secondRunId = Guid.NewGuid();
            var dummyDungeon = new LocalDungeonDefinition(100003221u, 110, 0, 0, 0, new LocalDungeonRoom(0, 0, 1, []));
            var secondRun = new LocalDungeonState(account.OwnerGuid, 1, ch.Id, LocalDungeonPhase.Ready, 340, [100003221u], dummyDungeon)
            {
                RunId = secondRunId,
                StormWrathWeek = week
            };
            var deathKey = $"dungeon-death:{secondRunId:N}:1";
            var withDeath = LocalReceiptChanges.Add(withFirstClear, new(
                deathKey,
                System.Text.Json.JsonSerializer.Serialize(new { RunId = secondRunId, Dungeon = dummyDungeon.Id, Character = ch.Id, Actor = (ushort)1 }),
                System.Text.Json.JsonSerializer.Serialize(new { Actor = (ushort)1, RoomCleared = true, DungeonCleared = true })) { NoAssetGrants = true });
            var secondClearAssets = LocalStormWrathWeeklyRules.Attach(withDeath, secondRun, deathKey) with { Revision = withFirstClear.Revision + 1 };
            var afterSecondClear = LocalAssetsRules.ProposedGameplayAccount(proposedAccount, withFirstClear, ch with { Revision = withFirstClear.Revision }, secondClearAssets);
            Check.True(afterSecondClear.Adventure.StormWrathWeek?.Cleared.Contains(ch.Id) == true, "Second weekly clear after reset ticket must commit without receipt key collision");
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = prevDisableFixed;
        }
        return Task.CompletedTask;
    }

    private static Task RaidTicketBoxes110CompatibilityContract()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1800000000);
        LocalItemTemplate MakeBox(uint id) => new(id, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 10, 0, 1, ushort.MaxValue, SampleHash) { PvfGiftItem = true };
        LocalItemTemplate MakeTicket(uint id) => new(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, SampleHash) { PvfGiftItem = true };
        LocalGiftBoxReward Resolve(uint id, uint count, string? reason) => new(id, count, MakeTicket(id), reason) { AttachType = 5 };

        var ch = new LocalCharacter(1, 0, "RaidBox", 0, 110, 0, 0, new(ImmutableDictionary<string, long>.Empty), 38, 0, 500, 300, 0, 0, SampleHash)
        {
            Gameplay = LocalGameplayProfile.Empty with { Initialized = true }
        };
        var account = new LocalAccountSnapshot("local", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [ch], ch);

        void VerifyOpen(LocalGiftBoxDefinition def, ImmutableArray<LocalGiftBoxSelection> picks, uint expectedTicketId)
        {
            var grant = LocalGiftBoxRules.Grant(def.Template, 1, now);
            var asset = new LocalItemAsset(Guid.NewGuid(), def.Template, 1, 0, 65, grant.Attributes, grant.Raw119, []);
            var before = new LocalAssetsSnapshot(account.OwnerGuid, 1, ch.Id, ch.Revision, []) { Items = [asset] };
            var plan = LocalGiftBoxRules.Plan(account, before, 65, picks, def, now, attributes: [], random: _ => 0, runes: []);
            Check.Equal(expectedTicketId, plan.Rewards.Single().TemplateId);
            Check.Equal(1u, plan.Rewards.Single().Count);
        }

        // 1. Siroco / Ozma 110CN gold ticket boxes (10329188~10329191) have duplicate identical [value] 0.
        const string dupValueBox = """
[name]
`净化之圣物礼盒`
[usable job]
`[all]`
[/usable job]
[attach type]
`[account]`
[minimum level]
1
[value]
0
[stackable type]
`[booster]` 0
[stack limit]
10
[price]
150000
[value]
0
[booster info]
[etc]
1 10316036 1000 1
[/etc]
[/booster info]
[action usable place]
`[village]` `[seria room]`
[/action usable place]
[raid booster item]
6
[weekly delete item]
6
""";
        var sirocoBox110 = LocalPvfGiftBoxCatalog.Parse(MakeBox(10329188u), dupValueBox, Resolve, null, isClient110: true);
        Check.True(sirocoBox110.RandomUse);
        VerifyOpen(sirocoBox110, [], 10316036u);
        Check.Throws<InvalidDataException>(() => LocalPvfGiftBoxCatalog.Parse(MakeBox(10329188u), dupValueBox, Resolve, null, isClient110: false));

        // Conflicting duplicate [value] must still be rejected on Client110.
        string conflictingValueBox = dupValueBox.Replace("[price]\n150000\n[value]\n0", "[price]\n150000\n[value]\n100", StringComparison.Ordinal);
        Check.Throws<InvalidDataException>(() => LocalPvfGiftBoxCatalog.Parse(MakeBox(10329188u), conflictingValueBox, Resolve, null, isClient110: true));

        // 2. Selection raid ticket box with [raid booster item] (e.g. 10309961 / 10328270).
        const string raidSelectionBox = """
[usable job]
`[all]`
[/usable job]
[attach type]
`[account]`
[minimum level]
1
[value]
0
[stackable type]
`[booster selection]` 0
[booster category num]
0
[booster selection num]
1
[booster select category]
0 0
[etc]
490021188 1 490021190 1
[/etc]
[/booster select category]
[action usable place]
`[village]` `[seria room]`
[/action usable place]
[raid booster item]
7
[weekly delete item]
4
""";
        var ozmaSelect110 = LocalPvfGiftBoxCatalog.Parse(MakeBox(10328270u), raidSelectionBox, Resolve, null, isClient110: true);
        Check.Equal(1, ozmaSelect110.SelectionCount);
        VerifyOpen(ozmaSelect110, [new(490021188u, 0)], 490021188u);
        Check.Throws<InvalidDataException>(() => LocalPvfGiftBoxCatalog.Parse(MakeBox(10328270u), raidSelectionBox, Resolve, null, isClient110: false));

        // 3. Noblesse Dusk ticket box with [upgrade ticket group no] (10339658~10339660).
        const string upgradeTicketBox = """
[usable job]
`[all]`
[/usable job]
[attach type]
`[trade]`
[minimum level]
1
[stackable type]
`[booster]` 0
[booster info]
[etc]
1 10339646 1000 1
[/etc]
[/booster info]
[need material]
10327283 90
[/need material]
[stack limit]
10
[action usable place]
`[village]`
[/action usable place]
[upgrade ticket group no]
10 0 0 0 0
""";
        var noblesseDusk110 = LocalPvfGiftBoxCatalog.Parse(MakeBox(10339658u), upgradeTicketBox, Resolve, null, isClient110: true);
        VerifyOpen(noblesseDusk110, [], 10339646u);
        Check.Throws<InvalidDataException>(() => LocalPvfGiftBoxCatalog.Parse(MakeBox(10339658u), upgradeTicketBox, Resolve, null, isClient110: false));

        // 4. Anton Reboot ticket box with [variable need material] (490014757).
        const string variableMaterialBox = """
[usable job]
`[all]`
[/usable job]
[attach type]
`[account]`
[minimum level]
1
[stackable type]
`[booster]` 0
[booster info]
[etc]
1 490014758 5000 1
[/etc]
[/booster info]
[weekly delete item]
4
[variable need material]
[material count]
1
[materials]
10158964 3 10312876 30
[/materials]
[/variable need material]
""";
        var antonBox110 = LocalPvfGiftBoxCatalog.Parse(MakeBox(490014757u), variableMaterialBox, Resolve, null, isClient110: true);
        VerifyOpen(antonBox110, [], 490014758u);
        Check.Throws<InvalidDataException>(() => LocalPvfGiftBoxCatalog.Parse(MakeBox(490014757u), variableMaterialBox, Resolve, null, isClient110: false));

        return Task.CompletedTask;
    }
}

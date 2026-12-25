using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110AvatarAutoPickupTests
{
    private static readonly string ResourceHash = new('A', 64);

    private static readonly LocalItemTemplate MaterialTemplate =
        new(121, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, ResourceHash);

    private static readonly LocalItemTemplate EquipmentTemplate =
        new(5001, LocalItemKind.Weapon, 9, 64, 12, 1, 45, 1, ushort.MaxValue, ResourceHash);

    public static IEnumerable<(string Name, Func<Task> Run)> Cases()
    {
        yield return ("AvatarTierEvaluationRequires8CorePartsAndSupportsRareArtifactMix", () =>
        {
            AvatarTierEvaluationRequires8CorePartsAndSupportsRareArtifactMix();
            return Task.CompletedTask;
        });
        yield return ("EligibleDropsFilterByRoomAndOwnerAndOrderBySceneSlot", () =>
        {
            EligibleDropsFilterByRoomAndOwnerAndOrderBySceneSlot();
            return Task.CompletedTask;
        });
        yield return ("Rare8SetAutoPicksUpAfterDelayWithoutFakeAck43AndSkipsRoomMoveSweep",
            Rare8SetAutoPicksUpAfterDelayWithoutFakeAck43AndSkipsRoomMoveSweep);
        yield return ("Artifact8SetSweepsRemainingDropsBeforeRoomMoveAndNeverMisses",
            Artifact8SetSweepsRemainingDropsBeforeRoomMoveAndNeverMisses);
        yield return ("Rare8SetChainsRemainingDropsOnManualPickup",
            Rare8SetChainsRemainingDropsOnManualPickup);
        yield return ("OrdinaryAvatarDoesNotAutoPickupAndLeavesDropsOnGround",
            OrdinaryAvatarDoesNotAutoPickupAndLeavesDropsOnGround);
        yield return ("RealPvf110AvatarGradeCatalogReadsRareAndArtifactGrades",
            RealPvf110AvatarGradeCatalogReadsRareAndArtifactGrades);
        yield return ("UniqueAvatarPrepareInputHonorsDisableFixedExpirationsAndKeepsRelativePeriodRejected", () =>
        {
            UniqueAvatarPrepareInputHonorsDisableFixedExpirationsAndKeepsRelativePeriodRejected();
            return Task.CompletedTask;
        });
    }

    private static void AvatarTierEvaluationRequires8CorePartsAndSupportsRareArtifactMix()
    {
        static byte Lookup(uint id) => id switch
        {
            >= 4000 and < 4020 => 4, // 神器装扮
            >= 3000 and < 3020 => 3, // 稀有装扮
            >= 2000 and < 2020 => 2, // 高级装扮
            _ => 1                   // 普通装扮
        };

        // 1) 7件神器 + 皮肤(8)/光环(9)/武器装扮(10) -> 仍不足核心 8 部位 -> None
        var sevenArtifactWithSkinAura = MakeCharacterWithAvatars(
            Enumerable.Range(0, 7).Select(s => ((ushort)s, 4000u + (uint)s))
                .Append(((ushort)8, 4008u))
                .Append(((ushort)9, 4009u))
                .Append(((ushort)10, 4010u)));
        Check.Equal(Client110AvatarAutoPickupTier.None, Client110AvatarAutoPickupRules.Evaluate(sevenArtifactWithSkinAura, Lookup).Tier);

        // 2) 7件稀有 + 1件高级 -> None
        var sevenRareOneAdvanced = MakeCharacterWithAvatars(
            Enumerable.Range(0, 7).Select(s => ((ushort)s, 3000u + (uint)s))
                .Append(((ushort)7, 2007u)));
        Check.Equal(Client110AvatarAutoPickupTier.None, Client110AvatarAutoPickupRules.Evaluate(sevenRareOneAdvanced, Lookup).Tier);

        // 3) 8件稀有 -> Rare (1200ms, 不切房兜底, 支持连锁)
        var eightRare = MakeCharacterWithAvatars(Enumerable.Range(0, 8).Select(s => ((ushort)s, 3000u + (uint)s)));
        var rarePolicy = Client110AvatarAutoPickupRules.Evaluate(eightRare, Lookup);
        Check.Equal(Client110AvatarAutoPickupTier.Rare, rarePolicy.Tier);
        Check.Equal(TimeSpan.FromMilliseconds(1200), rarePolicy.Delay);
        Check.True(!rarePolicy.SweepOnRoomMove, "Rare 8-piece must not sweep on room move");
        Check.True(rarePolicy.ChainOnManualPickup, "Rare 8-piece must chain remaining drops on manual pickup");

        // 4) 6件稀有 + 2件神器混搭 -> Rare（不因升级单件龙袍失去自动拾物）
        var mixed = MakeCharacterWithAvatars(
            Enumerable.Range(0, 6).Select(s => ((ushort)s, 3000u + (uint)s))
                .Concat(new[] { ((ushort)6, 4006u), ((ushort)7, 4007u) }));
        Check.Equal(Client110AvatarAutoPickupTier.Rare, Client110AvatarAutoPickupRules.Evaluate(mixed, Lookup).Tier);

        // 5) 8件全神器 -> Artifact (450ms, 切房兜底 + 连锁)
        var eightArtifact = MakeCharacterWithAvatars(Enumerable.Range(0, 8).Select(s => ((ushort)s, 4000u + (uint)s)));
        var artifactPolicy = Client110AvatarAutoPickupRules.Evaluate(eightArtifact, Lookup);
        Check.Equal(Client110AvatarAutoPickupTier.Artifact, artifactPolicy.Tier);
        Check.Equal(TimeSpan.FromMilliseconds(450), artifactPolicy.Delay);
        Check.True(artifactPolicy.SweepOnRoomMove, "Artifact 8-piece must sweep remaining drops before room move");
        Check.True(artifactPolicy.ChainOnManualPickup, "Artifact 8-piece must chain remaining drops on manual pickup");
    }

    private static void EligibleDropsFilterByRoomAndOwnerAndOrderBySceneSlot()
    {
        var room = new LocalDungeonRoom(0, 0, 1001, [new LocalDungeonMonster(2001, 110, 0)]);
        var d1 = new LocalDungeonGroundDrop(0x01920002u, 0, 0, 402, 7, "k1", new LocalDungeonDropReward(100)) { SceneSlot = 5 };
        var d2 = new LocalDungeonGroundDrop(0x01920001u, 0, 0, 402, 0, "k1", new LocalDungeonDropReward(200)) { SceneSlot = 2 };
        var otherOwner = new LocalDungeonGroundDrop(0x01920003u, 0, 0, 402, 99, "k1", new LocalDungeonDropReward(300)) { SceneSlot = 1 };
        var otherRoom = new LocalDungeonGroundDrop(0x01930001u, 1, 0, 403, 7, "k2", new LocalDungeonDropReward(400)) { SceneSlot = 3 };

        var run = LocalDungeonState.Empty with
        {
            Phase = LocalDungeonPhase.Ready,
            Room = room,
            GroundDrops = ImmutableDictionary<uint, LocalDungeonGroundDrop>.Empty
                .Add(d1.ObjectKey, d1)
                .Add(d2.ObjectKey, d2)
                .Add(otherOwner.ObjectKey, otherOwner)
                .Add(otherRoom.ObjectKey, otherRoom)
        };

        var eligible = Client110AvatarAutoPickupRules.SelectEligibleDrops(run, characterId: 7);
        Check.Equal(2, eligible.Length);
        Check.Equal((ushort)2, eligible[0].SceneSlot);
        Check.Equal((ushort)5, eligible[1].SceneSlot);
    }

    private static async Task Rare8SetAutoPicksUpAfterDelayWithoutFakeAck43AndSkipsRoomMoveSweep()
    {
        var drops = new FixedDropCatalog(
            new LocalDungeonDropReward(1500),
            new LocalDungeonDropReward(0, MaterialTemplate) { StackCount = 3 },
            new LocalDungeonDropReward(0, EquipmentTemplate, QualitySeed: 1, Durability: EquipmentTemplate.MaximumDurability));

        var prevLookup = Client110AvatarAutoPickup.GradeLookup;
        var prevDelay = Client110AvatarAutoPickup.DelayOverride;
        try
        {
            Client110AvatarAutoPickup.GradeLookup = id => id >= 3000 && id < 3010 ? (byte)3 : (byte)0;
            Client110AvatarAutoPickup.DelayOverride = _ => TimeSpan.FromMilliseconds(35);

            await using var harness = await AutoPickupHarness.CreateAsync(drops, avatarTemplateBase: 3000u);
            var loadedFrames = await harness.EnterAndLoadAsync();

            // 进图首次加载绝不可推送干扰刷图的系统公告弹窗（Op488）
            Check.True(!loadedFrames.Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode),
                "Rare 8-piece must not emit disruptive entry announcement popup (N488) on C37");

            // 杀怪掉落 3 件（金币+材料+装备）
            ushort mobActor = LocalDungeonNavigation.ActorBase(harness.Run);
            var (killRes, killSent) = await harness.SendAsync(39, BuildMonsterDeath110(mobActor, harness.Character.Id), seq: 10);
            Check.Equal("LocalDungeonCombatAccepted", killRes.Outcome);
            Check.True(killSent.Any(f => f.Class == 0 && f.Opcode == 38), "Kill must emit N38 ground drops");

            // 等待后台延迟自动拾取触发并推送完全部 3 条 N39
            await WaitUntilAsync(() => harness.Run.GroundDrops.IsEmpty && harness.BackgroundNoticeCount(39) >= 3, TimeSpan.FromSeconds(3));
            Check.True(harness.Run.GroundDrops.IsEmpty, "Rare 8-piece must auto-pickup all drops after delay");

            // 校验后台推送帧：必须包含 3 条 N39，且绝不允许包含伪 ACK43 (Class=1, Op=43) 或 N488 弹窗
            var bgFrames = harness.DrainBackgroundFrames();
            Check.Equal(3, bgFrames.Count(f => f.Class == 0 && f.Opcode == 39));
            Check.True(!bgFrames.Any(f => f.Class == 1 && f.Opcode == 43), "Auto-pickup must never emit synthetic ACK43");
            Check.True(!bgFrames.Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode), "Auto-pickup must never emit N488 popup notice");
            Check.True(bgFrames.Any(f => f.Class == 0 && f.Opcode == 14), "Auto-pickup must push N14 bag/gold updates");

            // 校验真实权威资产：金币 +1500、材料×3、装备×1
            Check.Equal(1500L, harness.Assets.Gold);
            Check.Equal(3u, LocalItemRules.All(harness.Assets).Single(i => i.Template.TemplateId == 121).Count);
            Check.Equal(1, LocalItemRules.All(harness.Assets).Count(i => i.Template.TemplateId == 5001));

            // 测试稀有档切房前不兜底：把延迟拉长到 10 秒，进 Boss 房杀小怪前先切房场景
            Client110AvatarAutoPickup.DelayOverride = _ => TimeSpan.FromSeconds(10);
            var (moveRes, _) = await harness.SendAsync(45, BuildMoveRoom118(1, 0), seq: 11);
            Check.Equal("LocalDungeonRoomStarted", moveRes.Outcome);
            var (load2Res, _) = await harness.SendAsync(37, new byte[8], seq: 12);
            Check.Equal("LocalDungeonLoaded", load2Res.Outcome);

            ushort mob2 = LocalDungeonNavigation.ActorBase(harness.Run);
            var (kill2Res, _) = await harness.SendAsync(39, BuildMonsterDeath110(mob2, harness.Character.Id), seq: 13);
            Check.Equal("LocalDungeonCombatAccepted", kill2Res.Outcome);
            Check.Equal(3, harness.Run.GroundDrops.Count);

            // 稀有档清完中间房 (1,0) 后立刻切往 Boss 房 (2,0)：不会同步兜底，掉落仍留在地上
            var (moveBossRes, moveBossFrames) = await harness.SendAsync(45, BuildMoveRoom118(2, 0), seq: 14);
            Check.Equal("LocalDungeonRoomStarted", moveBossRes.Outcome);
            Check.True(!moveBossFrames.Any(f => f.Class == 0 && f.Opcode == 39), "Rare 8-piece must not sweep on room move");
            Check.Equal(3, harness.Run.GroundDrops.Count);
        }
        finally
        {
            Client110AvatarAutoPickup.GradeLookup = prevLookup;
            Client110AvatarAutoPickup.DelayOverride = prevDelay;
        }
    }

    private static async Task Artifact8SetSweepsRemainingDropsBeforeRoomMoveAndNeverMisses()
    {
        var drops = new FixedDropCatalog(
            new LocalDungeonDropReward(4200),
            new LocalDungeonDropReward(0, MaterialTemplate) { StackCount = 5 },
            new LocalDungeonDropReward(0, EquipmentTemplate, QualitySeed: 1, Durability: EquipmentTemplate.MaximumDurability));

        var prevLookup = Client110AvatarAutoPickup.GradeLookup;
        var prevDelay = Client110AvatarAutoPickup.DelayOverride;
        try
        {
            Client110AvatarAutoPickup.GradeLookup = id => id >= 4000 && id < 4010 ? (byte)4 : (byte)0;
            // 故意拉长延迟到 30 秒，模拟玩家击杀后 50ms 就秒跑进下个房间的极限场景！
            Client110AvatarAutoPickup.DelayOverride = _ => TimeSpan.FromSeconds(30);

            await using var harness = await AutoPickupHarness.CreateAsync(drops, avatarTemplateBase: 4000u);
            await harness.EnterAndLoadAsync();

            ushort mobActor = LocalDungeonNavigation.ActorBase(harness.Run);
            var (killRes, _) = await harness.SendAsync(39, BuildMonsterDeath110(mobActor, harness.Character.Id), seq: 10);
            Check.Equal("LocalDungeonCombatAccepted", killRes.Outcome);
            Check.Equal(3, harness.Run.GroundDrops.Count);

            // 秒切下个房间 (1,0)：神器 8 件套必须在切房前同步扫光本房全部 3 件掉落！
            var (moveRes, moveSent) = await harness.SendAsync(45, BuildMoveRoom118(1, 0), seq: 11);
            Check.Equal("LocalDungeonRoomStarted", moveRes.Outcome);
            Check.True(harness.Run.GroundDrops.IsEmpty, "Artifact 8-piece must sweep all remaining drops before room move");
            Check.Equal(3, moveSent.Count(f => f.Class == 0 && f.Opcode == 39));
            Check.True(!moveSent.Any(f => f.Class == 1 && f.Opcode == 43), "Room-move sweep must not emit fake ACK43");
            Check.Equal(4200L, harness.Assets.Gold);
            Check.Equal(5u, LocalItemRules.All(harness.Assets).Single(i => i.Template.TemplateId == 121).Count);
            Check.Equal(1, LocalItemRules.All(harness.Assets).Count(i => i.Template.TemplateId == 5001));
        }
        finally
        {
            Client110AvatarAutoPickup.GradeLookup = prevLookup;
            Client110AvatarAutoPickup.DelayOverride = prevDelay;
        }
    }

    private static async Task Rare8SetChainsRemainingDropsOnManualPickup()
    {
        var drops = new FixedDropCatalog(
            new LocalDungeonDropReward(900),
            new LocalDungeonDropReward(0, MaterialTemplate) { StackCount = 2 },
            new LocalDungeonDropReward(0, EquipmentTemplate, QualitySeed: 1, Durability: EquipmentTemplate.MaximumDurability));

        var prevLookup = Client110AvatarAutoPickup.GradeLookup;
        var prevDelay = Client110AvatarAutoPickup.DelayOverride;
        try
        {
            Client110AvatarAutoPickup.GradeLookup = id => id >= 3000 && id < 3010 ? (byte)3 : (byte)0;
            Client110AvatarAutoPickup.DelayOverride = _ => TimeSpan.FromSeconds(30);

            await using var harness = await AutoPickupHarness.CreateAsync(drops, avatarTemplateBase: 3000u);
            await harness.EnterAndLoadAsync();

            ushort mobActor = LocalDungeonNavigation.ActorBase(harness.Run);
            var (killRes, _) = await harness.SendAsync(39, BuildMonsterDeath110(mobActor, harness.Character.Id), seq: 10);
            Check.Equal("LocalDungeonCombatAccepted", killRes.Outcome);
            Check.Equal(3, harness.Run.GroundDrops.Count);

            // 玩家踩金币或手动按一次 X 拾取第 1 件 -> 应发 1 个 ACK43 + 3 个 N39（剩余 2 件一并连锁吸完）
            var firstDrop = harness.Run.GroundDrops.Values.OrderBy(d => d.SceneSlot).First();
            var (pickRes, pickSent) = await harness.SendAsync(43, BuildPickup20(firstDrop.SceneSlot), seq: 11);
            Check.Equal("LocalDungeonPickupAccepted", pickRes.Outcome);
            Check.True(harness.Run.GroundDrops.IsEmpty, "Manual pickup with Rare 8-piece must chain-sweep remaining drops in room");
            Check.Equal(1, pickSent.Count(f => f.Class == 1 && f.Opcode == 43));
            Check.Equal(3, pickSent.Count(f => f.Class == 0 && f.Opcode == 39));
            Check.Equal(900L, harness.Assets.Gold);
        }
        finally
        {
            Client110AvatarAutoPickup.GradeLookup = prevLookup;
            Client110AvatarAutoPickup.DelayOverride = prevDelay;
        }
    }

    private static async Task OrdinaryAvatarDoesNotAutoPickupAndLeavesDropsOnGround()
    {
        var drops = new FixedDropCatalog(new LocalDungeonDropReward(700));
        var prevLookup = Client110AvatarAutoPickup.GradeLookup;
        var prevDelay = Client110AvatarAutoPickup.DelayOverride;
        try
        {
            Client110AvatarAutoPickup.GradeLookup = _ => 2; // 高级装扮
            Client110AvatarAutoPickup.DelayOverride = _ => TimeSpan.FromMilliseconds(20);

            await using var harness = await AutoPickupHarness.CreateAsync(drops, avatarTemplateBase: 2000u);
            var loadedFrames = await harness.EnterAndLoadAsync();
            Check.True(!loadedFrames.Any(f => f.Class == 0 && f.Opcode == LocalServerNoticePackets.Opcode),
                "Ordinary/advanced avatars must not emit auto-pickup entry announcement");

            ushort mobActor = LocalDungeonNavigation.ActorBase(harness.Run);
            var (killRes, _) = await harness.SendAsync(39, BuildMonsterDeath110(mobActor, harness.Character.Id), seq: 10);
            Check.Equal("LocalDungeonCombatAccepted", killRes.Outcome);
            await Task.Delay(80);

            Check.Equal(1, harness.Run.GroundDrops.Count);
            Check.Equal(0L, harness.Assets.Gold);
        }
        finally
        {
            Client110AvatarAutoPickup.GradeLookup = prevLookup;
            Client110AvatarAutoPickup.DelayOverride = prevDelay;
        }
    }

    private static Task RealPvf110AvatarGradeCatalogReadsRareAndArtifactGrades()
    {
        const string pvfPath = @"C:\Games\110CN\110CN\Script.pvf";
        const string profilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        if (!File.Exists(pvfPath) || !File.Exists(profilePath))
            return Task.CompletedTask;

        using var provider = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog = new Client110AvatarGradeCatalog(provider);
        var itemTemplates = new LocalPvfItemTemplates(provider);
        var uniqueCatalog = new LocalUniqueAvatarCatalog(provider, new LocalAvatarCompoundCatalog(provider), new LocalPlayerMailPolicy(provider, itemTemplates));
        uniqueCatalog.Prepare(0, []);
        var def = uniqueCatalog.Definition(0);
        Check.True(def is not null && def.Products.Length > 0, "Job 0 must have artifact avatar definitions in 110CN PVF");

        uint artifactId = def!.Products[0].Product.Template.TemplateId;
        Check.Equal((byte)4, catalog.GetGrade(artifactId));

        var compound = new LocalAvatarCompoundCatalog(provider);
        compound.Prepare(0, []);
        var pool = compound.Pool(0, 0);
        Check.True(pool is not null && pool.Rare.Length > 0, "Job 0 hat must have rare avatar pool in 110CN PVF");
        uint rareId = pool!.Rare[0].Template.TemplateId;
        Check.Equal((byte)3, catalog.GetGrade(rareId));

        // 110CN 云服 DisableFixedExpirations=true 时，带 [expiration date] 的稀有克隆上衣 401500255 必须能通过神器装扮 PrepareInput
        bool previousFlag = LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            var fixedExpCompound = new LocalAvatarCompoundCatalog(provider);
            var fixedExpUnique = new LocalUniqueAvatarCatalog(provider, fixedExpCompound, new LocalPlayerMailPolicy(provider, itemTemplates));
            fixedExpUnique.Prepare(0, [401500255u]);
            var input401500255 = fixedExpUnique.Input(401500255u);
            Check.True(input401500255 is { Allowed: true, Grade: 3 },
                "Fixed-[expiration date] rare clone avatar 401500255 must be allowed when DisableFixedExpirations=true");
            Check.True(input401500255!.Template.ResourceExpiration is null,
                "Fixed-[expiration date] rare clone avatar must strip ResourceExpiration when DisableFixedExpirations=true");
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = previousFlag;
        }
        return Task.CompletedTask;
    }

    private static void UniqueAvatarPrepareInputHonorsDisableFixedExpirationsAndKeepsRelativePeriodRejected()
    {
        static string AvatarDef(uint id, string extraTag) =>
            $"[name]\n`TestClone{id}`\n[grade]\n3\n[attach type]\n`[trade]`\n[usable job]\n`[swordman]`\n[/usable job]\n" +
            $"[equipment type]\n`[coat avatar]` 0\n[minimum level]\n1\n[item category]\n`clear avatar`\n[/item category]\n" +
            "[avatar select ability]\n0 `[MAGICAL_ATTACK]` `+` 55\n[/avatar select ability]\n" + extraTag;

        static string OutputAvatarDef(uint id, string slot) =>
            $"[name]\n`Out{id}`\n[grade]\n2\n[attach type]\n`[trade]`\n[usable job]\n`[swordman]`\n[/usable job]\n" +
            $"[equipment type]\n`[{slot} avatar]` 0\n[minimum level]\n1\n" +
            "[avatar type select]\n7 0 0 300 0 0 0 30 0 0 660 0 0 0 0 0 0 1980 0 0 0 0 0 0 4500 0 0 2 `[A socket]` `[A socket]`\n[/avatar type select]\n" +
            "[avatar select ability]\n0 `[MAGICAL_ATTACK]` `+` 55\n[/avatar select ability]\n";

        var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["skill/abilitydatas.dat"] = "",
            ["stackable/21.stk"] = "[stackable type]\n`[etc]` 0\n[usable job]\n`[all]`\n[/usable job]\n[stack limit]\n1000\n[minimum level]\n1\n",
            ["stackable/899.stk"] = "[stackable type]\n`[etc]` 0\n[usable job]\n`[all]`\n[/usable job]\n[stack limit]\n1000\n[minimum level]\n1\n",
            ["stackable/490704046.stk"] = "[stackable type]\n`[etc]` 0\n[action type]\n`[bind cube]` 5\n[usable job]\n`[all]`\n[/usable job]\n[stack limit]\n1000\n[minimum level]\n1\n",
            ["etc/compoundavatar.etc"] = "1 `compound_sm.etc`\n"
        };
        var eqIndex = new Dictionary<long, string>
        {
            [900001] = "equipment/clone_fixed_exp.equ",
            [900002] = "equipment/clone_usable_period.equ"
        };
        texts["equipment/clone_fixed_exp.equ"] = AvatarDef(900001, "[expiration date]\n`2024-02-22 06:00:00`\n");
        texts["equipment/clone_usable_period.equ"] = AvatarDef(900002, "[usable period]\n15\n");

        var stkIndex = new Dictionary<long, string>
        {
            [21] = "stackable/21.stk",
            [899] = "stackable/899.stk",
            [490704046] = "stackable/490704046.stk"
        };

        var partNames = new (string Section, string EquipSlot)[]
        {
            ("hat", "hat"), ("hair", "hair"), ("face", "face"), ("coat", "coat"),
            ("pants", "pants"), ("shoes", "shoes"), ("neck", "breast"), ("belt", "waist")
        };
        var compoundEtc = new System.Text.StringBuilder();
        compoundEtc.AppendLine("[rare rate]");
        foreach (var (sec, _) in partNames) compoundEtc.AppendLine($"`{sec}` 950");
        compoundEtc.AppendLine("[/rare rate]");
        compoundEtc.AppendLine("[upper rare rate]");
        foreach (var (sec, _) in partNames) compoundEtc.AppendLine($"`{sec}` 325");
        compoundEtc.AppendLine("[/upper rare rate]");
        uint nextOutId = 910000;
        foreach (var (sec, eqSlot) in partNames)
        {
            uint r1 = nextOutId++, r2 = nextOutId++, r3 = nextOutId++, o1 = nextOutId++;
            foreach (uint oid in new[] { r1, r2, r3, o1 })
            {
                string path = $"equipment/out_{oid}.equ";
                eqIndex[oid] = path;
                texts[path] = OutputAvatarDef(oid, eqSlot);
            }
            compoundEtc.AppendLine($"[{sec} avatar]");
            compoundEtc.AppendLine($"3 {r1} 200 {r2} 300 {r3} 500 {o1} 1000");
            compoundEtc.AppendLine($"[/{sec} avatar]");
        }
        texts["etc/compound_sm.etc"] = compoundEtc.ToString();
        var indices = new Dictionary<string, IReadOnlyDictionary<long, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["equipment"] = eqIndex,
            ["stackable"] = stkIndex
        };

        bool previous = LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;
            var enabledCatalog = LocalAvatarCompoundCatalog.Parse(texts, indices);
            enabledCatalog.Prepare(0, [900001u, 900002u]);
            var fixedOn = enabledCatalog.Input(900001u);
            var relativeOn = enabledCatalog.Input(900002u);
            Check.True(fixedOn is { Allowed: true, Grade: 3 } && fixedOn.Template.ResourceExpiration is null,
                "Fixed-[expiration date] avatar must be allowed when DisableFixedExpirations=true");
            Check.True(relativeOn is { Allowed: false, Grade: 3 },
                "Relative [usable period] avatar must remain rejected even when DisableFixedExpirations=true");

            LocalFixedExpirationPolicy.DisableFixedExpirations = false;
            var disabledCatalog = LocalAvatarCompoundCatalog.Parse(texts, indices);
            disabledCatalog.Prepare(0, [900001u]);
            var fixedOff = disabledCatalog.Input(900001u);
            Check.True(fixedOff is { Allowed: false, Grade: 3 } && fixedOff.Template.ResourceExpiration is not null,
                "Fixed-[expiration date] avatar must remain rejected when DisableFixedExpirations=false");
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = previous;
        }
    }

    private static LocalCharacter MakeCharacterWithAvatars(IEnumerable<(ushort Slot, uint TemplateId)> wornAvatars)
    {
        var items = wornAvatars.Select(entry => new LocalSpecialAsset(
            Guid.NewGuid(),
            new LocalSpecialTemplate(entry.TemplateId, LocalSpecialItemKind.Avatar, entry.Slot, 0, 1, ushort.MaxValue, "hash"),
            Location: 3,
            Slot: entry.Slot,
            Attributes: new LocalItemAttributes(0, 0),
            Core153: ImmutableArray.Create(new byte[153]),
            Avatar: new LocalAvatarDetail(Guid.NewGuid(), ImmutableArray<byte>.Empty, ImmutableArray<byte>.Empty, 0)))
            .ToImmutableArray();

        var template = new LocalEntryTests.SyntheticTemplates().Get(0)!;
        return new LocalCharacter(
            1,
            template.Job,
            "AUTOHERO",
            110,
            0,
            0,
            0,
            template.Stats,
            0,
            0,
            0,
            100,
            0,
            0,
            ResourceHash,
            1000,
            new LocalTownPoint(38, 0, 100, 100, 5),
            null)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = new LocalProgressionState(0, 13, 2, 0, 156, 156, LocalProgressionRules.DayKey(DateTimeOffset.UtcNow), 100, 80),
                SpecialAssets = new LocalSpecialAssetsState(items)
            }
        };
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline)
                return;
            await Task.Delay(15);
        }
    }

    private static byte[] BuildEnter16(uint dungeonId)
    {
        byte[] body = new byte[21];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), dungeonId);
        return body;
    }

    private static byte[] BuildMoveRoom118(byte x, byte y)
    {
        byte[] body = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
        body[0] = x;
        body[1] = y;
        return body;
    }

    private static byte[] BuildMonsterDeath110(uint actorKey, ushort ownerKey)
    {
        byte[] body = new byte[74 + 14];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), actorKey);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4, 2), ownerKey);
        body[30] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(31, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(33, 2), ownerKey);
        BinaryPrimitives.WriteUInt64LittleEndian(body.AsSpan(35, 8), 5000);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(43, 2), 1);
        return body;
    }

    private static byte[] BuildPickup20(uint objectKey)
    {
        byte[] body = new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), objectKey);
        return body;
    }

    private sealed class FixedDropCatalog(params LocalDungeonDropReward[] rewards) : ILocalDungeonDropCatalog
    {
        private readonly ImmutableArray<LocalDungeonDropReward> _rewards = [.. rewards];
        public string Hash => new('D', 64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run, ushort actor, LocalDungeonMonster monster) => _rewards;
    }

    private sealed class TestTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => town == 38 && area == 1;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => town == 38 && area is 0 or 1 or 2 && x < 1000 && y < 1000;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => from.Town == 38 && from.Area == 0 && to.Town == 38 && to.Area == 2;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => IsRoom(town, area) ? new(38, 0, 699, 284, 5) : null;
        public int? DungeonGate(ushort town, ushort area) => town == 38 && area == 2 ? 320 : null;
    }

    private sealed class TestDungeons : ILocalDungeonCatalog
    {
        private readonly LocalDungeonDefinition _def;

        public TestDungeons()
        {
            var start = new LocalDungeonRoom(0, 0, 10010, [new LocalDungeonMonster(2001, 110, 0)]);
            var middle = new LocalDungeonRoom(1, 0, 10011, [new LocalDungeonMonster(2002, 110, 0)]);
            var boss = new LocalDungeonRoom(2, 0, 10012, [new LocalDungeonMonster(2003, 110, 3)]);
            _def = new LocalDungeonDefinition(1001u, 1, 0, 2, 0, start)
            {
                Rooms = [start, middle, boss],
                ResourceHash = new('A', 64),
                ExperienceMultiplier = 1m
            };
        }

        public ImmutableArray<uint> Available(int gate, byte level) => gate == 320 ? [1001u] : [];
        public LocalDungeonDefinition? Get(int gate, uint id, byte level) => gate == 320 && id == 1001u ? _def : null;
    }

    private sealed class TestTemplates(uint avatarTemplateBase) : ILocalCharacterTemplates
    {
        private readonly LocalEntryTests.SyntheticTemplates _base = new();

        public LocalCharacterTemplate? Get(byte job)
        {
            if (_base.Get(job) is not { } template)
                return null;

            var avatars = Enumerable.Range(0, 8).Select(s => new LocalSpecialAsset(
                Guid.NewGuid(),
                new LocalSpecialTemplate(avatarTemplateBase + (uint)s, LocalSpecialItemKind.Avatar, (ushort)s, 1, 1, ushort.MaxValue, ResourceHash),
                Location: 3,
                Slot: (ushort)s,
                Attributes: new LocalItemAttributes(1, 0),
                Core153: ImmutableArray.Create(new byte[153]),
                Avatar: new LocalAvatarDetail(Guid.NewGuid(), ImmutableArray<byte>.Empty, ImmutableArray<byte>.Empty, 0)))
                .ToImmutableArray();

            return template with
            {
                Gameplay = new LocalGameplayProfile(
                    [new LocalLearnedSkill(12, 1, 0)],
                    new LocalProgressionState(0, 13, 2, 0, 156, 156, LocalProgressionRules.DayKey(DateTimeOffset.UtcNow), 100, 80),
                    LocalQuestState.Empty,
                    Initialized: true)
                {
                    SpecialAssets = new LocalSpecialAssetsState(avatars)
                }
            };
        }
    }

    private sealed class FixedExperienceCatalog : ILocalDungeonExperienceCatalog
    {
        public uint Reward(uint monsterLevel, uint playerLevel, uint type, decimal multiplier) => 0;
        public string Hash => "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    }

    private sealed class AutoPickupHarness : IAsyncDisposable
    {
        private readonly string _dbPath;
        private readonly ConcurrentQueue<WirePacket> _backgroundFrames = new();
        private List<WirePacket>? _currentSent;
        private readonly object _sendGate = new();

        public GameSession Session { get; }
        public RouteRegistry Registry { get; }
        public LocalCharacter Character => Session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        public LocalDungeonState Run => Session.Snapshot.Get<LocalDungeonState>()!;
        public LocalAssetsSnapshot Assets => Session.Snapshot.Get<LocalAssetsSnapshot>()!;

        private AutoPickupHarness(string dbPath, GameSession session, RouteRegistry registry)
        {
            _dbPath = dbPath;
            Session = session;
            Registry = registry;
        }

        public static async Task<AutoPickupHarness> CreateAsync(ILocalDungeonDropCatalog drops, uint avatarTemplateBase)
        {
            string workDir = string.IsNullOrEmpty(Program.Work) ? Path.GetTempPath() : Program.Work;
            Directory.CreateDirectory(workDir);
            string dbPath = Path.Combine(workDir, $"client110-autopickup-{Guid.NewGuid():N}.sqlite");

            var store = new SqliteStateStore(dbPath);
            await store.InitializeLocalEntryAsync(default);

            var towns = new TestTowns();
            var dungeons = new TestDungeons();
            var quests = new LocalGameplayRulesTests.QuestCatalog();
            var templates = new TestTemplates(avatarTemplateBase);

            ICommandExecutor executor = new LocalEntryExecutor(store, templates, towns, quests);
            executor = new LocalDungeonExecutor(store, towns, dungeons, executor, store, quests, clientDelegatedCombat: true);
            executor = new LocalDungeonCombatExecutor(store, quests, new LocalGameplayRulesTests.ProgressionCatalog(),
                new FixedExperienceCatalog(), executor, enabled: true, drops: drops);
            executor = new LocalDungeonPickupExecutor(store, executor);
            executor = new LocalAssetsExecutor(store, executor);
            executor = new LocalRevivalExecutor(store, executor);
            executor = new LocalDungeonSettlementExecutor(store, store, executor);

            var session = new GameSession(16, executor);
            var entryModule = new LocalEntryModule(store, [1], () => 0);
            var registry = new RouteRegistry(Client110DungeonModule.Routes(entryModule.Routes(), quests));

            foreach (var (command, expectedStatus) in new (SessionCommand, string)[]
            {
                (new LocalLoginCommand(), "LoggedIn"),
                (new LocalListCommand(), "List"),
                (new LocalCreateCommand(0, "AUTOHERO", 0, CompleteOpening: true), "Created"),
                (new LocalSelectCommand(0), "Selected"),
                (new LocalTownSyncCommand(), "TownLoading"),
                (new LocalTownSyncCommand(), "TownReady"),
                (new LocalAssetsReadCommand(), "Projected"),
                (new LocalRoomReturnCommand(), "RoomReturned"),
                (new LocalTownChangeCommand(38, 2, 84, 249, 5, 38, 0), "TownAreaChanged")
            })
            {
                var step = await session.SubmitAsync(command);
                Check.Equal(expectedStatus, step.Status);
            }

            return new AutoPickupHarness(dbPath, session, registry);
        }

        public async Task<List<WirePacket>> EnterAndLoadAsync()
        {
            var (selRes, _) = await SendAsync(15, new byte[4], seq: 1);
            Check.Equal("LocalDungeonSelectorOpened", selRes.Outcome);
            var (enterRes, _) = await SendAsync(16, BuildEnter16(1001u), seq: 2);
            Check.Equal("LocalDungeonEntryStarted", enterRes.Outcome);
            var (loadRes, loadedSent) = await SendAsync(37, new byte[8], seq: 3);
            Check.Equal("LocalDungeonLoaded", loadRes.Outcome);
            return loadedSent;
        }

        public async Task<(RouteResult Result, List<WirePacket> Sent)> SendAsync(ushort opcode, byte[] body, ushort seq)
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode);
            if (!Registry.TryGet(key, out var handler))
                throw new InvalidOperationException($"Missing 110CN route for opcode {opcode}");

            var sent = new List<WirePacket>();
            lock (_sendGate)
                _currentSent = sent;

            var ctx = new RouteContext(
                Session,
                (raw, _) =>
                {
                    var decoded = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
                    lock (_sendGate)
                    {
                        if (_currentSent is not null)
                            _currentSent.Add(decoded);
                        else
                            _backgroundFrames.Enqueue(decoded);
                    }
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = true
            };

            try
            {
                var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, []);
                var result = await handler.HandleAsync(packet, ctx, CancellationToken.None);
                return (result, sent);
            }
            finally
            {
                lock (_sendGate)
                    _currentSent = null;
            }
        }

        public int BackgroundNoticeCount(ushort opcode)
            => _backgroundFrames.Count(f => f.Class == 0 && f.Opcode == opcode);

        public List<WirePacket> DrainBackgroundFrames()
        {
            var list = new List<WirePacket>();
            while (_backgroundFrames.TryDequeue(out var pkt))
                list.Add(pkt);
            return list;
        }

        public ValueTask DisposeAsync()
        {
            try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch { }
            return ValueTask.CompletedTask;
        }
    }
}

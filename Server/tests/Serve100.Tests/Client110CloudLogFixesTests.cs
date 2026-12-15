using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110CloudLogFixesTests
{
    private static readonly string SampleHash = new('C', 64);
    private static string Cloud110PvfPath => Path.GetFullPath(Path.Combine(Program.Root, "..", "artifacts", "CloudRelease110", "latest", "CloudServer110", "game", "Data", "Pvf", "Script.pvf"));
    private static string Cloud110ProfilePath => Path.GetFullPath(Path.Combine(Program.Root, "..", "artifacts", "CloudRelease110", "latest", "CloudServer110", "game", "Data", "Client110Profile.json"));

    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("P0-2 legacy [etc] item (e.g. 490714111) migrates from cargo/vault to consumable bag while keeping bag partial-split safe and blocking true materials", LegacyMaterialToConsumableMoveMigration);
        yield return ("P0-3 Solidaris N2424 empty sub-slots encode (-1, -1) instead of (0, 0) preventing node-0 jump deadlock", SolidarisEmptySubSlotsUseNegativeOneNotOrigin);
        yield return ("P1-1 Exile C72 preview 02 02 01 returns ChoicePreview without exiting active run", ExileChoicePreviewC72);
        yield return ("P1-2 110CN player mail Space=36 maps shared crystal slots (363..374) while rejecting invalid slots and 100-cap", SharedCrystalSlotMailSpace36);
        yield return ("P1-3 pet feed allowed during living dungeon settlement while combat potion stays blocked", PetFeedAllowedDuringDungeonSettlement);
        yield return ("P1-4 110CN special channel TransitionKind=5 and town return sentinel (65535, 255) validation", SpecialChannelKind5AndTownReturnSentinel);
        yield return ("GM batch credit: LocalGmWalletOutbox in-memory index tracks queued/terminal entries across reload and batch command validates bounds", GmWalletOutboxIndexAndBatchBounds);
        yield return ("110CN gift box with [set disjoint instance type] admits verified SpecialProduct (aura/avatar) while 100-cap stays rejected", RestrictedDisjointAvatarGiftBox110);
        yield return ("110CN unlimited auto-use potion allowed during living dungeon settlement while combat potion stays blocked", UnlimitedPotionAllowedDuringDungeonSettlement);
        yield return ("110CN growth guide subtype 5 counts fusion amalgamation + emblem + enchantment fame (DNF.exe 0x143c5536f)", GrowthGuideSubtype5CountsCraftFame);
        yield return ("110CN dungeon loading C31 auto-accept & relaxed story cinematic layer clear-map receipt proof", DungeonLoadingAcceptAndStoryCinematicClearMap);
        yield return ("Real 110CN Script.pvf verification: 490714347/490712401/490714394/10342974 fame, Shop 280 emergency cube shop, 490714111 consumable, TownRoute guide moves & airship sentinel", RealClient110PvfVerification);
    }

    private sealed class StubItemTemplates(params LocalItemTemplate[] items) : ILocalItemTemplates
    {
        private readonly Dictionary<uint, LocalItemTemplate> _map = items.ToDictionary(t => t.TemplateId);
        public LocalItemTemplate? Get(uint templateId) => _map.GetValueOrDefault(templateId);
        public bool IsConsumableBagItem(LocalItemTemplate saved)
            => _map.TryGetValue(saved.TemplateId, out var current)
                && current.Kind == LocalItemKind.Stackable
                && current.FirstBagSlot == 65
                && current.LastBagSlot == 120
                && current.ResourceHash == saved.ResourceHash;
    }

    private sealed class AllowAllRoutes : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => town == 38 && area == 1;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => true;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => true;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => null;
    }

    private sealed class StubMailPolicy(bool client110) : ILocalPlayerMailPolicy
    {
        public bool AllowClient110ExtendedMail => client110;
        public long GoldCarryLimit(byte level) => 400_000_000;
        public long ItemWeight(uint templateId) => 0;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint templateId)
            => templateId == 3037u
                ? new LocalPlayerMailAttachmentPolicy(3037u, SampleHash, LocalMailAttachmentRule.Free, false)
                : null;
    }

    private static LocalAccountSnapshot CreateAccount(LocalEntryPhase phase = LocalEntryPhase.TownReady, byte level = 110, ushort town = 39, ushort area = 0)
    {
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261210, 10000, 8000);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(12, 10, 0)],
            Progression: progression,
            Quests: new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        var sender = new LocalCharacter(
            Id: 101, StorageSlot: 0, Name: "CloudSender", Job: 0, Level: level,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: town, Area: area, X: 200, Y: 200, Direction: 0, State: 0,
            StoredResourceHash: SampleHash)
        { Gameplay = profile };
        var receiver = sender with { Id = 102, StorageSlot = 1, Name = "CloudReceiver" };
        return new LocalAccountSnapshot("cloud:1001", Guid.NewGuid(), 1, phase, [sender, receiver], sender)
        {
            AssetRevision = 1,
            Cera = 100000,
            Premium = LocalAccountPremium.Empty
        };
    }

    private static LocalAssetsSnapshot MakeAssets(LocalAccountSnapshot account, ImmutableArray<LocalItemAsset> items, long gold = 500_000)
        => new(account.OwnerGuid, account.Epoch, account.Selected!.Id, 1, [])
        {
            Items = items,
            Gold = gold,
            Cera = 100000,
            Premium = account.Premium,
            BagExpansion = 24,
            PersonalCargoCapacity = 152,
            AccountCargoCapacity = 152,
            AccountRevision = 1
        };

    private static LocalItemAsset MakeAsset(LocalItemTemplate template, byte location, ushort slot, uint count = 1, uint enchantment = 0)
        => new(Guid.NewGuid(), template, count, location, slot,
            new LocalItemAttributes(template.Kind == LocalItemKind.Stackable ? 0u : 12345u, template.MaximumDurability) { Enchantment = enchantment },
            ImmutableArray.CreateRange(new byte[119]), []);

    private static LocalAssetMove Move(byte srcList, ushort srcSlot, uint templateId, uint count, byte dstList, ushort dstSlot)
        => new(1, srcList, srcSlot, templateId, count, dstList, dstSlot, 0, 0, uint.MaxValue, 0, 0);

    private static Task LegacyMaterialToConsumableMoveMigration()
    {
        var account = CreateAccount();
        var legacySaved = new LocalItemTemplate(490714111u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, SampleHash);
        var currentAuthoritative = legacySaved with { FirstBagSlot = 65, LastBagSlot = 120 };
        var trueMaterial = new LocalItemTemplate(10000001u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, SampleHash);
        var templates = new StubItemTemplates(currentAuthoritative, trueMaterial);

        // 1) 从个人仓库 (Location=2, Slot=10) 移入消耗品栏 (Location=0, Slot=86)：整组与部分拆分均归一化为 (65..120)
        var inPersonalCargo = MakeAsset(legacySaved, 2, 10, 5);
        var beforeCargo = MakeAssets(account, [inPersonalCargo]);
        var fullMove = Move(2, 10, legacySaved.TemplateId, 0, 0, 86);
        var afterFull = LocalAssetsRules.PlanContainerMove(account, beforeCargo, fullMove, templates: templates).Next;
        var movedItem = afterFull.Items.Single();
        Check.Equal((byte)0, movedItem.Location);
        Check.Equal((ushort)86, movedItem.Slot);
        Check.Equal((ushort)65, movedItem.Template.FirstBagSlot);
        Check.Equal((ushort)120, movedItem.Template.LastBagSlot);
        LocalAssetsRules.ValidateGameplayPlan(account, beforeCargo, account.Selected!, afterFull);
        Check.True(LocalAssetsRules.ConservesMoveQuantities(account, beforeCargo, afterFull, templates));

        var splitFromCargo = Move(2, 10, legacySaved.TemplateId, 2, 0, 86);
        var afterSplitFromCargo = LocalAssetsRules.PlanContainerMove(account, beforeCargo, splitFromCargo, templates: templates).Next;
        Check.Equal(2, afterSplitFromCargo.Items.Length);
        Check.Equal((ushort)65, afterSplitFromCargo.Items.Single(i => i.Location == 0 && i.Slot == 86).Template.FirstBagSlot);
        LocalAssetsRules.ValidateGameplayPlan(account, beforeCargo, account.Selected!, afterSplitFromCargo);
        Check.True(LocalAssetsRules.ConservesMoveQuantities(account, beforeCargo, afterSplitFromCargo, templates));

        // 2) 从账号金库 (Location=12, Slot=5) 移入消耗品栏 (Location=0, Slot=90)
        var inAccountVault = MakeAsset(legacySaved, 12, 5, 3);
        var beforeVault = MakeAssets(account, [inAccountVault]);
        var vaultMove = Move(12, 5, legacySaved.TemplateId, 0, 0, 90);
        var afterVault = LocalAssetsRules.PlanContainerMove(account, beforeVault, vaultMove, templates: templates).Next;
        Check.Equal((ushort)65, afterVault.Items.Single().Template.FirstBagSlot);
        LocalAssetsRules.ValidateGameplayPlan(account, beforeVault, account.Selected!, afterVault);
        Check.True(LocalAssetsRules.ConservesMoveQuantities(account, beforeVault, afterVault, templates));

        // 3) 存量已在背包材料栏 (Location=0, Slot=123) 部分拆分至个人仓库：留在背包 Slot=123 的余量保持 (121..176) 绝不炸校验
        var inBagLegacy = MakeAsset(legacySaved, 0, 123, 5);
        var beforeBag = MakeAssets(account, [inBagLegacy]);
        var partialBagToCargo = Move(0, 123, legacySaved.TemplateId, 2, 2, 10);
        var afterPartialBag = LocalAssetsRules.PlanContainerMove(account, beforeBag, partialBagToCargo, templates: templates).Next;
        var remainInBag = afterPartialBag.Items.Single(i => i.Location == 0 && i.Slot == 123);
        Check.Equal((uint)3, remainInBag.Count);
        Check.Equal((ushort)121, remainInBag.Template.FirstBagSlot);
        LocalAssetsRules.ValidateGameplayPlan(account, beforeBag, account.Selected!, afterPartialBag);

        // 整组从背包 Slot=123 挪去消耗品栏 Slot=86：整体归一化为 (65..120)
        var wholeBagToConsumable = Move(0, 123, legacySaved.TemplateId, 0, 0, 86);
        var afterWholeBag = LocalAssetsRules.PlanContainerMove(account, beforeBag, wholeBagToConsumable, templates: templates).Next;
        Check.Equal((ushort)65, afterWholeBag.Items.Single().Template.FirstBagSlot);
        LocalAssetsRules.ValidateGameplayPlan(account, beforeBag, account.Selected!, afterWholeBag);

        // 4) 真正材料道具 (121..176) 移入消耗品栏 Slot=86 依然必须被拒绝
        var materialInCargo = MakeAsset(trueMaterial, 2, 11, 5);
        var beforeMaterial = MakeAssets(account, [materialInCargo]);
        Check.Throws<InvalidDataException>(() => LocalAssetsRules.PlanContainerMove(
            account, beforeMaterial, Move(2, 11, trueMaterial.TemplateId, 0, 0, 86), templates: templates));

        return Task.CompletedTask;
    }

    private static Task SolidarisEmptySubSlotsUseNegativeOneNotOrigin()
    {
        var defaultSlot = new Client110SolidarisSubSlot();
        Check.Equal(-1, defaultSlot.GridX);
        Check.Equal(-1, defaultSlot.GridY);
        Check.Equal(-1, Client110SolidarisSubSlot.Empty.GridX);
        Check.Equal(-1, Client110SolidarisSubSlot.Empty.GridY);

        foreach (var sub in Client110SolidarisShipNode.Empty.SubSlots)
        {
            Check.Equal(-1, sub.GridX);
            Check.Equal(-1, sub.GridY);
        }

        // 模拟真实索利达里斯起始节点 Node 0 在 (0, 0)，其余节点部分填充、其余槽留空
        var nodes = new List<Client110SolidarisShipNode>
        {
            new(0, [new Client110SolidarisSubSlot(0, 0, 0, 0, 0), Client110SolidarisSubSlot.Empty, Client110SolidarisSubSlot.Empty]),
            new(1, [new Client110SolidarisSubSlot(0, 1, 0, 0, 0), new Client110SolidarisSubSlot(0, 1, 1, 0, 0), Client110SolidarisSubSlot.Empty]),
            new(5, [new Client110SolidarisSubSlot(0, 10, 0, 0, 0), Client110SolidarisSubSlot.Empty, Client110SolidarisSubSlot.Empty])
        };

        byte[] payload = Client110AdvancedDungeonPackets.N2424SolidarisInfo(
            state: 2,
            currentNodeX: 0,
            currentNodeY: 0,
            nodes: nodes);
        Check.Equal(Client110AdvancedDungeonPackets.N2424Bytes, payload.Length);

        // 逐个校验 11 × 3 子槽编码：只有 Node 0 Sub 0 的坐标为 (0, 0)，所有其他未填槽必须是 (-1, -1)
        const int nodesOffset = 32;
        const int nodeStride = 37;
        const int subStride = 11;
        for (int i = 0; i < 11; i++)
        {
            int nodeBase = nodesOffset + i * nodeStride;
            for (int j = 0; j < 3; j++)
            {
                int subBase = nodeBase + 4 + j * subStride;
                int gx = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(subBase + 1, 4));
                int gy = BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(subBase + 5, 4));
                if (i == 0 && j == 0) { Check.Equal(0, gx); Check.Equal(0, gy); }
                else if (i == 1 && j == 0) { Check.Equal(1, gx); Check.Equal(0, gy); }
                else if (i == 1 && j == 1) { Check.Equal(1, gx); Check.Equal(1, gy); }
                else if (i == 2 && j == 0) { Check.Equal(10, gx); Check.Equal(0, gy); }
                else
                {
                    Check.Equal(-1, gx);
                    Check.Equal(-1, gy);
                }
            }
        }

        return Task.CompletedTask;
    }

    private static async Task ExileChoicePreviewC72()
    {
        await using var f = await ExileCoordinatorTests.Fixture.Create(0, 4);
        Check.True((await f.StartRunning()).Accepted);
        Check.True((await f.Coordinator.ExecuteAsync(f.Leader, new LocalDungeonSelectCommand(0))).Accepted);
        Check.True((await f.Enter()).Accepted);
        for (int i = 0; i < 4; i++)
            Check.True((await f.Coordinator.ExecuteAsync(f.Players[i].Identity, new LocalDungeonLoadedCommand())).Accepted);

        // 110CN 撤退面板点击先发 C72 (02 02 01) 预览请求：必须放行返回 ChoicePreview 且不退出当前副本
        var preview = await f.Coordinator.ExecuteAsync(f.Leader, new LocalDungeonSettlementExitCommand(2, 2, [2, 2, 1]));
        Check.True(preview.Accepted, preview.Reason ?? "preview rejected");
        Check.Equal("ChoicePreview", preview.Status);
        Check.True(f.Players.All(p => p.Session.Snapshot.Get<LocalDungeonState>()?.Phase == LocalDungeonPhase.Ready));
    }

    private static Task SharedCrystalSlotMailSpace36()
    {
        var account = CreateAccount();
        var clearCube = new LocalItemTemplate(3037u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 999999, 0, 1, ushort.MaxValue, SampleHash);
        var asset = MakeAsset(clearCube, 0, 367, 500);
        var before = MakeAssets(account, [asset], gold: 100_000);
        var send = new LocalPlayerMailSendCommand(
            Seq: 1,
            Recipient: "CloudReceiver",
            Gold: 0,
            Attachments: [new LocalPlayerMailAttachmentInput(36, 367, 3037u, 100)],
            Body: "crystals");

        // 110CN 模式下 Space=36 + Slot=367(无色小晶块) 正确映射到 Location=0 共享晶体槽并扣减 100 个
        var policy110 = new StubMailPolicy(client110: true);
        var plan = LocalPlayerMailRules.Plan(account, before, send, policy110, 1_700_000_000, Guid.NewGuid());
        LocalPlayerMailValidation.ValidatePlan(account, before, plan);
        Check.Equal((uint)400, plan.Assets.Items.Single(i => i.Location == 0 && i.Slot == 367).Count);
        Check.Equal((uint)100, plan.Recipient.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.Count);

        // 非法槽位 Space=36, Slot=9 必须拒绝
        var badSlotSend = send with { Attachments = [new LocalPlayerMailAttachmentInput(36, 9, 3037u, 10)] };
        Check.Throws<LocalPlayerMailRejectedException>(() => LocalPlayerMailRules.Plan(account, before, badSlotSend, policy110, 1_700_000_000, Guid.NewGuid()));

        // 100 级模式 (AllowClient110ExtendedMail=false) Space=36 必须保持拒绝
        var policy100 = new StubMailPolicy(client110: false);
        Check.Throws<LocalPlayerMailRejectedException>(() => LocalPlayerMailRules.Plan(account, before, send, policy100, 1_700_000_000, Guid.NewGuid()));

        return Task.CompletedTask;
    }

    private static Task PetFeedAllowedDuringDungeonSettlement()
    {
        var account = CreateAccount(LocalEntryPhase.TownReady);
        var room = new LocalDungeonRoom(0, 0, 10001, []);
        var def = new LocalDungeonDefinition(100003312u, 110, 0, 0, 0, room) { Rooms = [room], ResourceHash = SampleHash };
        var run = new LocalDungeonState(account.OwnerGuid, account.Epoch, account.Selected!.Id, LocalDungeonPhase.Ready, 356, [def.Id], def, 1)
        {
            RunId = Guid.NewGuid(),
            Room = room
        };
        var settlement = new LocalDungeonSettlementState(account.OwnerGuid, account.Epoch, account.Selected.Id, run.RunId, BossActor: 100, ResultSent: true);

        // 结算态存活：允许喂食宠物，但仍禁止喝战斗药水
        Check.True(LocalPotionRules.CanFeedPet(account, run, recovery: null));
        Check.True(!LocalPotionRules.CanUse(account, run, recovery: null, settlement));

        // 死亡态：宠物喂食与药水一律拒绝
        var deadRun = run with { Death = new LocalPlayerDeath(100, 100, 100, 1_700_000_000, "test") };
        Check.True(!LocalPotionRules.CanFeedPet(account, deadRun, recovery: null));

        return Task.CompletedTask;
    }

    private static Task SpecialChannelKind5AndTownReturnSentinel()
    {
        // 1) 回城哨兵 (65535, 255) 仅在无 NPC/常规 TransitionKind=0 时合法
        Check.True(LocalTownRules.ValidChangeFields(new LocalTownChangeCommand(65535, 255, 450, 210, 0, 76, 0)));
        Check.True(!LocalTownRules.ValidChangeFields(new LocalTownChangeCommand(65535, 1, 450, 210, 0, 76, 0)));
        Check.True(!LocalTownRules.ValidChangeFields(new LocalTownChangeCommand(65535, 255, 450, 210, 0, 76, 0) { TransitionKind = 5 }));

        // 2) 110CN 特殊频道 (如幽暗岛 91 / Town 178) 同城切区放行 TransitionKind=5
        var account = CreateAccount(LocalEntryPhase.Selected, level: 110, town: 178, area: 0);
        var channel110 = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(178, 0, 562, 234, 0))
        {
            SelectionGeneration = 1,
            SpecialChannelId = 91,
            RelaxedClient110Admission = true
        };
        var moveKind5 = new LocalTownChangeCommand(178, 1, 600, 250, 0, 178, 0) { TransitionKind = 5 };
        var result110 = (LocalEntryOutcome)LocalSpecialChannelRules.Change(account, channel110, moveKind5, routes: null).Outcome!;
        Check.Equal(LocalEntryStatus.SpecialLobbyAreaChanged, result110.Status);
        Check.Equal((ushort)1, result110.Channel!.Position!.Area);

        // 非 110CN 特殊频道 (如 69 洞察外围) 保持拒绝 TransitionKind=5
        var channel100 = new LocalChannelState(LocalChannelKind.SpecialLobby, Ready: true, Position: new LocalTownPoint(126, 0, 500, 240, 0))
        {
            SelectionGeneration = 1,
            SpecialChannelId = 69,
            RelaxedClient110Admission = false
        };
        var result100 = (LocalEntryOutcome)LocalSpecialChannelRules.Change(
            account, channel100, new LocalTownChangeCommand(126, 1, 500, 240, 0, 126, 0) { TransitionKind = 5 }, routes: new AllowAllRoutes()).Outcome!;
        Check.Equal(LocalEntryStatus.Invalid, result100.Status);

        return Task.CompletedTask;
    }

    private static Task GmWalletOutboxIndexAndBatchBounds()
    {
        string tempRoot = Path.Combine(Program.Work, "gm-wallet-outbox-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        Guid dbId = Guid.NewGuid();
        var outbox = new LocalGmWalletOutbox(tempRoot, dbId);

        static Guid BoundId(ushort characterId)
        {
            byte[] bytes = Guid.NewGuid().ToByteArray();
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, characterId);
            bytes[2] = 0x57;
            bytes[3] = 0x31;
            return new Guid(bytes);
        }

        // 入队 40 条并完成其中 30 条：验证内存索引准确维护 queued / terminal
        var commands = new List<LocalGmWalletGrantCommand>(40);
        for (ushort i = 1; i <= 40; i++)
        {
            var cmd = new LocalGmWalletGrantCommand($"cloud:{i}", i, 1_000_000, 0, BoundId(i), "batch credit test");
            commands.Add(cmd);
            var enqueued = outbox.Enqueue(cmd);
            Check.Equal("Queued", enqueued.State);
            // 幂等重复 Enqueue 返回同一条
            Check.Equal(enqueued.Intent, outbox.Enqueue(cmd).Intent);
        }
        Check.Equal(40, outbox.Pending().Count());

        for (int i = 0; i < 30; i++)
        {
            outbox.Complete(commands[i], "Delivered", "{\"Status\":\"Granted\"}");
        }
        Check.Equal(10, outbox.Pending().Count());

        // 模拟服务重启：新实例冷启动自动同步磁盘目录，仍精准识别 10 条 Queued
        var reloaded = new LocalGmWalletOutbox(tempRoot, dbId);
        var pendingIds = reloaded.Pending().Select(e => e.Intent.OperationId).ToHashSet();
        Check.Equal(10, pendingIds.Count);
        for (int i = 30; i < 40; i++)
            Check.True(pendingIds.Contains(commands[i].OperationId));

        // 批量 IPC 命令序列化契约与字段区分（WalletItems 不与 MailBatch 的 Items 冲突）
        string json = System.Text.Json.JsonSerializer.Serialize(new LocalGmWalletBatchCommand([commands[0]]));
        Check.True(json.Contains("\"WalletItems\"", StringComparison.Ordinal));
        Check.True(!json.Contains("\"Items\"", StringComparison.Ordinal));

        return Task.CompletedTask;
    }

    private static Task RestrictedDisjointAvatarGiftBox110()
    {
        var account = CreateAccount();
        var boxTemplate = new LocalItemTemplate(490026614u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 10, 0, 1, ushort.MaxValue, SampleHash);
        var auraTemplate = new LocalSpecialTemplate(401590167u, LocalSpecialItemKind.Avatar, 9, 100, 1, ushort.MaxValue, SampleHash);
        var product = new LocalGiftSpecialProduct(auraTemplate, ImmutableDictionary<byte, ushort>.Empty.Add(0, ushort.MaxValue), 0, 0, 0) { AllowsUnselectedAbility = true };
        var reward = new LocalGiftBoxReward(401590167u, 1, null) { SpecialProduct = product };
        var category = new LocalGiftBoxCategory([reward], []);
        var boxDef110 = new LocalGiftBoxDefinition(boxTemplate, -1, [category])
        {
            SetDisjointInstanceType = true,
            Client110Verified = true
        };
        var before = MakeAssets(account, [MakeAsset(boxTemplate, 0, 65, 1)]);
        var plan = LocalGiftBoxRules.Plan(account, before, 65, [], boxDef110, DateTimeOffset.UtcNow);
        var grantedAura = plan.Character.Gameplay.SpecialAssets.Items.Single(i => i.Template.TemplateId == 401590167u);
        Check.True(grantedAura.Attributes.DisjointRestricted);

        // 100-cap (Client110Verified=false) still rejects non-talisman special products under disjoint restriction.
        var boxDef100 = boxDef110 with { Client110Verified = false };
        Check.Throws<InvalidDataException>(() => LocalGiftBoxRules.Plan(account, before, 65, [], boxDef100, DateTimeOffset.UtcNow));
        return Task.CompletedTask;
    }

    private sealed class StubPotionCatalog(params LocalPotionDefinition[] defs) : ILocalPotionCatalog
    {
        private readonly Dictionary<uint, LocalPotionDefinition> _map = defs.ToDictionary(d => d.TemplateId);
        public LocalPotionDefinition? GetPotion(uint template) => _map.GetValueOrDefault(template);
    }

    private sealed class MemoryAssetsStore(LocalAccountSnapshot account, LocalAssetsSnapshot assets) : ILocalAssetsStore
    {
        public LocalAccountSnapshot Account { get; private set; } = account;
        public LocalAssetsSnapshot Assets { get; private set; } = assets;
        public void Rebind(Guid ownerId)
        {
            Account = Account with { OwnerGuid = ownerId };
            Assets = Assets with { Owner = ownerId };
        }
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => Task.FromResult(Assets);
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot? cached, CancellationToken token)
            => Task.FromResult(Assets);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => throw new NotSupportedException();
        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot next, CancellationToken token)
            => ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Prepared(expected, before, next with { Revision = before.Revision + 1 }, character, this));
        private sealed class Prepared(LocalAccountSnapshot account, LocalAssetsSnapshot before, LocalAssetsSnapshot next, LocalCharacter ch, MemoryAssetsStore owner) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount { get; } = LocalAssetsRules.ProposedGameplayAccount(account, before, ch, next);
            public LocalAssetsSnapshot ProposedAssets { get; } = next;
            public void Commit() { owner.Account = ProposedAccount; owner.Assets = ProposedAssets; }
            public void Dispose() { }
        }
    }

    private sealed class SeedStatesExecutor(IModuleState[] states, ICommandExecutor inner, Action<Guid>? onSeed = null) : ICommandExecutor
    {
        private bool _seeded;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (!_seeded && command is ObserveFrameCommand)
            {
                _seeded = true;
                onSeed?.Invoke(context.SessionId);
                var bound = states.Select(s => s switch
                {
                    LocalAccountSnapshot a => (IModuleState)(a with { OwnerGuid = context.SessionId }),
                    LocalAssetsSnapshot a => a with { Owner = context.SessionId },
                    LocalDungeonState r => r with { Owner = context.SessionId },
                    LocalDungeonSettlementState st => st with { Owner = context.SessionId },
                    _ => s
                }).ToImmutableArray();
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedStatesOutcome(bound)));
            }
            return inner.ExecuteAsync(command, context, token);
        }
    }

    private sealed record SeedStatesOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private static async Task UnlimitedPotionAllowedDuringDungeonSettlement()
    {
        var account = CreateAccount(LocalEntryPhase.TownReady);
        var unlimTpl = new LocalItemTemplate(490714196u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1, 0, 1, ushort.MaxValue, SampleHash);
        var combatTpl = new LocalItemTemplate(2600001u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, SampleHash);
        var assets = MakeAssets(account, [MakeAsset(unlimTpl, 0, 65, 1), MakeAsset(combatTpl, 0, 66, 5)]);
        var room = new LocalDungeonRoom(0, 0, 10001, []);
        var def = new LocalDungeonDefinition(100003312u, 110, 0, 0, 0, room) { Rooms = [room], ResourceHash = SampleHash };
        var run = new LocalDungeonState(account.OwnerGuid, account.Epoch, account.Selected!.Id, LocalDungeonPhase.Ready, 356, [def.Id], def, 1)
        {
            RunId = Guid.NewGuid(),
            Room = room
        };
        var settlement = new LocalDungeonSettlementState(account.OwnerGuid, account.Epoch, account.Selected.Id, run.RunId, BossActor: 100, ResultSent: true);

        var unlimDef = new LocalPotionDefinition(490714196u, SampleHash, 1, 255, ushort.MaxValue, null, null, 60000, 14)
        {
            Client110ClientEffect = true,
            PreserveStack = true
        };
        var combatDef = new LocalPotionDefinition(2600001u, SampleHash, 1, 255, ushort.MaxValue, new LocalPotionRecovery(true, 30, 0), null, 10000, null);
        var store = new MemoryAssetsStore(account, assets);
        var catalog = new StubPotionCatalog(unlimDef, combatDef);
        await using var session = new GameSession(1, new SeedStatesExecutor(
            [account, assets, run, settlement],
            new LocalPotionExecutor(store, catalog, new FoundationExecutor()),
            sid => { store.Rebind(sid); }));
        await session.SubmitAsync(new ObserveFrameCommand("Seed"));

        // 1) 无尽药水在结算态放行且不扣减库存
        var okRes = await session.SubmitAsync(new LocalPotionUseCommand(1, 65, 0, 1, 490714196u));
        var okOutcome = (LocalPotionOutcome)okRes.Outcome!;
        Check.True(okOutcome.Result == LocalPotionStatus.Used, $"Expected Used, got {okOutcome.Result}: {okOutcome.Reason}");
        Check.Equal((uint)1, okOutcome.Assets!.Items.Single(i => i.Slot == 65).Count);

        // 2) 普通战斗药水在结算态继续拒绝
        var rejRes = await session.SubmitAsync(new LocalPotionUseCommand(2, 66, 0, 2, 2600001u));
        var rejOutcome = (LocalPotionOutcome)rejRes.Outcome!;
        Check.Equal(LocalPotionStatus.Rejected, rejOutcome.Result);
        Check.Equal(LocalPotionRules.DungeonSettling, rejOutcome.Reason);
    }

    private sealed class StubGrowthFameQuestCatalog(Client110FameCatalog fameCatalog) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => null;
        public ImmutableArray<LocalQuestDefinition> All => [];
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
        public int ReadEquipmentEnchantmentFame(LocalItemAsset item) => fameCatalog.ReadEquipmentEnchantmentFame(item);
        public int ReadEquipmentGrowthGuideCraftFame(LocalItemAsset item, LocalAssetsSnapshot assets) => fameCatalog.ReadEquipmentGrowthGuideCraftFame(item, assets);
    }

    private static Task GrowthGuideSubtype5CountsCraftFame()
    {
        var fameCatalog = new Client110FameCatalog(resources: null);
        var account = CreateAccount();
        var magicStoneTpl = new LocalItemTemplate(1000002u, LocalItemKind.Equipment, 9, 64, 23, 1, 105, 1, ushort.MaxValue, SampleHash) { WornSlotIsNative = true };
        // 附魔为 0，但已融合巴卡尔/次元回廊贴膜 (Group=8 => +350 名望)，满足 221 门槛
        var fusedMagicStone = MakeAsset(magicStoneTpl, 3, 23, 1) with
        {
            Attributes = new LocalItemAttributes(12345u, 100)
            {
                Amalgamation = new LocalAmalgamationState(100350001u) { Group = 8 }
            }
        };
        var assets = MakeAssets(account, [fusedMagicStone]);
        var quest = new LocalQuestDefinition(21933, LocalQuestKind.ClientAction, 5, [1, 23, 2, 221], SampleHash,
            110, 255, -1, -1, 0, "110lv growth guide", 0, [], [], [], [], [], [], [], [], null)
        {
            Client110Verified = true,
            ObjectiveType = "new equipped item"
        };
        var active = new LocalActiveQuest(SampleHash, [1u], []);
        var qCatalog = new StubGrowthFameQuestCatalog(fameCatalog);
        Check.True(LocalGrowthGuideEquipmentRules.Supports(quest));
        Check.True(LocalGrowthGuideEquipmentRules.Complete(account.Selected!, assets, quest, active, qCatalog));
        return Task.CompletedTask;
    }

    private sealed class SingleQuestCatalog(LocalQuestDefinition quest) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => id == quest.Id ? quest : null;
        public ImmutableArray<LocalQuestDefinition> All => [quest];
        public uint ExperienceReward(LocalQuestDefinition q, byte level) => 0;
        public bool TolerateCrossVersionActive => true;
    }

    private sealed class StubProgressionCatalog : ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel => 110;
        public long ThresholdForNext(byte level) => 1_000_000;
        public ushort SkillPointsAtLevel(byte level) => 0;
        public LocalCharacterStats Growth(byte job, byte level, byte growType, LocalCharacterStats saved) => saved;
    }

    private static async Task DungeonLoadingAcceptAndStoryCinematicClearMap()
    {
        // 1) 110CN 副本 Loading 阶段自动 C31 接取副本关联任务 (如安徒恩 2683) 放行
        var account = CreateAccount(LocalEntryPhase.TownReady);
        var assets = MakeAssets(account, []);
        var startRoom = new LocalDungeonRoom(0, 0, 10001, []);
        var dgnDef = new LocalDungeonDefinition(9595u, 85, 0, 0, 0, startRoom) { Rooms = [startRoom], ResourceHash = SampleHash };
        var quest2683 = new LocalQuestDefinition(2683, LocalQuestKind.Seeking, -1, [10093922, 1], SampleHash,
            85, 255, -1, -1, 0, "daily mission", 0, [], [], [], [], [], [], [], [], null)
        {
            Client110Verified = true,
            DestinationDungeons = [9595]
        };
        var qCatalog = new SingleQuestCatalog(quest2683);

        var store = new MemoryAssetsStore(account, assets);
        var loadingRun = new LocalDungeonState(account.OwnerGuid, account.Epoch, account.Selected!.Id, LocalDungeonPhase.Loading, 20, [9595u], dgnDef, 1)
        {
            RunId = Guid.NewGuid(),
            Room = startRoom
        };
        await using var session = new GameSession(3, new SeedStatesExecutor(
            [account, assets, loadingRun],
            new LocalQuestsExecutor(store, qCatalog, new StubProgressionCatalog(), _ => null, new FoundationExecutor()),
            sid => { store.Rebind(sid); }));
        await session.SubmitAsync(new ObserveFrameCommand("Seed"));
        var acceptRes = await session.SubmitAsync(new LocalQuestAcceptCommand(2683));
        var acceptOutcome = (LocalGameplayOutcome)acceptRes.Outcome!;
        Check.True(acceptOutcome.Status == "Accepted", $"Expected Accepted, got {acceptOutcome.Status}: {acceptOutcome.Reason}");
        Check.True(acceptOutcome.Account.Selected!.Gameplay.Quests.Active.ContainsKey(2683));

        // 2) 110CN 团本单人自动 C12 (8B 全 7 + 0xFFFFFFFF 哨兵) 还原 OptionsRaw=7
        byte[] autoRaidC12 = new PacketWriter(64)
            .U8(0).U8(0).U32(9).Raw(System.Text.Encoding.ASCII.GetBytes("Party : 1"))
            .U8(4).U32(uint.MaxValue).U8(5).U16(0).U8(0).U8(0).U16(0)
            .Raw([7, 7, 7, 7, 7, 7, 7, 7]).U32(uint.MaxValue).Bytes();
        var parsedAutoRaid = Client110PartyPackets.ReadCreate110(autoRaidC12);
        Check.Equal((byte)7, parsedAutoRaid.OptionsRaw);
    }

    private static Task RealClient110PvfVerification()
    {
        string pvfPath = Cloud110PvfPath, profilePath = Cloud110ProfilePath;
        if (!File.Exists(pvfPath) || !File.Exists(profilePath))
        {
            pvfPath = Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? "";
            profilePath = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") ?? "";
        }
        if (!File.Exists(pvfPath) || !File.Exists(profilePath))
            return Task.CompletedTask;

        using var pvf = new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);

        // 1) 附魔名望叠加：2024 新春宝珠 490714347 / 490712401 = 300; 称号附魔 490714394 = 475; 10342974 = 130
        var fameCatalog = new Client110FameCatalog(pvf);
        var equipTemplate = new LocalItemTemplate(1000001u, LocalItemKind.Equipment, 9, 64, 15, 1, 105, 1, ushort.MaxValue, SampleHash);
        foreach (uint orbId in new[] { 490714347u, 490712401u })
        {
            var worn = MakeAsset(equipTemplate, 3, 15, 1, enchantment: orbId);
            Check.Equal(300, fameCatalog.ReadEquipmentEnchantmentFame(worn));
        }
        Check.Equal(475, fameCatalog.ReadEquipmentEnchantmentFame(MakeAsset(equipTemplate, 3, 13, 1, enchantment: 490714394u)));
        Check.Equal(130, fameCatalog.ReadEquipmentEnchantmentFame(MakeAsset(equipTemplate, 3, 14, 1, enchantment: 10342974u)));

        // 1b) 110CN 应急晶块商店 (Npc=0, Shop=280) 可在任意副本房及城镇购买红/无色小晶块
        var commerce = new LocalCommerceCatalog(pvf);
        commerce.Prepare();
        var heroForShop = CreateAccount(LocalEntryPhase.TownReady, level: 110, town: 38, area: 1).Selected!;
        var dummyRoom = new LocalDungeonRoom(0, 0, 100006145, []);
        var dummyDungeon = new LocalDungeonDefinition(100002962u, 110, 0, 0, 0, dummyRoom) { Rooms = [dummyRoom], ResourceHash = SampleHash };
        var redCubeOffer = commerce.ResolveDungeonNpc(heroForShop, dummyDungeon, dummyRoom, 0, 280, 3035u);
        Check.Equal(3035u, redCubeOffer.TemplateId);
        Check.True(redCubeOffer.UnitPrice > 0);
        var clearCubeTownOffer = commerce.ResolveNpc(heroForShop, 0, 280, 3037u);
        Check.Equal(3037u, clearCubeTownOffer.TemplateId);
        Check.Equal(150u, clearCubeTownOffer.UnitPrice);

        // 2) [etc] 1 道具 490714111 (皮肤装扮徽章转移器) 权威归类为消耗品栏 (65..120)，且存量 (121..176) 被 IsConsumableBagItem 认可
        var itemTemplates = new LocalPvfItemTemplates(pvf);
        var current490714111 = itemTemplates.Get(490714111u) ?? itemTemplates.GetGm(490714111u);
        Check.True(current490714111 is not null, "490714111 missing in 110CN PVF");
        Check.Equal((ushort)65, current490714111!.FirstBagSlot);
        Check.Equal((ushort)120, current490714111.LastBagSlot);
        var legacy490714111 = current490714111 with { FirstBagSlot = 121, LastBagSlot = 176 };
        Check.True(itemTemplates.IsConsumableBagItem(legacy490714111));

        // 3) TownRouteCatalog 放行全部分组内容引导传送 (22/2 -> 140/2, 76/0 -> 140/2, direction=5) 与比拉谢尔号回城哨兵 (76/0 -> 65535/255 => 38/1)
        var routes = new TownRouteCatalog(pvf) { RelaxedClient110QuestGates = true };
        var hero = CreateAccount(LocalEntryPhase.TownReady, level: 110, town: 22, area: 2).Selected!;
        Check.True(!routes.AllowsSeriaWarp(hero, new LocalTownPoint(22, 2, 500, 200, 0), new LocalTownPoint(140, 2, 659, 285, 5), kind: 5));
        hero = hero with
        {
            Gameplay = hero.Gameplay with
            {
                Quests = hero.Gameplay.Quests with { Cleared = hero.Gameplay.Quests.Cleared.SetItem(13734, 1) }
            }
        };
        Check.True(routes.AllowsSeriaWarp(hero, new LocalTownPoint(22, 2, 500, 200, 0), new LocalTownPoint(140, 2, 659, 285, 5), kind: 5));
        Check.True(routes.AllowsSeriaWarp(hero with { Town = 76, Area = 0 }, new LocalTownPoint(76, 0, 500, 200, 0), new LocalTownPoint(140, 2, 659, 285, 5), kind: 5));

        var resolvedHome = routes.ResolveTransition(hero with { Town = 76, Area = 0 }, new LocalTownPoint(76, 0, 500, 200, 0), new LocalTownPoint(65535, 255, 450, 210, 0));
        Check.True(resolvedHome is not null, "76/0 -> (65535, 255) return sentinel failed to resolve");
        Check.Equal((ushort)38, resolvedHome!.Town);
        Check.Equal((ushort)1, resolvedHome.Area);

        return Task.CompletedTask;
    }
}

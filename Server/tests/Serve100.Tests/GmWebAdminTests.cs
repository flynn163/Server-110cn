using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static class GmWebAdminTests
{
    private static readonly string SyntheticHash = new('A', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("GM advanced mail supports gold-only, crafted weapon with top quality/amp and rejects invalid craft", AdvancedMail);
        yield return ("GM offline item editor validates revisions and edits stacks, craft, cargo, avatar and pet data", EditItems);
        yield return ("GM maintenance supports wallet delta, fatigue restore, account contracts and safe/force mail cleanup", MaintenanceRules);
        yield return ("GM catalog infers weapon subtypes, filters placeholders and remains v1 cache compatible", CatalogEnhancements);
        yield return ("GM audit log persists JSONL entries, filters with pagination and exports UTF-8 BOM CSV", AuditLog);
    }

    private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) SyntheticOfflineState()
    {
        var baseChar = new LocalCharacter(1, 0, "测试剑魂", 0, 100, 1, 1,
            new(ImmutableDictionary<string, long>.Empty), 38, 1, 0, 0, 0, 0, SyntheticHash);
        var ch = baseChar with
        {
            Gameplay = baseChar.Gameplay with
            {
                Initialized = true,
                Progression = baseChar.Gameplay.Progression with { Fatigue = 12, FatigueLimit = 156 }
            }
        };
        var account = LocalAccountSnapshot.Empty(Guid.Empty, "cloud:1001") with
        {
            Phase = LocalEntryPhase.Exited,
            Cera = 500,
            Selected = ch,
            Characters = [ch]
        };
        var assets = new LocalAssetsSnapshot(Guid.Empty, 0, ch.Id, ch.Revision, [])
        {
            Cera = 500,
            Gold = 10_000,
            Coin = 10
        };
        return (account, assets);
    }

    private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) CommitPlan(
        LocalAccountSnapshot account, LocalGmOfflineGrantPlan plan)
    {
        long nextRev = plan.Assets.Revision + 1;
        var committedReceipts = plan.Assets.Receipts.ToImmutableDictionary(
            p => p.Key,
            p => p.Value.Revision == 0 ? p.Value with { Revision = nextRev } : p.Value);
        var committedAssets = plan.Assets with { Revision = nextRev, Receipts = committedReceipts };
        var committedChar = plan.Character with { Revision = nextRev };
        var committedAccount = account with
        {
            Cera = committedAssets.Cera,
            Premium = committedAssets.Premium,
            Selected = committedChar,
            Characters = [committedChar]
        };
        return (committedAccount, committedAssets);
    }

    private static Task EditItems()
    {
        var (account, assets) = SyntheticOfflineState();
        var now = DateTimeOffset.FromUnixTimeSeconds(1_760_000_000);
        var avatar = SpecialAssetsTests.Asset(LocalSpecialItemKind.Avatar, 3);
        var pet = SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet, id: 101);
        var artifact = SpecialAssetsTests.Asset(LocalSpecialItemKind.PetArtifact, id: 102);
        var ch = account.Selected!;
        ch = ch with { Gameplay = ch.Gameplay with { SpecialAssets = new([avatar, pet, artifact]) } };
        account = account with { Selected = ch, Characters = [ch] };
        var core = new byte[119].ToImmutableArray();
        var material = new LocalItemAsset(Guid.NewGuid(),
            new(10003, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, SyntheticHash),
            5, 0, 65, new(0, 0), core, []);
        var cargo = material with { InstanceId = Guid.NewGuid(), Location = 2, Slot = 0 };
        var weapon = new LocalItemAsset(Guid.NewGuid(),
            new(10001, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 100, ushort.MaxValue, SyntheticHash),
            1, 0, 9, new(12345, 22, Enchantment: 750), core.SetItem(42, 7), [1, 2, 3]);
        var shared = cargo with { InstanceId = Guid.NewGuid(), Location = 12 };
        assets = LocalItemRules.WithItems(assets, [material, cargo, weapon, shared]) with
        {
            AccountCargoCapacity = 8, AccountRevision = 9_007_199_254_740_993
        };
        account = account with { AssetRevision = assets.AccountRevision };
        var edit = new LocalGmItemEdit(material.InstanceId, material.Template.TemplateId, 0, 65,
            assets.Revision.ToString(), assets.AccountRevision.ToString(), "Count", Count: 6);
        var command = new LocalGmMaintenanceCommand(account.Account, ch.Id, LocalGmMaintenanceKind.EditItem,
            Guid.NewGuid(), "测试离线物品维护") { ItemEdit = edit };
        LocalGmOfflineGrantPlan Plan(LocalGmItemEdit input)
            => LocalGmMaintenanceRules.Plan(account, assets, command with { ItemEdit = input }, now);
        var request = new GmWebMaintenanceRequest(ch.Id, "EditItem", command.OperationId, "test", ItemEdit: edit);
        var json = JsonSerializer.Serialize(request, JsonSerializerOptions.Web);
        Check.Equal(edit, JsonSerializer.Deserialize<GmWebMaintenanceRequest>(json, JsonSerializerOptions.Web)!.ItemEdit!);
        Check.Throws<JsonException>(() => JsonSerializer.Deserialize<GmWebMaintenanceRequest>(
            json.Replace("\"location\":0,", ""), JsonSerializerOptions.Web));
        var count = Plan(edit);
        Check.Equal(6u, count.Assets.Items.Single(i => i.InstanceId == material.InstanceId).Count);
        LocalAssetsRules.ValidateGameplayPlan(account, assets, count.Character, count.Assets);
        var (_, committed) = CommitPlan(account, count);
        Check.Throws<InvalidDataException>(() => LocalGmMaintenanceRules.Receipt(committed, command));
        var countKey = LocalGmMaintenanceRules.ReceiptKey(command.OperationId);
        committed = committed with { Receipts = committed.Receipts.SetItem(countKey, committed.Receipts[countKey] with
            { Grants = LocalAssetMutations.Granted(assets, count.Assets) }) };
        Check.True(LocalGmMaintenanceRules.Receipt(committed, command) is not null);
        Check.Throws<InvalidDataException>(() => LocalGmMaintenanceRules.Receipt(committed,
            command with { ItemEdit = edit with { Count = 7 } }));
        Check.Throws<InvalidDataException>(() => LocalGmMaintenanceRules.ValidateIntent(command with { CoinDelta = 1 }));
        Check.Throws<InvalidDataException>(() => LocalGmMaintenanceRules.ValidateIntent(command with { Kind = LocalGmMaintenanceKind.RestoreFatigue }));
        Check.Throws<InvalidDataException>(() => LocalGmMaintenanceRules.Plan(account with { Phase = LocalEntryPhase.TownReady }, assets, command, now));
        Check.Throws<InvalidDataException>(() => LocalGmMaintenanceRules.Plan(account,
            assets with { Items = assets.Items.Replace(material, material with { Attributes = material.Attributes with { Locked = true } }) },
            command, now));
        foreach (var invalid in new[] { edit with { Count = 0 }, edit with { Count = 1001 }, edit with { Count = 5 },
            edit with { InstanceId = cargo.InstanceId }, edit with { TemplateId = 10001 }, edit with { Slot = 66 },
            edit with { Revision = "500" }, edit with { AccountRevision = "500" }, edit with { Forge = 1 } })
            Check.Throws<InvalidDataException>(() => Plan(invalid));

        var move = edit with { InstanceId = cargo.InstanceId, Location = 2, Slot = 0, Action = "Move", Count = null, DestinationSlot = 1 };
        var moved = Plan(move);
        Check.True(LocalItemRules.Same(cargo with { Slot = 1 }, moved.Assets.Items.Single(i => i.InstanceId == cargo.InstanceId)));
        LocalAssetsRules.ValidateGameplayPlan(account, assets, moved.Character, moved.Assets);
        Check.Throws<InvalidDataException>(() => Plan(move with { DestinationSlot = assets.PersonalCargoCapacity }));
        var sharedMove = Plan(move with { InstanceId = shared.InstanceId, Location = 12 });
        Check.True(!LocalItemRules.SameSharedAssets(assets, sharedMove.Assets));
        LocalAssetsRules.ValidateGameplayPlan(account, assets, sharedMove.Character, sharedMove.Assets);
        Check.Throws<InvalidDataException>(() => Plan(edit with { Action = "Move", Count = null, DestinationSlot = 9 }));
        var craft = edit with { InstanceId = weapon.InstanceId, TemplateId = weapon.Template.TemplateId, Slot = 9,
            Action = "Craft", Count = null, Reinforcement = 15, Forge = 8, AmplificationType = 3, AmplificationValue = 513 };
        var plan = Plan(craft);
        var crafted = LocalItemRules.FromWeapon(plan.Assets.Weapons.Single());
        Check.True(LocalItemRules.Same(weapon with
        {
            Attributes = weapon.Attributes with { Reinforcement = 15, Forge = 8, AmplificationType = 3, AmplificationValue = 513 },
            Raw119 = weapon.Raw119.SetItem(10, 15).SetItem(0x57, 8).SetItem(19, 3).SetItem(20, 1).SetItem(21, 2)
        }, crafted));
        // An ordinary gameplay request must still reject edits without the offline GM proof.
        Check.Throws<InvalidDataException>(() => LocalAssetsRules.ValidateGameplayPlan(account, assets, ch, plan.Assets));
        foreach (var invalid in new[] { craft with { Forge = 9 }, craft with { Reinforcement = 32 },
            craft with { AmplificationType = 0 }, craft with { AmplificationValue = 0 }, craft with { Forge = null } })
            Check.Throws<InvalidDataException>(() => Plan(invalid));

        var style = move with { InstanceId = avatar.InstanceId, TemplateId = avatar.Template.TemplateId,
            Location = avatar.Location, Slot = avatar.Slot, DestinationSlot = 4 };
        var changed = Plan(style);
        LocalAssetsRules.ValidateGameplayPlan(account, assets, changed.Character, changed.Assets);
        Check.Equal(avatar with { Slot = 4 }, changed.Character.Gameplay.SpecialAssets.Items[0]);
        Check.Throws<InvalidDataException>(() => Plan(style with { DestinationSlot = 120 }));
        var feed = style with { InstanceId = pet.InstanceId, TemplateId = pet.Template.TemplateId, Location = pet.Location,
            Slot = pet.Slot, Action = "Satiety", DestinationSlot = null, Satiety = 99 };
        var fed = Plan(feed);
        Check.Equal(pet with { Pet = pet.Pet! with { Satiety = 99, SatietyMicros = 0 } }, fed.Character.Gameplay.SpecialAssets.Items[1]);
        Check.Throws<InvalidDataException>(() => LocalAssetsRules.ValidateGameplayPlan(account, assets, fed.Character, fed.Assets));
        Check.Throws<InvalidDataException>(() => Plan(feed with { Satiety = 101 }));
        Check.Throws<InvalidDataException>(() => Plan(feed with { Action = "Move", Satiety = null, DestinationSlot = artifact.Slot }));
        Check.Equal(artifact with { Slot = 161 }, Plan(move with { InstanceId = artifact.InstanceId, TemplateId = artifact.Template.TemplateId,
            Location = artifact.Location, Slot = artifact.Slot, DestinationSlot = 161 }).Character.Gameplay.SpecialAssets.Items[2]);
        return Task.CompletedTask;
    }

    private static Task AdvancedMail()
    {
        var (account, assets) = SyntheticOfflineState();
        var now = DateTimeOffset.FromUnixTimeSeconds(1_760_000_000);

        // 1. 纯金币邮件 + 自定义标题/发件人/正文
        var goldCmd = new LocalGmMailGrantCommand("cloud:1001", 1, 0, 0, Guid.NewGuid(), "Pure gold test")
        {
            Sender = "活动大使",
            Title = "补偿金币",
            Body = "请查收 500 万金币",
            Gold = 5_000_000
        };
        var goldPlan = LocalGmOfflineGrantRules.Mail(account, assets, goldCmd, null, now);
        var goldMail = goldPlan.Character.Gameplay.Mailbox.Mails.Single();
        Check.Equal("活动大使", goldMail.Sender);
        Check.Equal("补偿金币", goldMail.Title);
        Check.Equal("请查收 500 万金币", goldMail.Body);
        Check.Equal(5_000_000u, goldMail.Gold);
        Check.Equal(0, goldMail.Attachments.Length);
        var (_, goldCommitted) = CommitPlan(account, goldPlan);
        Check.True(LocalGmOfflineGrantRules.MailReceipt(goldCommitted, goldCmd, null) is not null);
        // 幂等重放参数校验：修改金币后复用同 OperationId 必须被拒绝
        Check.Throws<InvalidDataException>(() =>
            LocalGmOfflineGrantRules.MailReceipt(goldCommitted, goldCmd with { Gold = 5_000_001 }, null));

        // 2. 打造武器邮件（最上级100% + 强化12 + 锻造8 + 红字力量110）+ 随信金币
        var weapon = new LocalItemTemplate(10001, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 100, ushort.MaxValue, SyntheticHash);
        var armor = new LocalItemTemplate(10002, LocalItemKind.Equipment, 9, 64, 14, 1, 35, 100, ushort.MaxValue, SyntheticHash);
        var mat = new LocalItemTemplate(10003, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, SyntheticHash);

        var craftCmd = new LocalGmMailGrantCommand("cloud:1001", 1, weapon.TemplateId, 1, Guid.NewGuid(), "Crafted weapon test")
        {
            Sender = "铁匠凯丽",
            Title = "神兵天降",
            Gold = 888,
            QualityPercent = 100,
            Reinforcement = 12,
            Forge = 8,
            AmplificationType = 3,
            AmplificationValue = 110
        };
        var craftPlan = LocalGmOfflineGrantRules.Mail(account, assets, craftCmd, weapon, now);
        var craftMail = craftPlan.Character.Gameplay.Mailbox.Mails.Single();
        Check.Equal(888u, craftMail.Gold);
        var att = craftMail.Attachments.Single().Asset;
        Check.Equal((byte)12, att.Attributes.Reinforcement);
        Check.Equal((byte)8, att.Attributes.Forge);
        Check.Equal((byte)3, att.Attributes.AmplificationType);
        Check.Equal((ushort)110, att.Attributes.AmplificationValue);
        Check.Equal(LocalQualityBoxRules.TopSeed, att.Attributes.QualitySeed);
        // 校验核心玩法资产守卫接受这件带打造的邮件附件
        LocalAssetsRules.ValidateGameplayPlan(account, assets, craftPlan.Character, craftPlan.Assets);

        // 3. 非法打造组合必须被拒绝
        // 非武器不能锻造
        Check.Throws<InvalidDataException>(() =>
            LocalGmOfflineGrantRules.ValidateMailIntent(craftCmd with { TemplateId = armor.TemplateId }, armor));
        // 堆叠材料不能强化/品级
        Check.Throws<InvalidDataException>(() =>
            LocalGmOfflineGrantRules.ValidateMailIntent(
                new LocalGmMailGrantCommand("cloud:1001", 1, mat.TemplateId, 10, Guid.NewGuid(), "bad") { Reinforcement = 10 }, mat));
        // 设置红字类型但数值为 0
        Check.Throws<InvalidDataException>(() =>
            LocalGmOfflineGrantRules.ValidateMailIntent(
                new LocalGmMailGrantCommand("cloud:1001", 1, weapon.TemplateId, 1, Guid.NewGuid(), "bad") { AmplificationType = 3, AmplificationValue = 0 }, weapon));
        // 强化超过 31 或锻造超过 8
        Check.Throws<InvalidDataException>(() =>
            LocalGmOfflineGrantRules.ValidateMailIntent(
                new LocalGmMailGrantCommand("cloud:1001", 1, weapon.TemplateId, 1, Guid.NewGuid(), "bad") { Reinforcement = 32 }, weapon));
        Check.Throws<InvalidDataException>(() =>
            LocalGmOfflineGrantRules.ValidateMailIntent(
                new LocalGmMailGrantCommand("cloud:1001", 1, weapon.TemplateId, 1, Guid.NewGuid(), "bad") { Forge = 9 }, weapon));

        return Task.CompletedTask;
    }

    private static Task MaintenanceRules()
    {
        var (account, assets) = SyntheticOfflineState();
        var now = DateTimeOffset.FromUnixTimeSeconds(1_760_000_000);

        // 1. 货币正负增减 + 负超限拒绝
        var wCmd = new LocalGmMaintenanceCommand("cloud:1001", 1, LocalGmMaintenanceKind.WalletDelta, Guid.NewGuid(), "wallet adjust")
        {
            CeraDelta = -200,
            GoldDelta = 50_000,
            CoinDelta = 5
        };
        var wPlan = LocalGmMaintenanceRules.Plan(account, assets, wCmd, now);
        Check.Equal(300L, wPlan.Assets.Cera);
        Check.Equal(60_000L, wPlan.Assets.Gold);
        Check.Equal(15L, wPlan.Assets.Coin);
        Check.True(LocalGmMaintenanceRules.IsExactOperatorGoldBypass(account, assets, wPlan.Assets, wPlan.Character));
        LocalAssetsRules.ValidateGameplayPlan(account, assets, wPlan.Character, wPlan.Assets);
        var (wAccount, wCommitted) = CommitPlan(account, wPlan);
        Check.True(LocalGmMaintenanceRules.Receipt(wCommitted, wCmd) is not null);
        // 扣减到负数拒绝
        Check.Throws<InvalidDataException>(() =>
            LocalGmMaintenanceRules.Plan(account, assets, wCmd with { OperationId = Guid.NewGuid(), CeraDelta = -600 }, now));

        // 2. 一键恢复满疲劳
        var fCmd = new LocalGmMaintenanceCommand("cloud:1001", 1, LocalGmMaintenanceKind.RestoreFatigue, Guid.NewGuid(), "restore fp");
        var fPlan = LocalGmMaintenanceRules.Plan(wAccount, wCommitted, fCmd, now);
        Check.Equal((ushort)156, fPlan.Character.Gameplay.Progression.Fatigue);
        LocalAssetsRules.ValidateGameplayPlan(wAccount, wCommitted, fPlan.Character, fPlan.Assets);
        var (fAccount, fCommitted) = CommitPlan(wAccount, fPlan);

        // 3. 四大账号契约设置（30天）与清空（0天）+ 守卫放行 + 非法编号拒绝
        var cCmd = new LocalGmMaintenanceCommand("cloud:1001", 1, LocalGmMaintenanceKind.SetContract, Guid.NewGuid(), "set conqueror")
        {
            ContractType = LocalPremiumRules.Conqueror,
            ContractDays = 30
        };
        var cPlan = LocalGmMaintenanceRules.Plan(fAccount, fCommitted, cCmd, now);
        Check.Equal(now.ToUnixTimeSeconds() + 30L * 86400, cPlan.Assets.Premium.ConquerorExpiresAt);
        Check.True(LocalGmMaintenanceRules.IsExactOperatorContractGrant(fAccount, fCommitted, cPlan.Assets, cPlan.Character));
        LocalAssetsRules.ValidateGameplayPlan(fAccount, fCommitted, cPlan.Character, cPlan.Assets);
        var (cAccount, cCommitted) = CommitPlan(fAccount, cPlan);

        var clearCmd = new LocalGmMaintenanceCommand("cloud:1001", 1, LocalGmMaintenanceKind.SetContract, Guid.NewGuid(), "clear conqueror")
        {
            ContractType = LocalPremiumRules.Conqueror,
            ContractDays = 0
        };
        var cleared = LocalGmMaintenanceRules.Plan(cAccount, cCommitted, clearCmd, now);
        Check.Equal(0L, cleared.Assets.Premium.ConquerorExpiresAt);
        LocalAssetsRules.ValidateGameplayPlan(cAccount, cCommitted, cleared.Character, cleared.Assets);
        var (clearedAccount, clearedCommitted) = CommitPlan(cAccount, cleared);

        // 110CN 黑钻 56 号合法，未知类型 99 号仍非法
        LocalGmMaintenanceRules.ValidateIntent(cCmd with { ContractType = LocalPremiumRules.BlackDiamond });
        Check.Throws<InvalidDataException>(() =>
            LocalGmMaintenanceRules.ValidateIntent(cCmd with { ContractType = 99 }));

        // 4. 邮箱安全删除 vs 强制删除
        var goldMailCmd = new LocalGmMailGrantCommand("cloud:1001", 1, 0, 0, Guid.NewGuid(), "unclaimed gold") { Gold = 100 };
        var withMail = LocalGmOfflineGrantRules.Mail(clearedAccount, clearedCommitted, goldMailCmd, null, now);
        var (acctWithMail, mailCommitted) = CommitPlan(clearedAccount, withMail);
        long mailId = acctWithMail.Selected!.Gameplay.Mailbox.Mails.Single().MailId;

        var safeDel = new LocalGmMaintenanceCommand("cloud:1001", 1, LocalGmMaintenanceKind.DeleteMails, Guid.NewGuid(), "safe del")
        {
            MailIds = [mailId],
            ForceDelete = false
        };
        // 未领取金币不能安全删除
        Check.Throws<InvalidDataException>(() =>
            LocalGmMaintenanceRules.Plan(acctWithMail, mailCommitted, safeDel, now));

        // 强制删除允许清除占位/未领邮件
        var forceDel = safeDel with { OperationId = Guid.NewGuid(), ForceDelete = true };
        var afterDel = LocalGmMaintenanceRules.Plan(acctWithMail, mailCommitted, forceDel, now);
        Check.Equal(0, LocalMailboxRules.Project(afterDel.Character.Gameplay.Mailbox).Mails.Length);

        return Task.CompletedTask;
    }

    private static async Task CatalogEnhancements()
    {
        var katana = GmWebCatalog.Parse(20001, "equipment", "equipment/character/swordman/weapon/katana/test.equ",
            "[name]\n`太极天帝剑`\n[minimum level]\n100\n[rarity]\n4\n[equipment type]\n`[weapon]` 0\n");
        Check.Equal("katana", katana.SubType);
        Check.Equal(1, katana.StackLimit);
        Check.True(!GmWebCatalog.IsPlaceholder(katana));

        var longbow = GmWebCatalog.Parse(20004, "equipment", "equipment/character/archer/weapon/longbow/test.equ",
            "[name]\n`吞噬本源长弓`\n[minimum level]\n105\n[rarity]\n4\n[equipment type]\n`[weapon]` 0\n");
        Check.Equal("longbow", longbow.SubType);

        var stack = GmWebCatalog.Parse(20002, "stackable", "stackable/material/crystal.stk",
            "[name]\n`堇青石`\n[minimum level]\n1\n[rarity]\n2\n[stackable type]\n`[material]` 0\n[stack limit]\n1000\n");
        Check.Equal(1000, stack.StackLimit);
        Check.True(stack.SubType is null);

        var dummy = new GmWebItem(20003, "name_99999", "stackable", "material", 1, 0, "stackable/dummy.stk");
        Check.True(GmWebCatalog.IsPlaceholder(dummy));

        // 模拟无 SubType/StackLimit 的 v1 缓存加载：自动推断武器子类与分类聚合
        string root = Path.Combine(Program.Work, "gm-cat-v1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string pvf = Path.Combine(root, "Script.pvf"), profile = Path.Combine(root, "profile.json"), cache = Path.Combine(root, "catalog.json");
        await File.WriteAllTextAsync(profile, "p");
        await File.WriteAllTextAsync(Path.Combine(root, "sk.dat"), "s");
        var v1Katana = new GmWebItem(20001, "太极天帝剑", "equipment", "weapon", 100, 4, "equipment/character/swordman/weapon/katana/test.equ");
        await GmWebCatalog.WriteCacheAsync(cache, pvf, profile, SyntheticHash, [v1Katana, longbow, stack, dummy], default);
        var loaded = new GmWebCatalog();
        await loaded.LoadAsync(pvf, profile, SyntheticHash, default, cache);
        Check.True(loaded.Ready, loaded.Error ?? "not ready");
        Check.Equal(v1Katana, loaded.FindById(20001));
        Check.Equal(v1Katana, loaded.FindItem(20001));
        Check.Equal("katana", GmWebCatalog.ResolveSubType(loaded.FindById(20001)!));
        Check.Equal("longbow", GmWebCatalog.ResolveSubType(loaded.FindById(20004)!));
        Check.Equal(1, GmWebCatalog.ResolveStackLimit(loaded.FindById(20001)!));
        Check.Equal(1000, GmWebCatalog.ResolveStackLimit(loaded.FindById(20002)!));
        Check.True(loaded.Categories.WeaponSubs.Any(s => s.Key == "katana" && s.Real == 1));
        Check.True(loaded.Categories.WeaponSubs.Any(s => s.Key == "longbow" && s.Real == 1));
        Check.True(loaded.Categories.Tags.Any(t => t.Key == "material" && t.Total == 2 && t.Real == 1));
    }

    private static Task AuditLog()
    {
        string root = Path.Combine(Program.Work, "gm-audit-" + Guid.NewGuid().ToString("N"));
        var log = new GmWebAuditLog(root);
        var t0 = DateTimeOffset.Parse("2026-11-22T01:00:00Z");
        log.Append(new(t0, "ItemMail", "Granted", "cloud:1", 10, "红眼", "req-1", "太极天帝剑 x1", "测试发放"));
        log.Append(new(t0.AddMinutes(1), "WalletDelta", "Granted", "cloud:2", 20, "剑魂", "req-2", "点券 +1000", "活动,补偿"));
        log.Append(new(t0.AddMinutes(2), "QuestChapter", "Granted", "cloud:3", 30, "旅人", "req-3", "110主线章节：神界：晴烟", "清理前置任务 42 条"));
        log.Append(new(t0.AddMinutes(3), "Notice", "Sent", "ALL", 0, "全服在线", "req-4", "已发送 3 人", "维护通知"));

        var (totalAll, allEntries) = log.Query(null, null, null, 0, 10);
        Check.Equal(4, totalAll);
        Check.Equal("Notice", allEntries[0].Action); // 倒序最新在前

        var (totalAcc, accEntries) = log.Query("cloud:2", "WalletDelta", "补偿", 0, 10);
        Check.Equal(1, totalAcc);
        Check.Equal("req-2", accEntries[0].OperationId);

        var (totalQuest, questEntries) = log.Query("cloud:3", "QuestChapter", "晴烟", 0, 10);
        Check.Equal(1, totalQuest);
        Check.Equal("req-3", questEntries[0].OperationId);

        byte[] csv = log.ExportCsv(null, null, null);
        // UTF-8 BOM + 正确转义含逗号字段
        Check.True(csv.Length > 3 && csv[0] == 0xEF && csv[1] == 0xBB && csv[2] == 0xBF);
        string text = Encoding.UTF8.GetString(csv, 3, csv.Length - 3);
        Check.True(text.Contains("\"活动,补偿\"", StringComparison.Ordinal));
        Check.True(text.Contains("\"QuestChapter\"", StringComparison.Ordinal));
        return Task.CompletedTask;
    }
}

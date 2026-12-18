using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Resources.NativePvf100;

namespace Serve100.Tests;

internal static class Client110StartupCacheTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("ExpertJob linear field scanner preserves boundaries and batches disassembly cache", ExpertJobLinearScannerAndDisassemblyCache);
        yield return ("PVF archive identity is deterministic and corrupt index.v1.bin safely falls back", ArchiveIdentityAndIndexSnapshotFallback);
        yield return ("CashAvatar boxes, Dye/AbilityChange and EquipmentCraft pruning and batch caches preserve exact semantics", CashAvatarBoxPruningAndEquipmentCraftBatchCache);
        yield return ("110CN Archer 2024 rare avatar box bypasses stale gift/ordinary/cash-avatar caches and opens from legacy saved item", ArcherRareAvatarBoxBypassesStaleCacheVersions);
    }

    private static Task ExpertJobLinearScannerAndDisassemblyCache()
    {
        // Backtick strings containing bracketed lines must not be mistaken for top-level tags.
        const string quotedTagEquipment =
            "[name]\r\n`test item\r\n[cannot disjoint]\r\n1\r\n`\r\n" +
            "[rarity]\r\n4\r\n" +
            "[grade]\r\n100\r\n" +
            "[minimum level]\r\n100\r\n" +
            "[item category]\r\n`boss drop`\r\n" +
            "[custom ability type]\r\n`warriors dungeon`\r\n";
        var parsed = LocalExpertJobCatalog.ParseDisassemblyEquipment(1001, quotedTagEquipment);
        Check.Equal(1001u, parsed.TemplateId);
        Check.Equal((byte)4, parsed.Rarity);
        Check.Equal((byte)100, parsed.Grade);
        Check.Equal((byte)100, parsed.MinimumLevel);
        Check.Equal((byte)100, parsed.ResourceGrade);
        Check.True(parsed.BossDrop);
        Check.True(parsed.WarriorsDungeon);

        Check.Throws<InvalidDataException>(() => LocalExpertJobCatalog.ParseDisassemblyEquipment(1002,
            "[rarity]\n2\n[cannot disjoint]\n1\n"));
        Check.Throws<InvalidDataException>(() => LocalExpertJobCatalog.ParseDisassemblyEquipment(1003,
            "[rarity]\n2\n[rarity]\n3\n"));
        Check.Throws<InvalidDataException>(() => LocalExpertJobCatalog.ParseDisassemblyEquipment(1004,
            "[rarity]\n2\n[attach type]\n`[trade delete]`\n"));

        // 110CN weapons (e.g. 117000079.equ) can carry [item category] both inside [weapon overspec per item] and at top level.
        const string duplicateCategoryEquipment =
            "[rarity]\n3\n[grade]\n84\n[minimum level]\n80\n" +
            "[weapon overspec per item]\n[item category]\n`legacy`\n[/item category]\n[/weapon overspec per item]\n" +
            "[item category]\n`legacy`\n[/item category]\n";
        var dupParsed = LocalExpertJobCatalog.ParseDisassemblyEquipment(117000079, duplicateCategoryEquipment);
        Check.Equal(117000079u, dupParsed.TemplateId);
        Check.Equal((byte)3, dupParsed.Rarity);
        Check.Equal((byte)84, dupParsed.Grade);
        Check.Equal((byte)80, dupParsed.MinimumLevel);
        Check.False(dupParsed.BossDrop);

        // Verify PrepareDisassembly batch caching across reopen without rereading equipment chunks.
        string root = Path.Combine(Program.Work, "startup-cache-expert-disassembly");
        const string exjBase =
            "[skill]\n{0} 1\n" +
            "[expertness exp]\n100 0 `lv1`\n" +
            "[auto learn recipe]\n" +
            "[compound rate]\n0 100 1 1\n" +
            "[endurance initial value]\n100\n" +
            "[endurance repair cost]\n100 10\n" +
            "[upgrade cost]\n1 100\n" +
            "[items]\n" +
            "[monstercard exp]\n" +
            "[product exp]\n" +
            "[only sell items]\n";
        string source = ResourceCacheTests.Write("expert-disassembly-batch",
            Entry("list/stackable.lst", "10 `stackable/dummy.stk`\n"),
            Entry("list/equipment.lst", "2001 `equipment/a.equ`\n2002 `equipment/b.equ`\n2003 `equipment/c.equ`\n"),
            Entry("list/quest.lst", "1 `quest/dummy.qst`\n"),
            Entry("quest/dummy.qst", "\n"),
            Entry("stackable/dummy.stk", "[name]\n`dummy`\n"),
            Entry("equipment/a.equ", "[rarity]\n2\n[grade]\n95\n[minimum level]\n95\n"),
            Entry("equipment/b.equ", "[rarity]\n3\n[grade]\n100\n[minimum level]\n100\n"),
            Entry("equipment/c.equ", "[rarity]\n4\n[cannot disjoint]\n1\n"),
            Entry("character/expertjob.etc", "[expertjob level limit]\n1 1\n"),
            Entry("character/expertjob/enchanter.exj", string.Format(System.Globalization.CultureInfo.InvariantCulture, exjBase, LocalExpertJobSkills.SkillId(1))),
            Entry("character/expertjob/alchemist.exj", string.Format(System.Globalization.CultureInfo.InvariantCulture, exjBase, LocalExpertJobSkills.SkillId(2))),
            Entry("character/expertjob/disjointer.exj", string.Format(System.Globalization.CultureInfo.InvariantCulture, exjBase, LocalExpertJobSkills.SkillId(3))),
            Entry("character/expertjob/doll_controller.exj", string.Format(System.Globalization.CultureInfo.InvariantCulture, exjBase, LocalExpertJobSkills.SkillId(4))));
        string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));

        using (var cold = new PvfResourceProvider(source, null, root, sha))
        {
            var expert = new LocalExpertJobCatalog(cold);
            Check.Equal(2, expert.PrepareDisassembly([2001u, 2002u, 2003u]));
            Check.Equal((byte)95, expert.FindDisassemblyEquipment(2001u)!.Grade);
            Check.Equal((byte)100, expert.FindDisassemblyEquipment(2002u)!.Grade);
            Check.True(expert.FindDisassemblyEquipment(2003u) is null);
            Check.True(expert.UnsupportedDisassemblyEquipment.ContainsKey(2003u));
            cold.FlushPreparationCache();
        }

        var loadedChunks = new HashSet<int>();
        using (var warm = new PvfResourceProvider(source, null, ResourceCacheSettings.Default,
            new ResourceLoadObserver(Chunk: c => loadedChunks.Add(c)), root, sha))
        {
            var expert = new LocalExpertJobCatalog(warm);
            Check.Equal(2, expert.PrepareDisassembly([2001u, 2002u, 2003u]));
            Check.Equal((byte)95, expert.FindDisassemblyEquipment(2001u)!.Grade);
            Check.Equal((byte)100, expert.FindDisassemblyEquipment(2002u)!.Grade);
            Check.True(expert.FindDisassemblyEquipment(2003u) is null);
            Check.True(expert.UnsupportedDisassemblyEquipment.ContainsKey(2003u));
            Check.True(warm.PreparationCacheInfo.Hits >= 2);
            // Equipment item chunks (5, 6, 7) and exj chunks (8..12) must not be reread on warm hit.
            Check.True(!loadedChunks.Contains(5) && !loadedChunks.Contains(6) && !loadedChunks.Contains(7));
        }
        return Task.CompletedTask;
    }

    private static Task ArchiveIdentityAndIndexSnapshotFallback()
    {
        string source = ResourceCacheTests.Write("index-snapshot-fallback",
            Entry("equipment/Weapon/Sword.equ", "[rarity]\n4\n"),
            Entry("stackable/Material/Cube.stk", "[stack limit]\n100\n"),
            Entry("etc/Sample.etc", "[test]\n1\n"));
        string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
        string cacheDir = Path.Combine(Program.Work, "index-snapshot-cache");

        // ArchiveIdentity must be deterministic and independent of assembly MVID.
        string expectedArchiveIdentity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",
            "archive-v1", sha.ToUpperInvariant(), "<MISSING>", "<MISSING>"))));
        using (var p1 = new PvfResourceProvider(source, null, cacheDir, sha, budgetPolicy: ResourceBudgetPolicy.Client110))
        using (var p2 = new PvfResourceProvider(source, null, cacheDir, sha, budgetPolicy: ResourceBudgetPolicy.Client110))
        {
            Check.Equal(expectedArchiveIdentity, p1.ArchiveIdentity);
            Check.Equal(p1.ArchiveIdentity, p2.ArchiveIdentity);
            Check.Equal(p1.PreparedIdentity, p2.PreparedIdentity);
            Check.Equal(Path.Combine(cacheDir, expectedArchiveIdentity, "strw.v1.bin"), p1.StringPoolCachePath);
            Check.Equal(Path.Combine(cacheDir, expectedArchiveIdentity, "index.v1.bin"), p1.IndexCachePath);
        }

        string indexPath = Path.Combine(cacheDir, expectedArchiveIdentity, "index.v1.bin");
        if (File.Exists(indexPath)) File.Delete(indexPath);

        // Cold build creates index.v1.bin.
        using (var cold = PvfArchive.OpenWithCache(source, null, null, indexPath))
        {
            Check.True(!cold.IsIndexCacheLoaded);
            Check.Equal(0, cold.Find("EQUIPMENT\\WEAPON\\SWORD.EQU"));
            Check.Equal(1, cold.Find("stackable/material/cube.stk"));
            Check.Equal(2, cold.Find("etc/sample.etc"));
            Check.Equal(-1, cold.Find("etc/missing.etc"));
        }
        Check.True(File.Exists(indexPath));

        // Warm open loads index.v1.bin directly.
        using (var warm = PvfArchive.OpenWithCache(source, null, null, indexPath))
        {
            Check.True(warm.IsIndexCacheLoaded);
            Check.Equal(0, warm.Find("EQUIPMENT/weapon/sword.equ"));
            Check.Equal(1, warm.Find("stackable/Material/Cube.stk"));
            Check.Equal(2, warm.Find("etc/Sample.etc"));
            Check.Equal(-1, warm.Find("etc/missing.etc"));
        }

        // Corrupting or truncating index.v1.bin must fall back cleanly and heal.
        byte[] intact = File.ReadAllBytes(indexPath);
        foreach (bool truncate in new[] { false, true })
        {
            byte[] broken = (byte[])intact.Clone();
            broken[^1] ^= 0xFF;
            File.WriteAllBytes(indexPath, truncate ? broken[..^16] : broken);
            using var fallback = PvfArchive.OpenWithCache(source, null, null, indexPath);
            Check.True(!fallback.IsIndexCacheLoaded);
            Check.Equal(0, fallback.Find("equipment/weapon/sword.equ"));
            Check.Equal(1, fallback.Find("stackable/material/cube.stk"));
            Check.Equal(2, fallback.Find("etc/sample.etc"));
        }
        using (var healed = PvfArchive.OpenWithCache(source, null, null, indexPath))
        {
            Check.True(healed.IsIndexCacheLoaded);
            Check.Equal(0, healed.Find("equipment/weapon/sword.equ"));
        }

        // Preverified source metadata fast path validates metadata and still rejects mismatched files.
        var info = new FileInfo(source);
        using (var fast = new PvfResourceProvider(source, null, cacheDir, sha, stableSource: true,
            budgetPolicy: ResourceBudgetPolicy.Default100, verifiedSourceMetadata: (info.Length, info.LastWriteTimeUtc.Ticks)))
        {
            Check.Equal("[test]\n1\n", fast.ReadText("etc/Sample.etc", 1024));
        }
        using (var mismatched = new PvfResourceProvider(source, null, cacheDir, new string('0', 64), stableSource: true,
            budgetPolicy: ResourceBudgetPolicy.Default100, verifiedSourceMetadata: (info.Length + 1, info.LastWriteTimeUtc.Ticks)))
        {
            Check.Throws<IOException>(() => mismatched.ReadText("etc/Sample.etc", 1024));
        }
        return Task.CompletedTask;
    }

    private static Task CashAvatarBoxPruningAndEquipmentCraftBatchCache()
    {
        string cacheDir = Path.Combine(Program.Work, "startup-cache-craft-boxes");
        const string ordinaryMaterial =
            "[name]\n`mat`\n[stackable type]\n`[material]` 0\n[attach type]\n`[free]`\n" +
            "[usable job]\n`[all]`\n[minimum level]\n1\n[stack limit]\n100\n";
        const string sword =
            "[name]\n`sword`\n[equipment type]\n`[weapon]` 12\n[sub type]\n0\n" +
            "[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n" +
            "[minimum level]\n100\n[grade]\n100\n[rarity]\n4\n";
        const string ampBook =
            "[name]\n`ampbook`\n[stackable type]\n`[waste]` 0\n[attach type]\n`[free]`\n" +
            "[usable job]\n`[all]`\n[minimum level]\n1\n[stack limit]\n10\n" +
            "[amplification random value]\n3 700 6 300\n";
        const string protectionTicket =
            "[name]\n`prot`\n[stackable type]\n`[waste]` 0\n[attach type]\n`[free]`\n" +
            "[usable job]\n`[all]`\n[minimum level]\n1\n[stack limit]\n10\n" +
            "[new protect equipment]\n10 15\n";
        const string dyeItem =
            "[name]\n`dye`\n[grade]\n1\n[rarity]\n1\n[usable job]\n`[all]`\n[/usable job]\n" +
            "[attach type]\n`[account]`\n[minimum level]\n1\n[stackable type]\n`[dye]` 0\n" +
            "[stack limit]\n1000\n[dye type]\n1\n[dye info]\n5 1000\n[/dye info]\n";
        string source = ResourceCacheTests.Write("craft-batch-and-pruning",
            Entry("list/equipment.lst", "3001 `equipment/sword.equ`\n"),
            Entry("list/stackable.lst", "4001 `stackable/mat1.stk`\n4002 `stackable/mat2.stk`\n4003 `stackable/book.stk`\n4004 `stackable/prot.stk`\n4005 `stackable/dye.stk`\n"),
            Entry("equipment/sword.equ", sword),
            Entry("stackable/mat1.stk", ordinaryMaterial),
            Entry("stackable/mat2.stk", ordinaryMaterial),
            Entry("stackable/book.stk", ampBook),
            Entry("stackable/prot.stk", protectionTicket),
            Entry("stackable/dye.stk", dyeItem),
            Entry("etc/(r)cerashop.etc", "[avatar]\n[/avatar]\n[buy restrict item]\n[/buy restrict item]\n[discount list]\n[/discount list]\n[buy only cera point]\n[/buy only cera point]\n"),
            Entry("etc/chn_coupon.etc", "[coupon]\n[/coupon]\n"),
            Entry("etc/chn_cerashop_multibonus.etc", "\n"),
            Entry("skill/abilitydatas.dat", "\n"),
            Entry("etc/disjoint.etc",
                "[cube index]\n`[no element]` 3037 3037 3037 3037 3037 3037 3037 3037 3037 3037\n" +
                "[cube creation const]\n100 1.5 1.5 1.5 1.5 1.5 1.5 1.5 1.5\n" +
                "[additional result]\n0 0 0 0 0 0 2 10 11 0\n" +
                "[additional result const]\n0 0 0 0 0 0 20 50 25 20 0\n" +
                "[additional result expand]\n0 0 0 0 0 0 1 12 0\n" +
                "[additional result expand const]\n0 0 0 0 0 0 40 10 50 0\n" +
                "[exclude additional result expand]\n[event result]\n"),
            Entry("equipment/pricetable.tbl", "[rate]\n500 300 200\n"),
            Entry("etc/epicpieceinfo.etc", "[equipment piece drop info]\n[piece list]\n999 900\n[/piece list]\n[/equipment piece drop info]\n"));
        string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
        uint[] roots = [3001u, 4001u, 4002u, 4003u, 4004u, 4005u];

        void VerifyRun(PvfResourceProvider provider, bool expectCacheHits)
        {
            var avatars = new LocalCashAvatarCatalog(provider);
            Check.Equal(0, avatars.Prepare());
            Check.Equal(0, avatars.PrepareGiftBoxes([4001u, 4002u]));

            var dyes = new LocalAvatarDyeCatalog(provider);
            Check.Equal(1, dyes.Prepare(roots));
            Check.Equal((short)5, dyes.GetDye(4005u)!.Color);

            var abilityChanges = new LocalPvfAvatarAbilityChangeCatalog(provider);
            Check.Equal(0, abilityChanges.Prepare(roots));

            var craft = new LocalEquipmentCraftCatalog(provider);
            craft.PrepareTickets(roots);
            Check.Equal(0, craft.PrepareEnchant(roots));
            var eq = craft.FindEquipment(3001u);
            Check.True(eq is not null);
            Check.Equal((short)12, eq!.TargetEquipmentSlot);
            Check.Equal(100, eq.MinimumLevel);

            var ticket = craft.FindEquipmentTicket(4003u);
            Check.True(ticket is not null);
            Check.Equal(LocalEquipmentTicketKind.Book, ticket!.Kind);
            Check.Equal(2, ticket.RandomValues.Length);
            Check.Equal((3, 700), ticket.RandomValues[0]);
            Check.Equal((6, 300), ticket.RandomValues[1]);

            var prot = craft.FindProtectionTicket(4004u);
            Check.True(prot is not null);
            Check.Equal(10, prot!.MinimumUpgradeLevel);
            Check.Equal(15, prot.MaximumUpgradeLevel);

            if (expectCacheHits)
                Check.True(provider.PreparationCacheInfo.Hits >= 6);
        }

        using (var cold = new PvfResourceProvider(source, null, cacheDir, sha, budgetPolicy: ResourceBudgetPolicy.Client110))
        {
            VerifyRun(cold, expectCacheHits: false);
            cold.FlushPreparationCache();
        }

        using (var warm = new PvfResourceProvider(source, null, cacheDir, sha, budgetPolicy: ResourceBudgetPolicy.Client110))
        {
            VerifyRun(warm, expectCacheHits: true);
        }
        return Task.CompletedTask;
    }

    private sealed record StaleGiftTemplateCachePayload(LocalItemTemplate? Template, string? Error, byte? AttachType, string? AttachError, bool NeedsScriptBody);
    private sealed record StaleOrdinaryTemplateCachePayload(LocalItemTemplate? Template);

    private static Task ArcherRareAvatarBoxBypassesStaleCacheVersions()
    {
        string cacheDir = Path.Combine(Path.GetTempPath(), "serve100-archer-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            const string archerCap =
                "[name]\n`archer rare cap`\n[grade]\n1\n[rarity]\n4\n" +
                "[usable job]\n`[archer]`\n[/usable job]\n" +
                "[attach type]\n`[trade]`\n[minimum level]\n1\n" +
                "[equipment type]\n`[hat avatar]` 0\n" +
                "[avatar type select]\n0 0 0 0 0 0 0\n0 0 0 0 0 0 0\n0 0 0 0 0 0 0\n[/avatar type select]\n" +
                "[avatar select ability]\n0 `[MAGICAL_ATTACK]` `+` 55\n[/avatar select ability]\n";
            const string rareBox490714331 =
                "[name]\n`2024 rare avatar set box`\n[grade]\n1\n[rarity]\n4\n" +
                "[usable job]\n`[swordman]` `[demonic swordman]` `[at swordman]` `[demonic lancer]` `[archer]`\n[/usable job]\n" +
                "[attach type]\n`[account]`\n[minimum level]\n1\n" +
                "[stackable type]\n`[booster selection]` 0\n[stack limit]\n10\n" +
                "[booster category num]\n1 1\n[booster selection num]\n0\n" +
                "[booster select category]\n3 0\n[avatar]\n417550104 1 3 0\n[/avatar]\n[/booster select category]\n";
            const string rareBox490714378 =
                "[name]\n`2024 rare avatar set box tradeable`\n[grade]\n1\n[rarity]\n4\n" +
                "[usable job]\n`[swordman]` `[demonic swordman]` `[at swordman]` `[demonic lancer]` `[archer]`\n[/usable job]\n" +
                "[attach type]\n`[free]`\n[trade limit]\n1 `[account]`\n[minimum level]\n1\n" +
                "[stackable type]\n`[booster selection]` 0\n[stack limit]\n10\n" +
                "[booster category num]\n1 1\n[booster selection num]\n0\n" +
                "[booster select category]\n3 0\n[avatar]\n417550104 1 3 0\n[/avatar]\n[/booster select category]\n";
            string source = ResourceCacheTests.Write("archer-2024-rare-cache-bump",
                Entry("list/equipment.lst", "417550104 `equipment/character/archer/avatar/cap/417550104.equ`\n"),
                Entry("list/stackable.lst",
                    "490714331 `stackable/cash/chn_490714331.stk`\n" +
                    "490714378 `stackable/cash/chn_490714378.stk`\n"),
                Entry("equipment/character/archer/avatar/cap/417550104.equ", archerCap),
                Entry("stackable/cash/chn_490714331.stk", rareBox490714331),
                Entry("stackable/cash/chn_490714378.stk", rareBox490714378),
                Entry("etc/(r)cerashop.etc", "[avatar]\n[/avatar]\n[buy restrict item]\n[/buy restrict item]\n[discount list]\n[/discount list]\n[buy only cera point]\n[/buy only cera point]\n"),
                Entry("etc/chn_coupon.etc", "[coupon]\n[/coupon]\n"),
                Entry("etc/chn_cerashop_multibonus.etc", "\n"),
                Entry("skill/abilitydatas.dat", "\n"),
                Entry("etc/epicpieceinfo.etc", "[equipment piece drop info]\n[piece list]\n999 900\n[/piece list]\n[/equipment piece drop info]\n"));
            string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));

            // 1) 预先向旧缓存键写入不含 ArcherPermitted=true 的毒化缓存，复现云服升级前落盘的旧条目。
            using (var poison = new PvfResourceProvider(source, null, cacheDir, sha, budgetPolicy: ResourceBudgetPolicy.Client110))
            {
                string boxHash = poison.Probe("stackable/cash/chn_490714331.stk").Sha256;
                var poisonedTemplate = new LocalItemTemplate(
                    490714331u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 10, 0, 1, 10753, boxHash)
                { PvfGiftItem = true, ArcherPermitted = false };
                _ = poison.Cached("gift-template-v5", "490714331|stackable/cash/chn_490714331.stk",
                    () => new StaleGiftTemplateCachePayload(poisonedTemplate, null, 5, null, true));
                _ = poison.Cached("ordinary-template-110-v6", "490714331|stackable/cash/chn_490714331.stk",
                    () => new StaleOrdinaryTemplateCachePayload(poisonedTemplate));
                poison.FlushPreparationCache();
            }

            // 2) 冷读加载（存在旧毒化缓存）：必须绕过旧缓存键并产出 ArcherPermitted=true。
            LocalGiftBoxDefinition boxDef;
            using (var cold = new PvfResourceProvider(source, null, cacheDir, sha, budgetPolicy: ResourceBudgetPolicy.Client110))
            {
                var gifts = new LocalPvfGiftBoxCatalog(cold);
                gifts.Prepare([490714331u, 490714378u]);
                boxDef = gifts.Get(490714331u) ?? throw new InvalidOperationException("490714331 missing");
                Check.Equal((ushort)10753, boxDef.Template.UsableJobs);
                Check.True(boxDef.Template.ArcherPermitted, "gift-template-v6 must bypass stale gift-template-v5 and set ArcherPermitted=true");
                Check.True(LocalItemRules.PermitsJob(boxDef.Template, 16), "Archer(Job=16) must be permitted on 490714331");

                var tradeableDef = gifts.Get(490714378u) ?? throw new InvalidOperationException("490714378 missing");
                Check.True(tradeableDef.Template.ArcherPermitted, "490714378 must also set ArcherPermitted=true");

                var ordinary = new LocalPvfItemTemplates(cold);
                ordinary.Prepare([490714331u, 490714378u]);
                Check.True(ordinary.Get(490714331u)!.ArcherPermitted, "ordinary-template-110-v7 must preserve ArcherPermitted=true");

                var avatars = new LocalCashAvatarCatalog(cold);
                avatars.Prepare();
                avatars.PrepareGiftBoxes([490714331u, 490714378u]);
                Check.True(avatars.FindBox(490714331u)!.Source.ArcherPermitted, "cash-avatar-boxes-v3 must preserve ArcherPermitted=true");
                cold.FlushPreparationCache();
            }

            // 3) 暖启加载：命中新缓存键后依然保持 ArcherPermitted=true。
            using (var warm = new PvfResourceProvider(source, null, cacheDir, sha, budgetPolicy: ResourceBudgetPolicy.Client110))
            {
                var gifts = new LocalPvfGiftBoxCatalog(warm);
                gifts.Prepare([490714331u, 490714378u]);
                var warmDef = gifts.Get(490714331u)!;
                Check.True(warmDef.Template.ArcherPermitted, "Warm hit on gift-template-v6 must retain ArcherPermitted=true");
                Check.True(warm.PreparationCacheInfo.Hits >= 2, "Warm load should hit upgraded preparation cache");
                boxDef = warmDef;
            }

            // 4) 端到端验证：旅人(Job=16)背包中存量旧存档(ArcherPermitted=false)通过 LocalGiftBoxRules.Plan 正常开启。
            var legacySavedSource = boxDef.Template with { ArcherPermitted = false };
            var sourceItem = new LocalItemAsset(
                Guid.NewGuid(), legacySavedSource, 1, 0, 99, new(0, 0), new byte[119].ToImmutableArray(), []);
            var (rawAcc, beforeAssets) = Client110ItemsAndGrowthTests.BuildTownSessionState(Guid.NewGuid(), [sourceItem]);
            var character = rawAcc.Selected! with { Job = 16, Level = 110 };
            var account = rawAcc with { Selected = character, Characters = [character] };
            var now = new DateTimeOffset(2026, 12, 6, 4, 15, 0, TimeSpan.Zero);

            // 若 definition 本身被毒化（ArcherPermitted=false），重现线上 LocalGiftFailure.Job 拒包。
            var poisonedDef = boxDef with { Template = boxDef.Template with { ArcherPermitted = false } };
            bool rejectedJob = false;
            try
            {
                _ = LocalGiftBoxRules.Plan(account, beforeAssets, 99,
                    [new LocalGiftBoxSelection(417550104u, 0)], poisonedDef, now,
                    categoryIndex: 3, categorySubIndex: 0,
                    attributes: [new LocalGiftBoxAttributeSelection(417550104u, 0)]);
            }
            catch (InvalidDataException ex) when (ex.Data[nameof(LocalGiftFailure)] is LocalGiftFailure.Job)
            {
                rejectedJob = true;
            }
            Check.True(rejectedJob, "Poisoned definition without ArcherPermitted must reproduce LocalGiftFailure.Job");

            // 使用升级缓存后的正确定义：旅人(Job=16)可直接开启旧存档 490714331 并获得弓箭手装扮。
            var plan = LocalGiftBoxRules.Plan(account, beforeAssets, 99,
                [new LocalGiftBoxSelection(417550104u, 0)], boxDef, now,
                categoryIndex: 3, categorySubIndex: 0,
                attributes: [new LocalGiftBoxAttributeSelection(417550104u, 0)]);
            Check.Equal(1, plan.Character.Gameplay.SpecialAssets.Items.Length);
            Check.Equal(417550104u, plan.Character.Gameplay.SpecialAssets.Items[0].Template.TemplateId);
            Check.Equal(0, LocalItemRules.All(plan.Assets).Count(r => r.Location == 0 && r.Slot == 99));
            return Task.CompletedTask;
        }
        finally
        {
            if (Directory.Exists(cacheDir))
                try { Directory.Delete(cacheDir, recursive: true); } catch { }
        }
    }

    private static (string Path, byte[] Body, int Type) Entry(string path, string value)
        => (path, Encoding.ASCII.GetBytes(value), 0);
}

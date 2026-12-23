using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

/// <summary>
/// 110CN 材质转换器 &amp; 「装备之力魔法书」全菜单（继承/铭刻、转换材质、升神、融合/分离、星辰赋予提炼、融合变换、融合升级、巴卡尔融合武器）回归测试。
/// </summary>
public static class Client110EquipmentBookTests
{
    private static readonly string HashA = new('A', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN portable texture voucher expiry policy, strict original level cap, substitute soul material, Group 6 fusion armor & BS=16 C1538",
            TextureFixAndOriginalLevelCap);
        yield return ("110CN C2134 Seon 105->110 equipment upgrade preserves crafting/options/fusion & enforces Lv80 exp",
            SeonUpgrade2134Flow);
        yield return ("110CN C1721 fusion upgrade (attached & standalone 105->110 film) and cross-level carving",
            CarvingAndFusionUpgrade1721Flow);
        yield return ("110CN C1721 Dusky Island upgrades the attached film when both preview IDs identify the bracelet",
            DuskyIslandAttachedFilm);
        yield return ("110CN B98 craft C1721 rejects a carving donor in an unopened slot", () => CarvingSlots(41, 40, 0));
        yield return ("110CN B98 craft C1721 rejects a carving target in an unopened slot", () => CarvingSlots(40, 41, 0));
        yield return ("110CN B98 craft C1721 expanded slots transfer reinforcement and charge gold once", () => CarvingSlots(40, 41, 8));
        yield return ("110CN B98 craft C1721 carving cannot spend an unopened voucher", () => CarvingVoucherSlot(70001));
        yield return ("110CN B98 craft C1721 carving cannot consume its target as the voucher", () => CarvingVoucherSlot(100051198));
        yield return ("110CN B98 craft C1721 film upgrade requires an open equipment slot", () => UpgradeSlot(true));
        yield return ("110CN B98 craft C2134 Seon upgrade requires an open equipment slot", () => UpgradeSlot(false));
        yield return ("110CN C1561 routes fusion series exchange (6/7/8/9/18) cleanly without MistGear pollution",
            FusionExchange1561Routing);
        yield return ("110CN B128 scent cannot impersonate a MistGear part", () => ScentFusion(1, 0, 8));
        yield return ("110CN B128 MistGear extraction cannot consume ordinary scent fusion", () => ScentFusion(0, 1, 8));
        yield return ("110CN B128 fusion cannot target an unopened equipment slot", () => ScentFusion(0, 0, 0));
        yield return ("110CN B128 ordinary scent fuses and returns as the original material", () => ScentFusion(0, 0, 8));
        yield return ("110CN C1738/C1739 fusion & separation (Group 6 cross-texture, Group 7 Bakal 3-option roundtrip, Group 19 MistGear, 4B failure ACK)",
            FusionAndSeparation1738_1739Flow);
        yield return ("110CN C1738 and C1739 keep a MistGear part and an accessory film independent in both orders",
            MistGearAccessoryFilm);
        yield return ("110CN C1739 ordinary separation ignores fusion and refusion materials", OrdinarySeparation);
        yield return ("110CN MistGear anti-dupe: Group 19 transfer clears source IsMistGear, blocks C1561/fused disassembly & yields exactly 1x 10344903 for pure MistGear",
            MistGearDisassemblyAndTransferAntiDupeGuards);
        yield return ("110CN B93 craft NPC disassembly refuses the entire batch across the open bag boundary", () => DisassemblySlots(0, false));
        yield return ("110CN B93 craft salvage preview excludes unopened equipment", () => DisassemblySlots(0, true));
        yield return ("110CN B93 craft salvage owner checks the current expansion even with matching UIDs", SalvageSlotProof);
        yield return ("110CN B93 craft expanded equipment slots can be previewed and disassembled together", () => DisassemblySlots(8, true));
        yield return ("110CN Bakal fusion weapon full suite: C2074 craft, C2075 option change, C2091/C2092 flame roll/apply & C1903 auto-roll (7B/9B)",
            BakalWeaponFullSuiteFlow);
        yield return ("110CN B129 three dragon conversion protects an attached fusion weapon", () => DragonConversion(true, 8));
        yield return ("110CN B129 three dragon conversion rejects a closed ingredient slot", () => DragonConversion(false, 0));
        yield return ("110CN B129 three dragon conversion accepts reordered eligible sources after expansion", () => DragonConversion(false, 8));
        yield return ("110CN B130 Bakal option change cannot charge twice for the same option", () => BakalOption(BakalChange.Repeated));
        yield return ("110CN B130 Bakal option change checks the actual attached weapon template", () => BakalOption(BakalChange.Unlisted));
        yield return ("110CN B130 old fusion reroll cannot override Bakal weapon options", () => BakalOption(BakalChange.Legacy));
        yield return ("110CN B130 Bakal option change preserves the other attributes and charges once", () => BakalOption(BakalChange.Normal));
        yield return ("110CN real Script.pvf end-to-end verification for Equipment Book catalogs & texture substitutions",
            RealPvfEquipmentBookVerification);
    }

    // ======================== 辅助构造 ========================

    private static LocalAccountSnapshot ReadyAccount(params LocalItemAsset[] worn)
    {
        var wornWeapon = worn.SingleOrDefault(r => r.Template.Kind == LocalItemKind.Weapon);
        var ch = new LocalCharacter(
            Id: 1, StorageSlot: 0, Name: "Book110", Job: 0, Level: 110, Created: 1,
            Revision: 1, Stats: new LocalCharacterStats(ImmutableDictionary<string, long>.Empty),
            Town: 39, Area: 0, X: 100, Y: 100, Direction: 0, State: 0, StoredResourceHash: HashA)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Progression = LocalProgressionState.Empty with { Hp = 1000 }
            },
            Weapon = wornWeapon is null ? null : LocalItemRules.ToWeapon(wornWeapon).Weapon,
            Worn = worn.ToImmutableArray()
        };
        return new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [ch], ch);
    }

    private static LocalAssetsSnapshot MakeAssets(LocalAccountSnapshot account, long gold, params LocalItemAsset[] items)
        => LocalItemRules.WithItems(
            new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, account.Selected!.Id, account.Selected.Revision, [])
            { Gold = gold },
            items);

    private static LocalItemTemplate EquipTemplate(uint id, LocalItemKind kind, ushort wornSlot, byte minLevel)
        => new(id, kind, 9, 64, wornSlot, 1, 50, minLevel, ushort.MaxValue, HashA)
        {
            WornSlotIsNative = kind != LocalItemKind.Weapon,
            WeaponQualification = LocalWeaponQualification.None
        };

    private static LocalItemTemplate StackTemplate(uint id, ushort firstSlot = 121, ushort lastSlot = 176, long? fixedExpiry = null)
        => new(id, LocalItemKind.Stackable, firstSlot, lastSlot, ushort.MaxValue, 10000, 0, 1, ushort.MaxValue, HashA)
        {
            ResourceExpiration = fixedExpiry,
            PvfGiftItem = fixedExpiry is not null
        };

    private static LocalItemAsset MakeEquip(
        uint id, byte location, ushort slot, LocalItemKind kind, ushort wornSlot, byte minLevel,
        byte reinforce = 0, byte ampType = 0, ushort ampVal = 0,
        LocalAmalgamationState? fusion = null, LocalEpic110OptionState? epic110 = null,
        byte bakalOpt0 = 0, byte bakalOpt1 = 0, byte bakalOpt2 = 0)
    {
        var tpl = EquipTemplate(id, kind, wornSlot, minLevel);
        var attrs = new LocalItemAttributes(12345, 50)
        {
            Reinforcement = reinforce,
            AmplificationType = ampType,
            AmplificationValue = ampVal,
            Amalgamation = fusion,
            Epic110Options = epic110
        };
        var raw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), id);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), 12345);
        raw[10] = reinforce;
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), 50);
        raw[19] = attrs.VisibleAmplificationType;
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20), attrs.VisibleAmplificationValue);
        raw[0x72] = bakalOpt0;
        raw[0x73] = bakalOpt1;
        raw[0x74] = bakalOpt2;
        return new LocalItemAsset(Guid.NewGuid(), tpl, 1, location, slot, attrs, raw.ToImmutableArray(), ImmutableArray<byte>.Empty);
    }

    private static LocalItemAsset MakeStack(uint id, ushort slot, uint count, ushort firstSlot = 121, ushort lastSlot = 176, long? fixedExpiry = null)
    {
        var tpl = StackTemplate(id, firstSlot, lastSlot, fixedExpiry);
        var raw = new byte[119];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), id);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), count);
        if (fixedExpiry is { } exp) BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56), checked((int)exp));
        var attrs = new LocalItemAttributes(0, 0) { ExpiresAt = fixedExpiry };
        return new LocalItemAsset(Guid.NewGuid(), tpl, count, 0, slot, attrs, raw.ToImmutableArray(), ImmutableArray<byte>.Empty);
    }

    private sealed class FakeGrowthCatalog : ILocalClient110GrowthCatalog
    {
        public Dictionary<uint, LocalItemTemplate> Templates { get; } = [];
        public Dictionary<uint, Client110SeonUpgradeRule> SeonUpgrades { get; } = [];
        public Dictionary<uint, Client110FusionUpgradeRule> FusionUpgrades { get; } = [];
        public Dictionary<uint, Client110FusionExchangeRule> FusionExchanges { get; } = [];
        public Dictionary<uint, Client110FusionRecipe> FusionRecipes { get; } = [];
        public HashSet<uint> FusionSources { get; } = [];
        public Client110CarvingRule? CarvingRule { get; set; }
        public Client110BakalWeaponRules? BakalRules { get; set; }

        public ulong Lv75Exp => Client110GrowthCatalog.DefaultLevel105Exp[75];
        public ulong ExpForLevel(int level, bool isSeon110 = false)
            => isSeon110 ? Client110GrowthCatalog.DefaultSeon110Exp[Math.Clamp(level, 1, 40)] : Client110GrowthCatalog.DefaultLevel105Exp[Math.Clamp(level, 1, 80)];
        public int LevelForExp(ulong exp, bool isSeon110 = false) => isSeon110 ? 1 : 80;
        public ulong MaxExp(bool isSeon110 = false) => isSeon110 ? Client110GrowthCatalog.DefaultSeon110Exp[^1] : Client110GrowthCatalog.DefaultLevel105Exp[^1];
        public ImmutableArray<ushort> ValidCustomOptions(uint templateId, ushort wornSlot) => [101, 102, 103, 104];
        public Client110GrowthItemMeta? InspectStackable(uint templateId) => null;
        public LocalItemTemplate? PrepareEquipmentTemplate(uint templateId) => Templates.GetValueOrDefault(templateId);
        public LocalItemTemplate? PrepareStackableTemplate(uint templateId) => Templates.GetValueOrDefault(templateId);
        public bool IsWeaponCloneMaterial(uint templateId) => false;
        public Client110WeaponCloneTarget? ResolveWeaponCloneTarget(byte job, uint src, uint mode, uint req, int seed) => null;
        public Client110SeonUpgradeRule? FindSeonUpgrade(uint sourceTemplateId) => SeonUpgrades.GetValueOrDefault(sourceTemplateId);
        public Client110FusionUpgradeRule? FindFusionUpgrade(uint sourceFusionId) => FusionUpgrades.GetValueOrDefault(sourceFusionId);
        public Client110FusionExchangeRule? FindFusionExchange(uint exchangeType) => FusionExchanges.GetValueOrDefault(exchangeType);
        public Client110FusionRecipe? FindFusionRecipe(uint donorTemplateId) => FusionRecipes.GetValueOrDefault(donorTemplateId);
        public bool IsFusionSource(uint templateId) => FusionSources.Contains(templateId);
        public Client110CarvingRule? GetCarvingRule() => CarvingRule;
        public Client110BakalWeaponRules? GetBakalWeaponRules() => BakalRules;
        public (byte Option0, byte Option1)? GetBakalWeaponDefaultOptions(uint templateId)
            => BakalRules is not null && BakalRules.OutputWeapons.Contains(templateId) ? ((byte)1, (byte)2) : null;
    }

    private sealed class TextureSyntheticCatalog : ILocalEquipmentCraftCatalog
    {
        public Dictionary<uint, LocalEquipmentTextureDefinition> Textures { get; } = [];
        public Dictionary<byte, LocalEquipmentTextureCost> TextureCosts { get; } = [];
        public Dictionary<uint, LocalEquipmentPortableDefinition> Portables { get; } = [];
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint template) => null;
        public LocalEquipmentEnchantDefinition? FindEnchant(uint template) => null;
        public LocalEquipmentTextureDefinition? FindTexture(uint template) => Textures.GetValueOrDefault(template);
        public LocalEquipmentTextureCost QuoteTexture(byte texture) => TextureCosts[texture];
        public LocalEquipmentPortableDefinition? FindPortableDevice(uint template) => Portables.GetValueOrDefault(template);
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition e, byte l, LocalEquipmentCraftMethod m) => throw new NotImplementedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition e, byte l) => throw new NotImplementedException();
        public void RequireAccess(LocalCharacter c, LocalEquipmentCraftCommand cmd) { }
    }

    private sealed class MapTemplates(Dictionary<uint, LocalItemTemplate> map) : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template) => map.GetValueOrDefault(template);
    }

    // ======================== Case 1: 材质转换器修复 + 原厂上限 + 替代材料 + Group 6 贴膜 ========================

    private static Task TextureFixAndOriginalLevelCap()
    {
        bool prior = LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            // 1) 验证 C1538 BS=16 12B 零填充读取 (20B + 12B = 32B)
            byte[] c1538Raw = new PacketWriter(32)
                .U16(9).U8(0).U8(1).I32(-1)
                .U32(3141u).U32(10099775u).U32(0)
                .Raw(new byte[12]).Bytes();
            var req1538 = Client110FestivalItemsPackets.ReadTexture110(c1538Raw);
            Check.Equal((ushort)9, req1538.Slot);
            Check.Equal((byte)1, req1538.Texture);
            Check.Equal(10099775u, req1538.AltMaterial1);

            // 2) 验证 110CN [change material] 传说灵魂替换解析
            const string texEtc = """
                [group]
                [input]
                100051198
                [output]
                100051198 100061081 100070997 100081023 100090809
                [/output]
                [/group]
                [cost]
                [texture]
                0
                [material]
                0 500000 3137 80 10327281 250
                [/material]
                [change material]
                2 10099775 1
                [/change material]
                [/cost]
                [cost]
                [texture]
                1
                [material]
                0 500000 3141 80 10327281 250
                [/material]
                [change material]
                2 10099775 1
                [/change material]
                [/cost]
                [cost]
                [texture]
                2
                [material]
                0 500000 3146 80 10327281 250
                [/material]
                [change material]
                2 10099775 1
                [/change material]
                [/cost]
                [cost]
                [texture]
                3
                [material]
                0 500000 3160 80 10327281 250
                [/material]
                [change material]
                2 10099775 1
                [/change material]
                [/cost]
                [cost]
                [texture]
                4
                [material]
                0 500000 3150 80 10327281 250
                [/material]
                [change material]
                2 10099775 1
                [/change material]
                [/cost]
                """;
            var (groups, costs) = LocalEquipmentCraftCatalog.ParseTextureRules(texEtc, HashA, isClient110: true);
            Check.Equal(1, groups.Count);
            Check.Equal(1, costs[1].Substitutions.Length);
            Check.Equal(10327281u, costs[1].Substitutions[0].OriginalMaterialId);
            Check.Equal(10099775u, costs[1].Substitutions[0].ReplaceMaterialId);
            Check.Equal(1u, costs[1].Substitutions[0].ReplaceCount);

            // 3) 端到端检验：带 2022 过期的 1..100 转换器严格拒 105 防具、带 2024 过期的 1..110 转换器放行 105 巴卡尔贴膜防具、传说灵魂替代扣除生效
            long expired2024 = new DateTimeOffset(2024, 2, 22, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
            var armor105Fused = MakeEquip(100051198u, 0, 9, LocalItemKind.Equipment, 14, 105,
                fusion: new LocalAmalgamationState(100230903u) { Group = 6 });
            var armor100 = MakeEquip(100050882u, 0, 10, LocalItemKind.Equipment, 14, 100);
            var voucher100 = MakeStack(490709546u, 65, 2, firstSlot: 65, lastSlot: 120, fixedExpiry: expired2024);
            var voucher110 = MakeStack(490034081u, 66, 2, firstSlot: 65, lastSlot: 120, fixedExpiry: expired2024);
            var leather = MakeStack(3141u, 121, 100);
            var legSoul = MakeStack(10099775u, 122, 5);

            var account = ReadyAccount();
            var assets = MakeAssets(account, 1_000_000, armor105Fused, armor100, voucher100, voucher110, leather, legSoul);
            var tplMap = LocalItemRules.All(assets).ToDictionary(r => r.Template.TemplateId, r => r.Template);
            tplMap[100061081u] = EquipTemplate(100061081u, LocalItemKind.Equipment, 14, 105);
            tplMap[100060676u] = EquipTemplate(100060676u, LocalItemKind.Equipment, 14, 100);
            tplMap[10327281u] = StackTemplate(10327281u);
            var templates = new MapTemplates(tplMap);

            var catalog = new TextureSyntheticCatalog();
            catalog.Textures[100051198u] = groups[100051198u];
            catalog.Textures[100050882u] = new(100050882u, [100050882u, 100060676u, 100070001u, 100080001u, 100090001u], HashA);
            foreach (var kv in costs) catalog.TextureCosts[kv.Key] = kv.Value;
            catalog.Portables[490709546u] = new(490709546u, LocalEquipmentCraftMethod.Texture, 1, 100, HashA);
            catalog.Portables[490034081u] = new(490034081u, LocalEquipmentCraftMethod.Texture, 1, 110, HashA);

            // 110CN 禁用固定过期后：
            LocalFixedExpirationPolicy.DisableFixedExpirations = true;

            // (a) 1..100 转换器对 105 防具必须按原厂上限拒绝，对 100 防具成功！
            Check.Throws<InvalidDataException>(() => LocalEquipmentCraftRules.Plan(
                account, assets,
                new LocalEquipmentCraftCommand(1, LocalEquipmentCraftMethod.Texture, 0, 9, 0, Selection: 1) { PortableTemplateId = 490709546 },
                catalog, templates, 0));
            var plan100 = LocalEquipmentCraftRules.Plan(
                account, assets,
                new LocalEquipmentCraftCommand(2, LocalEquipmentCraftMethod.Texture, 0, 10, 0, Selection: 1) { PortableTemplateId = 490709546 },
                catalog, templates, 0);
            Check.Equal(100060676u, LocalItemRules.All(plan100.Assets).Single(r => r.Slot == 10).Template.TemplateId);

            // (b) 1..110 转换器（带历史固定过期）对贴了 Group 6 巴卡尔贴膜的 105 防具成功且保留贴膜！
            var plan105 = LocalEquipmentCraftRules.Plan(
                account, assets,
                new LocalEquipmentCraftCommand(3, LocalEquipmentCraftMethod.Texture, 0, 9, 0, Selection: 1) { PortableTemplateId = 490034081 },
                catalog, templates, 0);
            var converted105 = LocalItemRules.All(plan105.Assets).Single(r => r.Slot == 9);
            Check.Equal(100061081u, converted105.Template.TemplateId);
            Check.Equal(100230903u, converted105.Attributes.Amalgamation!.SourceTemplateId);
            Check.Equal((byte)6, converted105.Attributes.Amalgamation!.Group);

            // (c) NPC 转换材质勾选传说灵魂 (10099775 x1) 替代 250 炉岩核（背包里 0 个炉岩核也能成功！）
            var planNpcSub = LocalEquipmentCraftRules.Plan(
                account, assets,
                new LocalEquipmentCraftCommand(4, LocalEquipmentCraftMethod.Texture, 0, 9, 0, Selection: 1)
                { PortableTemplateId = -1, RequestedMaterialIds = [3141u, 10099775u] },
                catalog, templates, 0);
            Check.Equal(500_000L, planNpcSub.Assets.Gold);
            Check.Equal(20u, LocalItemRules.All(planNpcSub.Assets).Single(r => r.Slot == 121).Count); // 100 - 80
            Check.Equal(4u, LocalItemRules.All(planNpcSub.Assets).Single(r => r.Slot == 122).Count);  // 5 - 1 传说灵魂
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations = prior;
        }
        return Task.CompletedTask;
    }

    // ======================== Case 2: C2134 105→110 仙界装备升神 ========================

    private static Task SeonUpgrade2134Flow()
    {
        byte[] c2134 = new PacketWriter(16).Raw(new byte[13]).U8(3).U16(14).Bytes();
        var req = Client110EquipmentBookPackets.ReadSeonUpgrade110(c2134);
        Check.Equal((byte)3, req.TargetList);
        Check.Equal((ushort)14, req.TargetSlot);
        Check.Equal(7, Client110EquipmentBookPackets.SeonUpgradeAccepted7(14, 100051204u).Length);

        var worn105 = MakeEquip(100051198u, 3, 14, LocalItemKind.Equipment, 14, 105, reinforce: 12,
            fusion: new LocalAmalgamationState(100230903u) { Group = 6 },
            epic110: new LocalEpic110OptionState(OptionExp: 2_808_799UL, Option0: 101, Option1: 102, Option2: 103, Option3: 104));
        var lowExp105 = MakeEquip(100051198u, 0, 9, LocalItemKind.Equipment, 14, 105,
            epic110: new LocalEpic110OptionState(OptionExp: 1000UL, Option0: 101, Option1: 102, Option2: 103, Option3: 104));
        var beryl = MakeStack(10327283u, 121, 500);
        var mist = MakeStack(10344910u, 122, 100);

        var account = ReadyAccount(worn105);
        var assets = MakeAssets(account, 500_000, worn105, lowExp105, beryl, mist);
        var catalog = new FakeGrowthCatalog();
        catalog.Templates[100051204u] = EquipTemplate(100051204u, LocalItemKind.Equipment, 14, 110);
        catalog.SeonUpgrades[100051198u] = new Client110SeonUpgradeRule(100051198u, 100051204u, 2_808_798UL, 200_000,
            [new(10327283u, 300), new(10344910u, 75)]);

        // 未满 80 级经验被拒
        Check.Throws<InvalidDataException>(() => LocalClient110GrowthRules.Plan(
            account, assets, new LocalClient110SeonUpgradeCommand(1, 0, 9), catalog, 1_700_000_000, 1));

        // 穿戴栏满级 105 史诗成功升神为 110 神·史诗，保留 +12 强化、贴膜与词条！
        var plan = LocalClient110GrowthRules.Plan(
            account, assets, new LocalClient110SeonUpgradeCommand(2, 3, 14), catalog, 1_700_000_000, 1);
        var upgraded = LocalItemRules.All(plan.Assets).Single(r => r.Location == 3 && r.Slot == 14);
        Check.Equal(100051204u, upgraded.Template.TemplateId);
        Check.Equal((byte)12, upgraded.Attributes.Reinforcement);
        Check.Equal(100230903u, upgraded.Attributes.Amalgamation!.SourceTemplateId);
        Check.Equal(300_000L, plan.Assets.Gold);
        Check.Equal(200u, LocalItemRules.All(plan.Assets).Single(r => r.Slot == 121).Count);
        Check.Equal(25u, LocalItemRules.All(plan.Assets).Single(r => r.Slot == 122).Count);

        // 背包缺少稀薄迷雾时自动回退扣除账号金库 (Location=12) 中的稀薄迷雾，并产生 N13(list=12) 刷新
        var cargoMist = MakeStack(10344910u, slot: 0, count: 90) with { Location = 12 };
        var assetsWithCargoMist = MakeAssets(account, 500_000, worn105, beryl, cargoMist) with { AccountCargoCapacity = 24 };
        var cargoPlan = LocalClient110GrowthRules.Plan(
            account, assetsWithCargoMist, new LocalClient110SeonUpgradeCommand(3, 3, 14), catalog, 1_700_000_000, 1);
        Check.Equal(15u, LocalItemRules.All(cargoPlan.Assets).Single(r => r.Location == 12 && r.Template.TemplateId == 10344910u).Count);
        byte[]? cargoRefresh = Client110AssetsSkillsModule.BuildAccountCargoChangePacket110(assetsWithCargoMist, cargoPlan.Assets);
        Check.True(cargoRefresh is not null && cargoRefresh[0] == 12, "Seon upgrade debiting account cargo must produce N13(list=12)");
        return Task.CompletedTask;
    }

    // ======================== Case 3: C1721 贴膜升神 & 跨级铭刻 ========================

    private static Task CarvingSlots(ushort sourceSlot, ushort targetSlot, ushort expansion)
    {
        var account = ReadyAccount();
        var source = MakeEquip(100050882, 0, sourceSlot, LocalItemKind.Equipment, 14, 100, reinforce: 11);
        var target = MakeEquip(100051198, 0, targetSlot, LocalItemKind.Equipment, 14, 105);
        var before = MakeAssets(account, 50_000, source, target) with { BagExpansion = expansion };
        LocalAssetsRules.Validate(before, account);
        var command = new LocalClient110CarvingOrFusionUpgradeCommand(1, 0, sourceSlot, 100050882, targetSlot, 100051198,
            1, 1, 1, 0, 0, 0, -1);
        LocalClient110GrowthPlan Plan() => LocalClient110GrowthRules.Plan(account, before, command, new FakeGrowthCatalog(), 1_700_000_000, 1);
        if (expansion == 0)
            Check.Throws<InvalidDataException>(() => Plan());
        else
        {
            var plan = Plan();
            LocalClient110GrowthRules.ValidatePlan(account, before, plan);
            Check.Equal(25_000L, plan.Assets.Gold);
            var rows = LocalItemRules.All(plan.Assets);
            Check.Equal((byte)0, rows.Single(r => r.InstanceId == source.InstanceId).Attributes.Reinforcement);
            Check.Equal((byte)11, rows.Single(r => r.InstanceId == target.InstanceId).Attributes.Reinforcement);
        }
        return Task.CompletedTask;
    }

    private static Task CarvingVoucherSlot(int rejectedVoucher)
    {
        var account = ReadyAccount();
        var source = MakeEquip(100050882, 0, 9, LocalItemKind.Equipment, 14, 100, reinforce: 11);
        var target = MakeEquip(100051198, 0, 10, LocalItemKind.Equipment, 14, 105);
        var voucher = MakeStack(70001, 97, 2, 65, 120);
        var before = MakeAssets(account, 0, source, target, voucher) with { BagExpansion = 0 };
        LocalAssetsRules.Validate(before, account);
        var command = new LocalClient110CarvingOrFusionUpgradeCommand(1, 1, 9, 100050882, 10, 100051198,
            1, 1, 1, 0, 0, 0, 70001);
        LocalClient110GrowthPlan Plan(LocalAssetsSnapshot assets, int voucherId = 70001) =>
            LocalClient110GrowthRules.Plan(account, assets, command with { PortableTemplateId = voucherId }, new FakeGrowthCatalog(), 1_700_000_000, 1);
        var after = Plan(before with { BagExpansion = 8 }).Assets;
        Check.Equal(1u, LocalItemRules.All(after).Single(r => r.InstanceId == voucher.InstanceId).Count);
        Check.Equal((byte)11, LocalItemRules.All(after).Single(r => r.InstanceId == target.InstanceId).Attributes.Reinforcement);
        Check.Throws<InvalidDataException>(() => Plan(before, rejectedVoucher));
        return Task.CompletedTask;
    }

    private static Task UpgradeSlot(bool film)
    {
        var account = ReadyAccount();
        var catalog = new FakeGrowthCatalog();
        uint sourceId = film ? 100301597u : 100051198u;
        uint targetId = film ? 100301753u : 100051204u;
        ushort part = film ? (ushort)19 : (ushort)14;
        var item = MakeEquip(sourceId, 0, 41, LocalItemKind.Equipment, part, 105,
            epic110: film ? null : new LocalEpic110OptionState(OptionExp: 2_808_799UL, Option0: 101, Option1: 102, Option2: 103, Option3: 104));
        catalog.Templates[targetId] = EquipTemplate(targetId, LocalItemKind.Equipment, part, 110);
        SessionCommand command;
        if (film)
        {
            catalog.FusionUpgrades[sourceId] = new(1, sourceId, targetId, 200_000, [new(10327283, 300)]);
            command = new LocalClient110CarvingOrFusionUpgradeCommand(1, 2, 41, sourceId, ushort.MaxValue, targetId, 1, 1, 1, 0, 0, 0, -1);
        }
        else
        {
            catalog.SeonUpgrades[sourceId] = new(sourceId, targetId, 2_808_798UL, 200_000, [new(10327283, 300)]);
            command = new LocalClient110SeonUpgradeCommand(1, 0, 41);
        }
        var before = MakeAssets(account, 500_000, item, MakeStack(10327283, 121, 301)) with { BagExpansion = 0 };
        LocalAssetsRules.Validate(before, account);
        LocalClient110GrowthPlan Plan(LocalAssetsSnapshot assets) =>
            LocalClient110GrowthRules.Plan(account, assets, command, catalog, 1_700_000_000, 1);
        var after = Plan(before with { BagExpansion = 8 }).Assets;
        Check.Equal(targetId, LocalItemRules.All(after).Single(r => r.InstanceId == item.InstanceId).Template.TemplateId);
        Check.Equal(300_000L, after.Gold);
        Check.Equal(1u, LocalItemRules.All(after).Single(r => r.Slot == 121).Count);
        Check.Throws<InvalidDataException>(() => Plan(before));
        return Task.CompletedTask;
    }

    private static Task DuskyIslandAttachedFilm()
    {
        const uint bracelet = 100313202, film = 100313311, upgradedFilm = 100313468;
        var req = Client110EquipmentBookPackets.ReadCarving110(
            Convert.FromHexString("02140072A8FA05FFFF72A8FA05010101000000000300FFFFFFFF"));
        var cmd = new LocalClient110CarvingOrFusionUpgradeCommand(1, req.CarvingType, req.SourceSlot, req.SourceItemId,
            req.TargetSlot, req.TargetItemId, req.KeepFlag0, req.KeepFlag1, req.KeepFlag2, req.CostType,
            req.SourceList, req.TargetList, req.PortableTemplateId);
        var worn = MakeEquip(bracelet, 3, 20, LocalItemKind.Equipment, 20, 105, reinforce: 12, ampType: 1, ampVal: 55,
            fusion: new LocalAmalgamationState(film) { Group = 5 });
        var account = ReadyAccount(worn);
        var assets = MakeAssets(account, 500_000, worn, MakeStack(10327283, 121, 301),
            MakeStack(10344910, 122, 77), MakeStack(10350666, 123, 354));
        var catalog = new FakeGrowthCatalog();
        catalog.FusionUpgrades[film] = new(1, film, upgradedFilm, 200_000,
            [new(10327283, 300), new(10344910, 75), new(10350666, 351)]);
        var plan = LocalClient110GrowthRules.Plan(account, assets, cmd, catalog, 1_700_000_000, 1);
        var after = plan.Assets.Worn.Single();
        var expectedFilm = new LocalAmalgamationState(upgradedFilm) { Group = 15 };
        Check.Equal(worn with { Attributes = worn.Attributes with { Amalgamation = expectedFilm } }, after);
        Check.Equal(bracelet, plan.Result.ResultItemId);
        Check.Equal(300_000L, plan.Assets.Gold);
        Check.True(LocalItemRules.All(plan.Assets).Where(r => r.Location == 0).OrderBy(r => r.Slot)
            .Select(r => r.Count).SequenceEqual(new uint[]{1, 2, 3}));
        foreach(var invalid in new[]{cmd with {TargetItemId = film}, cmd with {SourceItemId = film},
            cmd with {TargetSlot = 20}, cmd with {SourceList = 0}})
            Check.Throws<InvalidDataException>(()=>LocalClient110GrowthRules.Plan(account, assets, invalid, catalog, 1_700_000_000, 1));
        Check.Throws<InvalidDataException>(()=>LocalClient110GrowthRules.Plan(account, plan.Assets, cmd, catalog, 1_700_000_000, 2));
        return Task.CompletedTask;
    }

    private static Task CarvingAndFusionUpgrade1721Flow()
    {
        byte[] c1721 = new PacketWriter(32)
            .U8(2).U16(19).U32(100301500u).U16(0xFFFF).U32(100301753u)
            .U8(1).U8(1).U8(1).I32(0).U8(3).U8(0).I32(-1)
            .Raw(new byte[6]).Bytes();
        var req = Client110EquipmentBookPackets.ReadCarving110(c1721);
        Check.Equal((byte)2, req.CarvingType);
        Check.Equal(100301753u, req.TargetItemId);
        Check.Equal(9, Client110EquipmentBookPackets.CarvingAccepted9(2, 19, 100301753u, 3).Length);

        var wornNecklaceWithFilm = MakeEquip(100301500u, 3, 19, LocalItemKind.Equipment, 19, 110,
            fusion: new LocalAmalgamationState(100301597u) { Group = 5 });
        var standaloneFilm = MakeEquip(100301597u, 0, 9, LocalItemKind.Equipment, 19, 105);
        var beryl = MakeStack(10327283u, 121, 700);
        var mist = MakeStack(10344910u, 122, 200);
        var purple = MakeStack(10350666u, 123, 800);

        var account = ReadyAccount(wornNecklaceWithFilm);
        var assets = MakeAssets(account, 1_000_000, wornNecklaceWithFilm, standaloneFilm, beryl, mist, purple);
        var catalog = new FakeGrowthCatalog();
        catalog.Templates[100301753u] = EquipTemplate(100301753u, LocalItemKind.Equipment, 19, 110);
        catalog.FusionUpgrades[100301597u] = new Client110FusionUpgradeRule(1, 100301597u, 100301753u, 200_000,
            [new(10327283u, 300), new(10344910u, 75), new(10350666u, 351)]);
        catalog.FusionRecipes[100301753u] = new Client110FusionRecipe(15, 100301753u, 105, 110, [4, 6], false, false, false, 0, [], 0, []);

        // 1) 已贴膜穿戴首饰直接贴膜升神 -> Group 15 神·火龙
        var planAttached = LocalClient110GrowthRules.Plan(
            account, assets,
            new LocalClient110CarvingOrFusionUpgradeCommand(1, 2, 19, 100301500u, 0xFFFF, 100301753u, 1, 1, 1, 0, 3, 0, -1),
            catalog, 1_700_000_000, 1);
        var updatedWorn = LocalItemRules.All(planAttached.Assets).Single(r => r.Location == 3 && r.Slot == 19);
        Check.Equal(100301753u, updatedWorn.Attributes.Amalgamation!.SourceTemplateId);
        Check.Equal((byte)15, updatedWorn.Attributes.Amalgamation!.Group);

        // 2) 背包独立 105 贴膜本体直接升神为 110 神·火龙
        var planStandalone = LocalClient110GrowthRules.Plan(
            account, assets,
            new LocalClient110CarvingOrFusionUpgradeCommand(2, 2, 9, 100301597u, 0xFFFF, 100301753u, 1, 1, 1, 0, 0, 0, -1),
            catalog, 1_700_000_000, 1);
        Check.Equal(100301753u, LocalItemRules.All(planStandalone.Assets).Single(r => r.Slot == 9).Template.TemplateId);

        // 3) C1721 type=0 跨级铭刻 (100 -> 105)
        var carveAccount = ReadyAccount();
        var src100 = MakeEquip(100050882u, 0, 10, LocalItemKind.Equipment, 14, 100, reinforce: 11, ampType: 1, ampVal: 55);
        var dst105 = MakeEquip(100051198u, 0, 11, LocalItemKind.Equipment, 14, 105);
        var aiolite = MakeStack(10312876u, 124, 20);
        var carveAssets = MakeAssets(carveAccount, 100_000, src100, dst105, aiolite);
        var planCarve = LocalClient110GrowthRules.Plan(
            carveAccount, carveAssets,
            new LocalClient110CarvingOrFusionUpgradeCommand(3, 0, 10, 100050882u, 11, 100051198u, 1, 1, 1, 0, 0, 0, -1),
            catalog, 1_700_000_000, 1);
        var afterSrc = LocalItemRules.All(planCarve.Assets).Single(r => r.Slot == 10);
        var afterDst = LocalItemRules.All(planCarve.Assets).Single(r => r.Slot == 11);
        Check.Equal((byte)0, afterSrc.Attributes.Reinforcement);
        Check.Equal((byte)11, afterDst.Attributes.Reinforcement);
        Check.Equal((byte)1, afterDst.Attributes.AmplificationType);
        Check.Equal(75_000L, planCarve.Assets.Gold);
        Check.Equal(20u, LocalItemRules.All(planCarve.Assets).Single(r => r.Slot == 124).Count);

        // 4) C1721 type=0 选择材料单选扣费 (CostType = 10312876, 0 金币仅扣 5 个堇青石)
        var carveAssetsNoGold = MakeAssets(carveAccount, 0, src100, dst105, aiolite);
        var planCarveMat = LocalClient110GrowthRules.Plan(
            carveAccount, carveAssetsNoGold,
            new LocalClient110CarvingOrFusionUpgradeCommand(4, 0, 10, 100050882u, 11, 100051198u, 1, 1, 1, 10312876, 0, 0, -1),
            catalog, 1_700_000_000, 1);
        Check.Equal(0L, planCarveMat.Assets.Gold);
        Check.Equal(15u, LocalItemRules.All(planCarveMat.Assets).Single(r => r.Slot == 124).Count);

        // Current 110CN PVF allows 95 -> 96..100 -> 105 by two carvings, not a direct 95 -> 105 inheritance.
        catalog.CarvingRule = new(25_000, 10312876u, 5,
            [(95, 95, 96, 100), (96, 100, 105, 105), (105, 105, 110, 110)], [3, 4, 6, 7], [3, 4, 6, 7]);
        var src95 = MakeEquip(100050001u, 0, 9, LocalItemKind.Equipment, 14, 95, reinforce: 11, ampType: 1, ampVal: 55);
        var bridge100 = MakeEquip(100050882u, 0, 10, LocalItemKind.Equipment, 14, 100);
        var bridgeAssets = MakeAssets(carveAccount, 100_000, src95, bridge100, dst105);
        Check.Throws<InvalidDataException>(() => LocalClient110GrowthRules.Plan(carveAccount, bridgeAssets,
            new LocalClient110CarvingOrFusionUpgradeCommand(5, 0, 9, src95.Template.TemplateId, 11, dst105.Template.TemplateId, 1, 1, 1, 0, 0, 0, -1),
            catalog, 1_700_000_000, 1));
        var firstCarve = LocalClient110GrowthRules.Plan(carveAccount, bridgeAssets,
            new LocalClient110CarvingOrFusionUpgradeCommand(6, 0, 9, src95.Template.TemplateId, 10, bridge100.Template.TemplateId, 1, 1, 1, 0, 0, 0, -1),
            catalog, 1_700_000_000, 1);
        var secondCarve = LocalClient110GrowthRules.Plan(carveAccount, firstCarve.Assets,
            new LocalClient110CarvingOrFusionUpgradeCommand(7, 0, 10, bridge100.Template.TemplateId, 11, dst105.Template.TemplateId, 1, 1, 1, 0, 0, 0, -1),
            catalog, 1_700_000_000, 1);
        Check.Equal(50_000L, secondCarve.Assets.Gold);
        Check.Equal((byte)0, LocalItemRules.All(secondCarve.Assets).Single(r => r.Slot == 9).Attributes.Reinforcement);
        Check.Equal((byte)0, LocalItemRules.All(secondCarve.Assets).Single(r => r.Slot == 10).Attributes.Reinforcement);
        var finalTarget = LocalItemRules.All(secondCarve.Assets).Single(r => r.Slot == 11);
        Check.Equal(dst105.InstanceId, finalTarget.InstanceId);
        Check.Equal((byte)11, finalTarget.Attributes.Reinforcement);
        Check.Equal((byte)1, finalTarget.Attributes.AmplificationType);
        Check.Equal((ushort)55, finalTarget.Attributes.AmplificationValue);
        return Task.CompletedTask;
    }

    // ======================== Case 4: C1561 融合装备变换分流 ========================

    private static Task FusionExchange1561Routing()
    {
        var fireDragon = MakeEquip(100301597u, 0, 9, LocalItemKind.Equipment, 19, 105);
        var dragonBreath = MakeStack(10334652u, 121, 120);
        var soul = MakeStack(10309021u, 122, 5);
        var account = ReadyAccount();
        var assets = MakeAssets(account, 0, fireDragon, dragonBreath, soul);

        var catalog = new FakeGrowthCatalog();
        catalog.Templates[100301599u] = EquipTemplate(100301599u, LocalItemKind.Equipment, 19, 105);
        catalog.FusionExchanges[6u] = new Client110FusionExchangeRule(
            6u, [100301597u, 100301599u], 0, [new(10334652u, 96), new(10309021u, 1)], BanTransportStone: true);

        var plan = LocalClient110GrowthRules.Plan(
            account, assets,
            new LocalClient110MistGearExchangeCommand(1, 9, 100301597u, 0, 100301599u, ExchangeType: 6, 0, 0, 0, 0, 0),
            catalog, 1_700_000_000, 1);
        var exchanged = LocalItemRules.All(plan.Assets).Single(r => r.Slot == 9);
        Check.Equal(100301599u, exchanged.Template.TemplateId);
        Check.True(exchanged.Attributes.Epic110Options is null, "Fusion exchange must never pollute equipment as MistGear");
        Check.True(exchanged.Attributes.BanTransportStone);
        Check.Equal(24u, LocalItemRules.All(plan.Assets).Single(r => r.Slot == 121).Count);
        Check.Equal(4u, LocalItemRules.All(plan.Assets).Single(r => r.Slot == 122).Count);
        return Task.CompletedTask;
    }

    private static Task OrdinarySeparation()
    {
        const string rules = """
            [amalgamation group]
            [index] 18
            [need item] 10327283 50 10309021 10 [/need item]
            [refusion need item] 10327283 50 10309021 10 [/refusion need item]
            [/amalgamation group]
            [amalgamation group]
            [index] 1
            [need item] 10312876 50 10309021 10 [/need item]
            [/amalgamation group]
            [amalgamation group]
            [index] 19
            [need item] 0 250000 [/need item]
            [division reward item] 10344903
            [/amalgamation group]
            [amalgamation item list] 100323347 18 100000001 1 10344903 19 [/amalgamation item list]
            """;
        var parsed = Client110GrowthCatalog.ParseEquipmentUpgradeSystem(rules);
        var catalog = new FakeGrowthCatalog();
        catalog.FusionRecipes[100323347] = parsed.Recipes[100323347];
        catalog.Templates[100323347] = EquipTemplate(100323347, LocalItemKind.Equipment, 21, 110);
        CheckRingSeparation(catalog);
        Check.True(parsed.Recipes[100000001].SeparateMaterials.IsEmpty);
        Check.Equal(250_000L, parsed.Recipes[10344903].SeparateGoldCost);
        return Task.CompletedTask;
    }

    private static void CheckRingSeparation(ILocalClient110GrowthCatalog catalog)
    {
        var ring = MakeEquip(100323164, 0, 57, LocalItemKind.Equipment, 21, 105, reinforce: 12,
            fusion: new LocalAmalgamationState(100323347) { Group = 18 },
            epic110: new LocalEpic110OptionState(755039, 1, 2, 3, 4));
        var account = ReadyAccount();
        var request = new LocalClient110SeparationCommand(1, 57, 100323164, 0, 0);
        var assets = MakeAssets(account, 0, ring) with { BagExpansion = 24 };
        var plan = LocalClient110GrowthRules.Plan(account, assets, request, catalog, 1_700_000_000, 7);
        LocalClient110GrowthRules.ValidatePlan(account, assets, plan);
        Check.Equal(0L, plan.Assets.Gold);
        Check.Equal(2, plan.Assets.Items.Length);
        var updated = plan.Assets.Items.Single(r => r.InstanceId == ring.InstanceId);
        Check.True(LocalItemRules.Same(ring with { Attributes = ring.Attributes with { Amalgamation = null } }, updated));
        Check.Equal(100323347u, plan.Assets.Items.Single(r => r.Slot == plan.Result.ReturnSlot).Template.TemplateId);
        var recipe = catalog.FindFusionRecipe(100323347)!;
        Check.True(recipe.Materials.Any(m => m.MaterialId == 10327283 && m.Count == 50));
        Check.True(recipe.Materials.Any(m => m.MaterialId == 10309021 && m.Count == 10));
        Check.Throws<InvalidDataException>(() => LocalClient110GrowthRules.Plan(account, plan.Assets, request, catalog, 1_700_000_000, 7));
        var stocked = assets with { Items = [ring, MakeStack(10327283, 121, 50), MakeStack(10309021, 122, 10)] };
        var result = LocalClient110GrowthRules.Plan(account, stocked, request, catalog, 1_700_000_000, 7);
        foreach (var item in stocked.Items.Where(r => r.Template.Kind == LocalItemKind.Stackable))
            Check.True(LocalItemRules.Same(item, result.Assets.Items.Single(r => r.InstanceId == item.InstanceId)));
    }

    // ======================== Case 5: C1738 / C1739 融合与分离全链路 ========================

    private static Task ScentFusion(byte fusionFlag, byte separationFlag, ushort expansion)
    {
        const uint scent = LocalAmalgamationCore.ScentTemplateId;
        var target = MakeEquip(101001101, 0, 41, LocalItemKind.Weapon, 12, 100);
        var account = ReadyAccount();
        var before = MakeAssets(account, 0, target, MakeStack(scent, 121, 1)) with { BagExpansion = expansion };
        var catalog = new FakeGrowthCatalog();
        catalog.Templates[scent] = StackTemplate(scent);
        catalog.FusionRecipes[scent] = new(1, scent, 100, 100, [4, 6], false, true, false, 0, [], 0, []);
        var fuse = new LocalClient110FusionCommand(1, 41, 101001101, 0, 121, scent, 0, -1, fusionFlag);
        LocalClient110GrowthPlan Fuse() => LocalClient110GrowthRules.Plan(account, before, fuse, catalog, 1_700_000_000, 1);
        if (fusionFlag != 0 || expansion == 0)
            Check.Throws<InvalidDataException>(() => Fuse());
        else
        {
            var fused = Fuse().Assets;
            var weapon = LocalItemRules.All(fused).Single();
            Check.True(weapon.Attributes.Amalgamation is { Group: 0, SourceTemplateId: scent });
            Check.False(LocalMistGearRules.IsHazyMistGearFusion(weapon));
            var separate = new LocalClient110SeparationCommand(2, 41, 101001101, 0, separationFlag);
            LocalClient110GrowthPlan Separate() => LocalClient110GrowthRules.Plan(account, fused, separate, catalog, 1_700_000_000, 2);
            if (separationFlag != 0)
                Check.Throws<InvalidDataException>(() => Separate());
            else
            {
                var after = Separate();
                Check.Equal(scent, after.Result.ReturnItemId);
                Check.True(LocalItemRules.All(after.Assets).Single(r => r.InstanceId == target.InstanceId).Attributes.Amalgamation is null);
            }
        }
        return Task.CompletedTask;
    }

    private static Task FusionAndSeparation1738_1739Flow()
    {
        // 验证 110CN 4B 失败 ACK 与 9B/15B 成功 ACK
        Check.Equal(9, Client110EquipmentBookPackets.FusionAccepted9(12, 101001101u, 3, 0).Length);
        Check.Equal(4, Client110EquipmentBookPackets.FusionRejected4(22, 1).Length);
        Check.Equal((byte)1, Client110EquipmentBookPackets.FusionRejected4(22, 1)[3]);
        Check.Equal(15, Client110EquipmentBookPackets.SeparationAccepted15(12, 101001101u, 3, 9, 101001067u, 0).Length);
        Check.Equal(4, Client110EquipmentBookPackets.SeparationRejected4(22, 1).Length);

        var wornWeapon = MakeEquip(101001101u, 3, 12, LocalItemKind.Weapon, 12, 110);
        var bakalWeapon = MakeEquip(101001067u, 0, 9, LocalItemKind.Weapon, 12, 105, bakalOpt0: 15, bakalOpt1: 42, bakalOpt2: 120);
        var wornCoat = MakeEquip(100051204u, 3, 14, LocalItemKind.Equipment, 14, 110);
        var untradeBeryl = MakeStack(10334795u, 121, 30);
        var tradeBeryl = MakeStack(10327283u, 122, 200);
        var soul = MakeStack(10309021u, 123, 50);
        var mistPart = MakeStack(10344903u, 124, 2);

        var account = ReadyAccount(wornWeapon, wornCoat);
        var assets = MakeAssets(account, 1_000_000, wornWeapon, bakalWeapon, wornCoat, untradeBeryl, tradeBeryl, soul, mistPart);

        var catalog = new FakeGrowthCatalog();
        catalog.Templates[101001067u] = EquipTemplate(101001067u, LocalItemKind.Weapon, 12, 105);
        catalog.Templates[10344903u] = StackTemplate(10344903u);
        var fusionMats = ImmutableArray.Create(
            new Client110MaterialRequirement(10327283u, 50, [10334795u]),
            new Client110MaterialRequirement(10309021u, 10));
        catalog.FusionSources.Add(101001067u);
        catalog.FusionRecipes[101001067u] = new Client110FusionRecipe(7, 101001067u, 105, 110, [4, 6], false, true, false, 0, fusionMats, 0, []);
        catalog.FusionRecipes[10344903u] = new Client110FusionRecipe(19, 10344903u, 105, 110, [4, 6], false, false, true, 250_000, [], 250_000, [], SeparateReturnItemId: 10344903u);

        // 1) 巴卡尔融合武器贴到已穿戴主武器：优先扣完 30 个无法交易金绿柱石 + 补扣 20 个普通金绿柱石 + 10 灵魂之源；3 条属性完整迁移！
        var fusePlan = LocalClient110GrowthRules.Plan(
            account, assets,
            new LocalClient110FusionCommand(1, 12, 101001101u, 3, 9, 101001067u, 0, -1, 0),
            catalog, 1_700_000_000, 1);
        var fusedWpn = LocalItemRules.All(fusePlan.Assets).Single(r => r.Location == 3 && r.Slot == 12);
        Check.Equal(101001067u, fusedWpn.Attributes.Amalgamation!.SourceTemplateId);
        Check.Equal((byte)7, fusedWpn.Attributes.Amalgamation!.Group);
        Check.Equal((byte)15, fusedWpn.Raw119[0x72]);
        Check.Equal((byte)42, fusedWpn.Raw119[0x73]);
        Check.Equal((byte)120, fusedWpn.Raw119[0x74]);
        Check.True(LocalItemRules.All(fusePlan.Assets).All(r => r.Slot != 121), "Untradable beryl must be consumed first");
        Check.Equal(180u, LocalItemRules.All(fusePlan.Assets).Single(r => r.Slot == 122).Count);

        // 2) 分离主武器上的巴卡尔融合武器：3 条词条完整带回背包里返还的焚烬龙焰！
        var accAfterFuse = account with { Selected = account.Selected! with { Weapon = fusePlan.Assets.Equipped, Worn = fusePlan.Assets.Worn } };
        var sepPlan = LocalClient110GrowthRules.Plan(
            accAfterFuse, fusePlan.Assets with { Revision = accAfterFuse.Selected!.Revision },
            new LocalClient110SeparationCommand(2, 12, 101001101u, 3, 0),
            catalog, 1_700_000_000, 42);
        var clearedWpn = LocalItemRules.All(sepPlan.Assets).Single(r => r.Location == 3 && r.Slot == 12);
        Check.True(clearedWpn.Attributes.Amalgamation is null);
        Check.Equal((byte)0, clearedWpn.Raw119[0x72]);
        var returnedBakal = LocalItemRules.All(sepPlan.Assets).Single(r => r.Location == 0 && r.Slot == sepPlan.Result.ReturnSlot);
        Check.Equal(101001067u, returnedBakal.Template.TemplateId);
        Check.Equal((byte)15, returnedBakal.Raw119[0x72]);
        Check.Equal((byte)42, returnedBakal.Raw119[0x73]);
        Check.Equal((byte)120, returnedBakal.Raw119[0x74]);
        Check.Equal(180u, sepPlan.Assets.Items.Single(r => r.Slot == 122).Count);
        Check.Equal(40u, sepPlan.Assets.Items.Single(r => r.Slot == 123).Count);

        // 3) Group 19 星辰赋予 (flag=1) 与提炼返还 10344903
        var mistFuse = LocalClient110GrowthRules.Plan(
            account, assets,
            new LocalClient110FusionCommand(3, 14, 100051204u, 3, 124, 10344903u, 0, -1, 1),
            catalog, 1_700_000_000, 1);
        var mistCoat = LocalItemRules.All(mistFuse.Assets).Single(r => r.Location == 3 && r.Slot == 14);
        Check.Equal((byte)19, mistCoat.Attributes.Amalgamation!.Group);
        Check.True(mistCoat.Attributes.Epic110Options!.IsMistGear);
        Check.Equal(750_000L, mistFuse.Assets.Gold);

        var accAfterMist = account with { Selected = account.Selected! with { Weapon = mistFuse.Assets.Equipped, Worn = mistFuse.Assets.Worn } };
        var mistSep = LocalClient110GrowthRules.Plan(
            accAfterMist, mistFuse.Assets with { Revision = accAfterMist.Selected!.Revision },
            new LocalClient110SeparationCommand(4, 14, 100051204u, 3, 1),
            catalog, 1_700_000_000, 1);
        Check.True(LocalItemRules.All(mistSep.Assets).Single(r => r.Location == 3 && r.Slot == 14).Attributes.Amalgamation is null);
        Check.Equal(10344903u, mistSep.Result.ReturnItemId);
        Check.Equal(mistFuse.Assets.Gold - 250_000, mistSep.Assets.Gold);
        return Task.CompletedTask;
    }

    // ======================== Case 5b: 百变装备防 1 变 2 刷部件与分解统一校验 ========================

    private static Task MistGearAccessoryFilm()
    {
        const uint part = LocalMistGearRules.MistGearPartTemplateId;
        const uint neck = 100301702, film = 100301601;
        var options = new LocalEpic110OptionState(500000, 101, 102, 103, 104, ExtraFlags: 1);
        var account = ReadyAccount();
        var catalog = new FakeGrowthCatalog();
        var donor = MakeEquip(film, 0, 10, LocalItemKind.Equipment, 19, 105);
        catalog.Templates[film] = donor.Template;
        catalog.Templates[part] = StackTemplate(part);
        catalog.FusionSources.Add(film);
        catalog.FusionRecipes[film] = new(5, film, 105, 110, [4, 6], false, false, false, 0,
            [new Client110MaterialRequirement(10327283u, 50), new Client110MaterialRequirement(10309021u, 10)], 0, []);
        catalog.FusionRecipes[part] = new(19, part, 105, 110, [4, 6], false, false, true,
            250000, [], 250000, [], SeparateReturnItemId: part);
        var addFilm = new LocalClient110FusionCommand(1, 9, neck, 0, 10, film, 0, -1, 0);
        var addPart = new LocalClient110FusionCommand(2, 9, neck, 0, 121, part, 0, -1, 1);
        var removeFilm = new LocalClient110SeparationCommand(3, 9, neck, 0, 0);
        var removePart = new LocalClient110SeparationCommand(4, 9, neck, 0, 1);
        LocalItemAsset Target(LocalAssetsSnapshot a) => LocalItemRules.All(a).Single(x => x.Template.TemplateId == neck);
        uint Count(LocalAssetsSnapshot a, uint id) => (uint)LocalItemRules.All(a).Where(x => x.Template.TemplateId == id).Sum(x => (long)x.Count);
        LocalAssetsSnapshot Apply(LocalAssetsSnapshot a, SessionCommand command)
        {
            var planned = LocalClient110GrowthRules.Plan(account, a, command, catalog, 1700000000, 1).Assets;
            // 返还的装备在存储提交时分配实例号，后续请求从已提交背包开始。
            return LocalItemRules.WithItems(planned, LocalItemRules.All(planned)
                .Select(r => r.InstanceId == Guid.Empty ? r with { InstanceId = Guid.NewGuid() } : r));
        }
        foreach (var partFirst in new[] { true, false })
        foreach (var partOffFirst in new[] { true, false })
        {
            var item = MakeEquip(neck, 0, 9, LocalItemKind.Equipment, 19, 110, 12, 2, 130, epic110: options);
            var before = MakeAssets(account, 1000000, item, donor, MakeStack(part, 121, 2),
                MakeStack(10327283, 122, 100), MakeStack(10309021, 123, 20));
            var single = Apply(before, partFirst ? addPart : addFilm);
            Check.Throws<InvalidDataException>(() => Apply(single, partFirst ? removeFilm : removePart));
            var both = Apply(single, partFirst ? addFilm : addPart);
            var fused = Target(both);
            Check.True(LocalMistGearRules.IsHazyMistGearFusion(fused) && !LocalMistGearRules.IsPureMistGear(fused));
            Check.True(fused.Attributes.Amalgamation is { SourceTemplateId: film, Group: 5, HasMistGearPart: true });
            Check.Equal(options with { IsMistGear = true }, fused.Attributes.Epic110Options!);
            Check.Equal((byte)12, fused.Attributes.Reinforcement);
            Check.Equal(750000L, both.Gold);
            Check.Equal(50u, Count(both, 10327283));
            Check.Equal(10u, Count(both, 10309021));
            Check.Equal(0u, Count(both, film));
            Check.Equal(1u, Count(both, part));
            Check.Throws<InvalidDataException>(() => Apply(both, addPart));
            var json = System.Text.Json.JsonSerializer.Serialize(fused.Attributes.Amalgamation);
            Check.Equal(fused.Attributes.Amalgamation!, System.Text.Json.JsonSerializer.Deserialize<LocalAmalgamationState>(json)!);
            var one = Apply(both, partOffFirst ? removePart : removeFilm);
            Check.Equal(partOffFirst ? film : part, Target(one).Attributes.Amalgamation!.SourceTemplateId);
            Check.Equal(!partOffFirst, LocalMistGearRules.IsHazyMistGearFusion(Target(one)));
            Check.Equal(!partOffFirst, Target(one).Attributes.Epic110Options!.IsMistGear);
            Check.Throws<InvalidDataException>(() => Apply(one, partOffFirst ? removePart : removeFilm));
            var cleared = Apply(one, partOffFirst ? removeFilm : removePart);
            Check.True(Target(cleared).Attributes.Amalgamation is null);
            Check.Equal(options, Target(cleared).Attributes.Epic110Options!);
            Check.Equal(1u, Count(cleared, film));
            Check.Equal(2u, Count(cleared, part));
            Check.Equal(500000L, cleared.Gold);
        }
        return Task.CompletedTask;
    }

    private static async Task MistGearDisassemblyAndTransferAntiDupeGuards()
    {
        var coatA = MakeEquip(100051204u, 0, 9, LocalItemKind.Equipment, 14, 105,
            epic110: new LocalEpic110OptionState(OptionExp: 500_000, Option0: 101, Option1: 102, Option2: 103, Option3: 104));
        var coatB = MakeEquip(100051205u, 0, 10, LocalItemKind.Equipment, 14, 105,
            epic110: new LocalEpic110OptionState(OptionExp: 100_000, Option0: 101, Option1: 102, Option2: 103, Option3: 104));
        var pureMistC = MakeEquip(100051206u, 0, 11, LocalItemKind.Equipment, 14, 105,
            epic110: new LocalEpic110OptionState(OptionExp: 500_000, Option0: 101, Option1: 102, Option2: 103, Option3: 104, IsMistGear: true, ExtraFlags: 1));
        var mistPart = MakeStack(LocalMistGearRules.MistGearPartTemplateId, 121, 2);

        var account = ReadyAccount();
        var pureMistD = MakeEquip(100345884u, 0, 12, LocalItemKind.Equipment, 14, 105, epic110: pureMistC.Attributes.Epic110Options);
        var pureMistE = pureMistD with { InstanceId = Guid.NewGuid(), Slot = 13 };
        var assets = MakeAssets(account, 2_000_000, coatA, coatB, pureMistC, pureMistD, pureMistE, mistPart);

        var catalog = new FakeGrowthCatalog();
        catalog.Templates[100051204u] = EquipTemplate(100051204u, LocalItemKind.Equipment, 14, 105);
        catalog.Templates[100051205u] = EquipTemplate(100051205u, LocalItemKind.Equipment, 14, 105);
        catalog.Templates[100051206u] = EquipTemplate(100051206u, LocalItemKind.Equipment, 14, 105);
        catalog.Templates[100345884u] = pureMistD.Template;
        catalog.Templates[LocalMistGearRules.MistGearPartTemplateId] = StackTemplate(LocalMistGearRules.MistGearPartTemplateId);
        catalog.Templates[3037u] = StackTemplate(3037u);
        catalog.FusionRecipes[LocalMistGearRules.MistGearPartTemplateId] = new Client110FusionRecipe(
            19, LocalMistGearRules.MistGearPartTemplateId, 105, 110, [4, 6], false, false, true,
            250_000, [], 250_000, [], SeparateReturnItemId: LocalMistGearRules.MistGearPartTemplateId);

        // 1) 纯净百变 C 禁止再次赋予 Group 19 星辰部件
        Check.Throws<InvalidDataException>(() => LocalClient110GrowthRules.Plan(
            account, assets,
            new LocalClient110FusionCommand(1, 11, 100051206u, 0, 121, LocalMistGearRules.MistGearPartTemplateId, 0, -1, 1),
            catalog, 1_700_000_000, 1));

        // 2) 普通史诗 A 赋予 1 个 10344903 -> 成为 Group 19 朦胧百变（非纯净百变）
        var fusePlan = LocalClient110GrowthRules.Plan(
            account, assets,
            new LocalClient110FusionCommand(2, 9, 100051204u, 0, 121, LocalMistGearRules.MistGearPartTemplateId, 0, -1, 1),
            catalog, 1_700_000_000, 1);
        var hazyA = LocalItemRules.All(fusePlan.Assets).Single(r => r.Location == 0 && r.Slot == 9);
        Check.True(LocalMistGearRules.IsHazyMistGearFusion(hazyA));
        Check.False(LocalMistGearRules.IsPureMistGear(hazyA));

        // 3) Group 19 朦胧百变 A 禁止冒充纯净百变走 C1561 变换
        Check.Throws<InvalidDataException>(() => LocalClient110GrowthRules.Plan(
            account, fusePlan.Assets,
            new LocalClient110MistGearExchangeCommand(3, 9, 100051204u, 0, 100051205u, 10, 101, 102, 103, 104, 0),
            catalog, 1_700_000_000, 1));

        // 4) Group 19 朦胧百变 A 禁止与纯净百变 C 通过属性等级转移互换（防止把 Group 19 挂到纯净百变上）
        Check.Throws<InvalidDataException>(() => LocalClient110GrowthRules.Plan(
            account, fusePlan.Assets,
            new LocalClient110OptionGrowthCommand(4, 0, 11, 100051206u, 9, 100051204u, GrowType: 2, TicketSlot: 0, IsPerfectOrTransfer: 1),
            catalog, 1_700_000_000, 1));

        // 5) 关键防刷漏洞校验：朦胧百变 A -> 普通史诗 B 做属性等级转移 (GrowType=2)
        //    B 获得 Group 19 融合态与 IsMistGear=true，原装备 A 的 Amalgamation 与 IsMistGear 必须同步清零！
        var transferPlan = LocalClient110GrowthRules.Plan(
            account, fusePlan.Assets,
            new LocalClient110OptionGrowthCommand(5, 0, 10, 100051205u, 9, 100051204u, GrowType: 2, TicketSlot: 0, IsPerfectOrTransfer: 1),
            catalog, 1_700_000_000, 1);
        var afterA = LocalItemRules.All(transferPlan.Assets).Single(r => r.Location == 0 && r.Slot == 9);
        var afterB = LocalItemRules.All(transferPlan.Assets).Single(r => r.Location == 0 && r.Slot == 10);
        Check.True(afterA.Attributes.Amalgamation is null);
        Check.False(afterA.Attributes.Epic110Options?.IsMistGear == true);
        Check.False(LocalMistGearRules.IsPureMistGear(afterA));
        Check.True(LocalMistGearRules.IsHazyMistGearFusion(afterB));
        Check.True(afterB.Attributes.Epic110Options?.IsMistGear == true);
        Check.False(LocalMistGearRules.IsPureMistGear(afterB));

        // 同时有贴膜时，转移必须整组移动，不能把源装备变成可重复分解的纯净百变。
        var film = new LocalAmalgamationState(100230903u) { Group = 6, HasMistGearPart = true };
        var combined = LocalItemRules.WithItems(fusePlan.Assets, LocalItemRules.All(fusePlan.Assets)
            .Select(x => x.InstanceId == hazyA.InstanceId
                ? x with { Attributes = x.Attributes with { Amalgamation = film } } : x));
        Check.Throws<InvalidDataException>(() => LocalClient110GrowthRules.Plan(
            account, combined,
            new LocalClient110OptionGrowthCommand(4, 0, 11, 100051206u, 9, 100051204u, GrowType: 2, TicketSlot: 0, IsPerfectOrTransfer: 1),
            catalog, 1_700_000_000, 1));
        var moved = LocalClient110GrowthRules.Plan(
            account, combined,
            new LocalClient110OptionGrowthCommand(5, 0, 10, 100051205u, 9, 100051204u, GrowType: 2, TicketSlot: 0, IsPerfectOrTransfer: 1),
            catalog, 1_700_000_000, 1);
        var from = LocalItemRules.All(moved.Assets).Single(r => r.Location == 0 && r.Slot == 9);
        var to = LocalItemRules.All(moved.Assets).Single(r => r.Location == 0 && r.Slot == 10);
        Check.True(from.Attributes.Amalgamation is null);
        Check.False(from.Attributes.Epic110Options?.IsMistGear == true);
        Check.Equal(film, to.Attributes.Amalgamation!);
        Check.True(LocalMistGearRules.IsHazyMistGearFusion(to));
        Check.False(LocalMistGearRules.IsPureMistGear(to));

        // 6) 副职业分解机校验：拒绝带融合态的 B，放行无融合的 A 与纯净百变 C
        Check.Throws<InvalidDataException>(() => LocalExpertJobDisassemblyOperations.RequireSource(afterB, 1_700_000_000));
        LocalExpertJobDisassemblyOperations.RequireSource(afterA, 1_700_000_000);
        LocalExpertJobDisassemblyOperations.RequireSource(pureMistC, 1_700_000_000);

        // 7) NPC 分解校验：拒绝直接分解带融合态的 B；分解转移后的原装备 A 不给 10344903；分解纯净百变 C 严格给 1 个 10344903
        var commerceStore = new InMemoryCommerceStore();
        var commerceExec = new LocalCommerceExecutor(
            commerceStore,
            new MinimalMistCommerceCatalog(),
            new MapTemplates(catalog.Templates),
            new SeedOnlyExecutor(),
            growth110: catalog);
        await using var session = new GameSession(8, commerceExec);
        var sessionAccount = account with { OwnerGuid = session.Id };
        var sessionAssets = transferPlan.Assets with { Owner = session.Id };
        commerceStore.Seed(session.Id, sessionAssets);
        await session.SubmitAsync(new MistSeedCommand([sessionAccount, sessionAssets]));

        // 7a) 直接分解朦胧百变 B 必须拒绝
        var disB = (LocalCommerceOutcome)(await session.SubmitAsync(new LocalDisassembleCommand(6, 0, ushort.MaxValue, 1, [10]))).Outcome!;
        Check.Equal(LocalCommerceStatus.Rejected, disB.Result);

        // 7b) 分解已转出 Group 19 的普通装备 A：不得再给 10344903
        var disA = (LocalCommerceOutcome)(await session.SubmitAsync(new LocalDisassembleCommand(7, 0, ushort.MaxValue, 1, [9]))).Outcome!;
        Check.Equal(LocalCommerceStatus.Disassembled, disA.Result);
        Check.False(disA.Grants.Any(g => g.TemplateId == LocalMistGearRules.MistGearPartTemplateId));

        // 7c) 分解纯净星辰百变 C：严格给 1 个 10344903
        var disC = (LocalCommerceOutcome)(await session.SubmitAsync(new LocalDisassembleCommand(8, 0, ushort.MaxValue, 1, [11]))).Outcome!;
        Check.Equal(LocalCommerceStatus.Disassembled, disC.Result);
        Check.Equal(1u, disC.Grants.Single(g => g.TemplateId == LocalMistGearRules.MistGearPartTemplateId).Granted);
        Check.Equal(10u, disC.Grants.Single(g => g.TemplateId == 3037u).Granted);

        // A fixed PVF output already supplies one part for each source. Never add a second refund.
        var batch = (LocalCommerceOutcome)(await session.SubmitAsync(new LocalDisassembleCommand(9, 0, ushort.MaxValue, 1, [12, 13]))).Outcome!;
        Check.Equal(LocalCommerceStatus.Disassembled, batch.Result);
        Check.Equal(2u, batch.Grants.Single().Granted);
        Check.Equal(LocalMistGearRules.MistGearPartTemplateId, batch.Grants.Single().TemplateId);
        var repeat = (LocalCommerceOutcome)(await session.SubmitAsync(new LocalDisassembleCommand(10, 0, ushort.MaxValue, 1, [12, 13]))).Outcome!;
        Check.Equal(LocalCommerceStatus.Rejected, repeat.Result);
    }

    private static Task SalvageSlotProof()
    {
        var account = ReadyAccount();
        var channel = new LocalChannelState(LocalChannelKind.Town, true);
        var gear = MakeEquip(101001101, 0, 41, LocalItemKind.Weapon, 12, 105);
        var before = MakeAssets(account, 0, gear) with { BagExpansion = 8 };
        var selection = new LocalSalvageSelection(Guid.NewGuid(),
            new(account.Account, account.OwnerGuid, account.Epoch, account.Selected!.Id, channel.SelectionGeneration),
            before.Revision, before.AccountRevision, [gear.InstanceId]);
        var request = new LocalDisassembleCommand(1, 0, ushort.MaxValue, 30, [41]) { Assistant = selection };
        Check.True(selection.Matches(request, account, channel, before));
        Check.False(selection.Matches(request, account, channel, before with { BagExpansion = 0 }));
        return Task.CompletedTask;
    }

    private static async Task DisassemblySlots(ushort expansion, bool preview)
    {
        var store = new InMemoryCommerceStore();
        var templates = new MapTemplates(new() { [3037] = StackTemplate(3037) });
        await using var session = new GameSession(8,
            new LocalCommerceExecutor(store, new MinimalMistCommerceCatalog(), templates, new SeedOnlyExecutor()));
        var account = ReadyAccount() with { OwnerGuid = session.Id };
        var armor = MakeEquip(100051109, 0, 40, LocalItemKind.Equipment, 14, 105);
        var weapon = MakeEquip(101001101, 0, 41, LocalItemKind.Weapon, 12, 105);
        var before = MakeAssets(account, 0, armor, weapon) with { BagExpansion = expansion };
        LocalAssetsRules.Validate(before, account);
        store.Seed(session.Id, before);
        await session.SubmitAsync(new MistSeedCommand([account, before, new LocalChannelState(LocalChannelKind.Town, true)]));
        if (preview)
        {
            var context = new RouteContext(session, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask)
                { Client110Bridge = true, AuthenticatedAccount = account.Account };
            var list = await DanjinAssistant.ExecuteAsync(context, account.Account, new("salvageList"), default,
                new SalvageCatalog(_ => ("Gear", 4), _ => "Cubes", () => null));
            Check.Equal("Ready", list.State);
            ushort[] eligible = expansion == 0 ? [40] : [40, 41];
            Check.True(list.Equipment!.Select(x => x.Slot).SequenceEqual(eligible));
            if (expansion == 0) Check.Equal("背包格未开放", list.Protected!.Single().Reason);
        }
        var result = (LocalCommerceOutcome)(await session.SubmitAsync(
            new LocalDisassembleCommand(1, 0, ushort.MaxValue, 30, [40, 41]))).Outcome!;
        var saved = await store.ReadAssetsAsync(account, default);
        if (expansion == 0)
        {
            Check.Equal(LocalCommerceStatus.Rejected, result.Result);
            Check.True(LocalItemRules.SameAssets(before, saved));
        }
        else
        {
            Check.Equal(LocalCommerceStatus.Disassembled, result.Result);
            Check.True(LocalItemRules.All(saved).Single() is { Template.TemplateId: 3037, Count: 20 });
        }
    }

    private sealed record MistSeedCommand(ImmutableArray<IModuleState> States) : SessionCommand;

    private sealed record MistSeedOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {
        public string Status => "Seeded";
    }

    private sealed class SeedOnlyExecutor : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => command is MistSeedCommand seed
                ? ValueTask.FromResult(new CommandEffect("Seed", new MistSeedOutcome(seed.States)))
                : ValueTask.FromResult(new CommandEffect("Ignored"));
    }

    private sealed class MinimalMistCommerceCatalog : ILocalCommerceCatalog
    {
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => throw new NotImplementedException();
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new NotImplementedException();
        public uint SalePrice(uint template) => 1000;
        public void RequireNpc(LocalCharacter character, uint npc) { }
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null)
            => template == 100345884u
                ? new Dictionary<uint, uint> { [LocalMistGearRules.MistGearPartTemplateId] = 1u }
                : new Dictionary<uint, uint> { [3037u] = 10u };
    }

    private sealed class InMemoryCommerceStore : ILocalAssetsStore
    {
        private readonly Dictionary<Guid, LocalAssetsSnapshot> _saved = [];

        public void Seed(Guid owner, LocalAssetsSnapshot initial) => _saved[owner] = initial;

        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
            => Task.FromResult(_saved[expected.OwnerGuid]);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalAssetsSnapshot next, CancellationToken token)
            => PrepareCore(expected, before, expected.Selected!, next);

        public ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next, CancellationToken token)
            => PrepareCore(expected, before, nextCharacter, next);

        private ValueTask<IPreparedLocalAssetsWrite> PrepareCore(LocalAccountSnapshot expected, LocalAssetsSnapshot before, LocalCharacter nextCharacter, LocalAssetsSnapshot next)
        {
            var materializedRows = LocalItemRules.All(next)
                .Select(r => r.InstanceId == Guid.Empty ? r with { InstanceId = Guid.NewGuid() } : r)
                .ToArray();
            var withIds = LocalItemRules.WithItems(next, materializedRows);
            bool shared = !LocalItemRules.SameSharedAssets(before, next);
            var committed = withIds with { Revision = before.Revision + 1, AccountRevision = before.AccountRevision + (shared ? 1 : 0) };
            var nextAccount = LocalAssetsRules.ProposedGameplayAccount(expected, before, nextCharacter, committed);
            return ValueTask.FromResult<IPreparedLocalAssetsWrite>(new Prepared(nextAccount, committed, () => _saved[expected.OwnerGuid] = committed));
        }

        private sealed class Prepared(LocalAccountSnapshot acc, LocalAssetsSnapshot assets, Action onCommit) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount => acc;
            public LocalAssetsSnapshot ProposedAssets => assets;
            public void Commit() => onCommit();
            public void Dispose() { }
        }
    }

    // ======================== Case 6: 巴卡尔融合武器全套系统 ========================

    private static FakeGrowthCatalog DragonCatalog()
    {
        var catalog = new FakeGrowthCatalog
        {
            BakalRules = new([101001062], [101001061], [101001063],
                ImmutableDictionary<int, uint>.Empty.Add(1, 101001067), [101001067],
                [new(10327283, 100)], [new(10327283, 50)], [1, 2, 10, 20], [110, 120, 181],
                ImmutableDictionary<byte, byte>.Empty.Add(10, 110), [10343706], [10340761])
        };
        catalog.Templates[101001067] = EquipTemplate(101001067, LocalItemKind.Weapon, 12, 105);
        return catalog;
    }

    private static Task DragonConversion(bool fused, ushort expansion)
    {
        var first = MakeEquip(101001062, 0, 9, LocalItemKind.Weapon, 12, 105);
        var second = MakeEquip(101001061, 0, 41, LocalItemKind.Weapon, 12, 105);
        if (fused)
        {
            var film = new LocalAmalgamationState(101001067) { Group = 7 };
            second = second with
            {
                Attributes = second.Attributes with { Amalgamation = film },
                Raw119 = second.Raw119.SetItem(0x72, 1).SetItem(0x73, 2).SetItem(0x74, 120)
            };
        }
        var third = MakeEquip(101001063, 0, 11, LocalItemKind.Weapon, 12, 105);
        var account = ReadyAccount();
        var before = MakeAssets(account, 0, first, second, third, MakeStack(10327283, 121, 101)) with { BagExpansion = expansion };
        LocalAssetsRules.Validate(before, account);
        var cmd = new LocalClient110BakalWeaponCraftCommand(1, 11, 9, 41, 121, 122, 123, 1);
        LocalClient110GrowthPlan Plan() => LocalClient110GrowthRules.Plan(account, before, cmd, DragonCatalog(), 1_700_000_000, 7);
        if (fused || expansion == 0)
            Check.Throws<InvalidDataException>(() => Plan());
        else
        {
            var rows = LocalItemRules.All(Plan().Assets);
            Check.Equal(2, rows.Length);
            Check.Equal(1u, rows.Single(x => x.Template.TemplateId == 10327283).Count);
            var weapon = rows.Single(x => x.Template.Kind == LocalItemKind.Weapon);
            Check.Equal(101001067u, weapon.Template.TemplateId);
            Check.Bytes([1, 2, 0], weapon.Raw119.AsSpan(0x72, 3).ToArray());
        }
        return Task.CompletedTask;
    }

    private enum BakalChange { Repeated, Unlisted, Legacy, Normal }

    private static Task BakalOption(BakalChange change)
    {
        uint film = change == BakalChange.Unlisted ? 101001062u : 101001067u;
        var weapon = MakeEquip(101001101, 0, 9, LocalItemKind.Weapon, 12, 110,
            fusion: new LocalAmalgamationState(film) { Group = 7 }, bakalOpt0: 1, bakalOpt1: 2, bakalOpt2: 120);
        var account = ReadyAccount();
        var before = MakeAssets(account, 0, weapon, MakeStack(10327283, 121, 101));
        var catalog = DragonCatalog();
        LocalAssetsRules.Validate(before, account);
        var cmd = new LocalClient110BakalWeaponOptionChangeCommand(1, 9, 101001101, 0, 0, 10);
        LocalClient110GrowthPlan Plan(LocalAssetsSnapshot snapshot, SessionCommand request) =>
            LocalClient110GrowthRules.Plan(account, snapshot, request, catalog, 1_700_000_000, 7);
        if (change == BakalChange.Legacy)
            Check.Throws<InvalidDataException>(() => Plan(before, new LocalClient110FusionRerollCommand(1, 9, 0, 0, 121)));
        else if (change == BakalChange.Unlisted)
            Check.Throws<InvalidDataException>(() => Plan(before, cmd));
        else
        {
            var after = Plan(before, cmd).Assets;
            var rows = LocalItemRules.All(after);
            Check.Equal(51u, rows.Single(r => r.Slot == 121).Count);
            var changed = rows.Single(r => r.InstanceId == weapon.InstanceId);
            Check.Bytes([10, 2, 120], changed.Raw119.AsSpan(0x72, 3).ToArray());
            if (change == BakalChange.Repeated)
                Check.Throws<InvalidDataException>(() => Plan(after, cmd with { Sequence = 2 }));
        }
        return Task.CompletedTask;
    }

    private static Task BakalWeaponFullSuiteFlow()
    {
        var w0 = MakeEquip(101001062u, 0, 9, LocalItemKind.Weapon, 12, 105);  // 冰封之御
        var w1 = MakeEquip(101001061u, 0, 10, LocalItemKind.Weapon, 12, 105); // 寂灭之信
        var w2 = MakeEquip(101001063u, 0, 11, LocalItemKind.Weapon, 12, 105); // 怒战之意
        var beryl = MakeStack(10327283u, 121, 500);
        var soul = MakeStack(10309021u, 122, 50);
        var fire = MakeStack(10337789u, 123, 500);
        var openCube = MakeStack(10343706u, 124, 2);
        var rerollCube = MakeStack(10340761u, 125, 20);

        var account = ReadyAccount();
        var assets = MakeAssets(account, 0, w0, w1, w2, beryl, soul, fire, openCube, rerollCube);

        var conflict = ImmutableDictionary<byte, byte>.Empty.Add(1, 101).Add(2, 102).Add(10, 110);
        var catalog = new FakeGrowthCatalog
        {
            BakalRules = new Client110BakalWeaponRules(
                [101001062u], [101001061u], [101001063u],
                ImmutableDictionary<int, uint>.Empty.Add(1, 101001067u),
                [101001067u],
                [new(10327283u, 100), new(10309021u, 10), new(10337789u, 264)],
                [new(10327283u, 50), new(10309021u, 5), new(10337789u, 88)],
                [1, 2, 10, 20],
                [101, 102, 110, 120, 181],
                conflict,
                [10343706u],
                [10340761u, 10340903u, 10340904u],
                181)
        };
        catalog.Templates[101001067u] = EquipTemplate(101001067u, LocalItemKind.Weapon, 12, 105);

        // 1) C2074: 3 把龙武合成焚烬龙焰短剑，初始词条 (1, 2, 0)
        var craftPlan = LocalClient110GrowthRules.Plan(
            account, assets,
            new LocalClient110BakalWeaponCraftCommand(1, 9, 10, 11, 121, 122, 123, SelectedTargetIndex: 1),
            catalog, 1_700_000_000, 77);
        var craftedSlot = (ushort)craftPlan.Result.ResultSlot;
        var crafted = LocalItemRules.All(craftPlan.Assets).Single(r => r.Slot == craftedSlot);
        Check.Equal(101001067u, crafted.Template.TemplateId);
        Check.Equal((byte)1, crafted.Raw119[0x72]);
        Check.Equal((byte)2, crafted.Raw119[0x73]);
        Check.Equal((byte)0, crafted.Raw119[0x74]);

        // 2) C2075: 变更第 1 条属性 1 -> 10
        var materialized = crafted with { InstanceId = Guid.NewGuid() };
        var step2Assets = LocalItemRules.WithItems(craftPlan.Assets,
            LocalItemRules.All(craftPlan.Assets).Select(r => r.Slot == craftedSlot ? materialized : r))
            with { Revision = account.Selected!.Revision };
        var optPlan = LocalClient110GrowthRules.Plan(
            account, step2Assets,
            new LocalClient110BakalWeaponOptionChangeCommand(2, craftedSlot, 101001067u, 0, OptionIndex: 0, NewOptionId: 10),
            catalog, 1_700_000_000, 77);
        var afterOpt = LocalItemRules.All(optPlan.Assets).Single(r => r.Slot == craftedSlot);
        Check.Equal((byte)10, afterOpt.Raw119[0x72]);
        Check.Equal((byte)2, afterOpt.Raw119[0x73]);

        // 3) C2091 爆龙王冶炼台开启第 3 词条 (不可抽到与 10/2 冲突的 110/102)
        var step3Assets = optPlan.Assets with { Revision = account.Selected!.Revision };
        var openPlan = LocalClient110GrowthRules.Plan(
            account, step3Assets,
            new LocalClient110BakalWeaponFlameRollCommand(3, 0, craftedSlot, CubeSlot: 124),
            catalog, 1_700_000_000, 5);
        byte opt2 = openPlan.Result.CandidateOption2;
        Check.True(opt2 is 101 or 120 or 181, $"3rd option {opt2} must not conflict with 10(->110) or 2(->102)");
        Check.Equal(8, Client110EquipmentBookPackets.BakalWeaponFlameRollAccepted8(10, 2, opt2).Length);

        // 4) C2091 龙焰晶体洗练 + C2092 确认应用 (DNF.exe 实证: flag=0 应用转换属性, flag=1 保留当前属性)
        var step4Assets = openPlan.Assets with { Revision = account.Selected!.Revision };
        var rerollPlan = LocalClient110GrowthRules.Plan(
            account, step4Assets,
            new LocalClient110BakalWeaponFlameRollCommand(4, 0, craftedSlot, CubeSlot: 125),
            catalog, 1_700_000_000, 9);
        var keepCurrentPlan = LocalClient110GrowthRules.Plan(
            account, rerollPlan.Assets with { Revision = account.Selected!.Revision },
            new LocalClient110BakalWeaponFlameApplyCommand(5, craftedSlot, 101001067u, ApplyNewOption: 1,
                rerollPlan.Result.CandidateOption0, rerollPlan.Result.CandidateOption1, rerollPlan.Result.CandidateOption2),
            catalog, 1_700_000_000, 9);
        Check.Equal(opt2, LocalItemRules.All(keepCurrentPlan.Assets).Single(r => r.Slot == craftedSlot).Raw119[0x74]);
        var applyPlan = LocalClient110GrowthRules.Plan(
            account, rerollPlan.Assets with { Revision = account.Selected!.Revision },
            new LocalClient110BakalWeaponFlameApplyCommand(5, craftedSlot, 101001067u, ApplyNewOption: 0,
                rerollPlan.Result.CandidateOption0, rerollPlan.Result.CandidateOption1, rerollPlan.Result.CandidateOption2),
            catalog, 1_700_000_000, 9);
        Check.Equal(rerollPlan.Result.CandidateOption2, LocalItemRules.All(applyPlan.Assets).Single(r => r.Slot == craftedSlot).Raw119[0x74]);

        // 5) C1903 龙焰晶体洗练（经 0x9f4 排除词条，单次扣 1 晶体，不直接覆写武器 Raw119，由 ACK2091 展示并经 C2092(flag=0) 确认应用）
        var beforeAutoAssets = applyPlan.Assets with { Revision = account.Selected!.Revision };
        byte beforeAutoOpt2 = LocalItemRules.All(beforeAutoAssets).Single(r => r.Slot == craftedSlot).Raw119[0x74];
        uint beforeCubeCount = LocalItemRules.All(beforeAutoAssets).Single(r => r.Slot == 125).Count;
        var autoPlan = LocalClient110GrowthRules.Plan(
            account, beforeAutoAssets,
            new LocalClient110BakalWeaponAutoRollCommand(6, 1, 2, craftedSlot, 0, CubeSlot: 125, [120u]),
            catalog, 1_700_000_000, 123);
        Check.Equal(beforeCubeCount - 1u, LocalItemRules.All(autoPlan.Assets).Single(r => r.Slot == 125).Count);
        Check.Equal(beforeAutoOpt2, LocalItemRules.All(autoPlan.Assets).Single(r => r.Slot == craftedSlot).Raw119[0x74]);
        Check.True(autoPlan.Result.CandidateOption2 != 120 && autoPlan.Result.CandidateOption2 != beforeAutoOpt2,
            $"C1903 rolled option {autoPlan.Result.CandidateOption2} must exclude 120 and current {beforeAutoOpt2}");
        var applyAfterAuto = LocalClient110GrowthRules.Plan(
            account, autoPlan.Assets with { Revision = account.Selected!.Revision },
            new LocalClient110BakalWeaponFlameApplyCommand(7, craftedSlot, 101001067u, ApplyNewOption: 0,
                autoPlan.Result.CandidateOption0, autoPlan.Result.CandidateOption1, autoPlan.Result.CandidateOption2),
            catalog, 1_700_000_000, 123);
        Check.Equal(autoPlan.Result.CandidateOption2, LocalItemRules.All(applyAfterAuto.Assets).Single(r => r.Slot == craftedSlot).Raw119[0x74]);
        Check.Equal(7, Client110EquipmentBookPackets.BakalWeaponAutoRollAccepted7(1, 2, autoPlan.Result.CandidateOption2).Length);
        Check.Equal(9, Client110EquipmentBookPackets.BakalWeaponAutoRollRejected9(22, 1, 2).Length);
        return Task.CompletedTask;
    }

    // ======================== Case 7: 真实 110CN Script.pvf 全表端到端实证 ========================

    private static Task RealPvfEquipmentBookVerification()
    {
        string pvfPath = Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? @"C:\Games\110CN\110CN\Script.pvf";
        const string recoveryRoot = @"C:\Games\110CN\analysis-20261123\startup-recovery";
        string? profilePath = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if (profilePath is null && Directory.Exists(recoveryRoot))
            profilePath = Directory.GetFiles(recoveryRoot, "*profile*.json", SearchOption.AllDirectories).FirstOrDefault();
        if (!File.Exists(pvfPath) || !File.Exists(profilePath))
            return Task.CompletedTask;

        string cacheDir = Path.Combine(recoveryRoot, "server-runtime-110", "runtime", "cache");
        using var provider = new PvfResourceProvider(
            pvfPath,
            clientProfilePath: profilePath,
            cacheDirectory: Directory.Exists(cacheDir) ? cacheDir : Path.Combine(Path.GetTempPath(), "serve100-test-cache-110-book"),
            sourceSha256: null,
            stableSource: true,
            budgetPolicy: ResourceBudgetPolicy.Client110);
        var growthCatalog = new Client110GrowthCatalog(provider, new LocalPvfItemTemplates(provider));
        CheckRingSeparation(growthCatalog);

        // 1) 105→110 仙界升神：100051198 (海湾侠踪衬衫) -> 100051204 (神 : 海湾侠踪衬衫)
        var seon = growthCatalog.FindSeonUpgrade(100051198u);
        Check.True(seon is not null);
        Check.Equal(100051204u, seon!.TargetTemplateId);
        Check.Equal(2_808_798UL, seon.RequiredOptionExp);
        Check.Equal(200_000L, seon.GoldCost);

        // 2) 105→110 贴膜升神：100301597 (火龙项链) -> 100301753 (神 : 火龙项链) & 100345736 (深渊左槽) -> 100345891
        var fu1 = growthCatalog.FindFusionUpgrade(100301597u);
        var fu2 = growthCatalog.FindFusionUpgrade(100345736u);
        Check.True(fu1 is not null && fu1.TargetFusionId == 100301753u && fu1.GoldCost == 200_000);
        Check.True(fu2 is not null && fu2.TargetFusionId == 100345891u && fu2.Materials.Length == 3);

        // 3) 融合装备变换组 6/7/8/9/18 全部命中
        foreach (uint grp in new[] { 6u, 7u, 8u, 9u, 18u })
        {
            var ex = growthCatalog.FindFusionExchange(grp);
            Check.True(ex is not null && ex.EquipmentPool.Count >= 15 && ex.Materials.Length >= 2, $"Missing fusion exchange group {grp}");
        }
        // 组 7 应包含全部 125 件 5 材质巴卡尔防具贴膜（含布甲 100200972）
        Check.True(growthCatalog.FindFusionExchange(7u)!.EquipmentPool.Contains(100200972u));

        // 4) 融合配方 Group 5/6/7/8/15/16/18/19 全部命中且保留替代材料 10334795
        var g5 = growthCatalog.FindFusionRecipe(100301597u);
        var g6 = growthCatalog.FindFusionRecipe(100200972u);
        var g7 = growthCatalog.FindFusionRecipe(101001067u);
        var g8 = growthCatalog.FindFusionRecipe(100345736u);
        var g18 = growthCatalog.FindFusionRecipe(100301750u);
        var g19 = growthCatalog.FindFusionRecipe(10344903u);
        Check.True(g5 is { Group: 5 } && g5.Materials[0].ReplaceMaterialIds.Contains(10334795u));
        Check.True(g6 is { Group: 6, IgnoreArmorTexture: true });
        Check.True(g7 is { Group: 7, IsWeaponFusion: true });
        Check.True(g8 is { Group: 8 });
        Check.True(g18 is { Group: 18 });
        Check.True(g19 is { Group: 19, IsMistGearPart: true, SeparateReturnItemId: 10344903u });

        // 5) 巴卡尔武器全套表 (39 把产出, 80 常规词条, 81 龙焰词条)
        var bakal = growthCatalog.GetBakalWeaponRules();
        Check.True(bakal is not null);
        Check.Equal(39, bakal!.OutputWeapons.Length);
        Check.Equal(80, bakal.NormalOptionPool.Length);
        Check.Equal(81, bakal.UpgradeOptionPool.Length);
        Check.True(bakal.OpenCubeIds.Contains(10343706u));
        Check.True(bakal.RerollCubeIds.Contains(10340761u));

        // 6) 材质转换器实证：110CN 下历史 1..100/1..105 转换器（如 490709546/490713551）与 10336747/490034081 均统一提升至 1..110，且传说灵魂替代已加载
        var craft = new LocalEquipmentCraftCatalog(provider);
        craft.Prepare([100051198u, 490709546u, 490713551u, 10336747u, 490034081u]);
        Check.Equal(110, craft.FindPortableDevice(490709546u)!.MaximumTargetLevel);
        Check.Equal(110, craft.FindPortableDevice(490713551u)!.MaximumTargetLevel);
        Check.Equal(110, craft.FindPortableDevice(10336747u)!.MaximumTargetLevel);
        Check.Equal(110, craft.FindPortableDevice(490034081u)!.MaximumTargetLevel);
        Check.True(craft.QuoteTexture(0).Substitutions.Any(s => s.ReplaceMaterialId == 10099775u && s.ReplaceCount == 1));
        return Task.CompletedTask;
    }
}

using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110SewingMachineTests
{
    private static readonly string SampleHash = new('A', 64);
    private const string Client110PvfPath = @"C:\Games\110CN\110CN\Script.pvf";
    private const string Client110ProfilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";

    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN SewingMachine consumes 1 sewing + 2 threads, grants S/A box to bag and B/D avatar to avatar bag", SyntheticSewingMachineFlow);
        yield return ("110CN SewingMachine real Script.pvf catalog parses 490712829 S/A/B/D groups and key 490712830 x2", RealPvfSewingMachineCatalog);
    }

    private sealed class StubSewingCatalog(
        LocalSewingMachineDefinition def,
        LocalItemTemplate boxReward,
        LocalAvatarBoxProduct avatarReward) : ILocalSewingMachineCatalog
    {
        public LocalSewingMachineDefinition? FindSewingMachine(uint templateId)
            => templateId == def.Source.TemplateId ? def : null;
        public LocalItemTemplate? ResolveStackableReward(uint itemId)
            => itemId == boxReward.TemplateId ? boxReward : null;
        public LocalAvatarBoxProduct? ResolveAvatarReward(uint itemId)
            => itemId == avatarReward.Template.TemplateId ? avatarReward : null;
    }

    private static LocalAccountSnapshot CreateAccount()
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
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261211, 10000, 8000);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(12, 10, 0)],
            Progression: progression,
            Quests: new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true);
        var character = new LocalCharacter(
            Id: 91, StorageSlot: 0, Name: "SewingHero", Job: 0, Level: 110,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: 38, Area: 1, X: 200, Y: 200, Direction: 0, State: 0,
            StoredResourceHash: SampleHash)
        { Gameplay = profile };
        return new LocalAccountSnapshot("cloud:91", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [character], character)
        {
            AssetRevision = 1,
            Cera = 100000
        };
    }

    private static LocalAssetsSnapshot MakeAssets(LocalAccountSnapshot account, ImmutableArray<LocalItemAsset> items)
        => new(account.OwnerGuid, account.Epoch, account.Selected!.Id, 1, [])
        {
            Items = items,
            Cera = 100000,
            BagExpansion = 24,
            PersonalCargoCapacity = 152,
            AccountRevision = 1
        };

    private static Task SyntheticSewingMachineFlow()
    {
        var now = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
        var account = CreateAccount();

        var sewingTpl = new LocalItemTemplate(LocalSewingMachineConstants.SewingMachineTemplateId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, SampleHash);
        var threadTpl = new LocalItemTemplate(LocalSewingMachineConstants.ThreadTemplateId, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, SampleHash);
        var sBoxTpl = new LocalItemTemplate(490712860u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, SampleHash);
        var avatarTpl = new LocalSpecialTemplate(401550102u, LocalSpecialItemKind.Avatar, 0, 35, 1, ushort.MaxValue, SampleHash);
        var avatarProd = new LocalAvatarBoxProduct(avatarTpl, ImmutableDictionary<byte, ushort>.Empty.Add(1, ushort.MaxValue));

        var sGroup = new LocalSewingMachineGroup("s group", 1500, false, [new(sBoxTpl.TemplateId, 100, 1, true)], 100);
        var dGroup = new LocalSewingMachineGroup("d group", 64500, true, [new(avatarTpl.TemplateId, 10, 1, false)], 10);
        var def = new LocalSewingMachineDefinition(sewingTpl, threadTpl, 2, [sGroup, dGroup], 66000);
        var catalog = new StubSewingCatalog(def, sBoxTpl, avatarProd);

        var empty = MakeAssets(account, []);
        var before = LocalAssetMutations.PlanChange(
            account,
            empty,
            [],
            [LocalGiftBoxRules.Grant(sewingTpl, 2, now), LocalGiftBoxRules.Grant(threadTpl, 5, now)],
            new());
        before = before with
        {
            Items = before.Items.Select(x => x.InstanceId == Guid.Empty ? x with { InstanceId = Guid.NewGuid() } : x).ToImmutableArray()
        };
        ushort sewingSlot = LocalItemRules.All(before).Single(x => x.Template.TemplateId == sewingTpl.TemplateId).Slot;
        ushort threadSlot = LocalItemRules.All(before).Single(x => x.Template.TemplateId == threadTpl.TemplateId).Slot;

        // 1) Roll S group (pick=0 < 1500) -> 消耗 1 缝纫机 + 2 线团, S 组礼盒入普通背包
        var cmd = new LocalSewingMachineOpenCommand(1, sewingSlot, sewingTpl.TemplateId, threadSlot, threadTpl.TemplateId);
        var planS = LocalSewingMachineRules.Plan(account, before, cmd, catalog, now, random: _ => 0);
        if (planS.StackableReward is null || planS.StackableReward.Template.TemplateId != sBoxTpl.TemplateId || planS.AvatarReward is not null)
            throw new InvalidOperationException("Expected S-group stackable box reward");
        if (LocalItemRules.All(planS.Assets).Single(x => x.Slot == sewingSlot).Count != 1
            || LocalItemRules.All(planS.Assets).Single(x => x.Slot == threadSlot).Count != 3)
            throw new InvalidOperationException("Expected 1 sewing machine and 2 threads debited");

        // 2) Roll D group (pick=2000 >= 1500) -> 消耗 1 缝纫机 + 2 线团, D 组单件装扮入装扮栏 List=1
        var afterSAccount = account with { Selected = planS.Character, Characters = [planS.Character] };
        var afterSAssets = planS.Assets with
        {
            Items = planS.Assets.Items.Select(x => x.InstanceId == Guid.Empty ? x with { InstanceId = Guid.NewGuid() } : x).ToImmutableArray()
        };
        var planD = LocalSewingMachineRules.Plan(afterSAccount, afterSAssets, cmd, catalog, now, random: max => max > 2000 ? 2000UL : 0UL);
        if (planD.AvatarReward is null || planD.AvatarReward.Template.TemplateId != avatarTpl.TemplateId || planD.AvatarReward.Location != 1)
            throw new InvalidOperationException("Expected D-group avatar reward in avatar bag (location=1)");
        if (LocalItemRules.All(planD.Assets).Any(x => x.Slot == sewingSlot))
            throw new InvalidOperationException("Last sewing machine should be fully consumed");
        if (LocalItemRules.All(planD.Assets).Single(x => x.Slot == threadSlot).Count != 1)
            throw new InvalidOperationException("Remaining threads should be 1 after 2 pulls");

        // 3) 线团不足 2 个时必须拒绝
        var afterDAccount = afterSAccount with { Selected = planD.Character, Characters = [planD.Character] };
        var lowThreads = LocalAssetMutations.PlanChange(
            afterDAccount,
            planD.Assets,
            [],
            [LocalGiftBoxRules.Grant(sewingTpl, 1, now)],
            new());
        lowThreads = lowThreads with
        {
            Items = lowThreads.Items.Select(x => x.InstanceId == Guid.Empty ? x with { InstanceId = Guid.NewGuid() } : x).ToImmutableArray()
        };
        ushort lowSewingSlot = LocalItemRules.All(lowThreads).Single(x => x.Template.TemplateId == sewingTpl.TemplateId).Slot;
        var lowCmd = new LocalSewingMachineOpenCommand(2, lowSewingSlot, sewingTpl.TemplateId, threadSlot, threadTpl.TemplateId);
        bool rejectedLow = false;
        try { _ = LocalSewingMachineRules.Plan(afterDAccount, lowThreads, lowCmd, catalog, now, random: _ => 0); }
        catch (InvalidDataException) { rejectedLow = true; }
        if (!rejectedLow)
            throw new InvalidOperationException("Sewing machine must reject when thread count < 2");

        // 4) 验证 ACK208 188B 装扮行编码长度 (9 + 188 = 197B)
        var row188 = Client110MallGiftPackets.SpecialItemRow188(LocalSpecialAssetsModule.ItemView(planD.AvatarReward));
        var ack208 = Client110MallGiftPackets.FateBoxAccepted188(sewingSlot, threadSlot, [row188]);
        if (ack208.Length != 9 + 188 || ack208[0] != 1 || BinaryPrimitives.ReadUInt16LittleEndian(ack208.AsSpan(7, 2)) != 1)
            throw new InvalidOperationException($"Unexpected ACK208 length/header: {ack208.Length}");

        return Task.CompletedTask;
    }

    private static Task RealPvfSewingMachineCatalog()
    {
        if (!File.Exists(Client110PvfPath) || !File.Exists(Client110ProfilePath))
            return Task.CompletedTask;

        using var provider = new PvfResourceProvider(Client110PvfPath, clientProfilePath: Client110ProfilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
        var catalog = new Client110SewingMachineCatalog(provider);
        var def = catalog.FindSewingMachine(LocalSewingMachineConstants.SewingMachineTemplateId)
            ?? throw new InvalidOperationException("Failed to load 490712829 from Script.pvf");

        if (def.Key.TemplateId != LocalSewingMachineConstants.ThreadTemplateId || def.KeyCount != 2)
            throw new InvalidOperationException($"Expected thread 490712830 x2, got {def.Key.TemplateId} x{def.KeyCount}");
        if (def.Groups.Length != 4 || def.TotalRate != 100000)
            throw new InvalidOperationException($"Expected 4 groups totaling 100000, got {def.Groups.Length} / {def.TotalRate}");

        var sSample = catalog.ResolveStackableReward(def.Groups[0].Entries[0].ItemId);
        if (sSample is null)
            throw new InvalidOperationException("Failed to resolve sample S-group box reward from Script.pvf");

        var dGroup = def.Groups.Single(g => g.Name == "d group");
        var dSample = catalog.ResolveAvatarReward(dGroup.Entries[0].ItemId);
        if (dSample is null || dSample.Template.Kind != LocalSpecialItemKind.Avatar)
            throw new InvalidOperationException("Failed to resolve sample D-group avatar reward from Script.pvf");

        return Task.CompletedTask;
    }
}

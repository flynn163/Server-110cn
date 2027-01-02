using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Native 110CN Host business adapter for Wave5-M6:
/// CERA mall &amp; festival multi-buy bonuses (C63/C64/N53/N68/N413/N843/N851/N1026/N1037),
/// 6-table shop purchase limits (C707/ACK707), selection/random/fate gift boxes (C160/C510),
/// 188B lottery &amp; random boxes (C27/C1122/C208), account/personal cargo &amp; utility commerce
/// (C305..C308/C217/C393/C400/C422/C527/C972/C507), 188B special containers (N13 list=1/7/45/46 + N105 + 10B N103),
/// and 110CN Battle Pass (C1767 action=0/1/2, C1768, C1772, N1850, N1851 419B, N1852 25B).
/// </summary>
public static partial class Client110MallGiftModule
{
    private sealed record EntryStamp(Guid Owner, long Epoch, ushort CharacterId, long SelectionGeneration);

    private sealed record CrystalStamp(Guid Owner, long Epoch, ushort CharacterId, bool Active, bool InTown);

    private sealed class EntryProjectionState
    {
        public EntryStamp? Last;
        public HashSet<uint> SentAccountCodes { get; } = [];
        public HashSet<uint> SentBattlePassCodes { get; } = [];
    }

    private sealed class PremiumSyncState
    {
        public Guid ServiceOwner;
        public long ServiceEpoch;
        public ushort ServiceCharacter;
        public byte[]? LastServiceBody;
        public CrystalStamp? LastCrystal;
        public CrystalStamp? LastBlackDiamond;
        public Guid SkillOwner;
        public long SkillEpoch;
        public ushort SkillCharacter;
        public long LastSkillMasterExpiresAt;
        public bool HasSkillBaseline;
    }

    private static readonly ConditionalWeakTable<GameSession, PremiumSyncState> PremiumStates = new();

    internal static void RecordCharacterServicesSnapshot(
        GameSession session,
        LocalAccountSnapshot account,
        ushort characterId,
        byte[] body)
    {
        var sync = PremiumStates.GetOrCreateValue(session);
        sync.ServiceOwner = account.OwnerGuid;
        sync.ServiceEpoch = account.Epoch;
        sync.ServiceCharacter = characterId;
        sync.LastServiceBody = body;
    }

    internal static void RecordCrystalProjected(
        GameSession session,
        LocalAccountSnapshot account,
        ushort characterId,
        bool active,
        bool inTown)
    {
        var sync = PremiumStates.GetOrCreateValue(session);
        sync.LastCrystal = new CrystalStamp(account.OwnerGuid, account.Epoch, characterId, active, inTown);
    }

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> entryRoutes,
        ILocalCommerceCatalog? commerce = null,
        Func<LocalBattlePassDefinition?>? battlePass = null,
        ILocalFateCatalog? fate = null,
        ILocalFateRewardBoxCatalog? fateRewards = null,
        Func<DateTimeOffset>? clock = null,
        ILocalQuestCatalog? quests = null,
        bool unlockSpecialChannelQuests = false)
    {
        ArgumentNullException.ThrowIfNull(entryRoutes);
        Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.UtcNow);
        var entryStates = new ConditionalWeakTable<GameSession, EntryProjectionState>();
        return EnumerateRoutes(entryRoutes, commerce, battlePass, fate, fateRewards, now, entryStates, quests, unlockSpecialChannelQuests);
    }

    internal static RouteContext PrepareCommerceContext(RouteContext context, ILocalCommerceCatalog? commerce)
        => ApplyCommerceContext(context, commerce);

    internal static IFrameHandler WrapCeraQuery(IFrameHandler? inner) => new CeraQueryHandler(inner);

    internal static IFrameHandler WrapItemAction(
        IFrameHandler? fallback,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock)
        => new ItemAction110Handler(fallback, battlePass, clock);

    private static Dictionary<ushort, IFrameHandler> BuildCommandHandlers(
        ILocalCommerceCatalog? commerce,
        Func<LocalBattlePassDefinition?>? battlePass,
        ILocalFateCatalog? fate,
        ILocalFateRewardBoxCatalog? fateRewards,
        Func<DateTimeOffset> clock,
        ConditionalWeakTable<GameSession, EntryProjectionState> entryStates,
        ILocalQuestCatalog? quests,
        bool unlockSpecialChannelQuests,
        LocalContentPhase contentPhase = LocalContentPhase.Cap110Full)
        => new()
        {
            [Client110MallGiftPackets.CashBuyOpcode] = new CashBuyHandler(commerce, battlePass, clock, entryStates, quests, unlockSpecialChannelQuests, contentPhase),
            [Client110MallGiftPackets.ShopPurchaseCountOpcode] = new ShopPurchaseCountHandler(commerce),
            [Client110MallGiftPackets.GiftBoxUseOpcode] = new GiftBoxHandler(fate, fateRewards, clock),
            [Client110MallGiftPackets.CashPackageOpenOpcode] = new CashPackageHandler(clock),
            [Client110MallGiftPackets.LotteryOpcode] = new LotteryHandler(),
            [Client110MallGiftPackets.RandomBoxExpandOpcode] = new RandomBoxExpandHandler(),
            [Client110MallGiftPackets.RandomBoxSingleOpcode] = new RandomBoxSingleHandler(),
            [Client110MallGiftPackets.AccountCargoOpenOpcode] = new AccountCargoUpgradeHandler(Client110MallGiftPackets.AccountCargoOpenOpcode),
            [Client110MallGiftPackets.AccountCargoUpgradeOpcode] = new AccountCargoUpgradeHandler(Client110MallGiftPackets.AccountCargoUpgradeOpcode),
            [Client110MallGiftPackets.AccountCargoDepositOpcode] = new AccountCargoGoldHandler(Client110MallGiftPackets.AccountCargoDepositOpcode),
            [Client110MallGiftPackets.AccountCargoWithdrawOpcode] = new AccountCargoGoldHandler(Client110MallGiftPackets.AccountCargoWithdrawOpcode),
            [217] = new PacketErrorReportHandler(),
            [393] = new MagicSealHandler(),
            [429] = new MagicSealChangeHandler(),
            [Client110MallGiftPackets.ContainerCargoCouponOpcode] = new ContainerCouponHandler(cargo: true),
            [Client110MallGiftPackets.ContainerBagCouponOpcode] = new ContainerCouponHandler(cargo: false),
            [Client110MallGiftPackets.CrystalContractOpcode] = new CrystalContractHandler(),
            [Client110MallGiftPackets.GoldExpansionOpcode] = new GoldExpansionHandler(),
            [Client110MallGiftPackets.BattlePassMissionOpcode] = new BattlePassHandler(Client110MallGiftPackets.BattlePassMissionOpcode, battlePass, clock),
            [Client110MallGiftPackets.BattlePassRewardOpcode] = LocalSessionProjectionGate.Serialize(
                new BattlePassHandler(Client110MallGiftPackets.BattlePassRewardOpcode, battlePass, clock)),
            [Client110MallGiftPackets.BattlePassSocialOpcode] = new BattlePassHandler(Client110MallGiftPackets.BattlePassSocialOpcode, battlePass, clock)
        };

    internal static (
        Dictionary<ushort, IFrameHandler> Commands,
        Func<WirePacket, RouteContext, RouteResult, CancellationToken, ValueTask> EntryProjector)
        CreateBridgeParts(
            ILocalCommerceCatalog? commerce,
            Func<LocalBattlePassDefinition?>? battlePass,
            ILocalFateCatalog? fate,
            ILocalFateRewardBoxCatalog? fateRewards,
            Func<DateTimeOffset> clock,
            ILocalQuestCatalog? quests = null,
            bool unlockSpecialChannelQuests = false,
            LocalContentPhase contentPhase = LocalContentPhase.Cap110Full)
    {
        var entryStates = new ConditionalWeakTable<GameSession, EntryProjectionState>();
        var commands = BuildCommandHandlers(commerce, battlePass, fate, fateRewards, clock, entryStates, quests, unlockSpecialChannelQuests, contentPhase);
        return (commands, (packet, context, result, token)
            => ProjectEntryAsync(packet, context, result, commerce, battlePass, clock, entryStates, token));
    }

    private static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> EnumerateRoutes(
        IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> entryRoutes,
        ILocalCommerceCatalog? commerce,
        Func<LocalBattlePassDefinition?>? battlePass,
        ILocalFateCatalog? fate,
        ILocalFateRewardBoxCatalog? fateRewards,
        Func<DateTimeOffset> clock,
        ConditionalWeakTable<GameSession, EntryProjectionState> entryStates,
        ILocalQuestCatalog? quests,
        bool unlockSpecialChannelQuests)
    {
        var overrides = BuildCommandHandlers(commerce, battlePass, fate, fateRewards, clock, entryStates, quests, unlockSpecialChannelQuests);

        bool sawC63 = false;
        bool sawC507 = false;

        foreach (var route in entryRoutes)
        {
            if (route.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1 })
            {
                if (route.Key.Opcode is 120 or 143)
                {
                    yield return new(route.Key, new EntryProjectionHandler(route.Value, commerce, battlePass, clock, entryStates));
                    continue;
                }
                if (route.Key.Opcode == Client110MallGiftPackets.CeraQueryOpcode)
                {
                    sawC63 = true;
                    yield return new(route.Key, new CeraQueryHandler(route.Value));
                    continue;
                }
                if (route.Key.Opcode == Client110MallGiftPackets.ItemActionOpcode)
                {
                    sawC507 = true;
                    yield return new(route.Key, new ItemAction110Handler(route.Value, battlePass, clock));
                    continue;
                }
                if (overrides.Remove(route.Key.Opcode, out var replacement))
                {
                    yield return new(route.Key, replacement);
                    continue;
                }
            }

            yield return route;
        }

        if (!sawC63)
            yield return GameRoute(Client110MallGiftPackets.CeraQueryOpcode, new CeraQueryHandler(null));
        if (!sawC507)
            yield return GameRoute(Client110MallGiftPackets.ItemActionOpcode, new ItemAction110Handler(null, battlePass, clock));

        foreach (var remaining in overrides)
            yield return GameRoute(remaining.Key, remaining.Value);
    }

    /// <summary>
    /// Unified 110CN 188B full-container projection: emits N13 list=0/2/0x31/12 + N14 list=3 (when includeOrdinary)
    /// and 188B special containers N13 list=1 (avatars), list=7 (pets/artifacts/supplies), N105 (creatures),
    /// 10B N103 (pet satiety), list=45 (public common inventory), and list=46 (talismans/runes + N14 list=3 worn).
    /// </summary>
    public static async ValueTask ProjectAllSpecialAssetsAsync(
        RouteContext context,
        ushort seq,
        LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,
        CancellationToken token,
        bool includeOrdinary = true)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(assets);

        if (includeOrdinary)
        {
            await SendOrdinaryBagAsync(context, seq, assets, token);
            if (assets.PersonalCargoCapacity > 0)
            {
                await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, seq,
                    CargoPacket110(assets, 2), token);
                await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, seq,
                    CargoPacket110(assets, 0x31), token);
            }
            if (assets.AccountCargoCapacity > 0)
            {
                await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, seq,
                    CargoPacket110(assets, 12), token);
            }
            var worn = BuildBagViews(assets, 3);
            if (worn.Length > 0)
            {
                await SendNoticeAsync(context, 14, seq, Client110AssetsPackets.OrdinaryWornDelta(worn), token);
            }
        }

        if (account.Selected is { } character)
        {
            var special = character.Gameplay.SpecialAssets;

            // list=1: 188B avatars + sockets/colors/option tail + N14 list=3 worn avatars
            var avatars = special.Items
                .Where(row => row.Location == 1 && row.Avatar is not null)
                .Select(LocalSpecialAssetsModule.ItemView)
                .ToArray();
            var wornAvatars = special.Items
                .Where(row => row.Location == 3 && row.Avatar is not null)
                .Select(LocalSpecialAssetsModule.ItemView)
                .ToArray();
            await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, seq,
                Client110MallGiftPackets.AvatarBag188(avatars, special.AvatarExpansion), token);
            if (wornAvatars.Length > 0)
            {
                await SendNoticeAsync(context, 14, seq,
                    Client110MallGiftPackets.AvatarWorn188(wornAvatars), token);
            }

            // list=7: 188B pets/artifacts/supplies + N105 + 10B N103 satiety + N14 list=3 worn pet/artifacts
            var petBagItems = special.Items
                .Where(row => row.Location == 7)
                .Select(LocalSpecialAssetsModule.ItemView)
                .ToArray();
            var petSupplies = assets.Items
                .Where(row => row.Location == 7 && row.Template.PetConsumable)
                .Select(LocalAssetsModule.ItemView)
                .ToArray();
            var allPets = special.Items.Where(row => row.Pet is not null).ToArray();
            var wornArtifacts = special.Items
                .Where(row => row.Location == 3 && row.Artifact is not null)
                .Select(LocalSpecialAssetsModule.ItemView)
                .ToArray();
            var wornPet = special.Items.SingleOrDefault(row => row.Location == 3 && row.Slot == 26 && row.Pet is not null);
            var wornPetSkin = special.Items.SingleOrDefault(row => row.Location == 3 && row.Slot == 33 && row.Pet is not null);

            await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, seq,
                Client110MallGiftPackets.PetBag188(petBagItems, petSupplies), token);

            if (wornArtifacts.Length > 0)
            {
                await SendNoticeAsync(context, 14, seq,
                    Client110MallGiftPackets.ArtifactWorn188(wornArtifacts), token);
            }
            if (wornPet is not null || wornPetSkin is not null)
            {
                await SendNoticeAsync(context, 14, seq,
                    Client110MallGiftPackets.PetWorn188(
                        wornPet is null ? null : LocalSpecialAssetsModule.ItemView(wornPet),
                        wornPetSkin is null ? null : LocalSpecialAssetsModule.ItemView(wornPetSkin),
                        character.Gameplay.PetSkinUnlocked), token);
            }

            if (allPets.Length > 0)
            {
                var creatures = allPets
                    .Select(row => LocalSpecialAssetsModule.CreatureView(row, special.TownDisplay, context.PetNames))
                    .ToArray();
                await SendNoticeAsync(context, Client110MallGiftPackets.CreaturesNoticeOpcode, seq,
                    LocalSpecialAssetsPackets.Creatures(creatures), token);

                if (character.Id != 0)
                {
                    foreach (var petRow in allPets.OrderBy(r => r.Pet!.NativeSerial))
                    {
                        var pet = petRow.Pet!;
                        if (pet.NativeSerial != 0 && pet.Satiety <= 100)
                        {
                            await SendNoticeAsync(context, Client110MallGiftPackets.PetSatietyNoticeOpcode, seq,
                                Client110MallGiftPackets.PetSatiety10(pet.NativeSerial, pet.Satiety, character.Id), token);
                        }
                    }
                }
            }

            // list=46: 188B talismans & runes + N14 list=3 worn talismans
            var runeBag = special.Items
                .Where(row => row.Location == 46
                    && row.Template.Kind is LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone)
                .Select(LocalSpecialAssetsModule.ItemView)
                .ToArray();
            await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, seq,
                Client110MallGiftPackets.RuneBag188(runeBag), token);
            var runeWorn = special.Items
                .Where(row => row.Location == 3 && row.Template.Kind == LocalSpecialItemKind.RuneTotem)
                .Select(LocalSpecialAssetsModule.ItemView)
                .ToArray();
            await SendNoticeAsync(context, 14, seq,
                Client110MallGiftPackets.RuneWorn188(runeWorn), token);
        }

        // list=45: 188B public common inventory
        var commonItems = BuildBagViews(assets, LocalItemRules.CommonInventoryLocation);
        await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, seq,
            Client110MallGiftPackets.PublicCargo188(commonItems), token);
    }

    public static async ValueTask ProjectBattlePass110Async(
        RouteContext context,
        ushort seq,
        LocalAccountSnapshot account,
        LocalBattlePassDefinition definition,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(definition);

        var pass = LocalBattlePassRules.Bind(account.Premium.BattlePass, definition);
        await SendNoticeAsync(context, Client110MallGiftPackets.BattlePassInfoNoticeOpcode, seq,
            LocalBattlePassPackets.Info(pass.Advanced, pass.Level, pass.Experience), token);

        var missionState = pass.MissionState;
        var daily = BuildMissionWireRows(missionState.Daily, definition);
        var weekly = definition.UsesRepeatMissions
            ? BuildRepeatMissionWireRows(missionState.Weekly, definition)
            : BuildMissionWireRows(missionState.Weekly, definition);
        var season = BuildMissionWireRows(missionState.Season, definition);
        ushort weekIndex = checked((ushort)LocalBattlePassMissionRules.CurrentWeekIndex(missionState, definition));
        bool weeklyBlocked = definition.UsesRepeatMissions
            ? missionState.WeeklyGainedExp >= LocalBattlePassMissionRules.WeeklyExpCap(missionState, definition)
            : missionState.WeeklyClaims >= definition.WeeklyMissionRewardLimit;

        await SendNoticeAsync(context, Client110MallGiftPackets.BattlePassMissionsNoticeOpcode, seq,
            Client110MallGiftPackets.BattlePassMissions419(
                daily,
                weekly,
                season,
                weeklyBlocked,
                stageValue: missionState.WeeklyGainedExp,
                seasonParam: weekIndex), token);

        await SendNoticeAsync(context, Client110MallGiftPackets.BattlePassRewardsNoticeOpcode, seq,
            Client110MallGiftPackets.BattlePassRewards25(pass.Claims), token);
    }

    internal static IFrameHandler WrapBattlePassGameplay(
        IFrameHandler inner,
        Func<LocalBattlePassDefinition?> battlePass,
        Func<DateTimeOffset> clock)
        => new BattlePassGameplaySyncHandler(inner, battlePass, clock);

    private static async ValueTask ProjectEntryAsync(
        WirePacket packet,
        RouteContext effectiveContext,
        RouteResult result,
        ILocalCommerceCatalog? commerce,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock,
        ConditionalWeakTable<GameSession, EntryProjectionState> entryStates,
        CancellationToken token)
    {
        if (!effectiveContext.Client110Bridge
            || result.Outcome is "LocalEntryAlreadyTownReady" or "LocalEntryTownSyncIgnored")
        {
            return;
        }

        var account = effectiveContext.Session.Snapshot.Get<LocalAccountSnapshot>();
        var channelState = effectiveContext.Session.Snapshot.Get<LocalChannelState>();
        bool inTown = account is
        {
            Phase: LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady,
            Selected: { Gameplay.Initialized: true }
        };
        bool inSpecialLobby = LocalSpecialChannelRules.CanProjectAssets(account, channelState);
        if ((!inTown && !inSpecialLobby)
            || account?.Selected is not { Gameplay.Initialized: true } character
            || !LocalEntryRules.Owns(account, effectiveContext.Session.Id))
        {
            return;
        }

        var run = effectiveContext.Session.Snapshot.Get<LocalDungeonState>();
        if (run is not null && run.Owner == account.OwnerGuid && run.Epoch == account.Epoch
            && run.CharacterId == character.Id && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
        {
            var dungeonSync = PremiumStates.GetOrCreateValue(effectiveContext.Session);
            if (dungeonSync.LastCrystal is { } prevCrystal
                && prevCrystal.Owner == account.OwnerGuid
                && prevCrystal.Epoch == account.Epoch
                && prevCrystal.CharacterId == character.Id)
            {
                dungeonSync.LastCrystal = prevCrystal with { InTown = false };
            }
            return;
        }

        var state = entryStates.GetOrCreateValue(effectiveContext.Session);
        long selectionGeneration = channelState?.SelectionGeneration ?? 0;
        var stamp = new EntryStamp(account.OwnerGuid, account.Epoch, character.Id, selectionGeneration);
        bool freshCharacterEntry = result.Outcome is "LocalEntryTownLoading" or "LocalEntryTownEntered"
            or "LocalEntrySpecialLobbyLoading" or "LocalEntryOculusLoading" or "LocalEntryOculusEntered"
            or "LocalEntryRaidLoading" or "LocalEntryRaidEntered";
        if (!freshCharacterEntry && state.Last == stamp)
        {
            var existingAssets = effectiveContext.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var existingPremium = existingAssets?.Premium ?? account.Premium;
            var existingNow = clock();
            var sync = PremiumStates.GetOrCreateValue(effectiveContext.Session);
            bool crystalActive = LocalPremiumRules.Remaining(existingPremium, LocalPremiumRules.Crystal, existingNow) > 0;
            bool needCrystalRestore = sync.LastCrystal is null
                || sync.LastCrystal.Owner != account.OwnerGuid
                || sync.LastCrystal.Epoch != account.Epoch
                || sync.LastCrystal.CharacterId != character.Id
                || !sync.LastCrystal.InTown
                || (!sync.LastCrystal.Active && crystalActive);
            if (crystalActive && needCrystalRestore)
            {
                await SendNoticeAsync(effectiveContext, Client110MallGiftPackets.CrystalContractNoticeOpcode, packet.Sequence,
                    LocalCrystalContractPackets.Selection(character.Gameplay.CrystalContractSelection), token);
                sync.LastCrystal = new CrystalStamp(account.OwnerGuid, account.Epoch, character.Id, Active: true, InTown: true);
            }
            else if (sync.LastCrystal is { } prev && prev.Owner == account.OwnerGuid
                && prev.Epoch == account.Epoch && prev.CharacterId == character.Id)
            {
                sync.LastCrystal = prev with { Active = crystalActive, InTown = true };
            }
            await ProjectCharacterServicesAsync(effectiveContext, packet.Sequence, existingPremium.Services, existingNow, token);
            return;
        }
        if (freshCharacterEntry || state.Last is null || state.Last.Owner != account.OwnerGuid
            || state.Last.Epoch != account.Epoch || state.Last.SelectionGeneration != selectionGeneration)
        {
            state.SentAccountCodes.Clear();
            state.SentBattlePassCodes.Clear();
            var resetSync = PremiumStates.GetOrCreateValue(effectiveContext.Session);
            resetSync.LastServiceBody = null;
            resetSync.LastCrystal = null;
        }

        var assets = effectiveContext.Session.Snapshot.Get<LocalAssetsSnapshot>();
        if (assets is null || !assets.BelongsTo(account))
        {
            var read = await effectiveContext.Session.SubmitAsync(new LocalAssetsReadCommand(), token);
            if (read.Outcome is LocalAssetsOutcome { Result: LocalAssetsStatus.Projected, Assets: { } loaded })
                assets = loaded;
        }

        var now = clock();
        long cera = assets?.Cera ?? account.Cera;
        var mileage = assets?.Mileage ?? account.Mileage;
        var premium = assets?.Premium ?? account.Premium;

        // 1. CERA wallet (N53, 13B) + Mileage snapshot (N413, 13B)
        await SendNoticeAsync(effectiveContext, Client110MallGiftPackets.CeraWalletNoticeOpcode, packet.Sequence,
            LocalEntryPackets.AccountWallet(cera), token);
        await SendNoticeAsync(effectiveContext, Client110MallGiftPackets.MileageNoticeOpcode, packet.Sequence,
            LocalMileagePackets.Snapshot(mileage.Balance, mileage.ByCashshop, mileage.Today), token);

        // 2. Account purchased codes (N68), cash limits (N851), festival buy count (N1026/N1037)
        if (assets is not null)
        {
            await SendAccountPurchasedCodesAsync(effectiveContext, packet.Sequence, commerce, assets, state, token);

            if (assets.CashPurchases.Keys.Any(id => !LocalNpcPurchaseRules.IsCounter(id)
                    && !LocalFestivalPurchaseBonusRules.IsCounter(id)
                    && !LocalMileagePurchaseRules.IsCounter(id))
                || effectiveContext.CashPurchaseLimits?.Count > 0
                || effectiveContext.CharacterCashPurchaseLimits?.Count > 0
                || effectiveContext.CashPurchasePolicies?.Count > 0)
            {
                await SendNoticeAsync(effectiveContext, Client110MallGiftPackets.CashPurchaseLimitNoticeOpcode, packet.Sequence,
                    LocalCommerceModule.CashLimitsPacket(assets, effectiveContext.CashPurchaseLimits, now,
                        character, effectiveContext.CharacterCashPurchaseLimits,
                        effectiveContext.CashPurchasePolicies, effectiveContext.CharacterCashPurchasePolicies), token);
            }

            await SendFestivalBuyCountsAsync(effectiveContext, packet.Sequence, assets, token);
        }

        // 3. Contracts & privileges: N66 (22/27/84/97 + char slots), N1755, 77B ACK897 (devil services), N889 (crystal), N938 (gold expansion)
        await ProjectPremiumContractsAsync(effectiveContext, packet.Sequence, premium, now,
            includeZeroCharSlots: false, token, previousSkillMasterExpiresAt: null, isEntry: true);
        await SendNoticeAsync(effectiveContext, Client110MallGiftPackets.CrystalContractNoticeOpcode, packet.Sequence,
            LocalCrystalContractPackets.Selection(character.Gameplay.CrystalContractSelection), token);
        RecordCrystalProjected(effectiveContext.Session, account, character.Id,
            active: LocalPremiumRules.Remaining(premium, LocalPremiumRules.Crystal, now) > 0, inTown: true);
        await SendNoticeAsync(effectiveContext, Client110MallGiftPackets.GoldExpansionNoticeOpcode, packet.Sequence,
            LocalGoldExpansionPackets.State(character.Gameplay.GoldExpansion), token);

        // 4. Special containers 188B (N13 list=1/7/45/46 + N105 + 10B N103) + N1929 unique avatar gauge
        if (assets is not null)
        {
            await ProjectAllSpecialAssetsAsync(effectiveContext, packet.Sequence, account, assets, token, includeOrdinary: false);
            await SendNoticeAsync(effectiveContext, 1929, packet.Sequence,
                LocalUniqueAvatarPackets.Gauge(assets.UniqueAvatarGauge), token);
        }

        // 5. 110CN Battle Pass projection (进城自动刷新周期并统计今日登录 + N1850 21B + N1851 419B + N1852 25B + N68 buy codes)
        if (battlePass?.Invoke() is { } passDefinition)
        {
            await EnsureBattlePassMissionsRefreshedAsync(effectiveContext, passDefinition, now, countLogin: true, token);
            var refreshedAccount = effectiveContext.Session.Snapshot.Get<LocalAccountSnapshot>() ?? account;
            await SendBattlePassCodesAsync(effectiveContext, packet.Sequence, refreshedAccount.Premium.BattlePass, passDefinition, state, token);
            await ProjectBattlePass110Async(effectiveContext, packet.Sequence, refreshedAccount, passDefinition, token);
        }

        await Client110ItemUsage.SendAsync(effectiveContext, packet.Sequence, account, now, true, token);

        // Redline: never emit legacy 100-cap N2090 (reassigned to DUNGEON_AND_LIFE_CROPS in 110CN).
        state.Last = stamp;
    }

    private sealed class EntryProjectionHandler(
        IFrameHandler inner,
        ILocalCommerceCatalog? commerce,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock,
        ConditionalWeakTable<GameSession, EntryProjectionState> entryStates) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var effectiveContext = ApplyCommerceContext(context, commerce);
            var result = await inner.HandleAsync(packet, effectiveContext, token);
            await ProjectEntryAsync(packet, effectiveContext, result, commerce, battlePass, clock, entryStates, token);
            return result;
        }
    }

}

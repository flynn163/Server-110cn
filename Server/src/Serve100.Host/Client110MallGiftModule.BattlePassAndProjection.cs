using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110MallGiftModule
{
    private sealed class BattlePassHandler(
        ushort opcode,
        Func<LocalBattlePassDefinition?>? battlePass,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            if (opcode == Client110MallGiftPackets.BattlePassSocialOpcode)
                return await HandleSocialAsync(packet, context, token);

            if (opcode == Client110MallGiftPackets.BattlePassMissionOpcode)
                return await HandleMissionAsync(packet, context, token);

            return await HandleRewardClaimAsync(packet, context, token);
        }

        private async ValueTask<RouteResult> HandleMissionAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalBattlePassOutcome? outcome = null;
            string? reason = null;
            Client110BattlePassMissionRequest? parsed = null;
            try
            {
                parsed = Client110MallGiftPackets.ReadBattlePassMission110(packet.Body);
                if (battlePass?.Invoke() is { } currentDef)
                    await EnsureBattlePassMissionsRefreshedAsync(context, currentDef, clock(), countLogin: false, token);

                SessionCommand command = parsed.Action switch
                {
                    0 => new LocalBattlePassShopVisitCommand(),
                    1 => new LocalBattlePassMissionClaimCommand(MapMissionGroup110(parsed.Argument), parsed.MissionId),
                    2 => new LocalBattlePassMissionClaimAllCommand(),
                    _ => throw new ProtocolException("Unsupported 110CN Battle Pass mission action")
                };
                var effect = await context.Session.SubmitAsync(command, token);
                outcome = effect.Outcome as LocalBattlePassOutcome
                    ?? throw new ProtocolException("Battle Pass mission owner omitted outcome");
            }
            catch (ProtocolException ex)
            {
                reason = ex.Message;
            }

            if (outcome?.Status == "LeaseLost")
                throw new ProtocolException("Battle Pass account owner is retired");

            bool accepted = parsed is not null
                && outcome?.Status is "MissionClaimed" or "ShopVisited" or "ShopVisitCurrent" or "MissionsRefreshed" or "MissionsCurrent";
            byte[] reply = accepted
                ? Client110MallGiftPackets.BattlePassMissionAcknowledged110(packet.Body)
                : LocalBattlePassPackets.Rejected();

            await SendAckAsync(context, Client110MallGiftPackets.BattlePassMissionOpcode, packet.Sequence, reply, token);

            if (battlePass?.Invoke() is { } passDefinition
                && (outcome?.Account ?? context.Session.Snapshot.Get<LocalAccountSnapshot>()) is { Selected: not null } account)
            {
                await ProjectBattlePass110Async(context, packet.Sequence, account, passDefinition, token);
            }

            string resultOutcome = "Client110BattlePass" + (outcome?.Status ?? "MissionRejected");
            await context.RecordResultAsync(resultOutcome, outcome?.Reason ?? reason);
            return new(resultOutcome, outcome?.Reason ?? reason);
        }

        private static LocalBattlePassMissionGroup MapMissionGroup110(int argument) => argument switch
        {
            0 => LocalBattlePassMissionGroup.Daily,
            1 or 3 => LocalBattlePassMissionGroup.Weekly,
            2 => LocalBattlePassMissionGroup.Season,
            _ => throw new ProtocolException("Unsupported 110CN Battle Pass mission group")
        };

        private async ValueTask<RouteResult> HandleRewardClaimAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            LocalBattlePassOutcome outcome;
            try
            {
                var trimmed = Client110MallGiftPackets.TrimFixedC2SPadding(Client110MallGiftPackets.BattlePassRewardOpcode, packet.Body, 19);
                var input = LocalBattlePassPackets.ReadClaim(trimmed);
                var effect = await context.Session.SubmitAsync(
                    new LocalBattlePassClaimCommand(new LocalBattlePassClaim(input.Action, input.Tier, input.Level), AllowMailFallback: true), token);
                outcome = effect.Outcome as LocalBattlePassOutcome
                    ?? throw new ProtocolException("Battle Pass reward owner omitted outcome");
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110MallGiftPackets.BattlePassRewardOpcode, packet.Sequence,
                    LocalBattlePassPackets.Rejected(), token);
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement(LocalBattlePassFeedback.ClaimFailure("Rejected", ex.Message)), token);
                await context.RecordResultAsync("Client110BattlePassRejected", ex.Message);
                return new("Client110BattlePassRejected", ex.Message);
            }

            if (outcome.Status == "LeaseLost")
                throw new ProtocolException("Battle Pass account owner is retired");

            if (outcome.Status == "Claimed" && outcome.Assets is { } assets)
            {
                await Client110AssetsSkillsModule.ProjectOrdinaryBagDeltaAndFull110Async(context, packet.Sequence, beforeAssets, assets, token);
                await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, packet.Sequence, beforeAssets, assets, token);
                if (assets.Items.Any(i => i.Location == 7) && outcome.Account.Selected is { } selected)
                    await ProjectPetContainerAsync(context, packet.Sequence, selected, assets, token);
                if (beforeAssets is null
                    || beforeAssets.Premium.ConquerorExpiresAt != assets.Premium.ConquerorExpiresAt
                    || beforeAssets.Premium.SkillMasterExpiresAt != assets.Premium.SkillMasterExpiresAt
                    || beforeAssets.Premium.BlackDiamondExpiresAt != assets.Premium.BlackDiamondExpiresAt
                    || beforeAssets.Premium.CrystalExpiresAt != assets.Premium.CrystalExpiresAt
                    || beforeAssets.Premium.GrowthExpiresAt != assets.Premium.GrowthExpiresAt
                    || beforeAssets.Premium.Services != assets.Premium.Services)
                {
                    await ProjectPremiumContractsAsync(context, packet.Sequence, assets.Premium, clock(),
                        includeZeroCharSlots: false, token,
                        previousSkillMasterExpiresAt: beforeAssets?.Premium.SkillMasterExpiresAt);
                }
            }

            await SendAckAsync(context, Client110MallGiftPackets.BattlePassRewardOpcode, packet.Sequence,
                outcome.Status == "Claimed" ? LocalBattlePassPackets.Acknowledged() : LocalBattlePassPackets.Rejected(), token);

            if (outcome.Status != "Claimed")
            {
                await SendNoticeAsync(context, LocalServerNoticePackets.Opcode, packet.Sequence,
                    LocalServerNoticePackets.Announcement(LocalBattlePassFeedback.ClaimFailure(outcome.Status, outcome.Reason)), token);
            }

            if (battlePass?.Invoke() is { } passDefinition)
                await ProjectBattlePass110Async(context, packet.Sequence, outcome.Account, passDefinition, token);

            if (outcome.Status == "Claimed" && outcome.MailDelivered)
                await Client110AttendanceEventsModule.TrySendMailAlarmAsync(context, packet.Sequence, token);

            _ = clock;
            await context.RecordResultAsync("Client110BattlePass" + outcome.Status, outcome.Reason);
            return new("Client110BattlePass" + outcome.Status, outcome.Reason);
        }

        private async ValueTask<RouteResult> HandleSocialAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            byte mode;
            byte aux;
            try
            {
                var trimmed = Client110MallGiftPackets.TrimFixedC2SPadding(Client110MallGiftPackets.BattlePassSocialOpcode, packet.Body, 15);
                (mode, aux) = LocalBattlePassPackets.ReadSocial(trimmed);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, Client110MallGiftPackets.BattlePassSocialOpcode, packet.Sequence,
                    LocalBattlePassPackets.Rejected(), token);
                await context.RecordResultAsync("Client110BattlePassSocialRejected", ex.Message);
                return new("Client110BattlePassSocialRejected", ex.Message);
            }

            if (await Client110AttendanceEventsModule.TryHandleBattlePassSocial1772Async(
                mode, aux, packet.Sequence, context, battlePass, clock, token))
            {
                return new(mode == 2 ? "Client110BattlePassSocialRead" : "Client110BattlePassSocialApplied");
            }

            var effect = await context.Session.SubmitAsync(new LocalBattlePassSocialReadCommand(QueryOnly: mode == 2), token);
            var outcome = effect.Outcome as LocalBattlePassOutcome
                ?? throw new ProtocolException("Battle Pass social owner omitted outcome");
            if (outcome.Status == "LeaseLost")
                throw new ProtocolException("Battle Pass account owner is retired");

            if (outcome.Status == "SocialRead")
            {
                await SendNoticeAsync(context, Client110MallGiftPackets.BattlePassExpInfoNoticeOpcode, packet.Sequence,
                    LocalBattlePassPackets.EmptySocial(), token);
            }

            bool accepted = outcome.Status == "SocialRead" && mode == 2;
            await SendAckAsync(context, Client110MallGiftPackets.BattlePassSocialOpcode, packet.Sequence,
                accepted ? LocalBattlePassPackets.Acknowledged() : LocalBattlePassPackets.Rejected(), token);
            return new("Client110BattlePass" + outcome.Status, outcome.Reason);
        }
    }

    internal static async ValueTask EnsureBattlePassMissionsRefreshedAsync(
        RouteContext context,
        LocalBattlePassDefinition definition,
        DateTimeOffset now,
        bool countLogin,
        CancellationToken token)
    {
        if (definition.Missions.Count == 0 || !definition.Schedule.Active(now))
            return;
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is null || !LocalEntryRules.Owns(account, context.Session.Id)
            || !LocalEntryRules.CanTownSync(account))
            return;

        var missions = account.Premium.BattlePass.MissionState;
        long today = LocalBattlePassMissionRules.DailyPeriod(now);
        long thisWeek = LocalBattlePassMissionRules.WeeklyPeriod(now);
        bool upToDate = missions.DailyPeriod == today
            && missions.WeeklyPeriod == thisWeek
            && (!countLogin || missions.LastLoginDay == today);
        if (upToDate)
            return;

        try
        {
            var effect = await context.Session.SubmitAsync(new LocalBattlePassMissionRefreshCommand(countLogin), token);
            if (effect.Outcome is LocalBattlePassOutcome { Status: "LeaseLost" })
                throw new ProtocolException("Battle Pass account owner is retired");
        }
        catch (NotSupportedException)
        {
            // Minimal test harness without LocalBattlePassExecutor
        }
    }

    private sealed class BattlePassGameplaySyncHandler(
        IFrameHandler inner,
        Func<LocalBattlePassDefinition?> battlePass,
        Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var definition = battlePass();
            var beforePass = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Premium.BattlePass;
            if (context.Client110Bridge && definition is not null)
                await EnsureBattlePassMissionsRefreshedAsync(context, definition, clock(), countLogin: false, token);

            var result = await inner.HandleAsync(packet, context, token);

            if (context.Client110Bridge && definition is not null
                && context.Session.Snapshot.Get<LocalAccountSnapshot>() is { Selected: not null } afterAccount
                && LocalEntryRules.Owns(afterAccount, context.Session.Id)
                && afterAccount.Premium.BattlePass != beforePass)
            {
                await ProjectBattlePass110Async(context, packet.Sequence, afterAccount, definition, token);
            }
            return result;
        }
    }


    private static async ValueTask ProjectGiftContainers188Async(
        RouteContext context,
        ushort seq,
        LocalCommerceOutcome outcome,
        LocalAssetsSnapshot assets,
        DateTimeOffset now,
        CancellationToken token,
        LocalAssetsSnapshot? beforeAssets = null)
    {
        await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, seq, beforeAssets, assets, token);
        await Client110AssetsSkillsModule.ProjectWeiyangInventoryChanges110Async(context, seq, beforeAssets, assets, token);

        if (outcome.RefreshPersonalCargo && assets.PersonalCargoCapacity > 0)
        {
            await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, seq,
                CargoPacket110(assets, 2), token);
        }

        // Account materials share list 44 with Fate and Arad items. Replays also need the full committed stack.
        if (!outcome.Grants.IsDefaultOrEmpty && outcome.Grants.Any(g => g.Location == LocalAccountMaterialInventory.Location))
        {
            await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, seq,
                LocalFateModule.CollectionPacket(assets, outcome.Account.Adventure.Arad, client110: true), token);
        }

        if (outcome.RefreshCommonInventory
            || (!outcome.Grants.IsDefaultOrEmpty && outcome.Grants.Any(g => g.Location == LocalItemRules.CommonInventoryLocation)))
        {
            var common = BuildBagViews(assets, LocalItemRules.CommonInventoryLocation);
            await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, seq,
                Client110MallGiftPackets.PublicCargo188(common), token);
        }

        if (!outcome.GiftRewards.IsDefaultOrEmpty && outcome.GiftRewards.Any(reward => reward.EpicPiece))
        {
            await SendNoticeAsync(context, LocalEpicBookPackets.Opcode, seq,
                LocalEpicBookPackets.Snapshot(assets.EpicPieces), token);
        }

        if (outcome.PremiumChanged || beforeAssets?.Premium.Services != assets.Premium.Services)
        {
            await ProjectPremiumContractsAsync(context, seq, assets.Premium, now,
                includeZeroCharSlots: false, token,
                previousSkillMasterExpiresAt: beforeAssets?.Premium.SkillMasterExpiresAt);
        }

        if (outcome.Account.Selected is { } character)
        {
            var special = character.Gameplay.SpecialAssets;
            var specialGrants = outcome.GiftSpecialGrants.IsDefault ? ImmutableArray<LocalSpecialAsset>.Empty : outcome.GiftSpecialGrants;

            if (specialGrants.Any(row => row.Template.Kind == LocalSpecialItemKind.Avatar))
            {
                var avatars = special.Items.Where(row => row.Location == 1 && row.Avatar is not null)
                    .Select(LocalSpecialAssetsModule.ItemView).ToArray();
                await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, seq,
                    Client110MallGiftPackets.AvatarBag188(avatars, special.AvatarExpansion), token);
            }

            if (specialGrants.Any(row => row.Template.Kind is LocalSpecialItemKind.Pet or LocalSpecialItemKind.PetArtifact)
                || assets.Items.Any(row => row.Location == 7))
            {
                await ProjectPetContainerAsync(context, seq, character, assets, token);
            }

            if (specialGrants.Any(row => row.Template.Kind is LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone))
            {
                var runeBag = special.Items
                    .Where(row => row.Location == 46 && row.Template.Kind is LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone)
                    .Select(LocalSpecialAssetsModule.ItemView).ToArray();
                var runeWorn = special.Items
                    .Where(row => row.Location == 3 && row.Template.Kind == LocalSpecialItemKind.RuneTotem)
                    .Select(LocalSpecialAssetsModule.ItemView).ToArray();
                await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, seq,
                    Client110MallGiftPackets.RuneBag188(runeBag), token);
                await SendNoticeAsync(context, 14, seq,
                    Client110MallGiftPackets.RuneWorn188(runeWorn), token);
            }
        }
    }

    private static async ValueTask ProjectPetContainerAsync(
        RouteContext context,
        ushort seq,
        LocalCharacter character,
        LocalAssetsSnapshot assets,
        CancellationToken token)
    {
        var special = character.Gameplay.SpecialAssets;
        var petBagItems = special.Items.Where(row => row.Location == 7).Select(LocalSpecialAssetsModule.ItemView).ToArray();
        var supplies = assets.Items.Where(row => row.Location == 7 && row.Template.PetConsumable)
            .Select(LocalAssetsModule.ItemView).ToArray();
        await SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, seq,
            Client110MallGiftPackets.PetBag188(petBagItems, supplies), token);

        var allPets = special.Items.Where(row => row.Pet is not null).ToArray();
        if (allPets.Length > 0)
        {
            await SendNoticeAsync(context, Client110MallGiftPackets.CreaturesNoticeOpcode, seq,
                LocalSpecialAssetsPackets.Creatures(allPets.Select(row =>
                    LocalSpecialAssetsModule.CreatureView(row, special.TownDisplay, context.PetNames)).ToArray()), token);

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
    }

    internal static ValueTask ProjectPremiumContractsAsync(
        RouteContext context,
        ushort seq,
        LocalAccountPremium premium,
        DateTimeOffset now,
        bool includeZeroCharSlots,
        CancellationToken token)
        => ProjectPremiumContractsAsync(context, seq, premium, now, includeZeroCharSlots, token,
            previousSkillMasterExpiresAt: null, isEntry: false);

    internal static async ValueTask ProjectPremiumContractsAsync(
        RouteContext context,
        ushort seq,
        LocalAccountPremium premium,
        DateTimeOffset now,
        bool includeZeroCharSlots,
        CancellationToken token,
        long? previousSkillMasterExpiresAt,
        bool isEntry = false)
    {
        bool duel = LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>());
        var activeBatch = new List<(byte Type, ulong Remaining)>(5);
        foreach (byte type in new[] { LocalPremiumRules.Conqueror, LocalPremiumRules.SkillMaster, LocalPremiumRules.BlackDiamond, LocalPremiumRules.Crystal, LocalPremiumRules.Growth })
        {
            long deadline = LocalPremiumRules.Deadline(premium, type);
            ulong remaining = duel && type != LocalPremiumRules.Crystal
                ? 0
                : LocalPremiumRules.Remaining(premium, type, now);
            if (deadline != 0)
            {
                await SendNoticeAsync(context, Client110MallGiftPackets.PremiumNoticeOpcode, seq,
                    LocalPremiumPackets.Status(type, remaining), token);
            }
            if (remaining > 0)
                activeBatch.Add((type, remaining));
        }

        if (includeZeroCharSlots || premium.CharacterSlotExpansion > 0)
        {
            await SendNoticeAsync(context, Client110MallGiftPackets.PremiumNoticeOpcode, seq,
                LocalPremiumPackets.CharacterSlots(LocalCharacterSlots.Capacity(premium)), token);
        }

        if (activeBatch.Count > 0)
        {
            await SendNoticeAsync(context, Client110MallGiftPackets.PremiumBatchNoticeOpcode, seq,
                Client110MallGiftPackets.PremiumBatchNoticeN1755(activeBatch), token);
        }

        byte vipTier = !duel && LocalPremiumRules.IsBlackDiamondActive(premium, now)
            ? LocalPremiumRules.BlackDiamondVipTier
            : (byte)0;
        if (vipTier > 0 || !isEntry || premium.BlackDiamondExpiresAt != 0)
        {
            await SendNoticeAsync(context, Client110MallGiftPackets.VipServiceNoticeOpcode, seq,
                Client110MallGiftPackets.VipServiceNoticeN487(vipTier), token);
        }

        await ProjectCharacterServicesAsync(context, seq, premium.Services, now, token);

        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (!isEntry && account?.Selected is { Gameplay.Initialized: true } selectedChar
            && selectedChar.Gameplay.Progression.FatigueLimit != LocalPremiumRules.EffectiveFatigueLimit(premium, now))
        {
            try
            {
                var refreshed = await LocalFatigueItemModule.HeartbeatAsync(context, selectedChar.Id, token);
                await LocalFatigueItemModule.ProjectRefreshAsync(refreshed, context, seq, token);
                account = refreshed.State;
            }
            catch (ProtocolException)
            {
                // Skip immediate fatigue refresh if the session does not mount an entry heartbeat executor.
            }
            catch (InvalidOperationException)
            {
                // Skip immediate fatigue refresh in synthetic unit test harnesses without heartbeat handling.
            }
        }
        var sync = PremiumStates.GetOrCreateValue(context.Session);
        if (account?.Selected is { } character)
        {
            var run = context.Session.Snapshot.Get<LocalDungeonState>();
            bool inDungeon = run is not null && run.Owner == account.OwnerGuid && run.Epoch == account.Epoch
                && run.CharacterId == character.Id && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready;
            bool blackDiamondActive = !duel && LocalPremiumRules.IsBlackDiamondActive(premium, now);
            bool sameBdOwner = sync.LastBlackDiamond is { } prevBd
                && prevBd.Owner == account.OwnerGuid
                && prevBd.Epoch == account.Epoch
                && prevBd.CharacterId == character.Id;
            bool bdChanged = !isEntry && sameBdOwner && sync.LastBlackDiamond!.Active != blackDiamondActive;
            sync.LastBlackDiamond = new CrystalStamp(account.OwnerGuid, account.Epoch, character.Id, blackDiamondActive, !inDungeon);
            if (bdChanged && !inDungeon && context.Client110Bridge)
            {
                await LocalTownAppearance.SendAsync(context, seq, LocalEntryModule.View(character), replay: false, token);
            }

            bool crystalActive = LocalPremiumRules.Remaining(premium, LocalPremiumRules.Crystal, now) > 0;
            if (!isEntry)
            {
                bool wasActive = sync.LastCrystal is { } prevCrystal
                    && prevCrystal.Owner == account.OwnerGuid
                    && prevCrystal.Epoch == account.Epoch
                    && prevCrystal.CharacterId == character.Id
                    && prevCrystal.Active;
                if (!inDungeon && !wasActive && crystalActive)
                {
                    await SendNoticeAsync(context, Client110MallGiftPackets.CrystalContractNoticeOpcode, seq,
                        LocalCrystalContractPackets.Selection(character.Gameplay.CrystalContractSelection), token);
                    sync.LastCrystal = new CrystalStamp(account.OwnerGuid, account.Epoch, character.Id, Active: true, InTown: true);
                }
                else if (sync.LastCrystal is { } prev && prev.Owner == account.OwnerGuid
                    && prev.Epoch == account.Epoch && prev.CharacterId == character.Id)
                {
                    sync.LastCrystal = prev with { Active = crystalActive, InTown = !inDungeon };
                }
            }

            bool sameSkillOwner = sync.HasSkillBaseline
                && sync.SkillOwner == account.OwnerGuid
                && sync.SkillEpoch == account.Epoch
                && sync.SkillCharacter == character.Id;
            long? prevSkillMaster = previousSkillMasterExpiresAt
                ?? (sameSkillOwner ? sync.LastSkillMasterExpiresAt : null);
            bool skillMasterExtended = !isEntry
                && !duel
                && character.Gameplay.Initialized
                && prevSkillMaster is { } prevExp
                && premium.SkillMasterExpiresAt > prevExp
                && premium.SkillMasterExpiresAt > now.ToUnixTimeSeconds();

            sync.SkillOwner = account.OwnerGuid;
            sync.SkillEpoch = account.Epoch;
            sync.SkillCharacter = character.Id;
            sync.LastSkillMasterExpiresAt = premium.SkillMasterExpiresAt;
            sync.HasSkillBaseline = true;

            if (skillMasterExtended)
                await TryRecoverAutomaticAwakening110Async(context, seq, token);
        }
    }

    internal static async ValueTask ProjectCharacterServicesAsync(
        RouteContext context,
        ushort seq,
        LocalServiceDeadlines deadlines,
        DateTimeOffset now,
        CancellationToken token)
    {
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is not { } character || !LocalEntryRules.Owns(account, context.Session.Id))
            return;

        var run = context.Session.Snapshot.Get<LocalDungeonState>();
        byte[] body = LocalCharacterServiceModule.Packet(
            deadlines,
            character.Gameplay.CharacterServices,
            now,
            LocalHpMpRecoveryReceipt.Used(account, run, context.Session.Snapshot.Get<LocalHpMpRecoveryReceipt>()));

        var sync = PremiumStates.GetOrCreateValue(context.Session);
        if (sync.ServiceOwner == account.OwnerGuid
            && sync.ServiceEpoch == account.Epoch
            && sync.ServiceCharacter == character.Id
            && sync.LastServiceBody is { } old
            && old.AsSpan().SequenceEqual(body))
        {
            return;
        }

        if (sync.LastServiceBody is not null || deadlines != LocalServiceDeadlines.Empty)
            await SendAckAsync(context, 897, seq, body, token);

        sync.ServiceOwner = account.OwnerGuid;
        sync.ServiceEpoch = account.Epoch;
        sync.ServiceCharacter = character.Id;
        sync.LastServiceBody = body;
    }

    private static async ValueTask TryRecoverAutomaticAwakening110Async(
        RouteContext context,
        ushort seq,
        CancellationToken token)
    {
        SessionResult recovered;
        try
        {
            recovered = await context.Session.SubmitAsync(
                new LocalAutomaticAwakeningRecoverCommand(PreserveCommerceReplay: true), token);
        }
        catch (NotSupportedException)
        {
            return;
        }

        if (recovered.Outcome is null)
            return;

        if (recovered.Outcome is not LocalGameplayOutcome outcome
            || outcome.Result is not (LocalGameplayStatus.Initialized or LocalGameplayStatus.Unchanged))
        {
            throw new ProtocolException("Contract automatic awakening synchronization failed after the committed premium change");
        }

        if (outcome.Result == LocalGameplayStatus.Initialized && outcome.Account.Selected is { } updated)
            await Client110AssetsSkillsModule.ProjectSkillsAsync(context, seq, updated, token);
    }


    private static async ValueTask SendBattlePassCodesAsync(
        RouteContext context,
        ushort seq,
        LocalBattlePassState pass,
        LocalBattlePassDefinition definition,
        EntryProjectionState state,
        CancellationToken token)
    {
        var codes = new List<uint>(2);
        if (pass.Deluxe && state.SentBattlePassCodes.Add(definition.BuyCode))
            codes.Add(definition.BuyCode);
        uint advCode = checked(definition.BuyCode + 1);
        if (pass.Advanced && state.SentBattlePassCodes.Add(advCode))
            codes.Add(advCode);
        if (codes.Count > 0)
        {
            await SendNoticeAsync(context, Client110MallGiftPackets.PurchasedCodesNoticeOpcode, seq,
                LocalBattlePassPackets.PurchasedCodes(codes), token);
        }
    }


    private static LocalBattlePassMissionWire[] BuildRepeatMissionWireRows(
        ImmutableArray<LocalBattlePassMissionProgress> rows,
        LocalBattlePassDefinition definition)
    {
        if (rows.IsDefaultOrEmpty)
            return [];

        var list = new List<LocalBattlePassMissionWire>(rows.Length);
        foreach (var row in rows)
        {
            if (row.Id is <= 0 or > ushort.MaxValue || row.Progress < 0)
                continue;
            int target = definition.Missions.TryGetValue(row.Id, out var mission) && mission.Target > 0
                ? mission.Target
                : 1;
            int claimable = row.Claimed ? 0 : row.Progress / target;
            int displayProgress = claimable > 0 ? target : row.Progress;
            list.Add(new LocalBattlePassMissionWire((ushort)row.Id, displayProgress, claimable > 0, row.Claimed, claimable));
        }
        return list.ToArray();
    }

    private static LocalBattlePassMissionWire[] BuildMissionWireRows(
        ImmutableArray<LocalBattlePassMissionProgress> rows,
        LocalBattlePassDefinition definition)
    {
        if (rows.IsDefaultOrEmpty)
            return [];

        var list = new List<LocalBattlePassMissionWire>(rows.Length);
        foreach (var row in rows)
        {
            if (row.Id is <= 0 or > ushort.MaxValue || row.Progress < 0)
                continue;
            bool complete = definition.Missions.TryGetValue(row.Id, out var mission)
                ? row.Progress >= mission.Target
                : row.Claimed || row.Progress > 0;
            list.Add(new LocalBattlePassMissionWire((ushort)row.Id, row.Progress, complete, row.Claimed));
        }
        return list.ToArray();
    }


    private static LocalBagItemView[] BuildBagViews(LocalAssetsSnapshot assets, byte location)
        => LocalItemRules.All(assets)
            .Where(row => row.Location == location)
            .OrderBy(row => row.Slot)
            .Select(LocalAssetsModule.ItemView)
            .ToArray();

    private static byte[] CargoPacket110(LocalAssetsSnapshot assets, byte list)
    {
        ushort capacity = list switch
        {
            12 => assets.AccountCargoCapacity,
            LocalItemRules.ExtendedPersonalCargoLocation => assets.ExtendedPersonalCargoCapacity,
            _ => assets.PersonalCargoCapacity
        };
        uint gold = list == 12 ? ClampGoldU32(assets.AccountCargoGold) : 0u;
        var items = BuildBagViews(assets, list).Where(item => item.Slot < capacity).ToArray();
        return Client110AssetsPackets.Cargo(list, capacity, items, gold);
    }

    private static ValueTask SendOrdinaryBagAsync(RouteContext context, ushort seq, LocalAssetsSnapshot assets, CancellationToken token)
    {
        ushort expansion = assets.BagExpansion is 0 or 8 or 16 or 24 ? assets.BagExpansion : (ushort)0;
        var items = LocalItemRules.All(assets)
            .Where(row => row.Location == 0 && row.Slot is >= 3 and <= 374)
            .OrderBy(row => row.Slot)
            .Select(LocalAssetsModule.ItemView)
            .ToArray();
        byte[] body = Client110AssetsPackets.OrdinaryBag(ClampGoldU32(assets.Gold), ClampU32(assets.Coin), items, expansion);
        return SendNoticeAsync(context, Client110EntryPackets.CargoNoticeOpcode, seq, body, token);
    }

    private static ValueTask SendOrdinarySlotDelta188Async(RouteContext context, ushort seq, LocalAssetsSnapshot assets, ushort slot, CancellationToken token)
    {
        var row = assets.Items.SingleOrDefault(item => item.Location == 0 && item.Slot == slot);
        byte[] body = row is null
            ? Client110AssetsPackets.OrdinaryBagDelta(0, [], [slot])
            : Client110AssetsPackets.OrdinaryBagDelta(0, [LocalAssetsModule.ItemView(row)], []);
        return SendNoticeAsync(context, 14, seq, body, token);
    }

    private static KeyValuePair<RouteKey, IFrameHandler> GameRoute(ushort opcode, IFrameHandler handler)
        => new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode), handler);

    private static ValueTask SendAckAsync(RouteContext context, ushort opcode, ushort seq, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, opcode, seq, body), token);

    private static ValueTask SendNoticeAsync(RouteContext context, ushort opcode, ushort seq, byte[] body, CancellationToken token)
        => context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, opcode, seq, body), token);

    private static uint ClampGoldU32(long gold) => (uint)Math.Clamp(gold, 0L, int.MaxValue);
    private static uint ClampU32(long value) => (uint)Math.Clamp(value, 0L, uint.MaxValue);
}

using System.Collections.Immutable;

namespace Serve100.Game;

public sealed class LocalSharedDungeonCommandRejectedException : Exception
{
    internal LocalSharedDungeonCommandRejectedException(SessionCommand command)
        : base($"Shared dungeon member cannot execute {command.GetType().Name} independently") { }
}

// Member run states are projections. Even a direct Game command must never
// mutate one through the independent single-player dungeon executors.
public sealed class LocalPartyDungeonGuardExecutor(ICommandExecutor inner) : ICommandExecutor
{
    public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        var run=context.Snapshot.Get<LocalDungeonState>();
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        if(run is not {SharedPartyGeneration:var generation}||generation==Guid.Empty
            ||command is LocalOperationHopeSelectCommand && run.Gate==LocalOperationHopeAdmission.Gate && run.Phase==LocalDungeonPhase.Selecting
            ||PersonalAction(command,context,account,run)
            ||command is LocalAradConquestTick or LocalAradRuntimeCommand or LocalAradDailyCommand or LocalAradGabrielTriggerCommand
                or LocalPetClockCommand or LocalDungeonLuckTickCommand or LocalBattlePassMissionRefreshCommand {CountLogin:false}
            ||command is ObserveFrameCommand or LocalHeartbeatCommand or LocalTownSyncCommand or LocalPositionCommand
                or LocalMotionCommand or LocalAccountInfoCommand or LocalCharacterInfoCommand or LocalAssetsReadCommand or LocalFateExchangeQueryCommand
                or LocalDungeonSpecialRewardCountCommand or LocalPartyAuthorityCommand or LocalPartyPeerRegisterCommand
                or LocalSaveGameOptionsCommand or LocalSaveClient110GameOptionsCommand or LocalSaveHotkeysCommand or LocalSaveQuickChatCommand
                or LocalSaveCooldownLayoutCommand
                or LocalCommunityStatusCommand or LocalTownRecoveryConfirmedCommand or LocalInventoryExpiryCommand
                or LocalClient110ItemLockExpireCommand or LocalClient110BagSortLockCommand
                or LocalClient110FriendCommand {Action:LocalClient110FriendAction.List}
                or LocalAdventureRequest {Operation:LocalAdventureOperation.Profile or LocalAdventureOperation.Candidates})
            return inner.ExecuteAsync(command,context,token);
        token.ThrowIfCancellationRequested();
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        const string reason="This action is unavailable for the current shared dungeon scene";
        IModuleOutcome outcome=command switch
        {
            LocalAradConquestCommand=>new LocalAradConquestOutcome(account,null,DateTimeOffset.UtcNow,Error:3),
            LocalAradEconomyCommand=>new LocalAradEconomyOutcome(3,account),
            LocalAradRuntimeCommand=>new LocalAradRuntimeOutcome(3,account),
            LocalAradPresetCommand=>new LocalAradPresetOutcome(account,assets,3),
            LocalAradDailyCommand=>new LocalAradDailyOutcome(account,null,0),
            LocalAdventurePurchaseCommand purchase=>new LocalAdventurePurchaseOutcome(purchase.Capsule?(ushort)19:(ushort)3,account,null),
            LocalFateCommand=>new LocalFateOutcome(LocalFateStatus.Rejected,account,assets,run,
                context.Snapshot.Get<LocalFateState>()??LocalFateState.Empty,Reason:reason),
            LocalFateBoxCommand=>new LocalFateBoxOutcome(LocalFateBoxStatus.Rejected,account,assets,Reason:reason),
            LocalRaidRewardClaimNextCommand=>new LocalRaidRewardClaimOutcome(LocalRaidRewardClaimStatus.Deferred,account),
            LocalRaidBiddingClaimNextCommand=>new LocalRaidBiddingPlayerOutcome(LocalRaidBiddingPlayerStatus.None,account),
            LocalRaidBiddingBidCommand=>new LocalRaidBiddingPlayerOutcome(LocalRaidBiddingPlayerStatus.Rejected,account,Reason:reason),
            LocalBattlePassMissionRefreshCommand or LocalBattlePassMissionClaimCommand or LocalBattlePassMissionClaimAllCommand
                or LocalBattlePassShopVisitCommand or LocalBattlePassClaimCommand or LocalBattlePassSocialReadCommand
                =>new LocalBattlePassOutcome("Rejected",account,assets,reason),
            LocalClient110FriendCommand=>new LocalClient110FriendOutcome(LocalClient110FriendStatus.Rejected,account,[],Reason:reason),
            LocalAdventureRequest=>new LocalAdventureOutcome(3,account),
            LocalPlayerMailCommand=>new LocalPlayerMailOutcome(LocalPlayerMailStatus.Rejected,account,assets,Reason:reason),
            LocalClient110AccountFlagUpgradeCommand flag=>new LocalClient110AccountFlagOutcome(3,flag.OperationType,flag.Slot,false,account,assets,assets,Reason:reason),
            LocalClient110BakalWeaponEffectCommand or LocalClient110EquipmentSpecificitySaveCommand
                =>new LocalClient110GrowthOutcome(LocalClient110GrowthStatus.Rejected,account,assets,Reason:reason),
            LocalRestoreTownVitalsCommand=>new LocalTownRecoveryOutcome(account,assets,false),
            LocalPetEvolutionCommand=>new LocalPetEvolutionOutcome(LocalPetEvolutionStatus.Rejected,account,assets,reason),
            LocalBattlePassExperienceItemCommand=>new LocalBattlePassExperienceItemOutcome(LocalBattlePassExperienceItemStatus.Rejected,account,assets,Reason:reason),
            LocalTownChangeCommand or LocalRoomReturnCommand=>new LocalEntryOutcome(LocalEntryStatus.InvalidPhase,account),
            LocalMidsummer2021Command=>new LocalMidsummer2021Outcome(LocalMidsummer2021Status.Rejected,account,assets,Reason:reason),
            LocalExpertJobCommand=>new LocalExpertJobOutcome(account,assets,Reason:reason),
            LocalCommerceCommand=>new LocalCommerceOutcome(LocalCommerceStatus.Rejected,account,assets,Reason:reason),
            LocalPotionUseCommand=>new LocalPotionOutcome(LocalPotionStatus.Rejected,account,assets,Reason:reason),
            LocalExperienceItemCommand=>new LocalExperienceItemOutcome(LocalExperienceItemStatus.Rejected,account,assets,Reason:reason),
            LocalWeaponRentalReadCommand=>new LocalWeaponRentalOutcome(LocalWeaponRentalStatus.Rejected,account,assets,reason),
            LocalSevenBuffCommand=>new LocalSevenBuffOutcome(LocalSevenBuffStatus.Rejected,account,assets,Reason:reason),
            LocalHpMpRecoveryCommand=>new LocalHpMpRecoveryOutcome(LocalHpMpRecoveryStatus.Rejected,account,assets,Reason:reason),
            LocalCrystalSelectionCommand=>new LocalCrystalSelectionOutcome(LocalCrystalSelectionStatus.Rejected,account,assets,Reason:reason),
            LocalCrystalCycleTickCommand=>new LocalCrystalCycleOutcome("Stopped",LocalCrystalCycleClock.Empty),
            LocalBuffRegistrationCommand or LocalSkillTrainCommand or LocalSkillSlotCommand or LocalSkillResetCommand or LocalSkillStyleSwitchCommand
                or LocalSkillQuickSlotSortCommand or LocalSkillCommandSaveCommand or LocalSkillCommandLockCommand or LocalSkillAdditionalDataCommand
                or LocalComboChainSaveCommand or LocalCinematicSkipCommand or LocalQuestNotificationsCommand
                or LocalStoryDigestUpdateCommand or LocalSynopsisReadCommand or LocalDungeonAndLifeTutorialCommand or LocalGrowthGuideWeaponCommand
                or LocalTrainingRoomDamageSaveCommand or LocalTrainingRoomStopwatchSaveCommand
                or LocalClassChangeCommand or LocalClassReplacementCommand or LocalClassTicketCommand
                or LocalQuestAcceptCommand or LocalQuestAbandonCommand or LocalQuestTriggerCommand or LocalQuestCompleteCommand
                or LocalQuestAnswerCommand or LocalDuelTrainingManualCommand or LocalPastQuestsCommand
                =>new LocalGameplayOutcome(LocalGameplayStatus.Rejected,account,assets,Reason:reason),
            LocalQuestTicketCommand or LocalQuestTicketPreviewCommand
                =>new LocalQuestTicketOutcome(LocalQuestTicketStatus.Rejected,account,assets,reason),
            LocalPetHatchCommand=>new LocalPetHatchOutcome(LocalPetHatchStatus.Rejected,account,assets,reason),
            LocalPetRenameCommand=>new LocalPetRenameOutcome(LocalPetRenameStatus.Rejected,account,assets,reason),
            LocalPetEnchantCommand=>new LocalPetEnchantOutcome(LocalPetEnchantStatus.Rejected,account,assets,reason),
            LocalEquipmentCraftCommand=>new LocalEquipmentCraftOutcome(account,assets,Reason:reason),
            LocalAutomaticRepairCommand=>new LocalAutomaticRepairOutcome(LocalAutomaticRepairStatus.Rejected,account,assets,Reason:reason),
            LocalAssetsMoveCommand or LocalInventorySortCommand or LocalClient110PermutationSortCommand or LocalClient110ItemLockCommand
                =>new LocalAssetsOutcome(LocalAssetsStatus.Rejected,account,assets,Reason:reason),
            LocalSpecialAssetsReadCommand or LocalSpecialAssetsMoveCommand or LocalRuneSocketCommand
                =>new LocalSpecialAssetsOutcome(LocalSpecialAssetsStatus.Rejected,account,assets,Reason:reason),
            LocalAuraEmblemMoveCommand=>new LocalAuraEmblemMoveOutcome(LocalAuraEmblemMoveStatus.Rejected,account,assets,reason),
            LocalEquipmentDurabilityCommand wear=>new LocalEquipmentDurabilityOutcome(LocalEquipmentDurabilityStatus.Rejected,account,assets,wear.Slot,reason),
            // Return the native C1782 failure ACK so the client can submit another compass.
            LocalWeiyangDungeonCommand=>new LocalWeiyangDungeonOutcome(LocalWeiyangDungeonStatus.Rejected,account,assets,run,Reason:reason),
            LocalOperationHopeSelectCommand or LocalDungeonSelectCommand or LocalDungeonEnterCommand or LocalDungeonLoadedCommand or LocalDungeonMoveCommand
                or LocalDungeonSceneControlCommand or LocalDungeonDrainWisdomLayerCommand or LocalDungeonSyncClearedRoomsCommand
                =>new LocalDungeonOutcome(LocalDungeonStatus.Rejected,account,run,Reason:reason),
            LocalDungeonDeathCommand or LocalDungeonDrainCleanupCommand
                =>new LocalDungeonCombatOutcome(LocalDungeonCombatStatus.Rejected,account,assets,run,Reason:reason),
            LocalDungeonPickupCommand=>new LocalDungeonPickupOutcome(LocalDungeonPickupStatus.Rejected,account,assets,run,Reason:reason),
            LocalDungeonPickupBatchCommand batch=>new LocalDungeonPickupBatchOutcome(
                batch.Items.IsDefault?[]:batch.Items.Select(_=>new LocalDungeonPickupOutcome(
                    LocalDungeonPickupStatus.Rejected,account,assets,run,Reason:reason)).ToImmutableArray(),account,assets,run),
            LocalPlayerDeathCommand or LocalCoinRevivalCommand or LocalDungeonReturnCommand or LocalDungeonSelectionReturnCommand or LocalDeathExpiryCommand
                =>new LocalRevivalOutcome(LocalRevivalStatus.Rejected,account,assets,run,Reason:reason),
            LocalDungeonBossConfirmationCommand or LocalDungeonCinematicClearCommand or LocalDungeonTryConfirmPendingCommand
                or LocalDungeonPlayResultCommand or LocalDungeonCardScrollCommand or LocalDungeonCardLayoutCommand or LocalDungeonCardSkipCommand
                or LocalDungeonFreeCardCommand or LocalDungeonPaidCardCommand or LocalDungeonCardTimeoutCommand or LocalDungeonSettlementExitCommand
                =>new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Rejected,account,run,null,assets,Reason:reason),
            _=>throw new LocalSharedDungeonCommandRejectedException(command)
        };
        return ValueTask.FromResult(new CommandEffect("LocalPartyDungeonGuard",outcome));
    }
    // Authorize the personal owner only. That owner still checks its own scene,
    // request, resources, character lease and revision before any commit.
    private static bool PersonalAction(SessionCommand command,CommandContext context,LocalAccountSnapshot account,LocalDungeonState run)
    {
        var snapshot=context.Snapshot;
        bool currentScene=CurrentSharedScene(snapshot,account,run);
        // The selector exists before the room admission proof. Role preferences
        // and personal queries need only the current member's bound selection.
        if(command is LocalSkillCommandLockCommand or LocalSkillAdditionalDataCommand or LocalSkillCommandSaveCommand or LocalCinematicSkipCommand
            or LocalQuestNotificationsCommand or LocalStoryDigestUpdateCommand or LocalSynopsisReadCommand or LocalDungeonAndLifeTutorialCommand or LocalGrowthGuideWeaponCommand or LocalRejectQuestCommand or LocalBattlePassSocialReadCommand {QueryOnly:true}
            or LocalWeaponRentalReadCommand or LocalAbaddonViewCommand or LocalDuelChannelInfoCommand)
            return currentScene||run.Phase==LocalDungeonPhase.Selecting&&run.Owner==context.SessionId
                &&LocalEntryRules.Owns(account,context.SessionId)&&run.Epoch==account.Epoch
                &&account.Selected?.Id==run.CharacterId&&snapshot.Get<LocalChannelState>() is {Ready:true,PendingPlacement:false};
        return currentScene&&command switch
        {
            LocalTrainingRoomDamageSaveCommand or LocalTrainingRoomStopwatchSaveCommand=>run.Definition?.IsTrainingRoom==true,
            // Only the leader's preview/cancel is personal. Confirmation and consumption stay with the party coordinator.
            LocalWeiyangDungeonCommand {Operation:0 or 1}=>LocalWeiyangEntryScene.IsClearedWeiyangRun(account,run)
                &&run.WeiyangEntry?.Party?.Leader==run.CharacterId,
            // 流放者和黑鸦各成员的材料和击杀凭据归个人。拾取执行器仍按房间和凭据验收。
            LocalDungeonPickupCommand or LocalDungeonPickupBatchCommand =>
                run.Phase == LocalDungeonPhase.Ready
                && snapshot.Get<LocalChannelState>() is { PendingPlacement: false } lobby
                && (lobby.SpecialChannelId switch
                {
                    72 => run.ExileEntry?.Matches(run) == true,
                    73 => run.BlackPurgatoryEntry?.Matches(run) == true,
                    _ => false
                }),
            LocalSkillSlotCommand or LocalSkillQuickSlotSortCommand or LocalComboChainSaveCommand or LocalSpecialAssetsReadCommand=>true,
            LocalPotionUseCommand or LocalExperienceItemCommand or LocalSkillMaterialConsumeCommand
                or LocalEquipmentMaterialConsumeCommand or LocalEquipmentDurabilityCommand or LocalEquipmentRepairCommand
                or LocalCrystalCycleTickCommand or LocalInventoryDiscardCommand
                or LocalAutomaticRepairCommand or LocalSevenBuffCommand or LocalHpMpRecoveryCommand or LocalCrystalSelectionCommand=>true,
            LocalAssetsMoveCommand move=>run.Phase==LocalDungeonPhase.Ready
                &&LocalAssetsRules.CanMoveEquipment(account,run,move.Move,snapshot.Get<LocalTownRecovery>(),
                    allowDungeonCargo:LocalDungeonOwlSummons.IsResultCargoMove(account,run,snapshot.Get<LocalDungeonSettlementState>(),move.Move)
                        &&LocalDungeonOwlSummons.PreAuthorizedRoom(snapshot,account,run,snapshot.Get<LocalAssetsSnapshot>(),
                            DateTimeOffset.UtcNow.ToUnixTimeSeconds(),move.Move) is not null,
                    settlement:snapshot.Get<LocalDungeonSettlementState>()),
            LocalNpcBuyCommand or LocalSellCommand or LocalDisassembleCommand=>
                LocalDungeonCommerceRules.LoadedRoom(account,run,snapshot.Get<LocalTownRecovery>()) is not null,
            LocalCashBuyCommand {AllowLivingDungeonPurchase:true}=>
                LocalDungeonCommerceRules.LoadedRoom(account,run,snapshot.Get<LocalTownRecovery>()) is not null,
            _=>false
        };
    }

    internal static bool CurrentSharedScene(SessionSnapshot snapshot,LocalAccountSnapshot account,LocalDungeonState run)
    {
        if(!run.Current(account)||snapshot.Get<LocalChannelState>() is not {} channel)return false;
        if(run.WeiyangEntry is {} entry)
        {
            if(!LocalOperationHopeAdmission.IsWeiyangPartyRun(run))return false;
            return entry.ChannelEntrance is null
                ?channel.Kind==LocalChannelKind.Town&&account.Phase==LocalEntryPhase.TownReady
                :LocalWeiyangEntryScene.PartyLobby(account,channel)&&LocalWeiyangEntryScene.ChannelEntrance(channel.Position);
        }
        if(channel.Kind==LocalChannelKind.Town&&account.Phase==LocalEntryPhase.TownReady)
            return run.ExileEntry is null&&run.BlackPurgatoryEntry is null&&run.EvildomWarProof is null&&run.EvildomChallengeProof is null
                &&(run.Gate==LocalGuildDungeonRules.Gate||run.GuildParty is not null?run.GuildParty?.Matches(run)==true:true)
                &&(run.Gate!=LocalOperationHopeAdmission.Gate||LocalOperationHopeAdmission.IsPartyRun(run));
        if(channel.Kind!=LocalChannelKind.SpecialLobby||!channel.Ready)return false;
        if(LocalSpecialChannelRules.IsClient110(channel.SpecialChannelId)&&run.Client110SpecialLobbyEntry
            &&LocalOperationHopeAdmission.IsOrdinaryPartyRun(run))return true;
        if(channel.SpecialChannelId==72&&LocalBlackExileLobbyRules.Qualified(account,channel))return run.ExileEntry?.Matches(run)==true;
        if(channel.SpecialChannelId==73&&LocalBlackExileLobbyRules.Qualified(account,channel))return run.BlackPurgatoryEntry?.Matches(run)==true;
        if(channel.SpecialChannelId==54&&run.EvildomWarProof is {} war&&war.Current(account,run)
            &&war.SelectionGeneration==channel.SelectionGeneration&&snapshot.Get<LocalEvildomWarMemberState>() is {} member)
            return member.Current(account,channel)&&member.ChallengeId==war.ChallengeId&&member.PartyGeneration==war.PartyGeneration;
        return channel.SpecialChannelId==66&&run.EvildomChallengeProof is {} challenge&&challenge.Current(account,run)
            &&challenge.SelectionGeneration==channel.SelectionGeneration;
    }
}

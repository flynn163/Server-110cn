using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Client110DungeonModule
{
    // -------------------------------------------------------------------------
    // 5. Settlement, Reward Cards, Rechallenge & Town Exit (C117/C46/C69/C70/C71/C72/C1426)
    // -------------------------------------------------------------------------

    private sealed class SettlementHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            var beforeAssets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var pendingBeforeCard = packet.Opcode == 71
                ? context.Session.Snapshot.Get<LocalDungeonSettlementState>()
                : null;

            SessionCommand command;
            switch (packet.Opcode)
            {
                case 117:
                    var boss = LocalDungeonSettlementPackets.ReadBossConfirmation(packet.Body);
                    command = new LocalDungeonBossConfirmationCommand(boss.Actor, boss.ReportedOwnerKey, boss.CompleteBody)
                    {
                        Sequence = packet.Sequence
                    };
                    break;
                case 46:
                {
                    var play = LocalDungeonSettlementPackets.ReadPlayResult(packet.Body);
                    var snapshot46 = context.Session.Snapshot;
                    var account46 = snapshot46.Get<LocalAccountSnapshot>();
                    var run46 = snapshot46.Get<LocalDungeonState>();
                    bool inRetiredTownScene = account46 is not null
                        && LocalEntryRules.Owns(account46, context.Session.Id)
                        && (run46 is null || run46.RunId == Guid.Empty)
                        && (account46.Phase == LocalEntryPhase.TownReady
                            || (account46.Phase == LocalEntryPhase.Selected
                                && snapshot46.Get<LocalChannelState>() is { Kind: LocalChannelKind.SpecialLobby, Ready: true } specialCh46
                                && LocalSpecialChannelRules.IsClient110(specialCh46.SpecialChannelId)));
                    if (inRetiredTownScene)
                    {
                        await context.RecordResultAsync("Client110DungeonSettlementRetiredWindow",
                            $"run={Guid.Empty}; op=46; reason=Late C46 play-result ignored after committed town return");
                        return new("LocalDungeonSettlementRetiredWindow",
                            "Late C46 play-result ignored after committed town return");
                    }
                    await EnsureSettlementEntryBeforePlayResult110Async(context, packet.Sequence, token);
                    command = new LocalDungeonPlayResultCommand(play.RankPoint, play.CompleteBody)
                    {
                        Sequence = packet.Sequence
                    };
                    break;
                }
                case 69:
                    LocalDungeonSettlementPackets.ReadEmpty(packet.Body);
                    command = new LocalDungeonCardScrollCommand { Client110Bridge = true };
                    break;
                case 70:
                    LocalDungeonSettlementPackets.ReadEmpty(packet.Body);
                    command = new LocalDungeonCardLayoutCommand { Client110Bridge = true };
                    break;
                case 1426:
                    LocalDungeonSettlementPackets.ReadEmpty(packet.Body);
                    command = new LocalDungeonCardSkipCommand { Client110Bridge = true };
                    break;
                case 71:
                {
                    // P1-4 disambiguation: 110CN 8B zero-padded 1B auto-card [1] for CardMember==1 can be trimmed to 2B [1, 0].
                    // Before the free card is revealed, treat [1, 0] for a CardMember==1 run as 1B auto free-card [1].
                    ReadOnlySpan<byte> cardBody = packet.Body;
                    if (cardBody.Length == 2 && cardBody[0] == 1 && cardBody[1] == 0
                        && context.Session.Snapshot.Get<LocalDungeonState>() is { } cardRun
                        && LocalOperationHopeAdmission.CardMember(cardRun) == 1
                        && pendingBeforeCard is not { EmptyCardRevealed: true })
                    {
                        cardBody = cardBody.Slice(0, 1);
                    }
                    var card = LocalDungeonSettlementPackets.ReadCard(cardBody);
                    command = card.Paid
                        ? new LocalDungeonPaidCardCommand(card.Member, card.CompleteBody)
                        : new LocalDungeonFreeCardCommand(card.Member, card.Automatic, card.CompleteBody) { Client110Bridge = true };
                    break;
                }
                case 72:
                {
                    LocalDungeonSettlementExit exit;
                    try
                    {
                        exit = Client110DungeonPackets.ReadExit110(packet.Body);
                    }
                    catch (ProtocolException ex)
                    {
                        byte opt = packet.Body.Length >= 2 ? packet.Body[1] : (byte)0;
                        await SendReplyAsync(context, 72, packet.Sequence, Client110DungeonPackets.ExitRejected110(opt), token);
                        await context.RecordResultAsync("Client110DungeonSettlementRejected",
                            $"op=72; hex={Convert.ToHexString(packet.Body)}; reason={ex.Message}");
                        return new("LocalDungeonSettlementRejected", ex.Message);
                    }
                    if (TryMatchUnsettledRetreat110(context.Session.Snapshot, exit))
                    {
                        if (context.Session.Snapshot.Get<LocalDungeonState>() is { Phase: LocalDungeonPhase.Loading } loadingRun
                            && !LocalRevivalRules.OculusLoadingRetreat(loadingRun))
                            await context.Session.SubmitAsync(new LocalDungeonLoadedCommand(), token);
                        var returnResponse = await context.Session.SubmitAsync(new LocalDungeonReturnCommand(), token);
                        var returnOutcome = returnResponse.Outcome as LocalRevivalOutcome
                            ?? throw new ProtocolException("110CN unsettled retreat owner returned an unexpected result");
                        if (returnOutcome.Result == LocalRevivalStatus.Returned)
                        {
                            await SendReplyAsync(context, 72, packet.Sequence, LocalDungeonSettlementPackets.Exit(1, exit.Option), token);
                            await ProjectRevivalAsync(returnOutcome, context, packet.Sequence, 72, token, beforeAssets);
                            await ProjectSpecialRewards110Async(context, packet.Sequence, token);
                            return new("LocalRevivalReturned", returnOutcome.Reason);
                        }
                        if (returnOutcome.Result == LocalRevivalStatus.Rejected)
                        {
                            await SendReplyAsync(context, 72, packet.Sequence, Client110DungeonPackets.ExitRejected110(exit.Option), token);
                            return new("LocalDungeonSettlementRejected", returnOutcome.Reason);
                        }
                        await ProjectRevivalAsync(returnOutcome, context, packet.Sequence, 72, token, beforeAssets);
                        return new("LocalRevival" + returnOutcome.Result, returnOutcome.Reason);
                    }
                    var snapshot = context.Session.Snapshot;
                    command = SettlementExit110(exit, snapshot.Get<LocalDungeonState>(), snapshot.Get<LocalWeiyangCompassPreview>());
                    break;
                }
                default:
                    throw new ProtocolException($"Unsupported 110CN settlement opcode: {packet.Opcode}");
            }

            var response = await context.Session.SubmitAsync(command, token);
            if (response.Outcome is LocalOculusOutcome oculusRetreat && command is LocalDungeonSettlementExitCommand exitCmd)
            {
                await LocalOculusModule.SendRetreatAsync(oculusRetreat, context, packet.Sequence, exitCmd.Option, token);
                await ProjectSpecialRewards110Async(context, packet.Sequence, token);
                return new("LocalOculus" + oculusRetreat.Result, oculusRetreat.Reason);
            }
            var outcome = response.Outcome as LocalDungeonSettlementOutcome
                ?? throw new ProtocolException("110CN settlement owner returned an unexpected result");
            return await ProjectSettlementAsync(packet, command, outcome, context, pendingBeforeCard, token, beforeAssets);
        }
    }

    private static bool IsClient110LegionClearRewardDungeon(uint dungeonId)
        => dungeonId is 100002985u or 100002986u or 100002987u or 100002988u or 100003223u // 失落之地：伊斯大陆
            or 100003180u or 100003185u or 100003190u or 100003195u or 100003200u or 100003213u // 大魔法师的次元回廊
            or 100003431u or 100003432u or 100003433u or 100003434u // 幽暗岛
            or 100003219u // 机械崛起：开战（专属 N2292 结算，避免普通 N34/N35 覆盖）
            or (>= 100003149u and <= 100003165u) // 机械崛起：巴卡尔攻坚战 17 图（PVF 声明 ignore default dungeon clear / disable clear reward）
            or 100003322u or 100003323u or 100003324u or 100003325u // 代号：盖波加 F1~F4（F1~F3 进电梯间不弹普通黑牌翻牌，F4 使用专属 N2362 结算）
            or Client110AdvancedClearCards.MeisterPhase1DungeonId // 机械七战神 1 阶段（PVF 声明 disable clear reward / reward card 0 / result board 0，由 N2181(0,3)->0x642->C1645 回城切二阶段，严禁弹普通结算刷德利拉）
            or (>= 400001974u and <= 400002065u) // 原版贵族机要 35 张棋盘图（PVF 声明 disable clear reward / direct eplp，严禁走普通 N34/N35/Rechallenge 绕过棋盘）
            or (>= 400002169u and <= 400002177u); // 110CN 噩梦回廊（倒塌的记忆图书馆，专属 N2411 结算界面，严禁下发普通 N34/N35）

    internal static LocalDungeonSettlementExitCommand SettlementExit110(LocalDungeonSettlementExit exit,
        LocalDungeonState? run, LocalWeiyangCompassPreview? preview)
        => new(exit.Action, exit.Option, exit.CompleteBody)
        {
            WeiyangReservedReturn = exit.CompleteBody.AsSpan().SequenceEqual(new byte[] { 1, 1, 1 })
                && run is { DungeonCleared: true, WeiyangEntry: not null }
                && run.RunId != Guid.Empty && preview?.RunId == run.RunId
        };

    internal static async ValueTask<RouteResult?> TryPrepareWeiyangSelectorAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        if (!context.Client110Bridge || LocalWeiyangEntryScene.ReservedExit(context.Session.Snapshot) is not { } exit ||
            packet.Body.AsSpan() is not [0, 0, 0, 0])
            return null;

        var response = await context.Session.SubmitAsync(new LocalWeiyangPrepareSelectorCommand(exit.RunId), token);
        var result = response.Outcome as LocalWeiyangSelectorOutcome ?? throw new ProtocolException("Missing Weiyang selector result");
        await SendReplyAsync(context, 15, packet.Sequence,
            result.Accepted ? Client110DungeonPackets.SelectAccepted() : Client110DungeonPackets.SelectRejected(4), token);
        if (result.Prepared is not null)
            await SendNoticeAsync(context, 27, packet.Sequence, Client110DungeonPackets.EmptyN27(), token);
        return new("LocalWeiyangSelector" + result.Status, result.Reason);
    }

    internal static bool TryMatchUnsettledRetreat110(SessionSnapshot snapshot, LocalDungeonSettlementExit exit)
    {
        var run = snapshot.Get<LocalDungeonState>() ?? LocalDungeonState.Empty;
        bool isNightmareCloister = run.Definition is { Id: >= 400002169u and <= 400002177u };
        if (exit.Action != 1 || (exit.Option != 2 && !(isNightmareCloister && exit.Option == 1)))
            return false;

        var account = snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is null)
            return false;

        var settlement = snapshot.Get<LocalDungeonSettlementState>();

        // 1. 活跃副本尚未进入普通 C46 结算（含加载中/就绪态未通关撤退，以及声明 ignore default dungeon clear / direct eplp 跳过 C46 的已通关退图）：直接走回城事务。
        if (run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready
            && run.RunId != Guid.Empty
            && run.Current(account))
        {
            return settlement?.Current(account, run) != true || !settlement.ResultSent;
        }

        // 2. 死亡倒计时等刚完成异步回城、等待客户端 C35 确认期间收到的滞后 C72 撤退：幂等回城不掉线。
        if (run.Phase == LocalDungeonPhase.Idle
            && settlement?.Exited(account, run) != true
            && snapshot.Get<LocalTownRecovery>() is { } recovery
            && recovery.Current(account))
        {
            return true;
        }

        return false;
    }

    private static async ValueTask EnsureSettlementEntryBeforePlayResult110Async(
        RouteContext context,
        ushort sequence,
        CancellationToken token)
    {
        var snapshot = context.Session.Snapshot;
        var account = snapshot.Get<LocalAccountSnapshot>();
        var run = snapshot.Get<LocalDungeonState>();
        var assets = snapshot.Get<LocalAssetsSnapshot>();
        if (account?.Selected is not { } character || run is not { Phase: LocalDungeonPhase.Ready, DungeonCleared: true, Definition: { } definition }
            || assets is null || run.WeiyangEntry is not null
            || definition.Id is LocalWisdomRules.Dungeon or LocalWatcherRules.Dungeon or LocalWatcherRules.EndGuide
            || LocalRubyCurse.Supported(definition.Id)
            || LocalOculusRewardRules.Supported(definition.Id)
            || assets.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(run)))
        {
            return;
        }

        if (LocalDungeonSettlementRules.CinematicClearSupported(run))
        {
            var clear = await context.Session.SubmitAsync(new LocalDungeonCinematicClearCommand(), token);
            if (clear.Outcome is LocalDungeonSettlementOutcome { Result: LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay } clearOutcome)
                await ProjectConfirmationAsync(clearOutcome, context, sequence, token, emitClearNotice: false);
            return;
        }

        ushort? target = LocalDungeonSettlementRules.ScriptedSettlementActor(run);
        if (target is null && LocalDungeonSettlementRules.EffectiveSettlementRoom(run) is { } room
            && (room.X == definition.BossX && room.Y == definition.BossY
                || LocalDungeonSettlementRules.IsPreBakalDragonRoom(definition, room)))
        {
            int first = LocalDungeonNavigation.ActorBase(run with { Room = room });
            for (int i = 0; i < room.Monsters.Length; i++)
            {
                if (room.Monsters[i].Type != 3)
                    continue;
                ushort actor = checked((ushort)(first + i));
                if (run.DeadActors.Contains(actor))
                {
                    target = actor;
                    break;
                }
            }
            // 110CN 主线/仙界剧情层（如 100003354 Map=100009101 Actor=622，以及 110CN 重制主线
            // 87 夺回西部线 Map=57857 的 [displayhuntdummy][boss] 房）可能以 Type!=3 的终结对象
            // 触发 DungeonCleared 后直接发 C46 不发 C117，需按已死亡阻塞怪 -> 任意已死亡对象 -> 空房 actor 0 兜底。
            if (target is null && (definition.Id >= 100000000 && definition.Id != 400000186 || definition.Client110RelaxedStory))
            {
                for (int i = room.Monsters.Length - 1; i >= 0; i--)
                {
                    if (!room.Monsters[i].BlocksRoom)
                        continue;
                    ushort actor = checked((ushort)(first + i));
                    if (run.DeadActors.Contains(actor))
                    {
                        target = actor;
                        break;
                    }
                }
                if (target is null)
                {
                    for (int i = room.Monsters.Length - 1; i >= 0; i--)
                    {
                        ushort actor = checked((ushort)(first + i));
                        if (run.DeadActors.Contains(actor))
                        {
                            target = actor;
                            break;
                        }
                    }
                }
                if (target is null && room.Monsters.All(m => !m.BlocksRoom))
                    target = 0;
            }
        }

        if (target is not { } bossActor)
            return;

        byte[] body = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(body, character.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), bossActor);
        try
        {
            var entry = await context.Session.SubmitAsync(
                new LocalDungeonBossConfirmationCommand(bossActor, character.Id, ImmutableArray.Create(body)), token);
            if (entry.Outcome is LocalDungeonSettlementOutcome { Result: LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.EntryReplay } settlement)
                await ProjectConfirmationAsync(settlement, context, sequence, token, emitClearNotice: false);
        }
        catch (InvalidDataException)
        {
            // Keep existing strict rejection path if the committed boss death proof cannot be validated.
        }
    }

    internal static async ValueTask ProjectConfirmationAsync(
        LocalDungeonSettlementOutcome outcome,
        RouteContext context,
        ushort sequence,
        CancellationToken token,
        bool emitClearNotice = true)
    {
        switch (outcome.Result)
        {
            case LocalDungeonSettlementStatus.ObjectConfirmed:
            case LocalDungeonSettlementStatus.PendingConfirmation:
                await SendNoticeAsync(context, 115, sequence,
                    LocalDungeonSettlementPackets.ObjectConfirmed(outcome.ConfirmationActor), token);
                break;

            case LocalDungeonSettlementStatus.Entered:
                if (!LocalDungeonCombatRules.PassiveQuestTerminal(outcome.Run))
                {
                    await SendNoticeAsync(context, 115, sequence,
                        LocalDungeonSettlementPackets.BossConfirmed(outcome.Settlement!.BossActor), token);
                }
                if (emitClearNotice && outcome.Oculus is null && !SuppressDungeonClearNoticeN31(outcome.Run.Definition?.Id)
                    && !CombatAlreadySentClear(context.Session, outcome.Run))
                    await SendNoticeAsync(context, 31, sequence, Client110DungeonPackets.DungeonClearedNoticeN31(), token);
                break;

            case LocalDungeonSettlementStatus.EntryReplay:
                if (!LocalDungeonCombatRules.PassiveQuestTerminal(outcome.Run))
                {
                    await SendNoticeAsync(context, 115, sequence,
                        LocalDungeonSettlementPackets.BossConfirmed(outcome.Settlement!.BossActor), token);
                }
                break;

            case LocalDungeonSettlementStatus.Rejected:
                await SendNoticeAsync(context, 115, sequence, LocalDungeonSettlementPackets.ConfirmationRejected(), token);
                break;

            case LocalDungeonSettlementStatus.ConfirmationSkipped:
                break;

            default:
                throw new ProtocolException(outcome.Reason ?? "110CN boss confirmation failed");
        }
    }

    internal static async ValueTask<RouteResult> ProjectSettlementAsync(
        WirePacket packet,
        SessionCommand command,
        LocalDungeonSettlementOutcome outcome,
        RouteContext context,
        LocalDungeonSettlementState? pendingBeforeCard,
        CancellationToken token,
        LocalAssetsSnapshot? beforeAssets = null,
        IReadOnlyList<Client110DungeonPackets.Client110PartyFreeCardSeat>? partyFreeSeats = null,
        IReadOnlyList<(byte Slot, ushort RemainingFatigue)>? partyLayoutFatigues = null,
        IReadOnlyList<Client110DungeonPackets.Client110PartyCardSnapshotSeat>? partyCardSnapshot = null)
    {
        if (packet.Opcode == 1426)
        {
            if (outcome.Result == LocalDungeonSettlementStatus.LeaseLost)
                throw new ProtocolException("110CN card-skip owner was retired");
            if (outcome.Result == LocalDungeonSettlementStatus.CardSkipObserved)
                await SendRechallengeIfPresentAsync(outcome, context, packet.Sequence, token);
            return new("LocalDungeonCardSkip" + outcome.Result, outcome.Reason);
        }

        await context.RecordResultAsync("Client110DungeonSettlement" + outcome.Result,
            $"run={outcome.Run.RunId}; op={packet.Opcode}; reason={outcome.Reason}");

        if (packet.Opcode == 117)
        {
            await ProjectConfirmationAsync(outcome, context, packet.Sequence, token);
            return new("LocalDungeonSettlement" + outcome.Result, outcome.Reason);
        }

        if (packet.Opcode == 71 && outcome.Result is LocalDungeonSettlementStatus.Rejected or LocalDungeonSettlementStatus.PersistenceFailure)
        {
            byte[] reject71 = partyCardSnapshot is { Count: > 0 }
                ? Client110DungeonPackets.PartyCardSnapshotAck71(accepted: false, partyCardSnapshot)
                : LocalDungeonSettlementPackets.PaidCardRejected(
                    outcome.Settlement?.EmptyCardRevealed == true,
                    LocalOperationHopeAdmission.CardMember(outcome.Run));
            await SendReplyAsync(context, 71, packet.Sequence, reject71, token);
            return new("LocalDungeonSettlement" + outcome.Result, outcome.Reason);
        }

        if (packet.Opcode == 72
            && (command is LocalDungeonSettlementExitCommand { Action: 2 }
                || outcome.Run.Definition?.Id == LocalWisdomRules.Dungeon
                || (outcome.Run.Definition is { } rubyExitDef && LocalRubyCurse.Supported(rubyExitDef.Id))
                || outcome.Run.WeiyangEntry is not null
                || outcome.Settlement?.WeiyangExit == true)
            && outcome.Result is LocalDungeonSettlementStatus.Rejected or LocalDungeonSettlementStatus.PersistenceFailure)
        {
            byte rejectedOption = command is LocalDungeonSettlementExitCommand rejectedExit ? rejectedExit.Option : (byte)0;
            await SendReplyAsync(context, 72, packet.Sequence, Client110DungeonPackets.ExitRejected110(rejectedOption), token);
            return new("LocalDungeonSettlement" + outcome.Result, outcome.Reason);
        }

        if (outcome.Result == LocalDungeonSettlementStatus.Rejected)
        {
            // 跨图/撤退竞态导致的迟到结算包（如无永久入场回执的 C46/C69/C70/C72）严禁抛 ProtocolException 暴力踢断玩家 TCP 连接。
            if (packet.Opcode == 72)
            {
                byte rejectedOption = command is LocalDungeonSettlementExitCommand rejectedExit ? rejectedExit.Option : (byte)0;
                await SendReplyAsync(context, 72, packet.Sequence, Client110DungeonPackets.ExitRejected110(rejectedOption), token);
            }
            return new("LocalDungeonSettlementRejected", outcome.Reason);
        }

        if (outcome.Result is LocalDungeonSettlementStatus.LeaseLost or LocalDungeonSettlementStatus.PersistenceFailure)
            throw new ProtocolException(outcome.Reason ?? "110CN settlement rejected without a confirmed failure packet");

        if (outcome.Result == LocalDungeonSettlementStatus.RetiredWindow)
            return new("LocalDungeonSettlementRetiredWindow", outcome.Reason);

        var character = outcome.Account.Selected ?? throw new ProtocolException("110CN settlement has no selected character");
        var profile = character.Gameplay.Progression;
        ushort remainingFatigue = outcome.MenuFatigue ?? profile.Fatigue;
        var actor = LocalEntryModule.View(character, remainingFatigue);

        switch (outcome.Result)
        {
            case LocalDungeonSettlementStatus.WeiyangCompleted:
                await ProjectWeiyangResultAsync(outcome, context, packet.Sequence, token);
                break;

            case LocalDungeonSettlementStatus.NoResult:
                if (outcome.Apply
                    && (outcome.Run.Definition?.Id is LocalWisdomRules.Dungeon or LocalWatcherRules.Dungeon or LocalWatcherRules.EndGuide
                        || outcome.Run.WeiyangEntry is not null))
                {
                    await SendNoticeAsync(context, 34, packet.Sequence,
                        LocalDungeonSettlementPackets.PlayResult(character.Id, outcome.Run.ClearElapsedMilliseconds, outcome.NoResultRankPoint), token);
                    await SendNoticeAsync(context, 37, packet.Sequence, LocalEntryModule.CharacterState(character), token);
                    await SendNoticeAsync(context, 35, packet.Sequence, Client110DungeonPackets.SettlementWithoutCardsN35(), token);
                    await SendNoticeAsync(context, 36, packet.Sequence, Client110EntryPackets.Fatigue(actor), token);
                    await SendRechallengeIfPresentAsync(outcome, context, packet.Sequence, token);
                }
                break;

            case LocalDungeonSettlementStatus.Completed:
            case LocalDungeonSettlementStatus.ResultReplay:
                // A second score window can deliver ACK69 after the first window has advanced
                // to the exit menu. N261 enables the buttons but cannot restore ResultUI state 10.
                if (outcome.RepeatedPlayResult && outcome.Run.Definition is
                    { Id: >= 100003295u and <= 100003297u, DisableClearReward: true })
                    break;
                if (outcome.Result == LocalDungeonSettlementStatus.ResultReplay
                    && (outcome.Settlement?.EmptyCardRevealed == true || outcome.Settlement?.PaidCardRevealed == true))
                {
                    break;
                }
                var receipt = outcome.Receipt ?? throw new ProtocolException("110CN settlement has no committed result");
                if (IsClient110LegionClearRewardDungeon(outcome.Run.Definition?.Id ?? 0u))
                {
                    // 110CN 军团地下城（伊斯大陆/次元回廊/幽暗岛）使用专属 N2260/N2261 结算界面，
                    // 不下发普通地下城的 N34 评分与 N35 翻牌通知，避免覆盖军团奖励面板。
                    await SendNoticeAsync(context, 37, packet.Sequence, LocalEntryModule.CharacterState(character), token);
                    await SendNoticeAsync(context, 36, packet.Sequence, Client110EntryPackets.Fatigue(actor), token);
                    break;
                }
                await SendNoticeAsync(context, 34, packet.Sequence,
                    LocalDungeonSettlementPackets.PlayResult(character.Id, receipt.ElapsedMilliseconds, receipt.RankPoint), token);
                await SendNoticeAsync(context, 37, packet.Sequence, LocalEntryModule.CharacterState(character), token);

                if (outcome.Run.Definition?.Abaddon == true)
                {
                    await SendNoticeAsync(context, 35, packet.Sequence, Client110DungeonPackets.SettlementWithoutCardsN35(), token);
                    await SendNoticeAsync(context, 36, packet.Sequence, Client110EntryPackets.Fatigue(actor), token);
                    if (outcome.Result == LocalDungeonSettlementStatus.Completed && receipt.AbaddonTimes is { } times)
                        await SendNoticeAsync(context, 1724, packet.Sequence, LocalAbaddonMechanicsPackets.Result(times.Best, times.Elapsed), token);
                    if (outcome.Result == LocalDungeonSettlementStatus.Completed && receipt.AbaddonMail is { } mail)
                        await ProjectAbaddonMail110Async(outcome.Account, mail.MailId, context, packet.Sequence, token);
                    if (outcome.Assets is { } abaddonAssets && (receipt.AbaddonReward is not null || receipt.AbaddonMail is not null))
                        await SendNoticeAsync(context, 13, packet.Sequence, BuildBagN13(abaddonAssets), token);
                    break;
                }

                bool hasRewardCards = outcome.Run.Definition?.DisableClearReward != true
                    && (outcome.Run.Definition?.UsesOrdinaryRewards != false
                        || receipt.FreeCardReward is not null
                        || receipt.OculusReward is not null
                        || (outcome.Run.Definition is { } dailyCardDef
                            && LocalBlackPurgatoryDailyRewardExecutor.Supported(dailyCardDef.Id)));
                if (!hasRewardCards)
                {
                    await SendNoticeAsync(context, 35, packet.Sequence, Client110DungeonPackets.SettlementWithoutCardsN35(), token);
                    await SendNoticeAsync(context, 36, packet.Sequence, Client110EntryPackets.Fatigue(actor), token);
                    if (outcome.Result == LocalDungeonSettlementStatus.Completed && !outcome.UnlockedDungeonPermissions.IsDefaultOrEmpty)
                    {
                        await SendNoticeAsync(context, 5, packet.Sequence,
                            LocalDungeonPackets.Permissions(outcome.UnlockedDungeonPermissions), token);
                    }
                    await SendRechallengeIfPresentAsync(outcome, context, packet.Sequence, token);
                    break;
                }

                var totals = receipt.MonsterExperienceTotals;
                var allFreeCardItems = BuildFreeCardViews(receipt);
                var namedViews = receipt.NamedExperience is { IsDefaultOrEmpty: false } named
                    ? named.Select(row => new LocalDungeonNamedExperienceView(row.Code, row.Experience)).ToArray()
                    : null;
                byte memberSlot = LocalOperationHopeAdmission.CardMember(outcome.Run);

                bool blackDiamondCard = outcome.Run.Definition?.DisableBlackDiamondCardReward != true
                    && (receipt.PaidCardReward?.BlackDiamondFree == true
                        || receipt.ClearExperience?.BlackDiamondBonusPercent > 0
                        || (outcome.Account is not null
                            && LocalDungeonCombatRules.HasBlackDiamondBonus(
                                outcome.Account,
                                context.Session.Snapshot.Get<LocalChannelState>(),
                                DateTimeOffset.UtcNow)));

                uint displayedClearExp = checked(receipt.ClearExperienceAward + receipt.GuildClearExperienceAward);
                byte[] n35 = partyFreeSeats is { Count: > 1 }
                    ? Client110DungeonPackets.SettlementCardsMultiSeatN35(
                        totals[0],
                        totals[1],
                        totals[2],
                        totals[3],
                        partyFreeSeats,
                        receipt.PaidCardReward?.Cost ?? 0,
                        displayedClearExp,
                        receipt.RankExperienceAward,
                        namedViews,
                        memberSlot,
                        blackDiamondExperience: receipt.BlackDiamondClearExperienceAward,
                        blackDiamondCard: blackDiamondCard)
                    : Client110DungeonPackets.SettlementCardsN35(
                        totals[0],
                        totals[1],
                        totals[2],
                        totals[3],
                        receipt.FreeCardReward?.Gold ?? 0,
                        receipt.PaidCardReward?.Cost ?? 0,
                        allFreeCardItems,
                        displayedClearExp,
                        receipt.RankExperienceAward,
                        namedViews,
                        memberSlot,
                        blackDiamondExperience: receipt.BlackDiamondClearExperienceAward,
                        blackDiamondCard: blackDiamondCard);
                await SendNoticeAsync(context, 35, packet.Sequence, n35, token);

                if (receipt.PaidCardReward is { Surprise: true } && outcome.Settlement?.PaidCardRevealed != true)
                {
                    await SendNoticeAsync(context, LocalDungeonSettlementPackets.SurpriseCardNotification, packet.Sequence,
                        LocalDungeonSettlementPackets.SurpriseCard(), token);
                }
                if (receipt.GuildReward is not null && outcome.Assets is { } guildAssets)
                    await SendNoticeAsync(context, 13, packet.Sequence, BuildBagN13(guildAssets), token);
                await SendNoticeAsync(context, 36, packet.Sequence, Client110EntryPackets.Fatigue(actor), token);
                if (outcome.Result == LocalDungeonSettlementStatus.Completed && !outcome.UnlockedDungeonPermissions.IsDefaultOrEmpty)
                {
                    await SendNoticeAsync(context, 5, packet.Sequence,
                        LocalDungeonPackets.Permissions(outcome.UnlockedDungeonPermissions), token);
                }
                break;

            case LocalDungeonSettlementStatus.Scroll:
                await SendReplyAsync(context, 69, packet.Sequence, LocalDungeonSettlementPackets.Scroll(), token);
                break;

            case LocalDungeonSettlementStatus.Layout:
                byte[] layoutBody = partyLayoutFatigues is { Count: > 1 }
                    ? Client110DungeonPackets.CardLayoutMultiSeat110(partyLayoutFatigues.ToArray())
                    : LocalDungeonSettlementPackets.CardLayout(remainingFatigue, LocalOperationHopeAdmission.CardMember(outcome.Run));
                await SendReplyAsync(context, 70, packet.Sequence, layoutBody, token);
                await SendRechallengeIfPresentAsync(outcome, context, packet.Sequence, token);
                break;

            case LocalDungeonSettlementStatus.FreeCard:
                await ProjectFreeCardAsync(outcome, context, packet.Sequence, token, partyCardSnapshot);
                await SendRechallengeIfPresentAsync(outcome, context, packet.Sequence, token);
                uint announcement = 0;
                var afterAccount = context.Session.Snapshot.Get<LocalAccountSnapshot>();
                var afterRun = context.Session.Snapshot.Get<LocalDungeonState>();
                var afterSettlement = context.Session.Snapshot.Get<LocalDungeonSettlementState>();
                if (pendingBeforeCard is { EmptyCardRevealed: false }
                    && afterAccount is not null && afterRun is not null && afterSettlement is { EmptyCardRevealed: true }
                    && pendingBeforeCard.Current(afterAccount, afterRun) && afterSettlement.Current(afterAccount, afterRun))
                {
                    announcement = afterRun.Definition?.Id ?? 0;
                }
                await ProjectSpecialRewards110Async(context, packet.Sequence, token, announcement);
                break;

            case LocalDungeonSettlementStatus.EmptyPaidCard:
                byte[] emptyPaidBody = partyCardSnapshot is { Count: > 0 }
                    ? Client110DungeonPackets.PartyCardSnapshotAck71(accepted: true, partyCardSnapshot)
                    : LocalDungeonSettlementPackets.EmptyPaidCard(outcome.Settlement!.EmptyCardRevealed, LocalOperationHopeAdmission.CardMember(outcome.Run));
                await SendReplyAsync(context, 71, packet.Sequence, emptyPaidBody, token);
                break;

            case LocalDungeonSettlementStatus.PaidCard:
                await ProjectPaidCardAsync(outcome, context, packet.Sequence, token, partyCardSnapshot);
                break;

            case LocalDungeonSettlementStatus.ChoicePreview:
                await SendReplyAsync(context, 72, packet.Sequence,
                    LocalDungeonSettlementPackets.Exit(2, ((LocalDungeonSettlementExitCommand)command).Option), token);
                break;

            case LocalDungeonSettlementStatus.ExitConfirmed:
                break;

            case LocalDungeonSettlementStatus.Exited:
            case LocalDungeonSettlementStatus.ExitReplay:
                byte option = ((LocalDungeonSettlementExitCommand)command).Option;
                if (option == 0)
                    await SendNoticeAsync(context, 36, packet.Sequence, Client110EntryPackets.Fatigue(actor), token);
                await SendReplyAsync(context, 72, packet.Sequence, LocalDungeonSettlementPackets.Exit(1, option), token);
                // Option 1 records the choice. N23/N24 retire the old room before the client sends C15.
                // A replay must not tear down the selector that the first exit just opened.
                if (outcome.Result == LocalDungeonSettlementStatus.ExitReplay && outcome.Settlement?.WeiyangReservedReturn == true)
                    break;
                var returnOutcome = outcome.Return ?? throw new ProtocolException("110CN settlement exit has no town return result");
                await ProjectRevivalAsync(returnOutcome, context, packet.Sequence, 72, token, beforeAssets);
                await ProjectSpecialRewards110Async(context, packet.Sequence, token);
                break;
        }

        return new("LocalDungeonSettlement" + outcome.Result);
    }

    internal static async ValueTask ProjectFreeCardAsync(
        LocalDungeonSettlementOutcome outcome,
        RouteContext context,
        ushort sequence,
        CancellationToken token,
        IReadOnlyList<Client110DungeonPackets.Client110PartyCardSnapshotSeat>? partyCardSnapshot = null)
    {
        byte ownMemberSlot = LocalOperationHopeAdmission.CardMember(outcome.Run);
        byte[] replyBody = partyCardSnapshot is { Count: > 0 }
            ? Client110DungeonPackets.PartyCardSnapshotAck71(accepted: true, partyCardSnapshot)
            : outcome.Settlement!.PaidCardRevealed && outcome.Receipt?.PaidCardReward is { } paidAfterFree
                ? Client110DungeonPackets.PartyCardSnapshotAck71(
                    accepted: true,
                    [new(ownMemberSlot, true, true, BuildPaidRewardViews(paidAfterFree))])
                : LocalDungeonSettlementPackets.FreeCard(outcome.Settlement.PaidCardRevealed, ownMemberSlot);
        await SendReplyAsync(context, 71, sequence, replyBody, token);

        bool bagRefreshed = false;
        if (outcome.Receipt?.FreeCardReward is not null || outcome.Receipt?.OculusReward is { Ordinal: > 0 })
        {
            var freeAssets = outcome.Assets ?? throw new ProtocolException("110CN free-card reply omitted its committed assets");
            if (!LocalDungeonSettlementRules.HasFreeCardClaim(freeAssets, outcome.Run, outcome.Receipt))
                throw new ProtocolException("110CN free-card reply has no committed entitlement");

            var freeGrants = freeAssets.Receipts[LocalDungeonSettlementRules.FreeCardKey(outcome.Run)].Grants;
            var freeIds = freeGrants
                .Select(row => row.InstanceId)
                .ToHashSet();
            var freeUpdates = LocalItemRules.All(freeAssets)
                .Where(row => row.Location == 0 && freeIds.Contains(row.InstanceId))
                .Select(LocalAssetsModule.ItemView)
                .ToArray();
            await SendNoticeAsync(context, 14, sequence, BuildBagUpdateN14(checked((uint)freeAssets.Gold), freeUpdates), token);
            if (outcome.Receipt.OculusReward is null
                && LocalDungeonSettlementRules.FreeCardOverflowMailId(freeAssets,outcome.Run) is not null)
                await Client110AttendanceEventsModule.TrySendMailAlarmAsync(context,sequence,token);
            if (freeGrants.Any(row => row.Location == LocalItemRules.CommonInventoryLocation))
                await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, sequence, null, freeAssets, token, force: true);

            if (outcome.Receipt.SpecialReward is not null
                || outcome.Receipt.CompletionReward is not null
                || outcome.Receipt.OculusReward is not null
                || outcome.Run.Definition?.OperationHope is not null
                || Client110AdvancedClearCards.SupportsClearCards(outcome.Run.Definition?.Id ?? 0u))
            {
                await SendNoticeAsync(context, 13, sequence, BuildBagN13(freeAssets), token);
                bagRefreshed = true;
            }
            if (outcome.HopeMissionClaimed && LocalOperationHopeMission.Select(outcome.Run) is > 0 and var mission)
                await SendReplyAsync(context, 34, sequence, LocalQuestsPackets.Completed(mission, 0), token);
        }

        // Tier 1 Black Purgatory Daily 4-dungeon reward projection using 188B N14 + 188B N13 (never legacy 153B).
        if (!bagRefreshed
            && outcome.Run.Definition is { } dailyDef
            && LocalBlackPurgatoryDailyRewardExecutor.Supported(dailyDef.Id)
            && outcome.Assets is { } dailyAssets
            && outcome.Run.RunId != Guid.Empty
            && dailyAssets.Receipts.TryGetValue(LocalBlackExileRewardRules.ClaimKey(outcome.Run.RunId), out var dailyClaim)
            && dailyClaim.Revision > 0 && dailyClaim.Revision <= dailyAssets.Revision)
        {
            var dailyGrantIds = dailyClaim.Grants
                .Select(row => row.InstanceId)
                .ToHashSet();
            var dailyUpdates = LocalItemRules.All(dailyAssets)
                .Where(row => row.Location == 0 && dailyGrantIds.Contains(row.InstanceId))
                .Select(LocalAssetsModule.ItemView)
                .ToArray();
            if (dailyUpdates.Length != 0)
            {
                await SendNoticeAsync(context, 14, sequence,
                    BuildBagUpdateN14(checked((uint)dailyAssets.Gold), dailyUpdates), token);
            }
            if (dailyClaim.Grants.Any(row => row.Location == LocalItemRules.CommonInventoryLocation))
                await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, sequence, null, dailyAssets, token, force: true);
            await SendNoticeAsync(context, 13, sequence, BuildBagN13(dailyAssets), token);
        }
    }

    internal static async ValueTask ProjectWeiyangResultAsync(
        LocalDungeonSettlementOutcome outcome,
        RouteContext context,
        ushort sequence,
        CancellationToken token)
    {
        if (!outcome.Apply)
            return;
        if (outcome.Result != LocalDungeonSettlementStatus.WeiyangCompleted || outcome.Run.WeiyangEntry is null)
            throw new ProtocolException("110CN deferred result has no committed Weiyang clear");
        var character = outcome.Account.Selected ?? throw new ProtocolException("110CN Weiyang settlement has no selected character");
        var actor = LocalEntryModule.View(character);
        await SendNoticeAsync(context, 34, sequence,
            LocalDungeonSettlementPackets.PlayResult(character.Id, outcome.Run.ClearElapsedMilliseconds, outcome.NoResultRankPoint), token);
        await SendNoticeAsync(context, 37, sequence, LocalEntryModule.CharacterState(character), token);
        await SendNoticeAsync(context, 35, sequence, Client110DungeonPackets.SettlementWithoutCardsN35(), token);
        await SendNoticeAsync(context, 36, sequence, Client110EntryPackets.Fatigue(actor), token);
    }

    private static async ValueTask ProjectPaidCardAsync(
        LocalDungeonSettlementOutcome outcome,
        RouteContext context,
        ushort sequence,
        CancellationToken token,
        IReadOnlyList<Client110DungeonPackets.Client110PartyCardSnapshotSeat>? partyCardSnapshot = null)
    {
        var paidReward = outcome.Receipt?.PaidCardReward ?? throw new ProtocolException("110CN paid-card reply omitted its frozen plan");
        var paidAssets = outcome.Assets ?? throw new ProtocolException("110CN paid-card reply omitted its committed assets");
        if (!LocalDungeonSettlementRules.HasPaidCardClaim(paidAssets, outcome.Run, outcome.Receipt))
            throw new ProtocolException("110CN paid-card reply has no committed entitlement");

        byte ownMemberSlot = LocalOperationHopeAdmission.CardMember(outcome.Run);
        byte[] paidReplyBody = partyCardSnapshot is { Count: > 0 }
            ? Client110DungeonPackets.PartyCardSnapshotAck71(accepted: true, partyCardSnapshot)
            : ownMemberSlot == 0
                ? LocalDungeonSettlementPackets.PaidCard(outcome.Settlement!.EmptyCardRevealed, BuildPaidRewardViews(paidReward))
                : Client110DungeonPackets.PartyCardSnapshotAck71(
                    accepted: true,
                    [new(ownMemberSlot, outcome.Settlement!.EmptyCardRevealed, true, BuildPaidRewardViews(paidReward))]);
        await SendReplyAsync(context, 71, sequence, paidReplyBody, token);

        if (paidReward.Cost != 0 || paidReward.Gold != 0 || !paidReward.Items.IsDefaultOrEmpty || paidReward.Artifact is not null)
        {
            var paidGrants = paidAssets.Receipts[LocalDungeonSettlementRules.PaidCardKey(outcome.Run)].Grants;
            var grantIds = paidGrants
                .Select(g => g.InstanceId)
                .ToHashSet();
            var updates = LocalItemRules.All(paidAssets)
                .Where(item => item.Location == 0 && grantIds.Contains(item.InstanceId))
                .Select(LocalAssetsModule.ItemView)
                .ToArray();
            await SendNoticeAsync(context, 14, sequence, BuildBagUpdateN14(checked((uint)paidAssets.Gold), updates), token);
            if (paidGrants.Any(row => row.Location == LocalItemRules.CommonInventoryLocation))
                await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, sequence, null, paidAssets, token, force: true);
            await SendNoticeAsync(context, 13, sequence, BuildBagN13(paidAssets), token);
        }
    }

    internal static LocalDungeonCardRewardView[] BuildFreeCardViews(LocalDungeonSettlementReceiptResult receipt)
    {
        var clearItems = (receipt.OculusReward?.Reward is { } oculusReward
                ? oculusReward.Items.Select(item => new LocalDungeonCardRewardView(item.Template.TemplateId, item.Count))
                : receipt.SpecialReward?.Items.Select(item => new LocalDungeonCardRewardView(item.Template.TemplateId, item.Count))
                    ?? Enumerable.Empty<LocalDungeonCardRewardView>())
            .Concat(receipt.CompletionReward?.Items.Select(item => new LocalDungeonCardRewardView(item.Template.TemplateId, item.Count))
                ?? Enumerable.Empty<LocalDungeonCardRewardView>())
            .ToArray();
        var freeItems = receipt.FreeCardReward?.Items.IsDefaultOrEmpty == false
            ? receipt.FreeCardReward.Items.Select(item => new LocalDungeonCardRewardView(item.Template.TemplateId, item.Count))
            : Enumerable.Empty<LocalDungeonCardRewardView>();
        if (receipt.FreeCardReward?.Artifact is { } artifact)
            freeItems = freeItems.Append(new LocalDungeonCardRewardView(artifact.Template.TemplateId, 1));
        return freeItems.Concat(clearItems).ToArray();
    }

    internal static LocalDungeonCardRewardView[] BuildPaidRewardViews(LocalDungeonPaidCardRewardPlan reward)
        => (reward.Gold == 0 ? Enumerable.Empty<LocalDungeonCardRewardView>() : [new LocalDungeonCardRewardView(0, reward.Gold)])
            .Concat(reward.Items.Select(item => new LocalDungeonCardRewardView(item.Template.TemplateId, item.Count)))
            .Concat(reward.Artifact is { } paidArtifact ? [new LocalDungeonCardRewardView(paidArtifact.Template.TemplateId, 1)] : [])
            .ToArray();

    internal static async ValueTask SendRechallengeIfPresentAsync(
        LocalDungeonSettlementOutcome outcome,
        RouteContext context,
        ushort sequence,
        CancellationToken token)
    {
        if (outcome.Rechallenge is not { } status)
            return;
        byte[] body = LocalDungeonSettlementPackets.Rechallenge(
            status == LocalDungeonRechallengeStatus.Allowed,
            status == LocalDungeonRechallengeStatus.FatigueUnavailable);
        await SendNoticeAsync(context, LocalDungeonSettlementPackets.RechallengeNotification, sequence, body, token);
        await context.RecordResultAsync("Client110DungeonSettlementRechallenge",
            $"run={outcome.Run.RunId}; dungeon={outcome.Run.Definition?.Id ?? 0u}; status={status}; state={body[0]}");
    }

}

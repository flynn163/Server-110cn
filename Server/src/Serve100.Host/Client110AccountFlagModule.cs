using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 冒险团资料 (N1331/ACK1395) 完整编码与新版账号勋章 (C2101/ACK2101) 路由模块。
/// </summary>
internal static class Client110AccountFlagModule
{
    public static LocalAccountFlagView ResolveView(LocalAdventureState state, Client110AccountFlagCatalog? catalog = null)
    {
        var eff = (catalog ?? Client110AccountFlagCatalog.Default).ResolveEffective(state.AccountFlag);
        return new LocalAccountFlagView(
            eff.FlagItemId,
            eff.UpgradeLevel,
            eff.Gem0ItemId,
            eff.Gem1ItemId,
            eff.Gem2ItemId,
            eff.Gem3ItemId);
    }

    public static byte[] BuildProfile110(
        LocalAccountSnapshot account,
        bool ack,
        Client110AccountFlagCatalog? catalog = null,
        DateTimeOffset? now = null,
        int mode = 0,
        bool publicView = false)
    {
        ushort actor = account.Selected?.Id ?? 0;
        var state = account.AdventureEconomy?.ForMonth(account.Adventure, now ?? DateTimeOffset.UtcNow) ?? account.Adventure;
        uint[] points = publicView ? [0u, 0u, 0u, 0u, 0u] : [state.Points0, state.Points1, state.Points2, state.Points3, state.Points4];
        var purchases = publicView ? null : state.Purchases;
        ulong charge = publicView ? 0ul : state.CapsuleCharge;
        uint preview = publicView ? 0u : (account.AdventureEconomy?.CapsulePreview(state.CapsuleCharge) ?? 0u);
        var flagView = ResolveView(state, catalog);
        ushort characterCount = (ushort)Math.Min(account.Characters.Count(), ushort.MaxValue);
        uint loginStreak = state.ConsecutiveLoginDays;
        return LocalAdventurePackets.Profile110(
            actor,
            state.Name,
            state.CreatedDate,
            state.Level,
            state.LevelExperience,
            points,
            purchases,
            flagView,
            ack: ack,
            charge: charge,
            preview: preview,
            mode: mode,
            characterCount: characterCount,
            loginStreak: loginStreak);
    }

    public static byte[] BuildCollection110(
        LocalAccountSnapshot account,
        LocalAdventureDirectory directory,
        bool ack = false,
        ReadOnlySpan<byte> trailingData = default)
    {
        ushort actor = account.Selected?.Id ?? 0;
        var (members, groups) = LocalAdventureModule.CollectMembersAndGroups(account, directory);
        return LocalAdventurePackets.ProfileCollection110(actor, LocalAdventureRules.CandidateGroup, members, groups, ack: ack, trailingData: trailingData);
    }

    public static async ValueTask SynchronizeTown110Async(
        RouteContext context,
        LocalAccountSnapshot account,
        ushort sequence,
        CancellationToken token,
        Client110AccountFlagCatalog? catalog = null,
        LocalAdventureDirectory? directory = null)
    {
        if (account.Selected is null)
            return;

        await context.SendAsync(
            PacketCodec.EncodeGame(
                PacketDirection.ServerToClient,
                0,
                LocalAdventurePackets.ProfileNotice,
                sequence,
                BuildProfile110(account, ack: false, catalog, mode: 0)),
            token);
        if (directory is not null)
        {
            await context.SendAsync(
                PacketCodec.EncodeGame(
                    PacketDirection.ServerToClient,
                    0,
                    LocalAdventurePackets.ProfileNotice,
                    sequence,
                    BuildCollection110(account, directory, ack: false)),
                token);
        }
        await LocalAdventureEconomyModule.SendProgressAsync(context, account, sequence, token);
        if (directory is not null && account.Adventure.Name is not null && account.Phase == LocalEntryPhase.TownReady && !directory.Challenges.IsEmpty)
            await LocalAdventureModule.SendChallengeList(context, account, directory, sequence, token);
        if (account.Adventure.WeeklyDungeonConfig is { IsDefault: false, Length: Client110WeeklyDungeonPackets.ColumnCount } weeklyCfg)
        {
            await context.SendAsync(
                PacketCodec.EncodeGame(
                    PacketDirection.ServerToClient,
                    0,
                    Client110WeeklyDungeonPackets.ConfigNoticeOpcode,
                    sequence,
                    Client110WeeklyDungeonPackets.ConfigNotice(weeklyCfg.AsSpan())),
                token);
        }
    }

    public static IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(Client110AccountFlagCatalog? catalog = null)
    {
        yield return new(
            new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, LocalAdventurePackets.AccountFlagUpgradeOpcode),
            new UpgradeHandler(catalog ?? Client110AccountFlagCatalog.Default));
    }

    private sealed class UpgradeHandler(Client110AccountFlagCatalog catalog) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            (int opType, int slot) req;
            try
            {
                req = LocalAdventurePackets.ReadAccountFlagUpgrade110(packet.Body);
            }
            catch (ProtocolException ex)
            {
                await SendAckAsync(context, packet.Sequence, 3, 0, 5, false, token);
                return new("Client110AccountFlagRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new LocalClient110AccountFlagUpgradeCommand(req.opType, req.slot, packet.Sequence),
                token);
            if (effect.Outcome is not LocalClient110AccountFlagOutcome outcome)
                throw new ProtocolException("Account flag upgrade owner omitted its result");

            if (outcome.Error != 0 || outcome.Assets is not { } afterAssets || outcome.BeforeAssets is not { } beforeAssets)
            {
                int wireError = outcome.Error == 0 ? 3 : outcome.Error;
                await SendAckAsync(context, packet.Sequence, wireError, req.opType, req.slot, false, token);
                if (FormatRejectNotice(outcome.Reason) is { } noticeText)
                {
                    await context.SendAsync(
                        PacketCodec.EncodeGame(
                            PacketDirection.ServerToClient,
                            0,
                            LocalServerNoticePackets.Opcode,
                            packet.Sequence,
                            LocalServerNoticePackets.Announcement(noticeText)),
                        token);
                }
                return new("Client110AccountFlagRejected", outcome.Reason);
            }

            // 1. 同步被扣减的背包/通用材料栏/账号金库与金币
            if (outcome.TouchedOrdinaryBag)
                await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context, packet.Sequence, beforeAssets, afterAssets, token);
            if (outcome.TouchedCommonInventory)
                await Client110AssetsSkillsModule.ProjectCommonInventoryChange110Async(context, packet.Sequence, beforeAssets, afterAssets, token);
            if (outcome.TouchedAccountCargo)
                await Client110AssetsSkillsModule.ProjectAccountCargoChange110Async(context, packet.Sequence, beforeAssets, afterAssets, token);

            // 2. 先发更新后的 N1331（携带新勋章/守护珠/强化等级 40B -> 触发客户端 0x1401e4730 刷新虚拟勋章与角色属性）
            await context.SendAsync(
                PacketCodec.EncodeGame(
                    PacketDirection.ServerToClient,
                    0,
                    LocalAdventurePackets.ProfileNotice,
                    packet.Sequence,
                    BuildProfile110(outcome.Account, ack: false, catalog, mode: 1)),
                token);

            // 3. 再发 ACK2101 (U8(1) + 13B) 触发客户端 0x1407fe440 播放升级/强化结果动画与 UI 刷新
            await SendAckAsync(context, packet.Sequence, 0, req.opType, req.slot, outcome.UpgradeSucceeded, token);

            // 4. 勋章/守护珠升级或强化会改变冒险家名望，推送 N2265 刷新总名望
            if (outcome.Account.Selected is { } flagOwner)
            {
                uint flagFame = LocalActorProjection.ResolveClient110Fame(outcome.Account, flagOwner, afterAssets);
                await context.SendAsync(
                    PacketCodec.EncodeGame(
                        PacketDirection.ServerToClient,
                        0,
                        Client110EntryPackets.FameUpdateNoticeOpcode,
                        packet.Sequence,
                        Client110EntryPackets.FameUpdate(flagOwner.Id, flagFame)),
                    token);
            }
            return new(
                "Client110AccountFlag" + outcome.Status,
                $"op={req.opType}; slot={req.slot}; ok={outcome.UpgradeSucceeded}");
        }

        private static string? FormatRejectNotice(string? reason)
        {
            if (string.IsNullOrWhiteSpace(reason))
                return null;
            if (reason.Contains("Insufficient account flag upgrade materials", StringComparison.Ordinal))
                return "勋章/守护珠升级或强化所需的能量核心或超导能量核心不足。";
            if (reason.Contains("Insufficient gold", StringComparison.Ordinal))
                return "勋章/守护珠升级或强化所需的金币不足。";
            if (reason.Contains("already at maximum", StringComparison.Ordinal))
                return "该勋章或守护珠已达到最高品级/强化上限。";
            if (reason.StartsWith("Requires level ", StringComparison.Ordinal))
                return "角色未达到开启勋章系统所需等级。";
            if (reason.Contains("only allowed in town", StringComparison.Ordinal))
                return "请在城镇或等待区内进行勋章/守护珠升级或强化。";
            return $"勋章/守护珠操作失败：{reason}";
        }

        private static ValueTask SendAckAsync(
            RouteContext context,
            ushort sequence,
            int error,
            int opType,
            int slot,
            bool succeeded,
            CancellationToken token)
            => context.SendAsync(
                PacketCodec.EncodeGame(
                    PacketDirection.ServerToClient,
                    1,
                    LocalAdventurePackets.AccountFlagUpgradeOpcode,
                    sequence,
                    LocalAdventurePackets.AccountFlagUpgradeAck110(error, opType, slot, succeeded)),
                token);
    }
}

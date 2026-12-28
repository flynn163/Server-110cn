using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 通用消耗品与养成辅助模块（全部强制输出 188B N13/N14 与 110CN Class1 3B 失败包）：
/// - 装扮染色(C490)、装扮属性变更(C451)、装扮合成(C99)、装扮分解(C202)、装扮打孔(C206)
/// - 宠物孵化(C102)、宠物改名(C100)
/// - 卡片升级(C595 -> 8B ACK595)、徽章合成(C256)、灿烂徽章升级(C1788)
/// - 护石/符文合成(C1650)、护石槽位重调(C1818)
/// - 角色改名激活(C501)与选角改名(C135)
/// - 客户端属性分布遥测(C1302)静默吸收
/// </summary>
public static class Client110ConsumablesModule
{
    public const ushort StatDistributionTelemetryOpcode = 1302;

    public static Dictionary<ushort, IFrameHandler> BuildCommandHandlers(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var commerceConcrete = services.GetService<LocalCommerceCatalog>();
        var avatarCompound = services.GetService<LocalAvatarCompoundCatalog>();
        var avatarDisassembly = services.GetService<LocalAvatarDisassemblyCatalog>();
        var avatarDrill = services.GetService<LocalAvatarDrillCatalog>();
        var emblemCompound = services.GetService<LocalEmblemCompoundCatalog>();
        var uniqueAvatar = services.GetService<LocalUniqueAvatarCatalog>();

        return BuildCommandHandlers(
            prepareAbilityChange: commerceConcrete is null ? null : ids => commerceConcrete.AvatarAbilityChanges.Prepare(ids),
            prepareAvatarCompound: avatarCompound is null ? null : avatarCompound.Prepare,
            prepareAvatarCompoundMemory: avatarCompound is null ? null : avatarCompound.PrepareMemory,
            prepareAvatarDisassembly: avatarDisassembly is null ? null : avatarDisassembly.Prepare,
            prepareAvatarDrill: avatarDrill is null ? null : avatarDrill.Prepare,
            prepareEmblemCompound: emblemCompound is null ? null : emblemCompound.Prepare,
            prepareUniqueAvatar: uniqueAvatar is null ? null : uniqueAvatar.Prepare);
    }

    public static Dictionary<ushort, IFrameHandler> BuildCommandHandlers(
        Action<IEnumerable<uint>>? prepareAbilityChange = null,
        Action<byte, IEnumerable<uint>>? prepareAvatarCompound = null,
        Action<byte>? prepareAvatarCompoundMemory = null,
        Action<byte, uint, IEnumerable<uint>>? prepareAvatarDisassembly = null,
        Action<byte, IEnumerable<uint>>? prepareAvatarDrill = null,
        Action<IEnumerable<uint>>? prepareEmblemCompound = null,
        Action<byte, IEnumerable<uint>>? prepareUniqueAvatar = null)
        => new()
        {
            [Client110FestivalItemsPackets.AvatarDyeOpcode] = new AvatarDye490Handler(),
            [Client110FestivalItemsPackets.AvatarAbilityChangeOpcode] = new AvatarAbilityChange451Handler(prepareAbilityChange),
            [99] = new AvatarCompound99Handler(prepareAvatarCompound, prepareAvatarCompoundMemory),
            [1787] = new UniqueAvatar1787Handler(prepareUniqueAvatar),
            [202] = new AvatarDisassembly202Handler(prepareAvatarDisassembly),
            [206] = new AvatarDrill206Handler(prepareAvatarDrill),
            [102] = new PetHatch102Handler(),
            [100] = new PetRename100Handler(),
            [LocalCardUpgradePackets.Opcode] = new CardUpgrade595Handler(),
            [256] = new EmblemCompound256Handler(prepareEmblemCompound),
            [LocalEmblemUpgradePackets.Opcode] = new EmblemUpgrade1788Handler(),
            [1650] = new RuneSynthesis1650Handler(),
            [LocalRuneSocketPackets.RerollOpcode] = new RuneReconfiguration1818Handler(),
            [501] = new CharacterRenameHandler(501),
            [135] = new CharacterRenameHandler(135),
            [StatDistributionTelemetryOpcode] = new StatDistributionTelemetryHandler()
        };

    // ======================== C490 装扮染色 ========================

    private sealed class AvatarDye490Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            (ushort Source, ushort Avatar) request;
            try { request = LocalAvatarDyePackets.Read(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, 490, packet.Sequence,
                    Client110FestivalItemsPackets.AvatarDyeRejected(19), token);
                return new("Client110AvatarDyeRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new LocalAvatarDyeCommand(packet.Sequence, request.Source, request.Avatar), token);
            var outcome = effect.Outcome as LocalAvatarDyeOutcome
                ?? throw new ProtocolException("Dye owner omitted its result");
            if (outcome.Result == LocalAvatarDyeStatus.LeaseLost)
                throw new ProtocolException("Dye account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (outcome.Result is LocalAvatarDyeStatus.Used or LocalAvatarDyeStatus.Replay)
            {
                if (outcome.Account.Selected is not { } character || outcome.Assets is not { } assets)
                    throw new ProtocolException("Dye omitted its committed character or inventory");
                var target = character.Gameplay.SpecialAssets.Items.Single(x => x.Location == 1 && x.Slot == request.Avatar);
                bodies.Add((1, 490, outcome.Result == LocalAvatarDyeStatus.Used
                    ? LocalAvatarDyePackets.Accepted(request.Avatar, target.Avatar!.Colors.AsSpan())
                    : Client110FestivalItemsPackets.AvatarDyeRejected(19)));
                bodies.Add((0, 13, Client110FestivalItemsModule.OrdinaryBagPacket188(assets)));
                bodies.Add((0, 13, Client110FestivalItemsModule.AvatarBagPacket188(character)));
            }
            else
            {
                bodies.Add((1, 490, Client110FestivalItemsPackets.AvatarDyeRejected(19)));
            }

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110AvatarDye" + outcome.Result, outcome.Reason);
        }
    }

    // ======================== C451 装扮属性变更 ========================

    private sealed class AvatarAbilityChange451Handler(Action<IEnumerable<uint>>? prepare) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            (ushort Source, uint SourceTemplate, ushort Avatar, uint AvatarTemplate, byte Ability) request;
            try { request = LocalAvatarAbilityChangePackets.Read(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, 451, packet.Sequence,
                    Client110FestivalItemsPackets.AvatarAbilityChangeRejected(19), token);
                return new("Client110AvatarAbilityChangeRejected", ex.Message);
            }

            if (prepare is not null
                && context.Session.Snapshot.Get<LocalAccountSnapshot>() is { Selected: { } ownedCharacter } account
                && LocalEntryRules.Owns(account, context.Session.Id)
                && context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } ownedAssets
                && ownedAssets.Current(account)
                && LocalItemRules.All(ownedAssets).Any(x => x.Location == 0 && x.Slot == request.Source && x.Template.TemplateId == request.SourceTemplate)
                && ownedCharacter.Gameplay.SpecialAssets.Items.Any(x => x.Location == 1 && x.Slot == request.Avatar && x.Template.TemplateId == request.AvatarTemplate))
            {
                try { prepare([request.SourceTemplate, request.AvatarTemplate]); }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    await Client110FestivalItemsModule.SendAckAsync(context, 451, packet.Sequence,
                        Client110FestivalItemsPackets.AvatarAbilityChangeRejected(19), token);
                    return new("Client110AvatarAbilityChangeRejected", ex.Message);
                }
            }

            var effect = await context.Session.SubmitAsync(
                new LocalAvatarAbilityChangeCommand(packet.Sequence, request.Source, request.SourceTemplate,
                    request.Avatar, request.AvatarTemplate, request.Ability), token);
            var outcome = effect.Outcome as LocalAvatarAbilityChangeOutcome
                ?? throw new ProtocolException("Avatar ability owner omitted its result");
            if (outcome.Result == LocalAvatarAbilityChangeStatus.LeaseLost)
                throw new ProtocolException("Avatar ability account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (outcome.Result is LocalAvatarAbilityChangeStatus.Used or LocalAvatarAbilityChangeStatus.Replay)
            {
                if (outcome.Account.Selected is not { } character || outcome.Assets is not { } assets)
                    throw new ProtocolException("Avatar ability omitted its committed character or inventory");
                bodies.Add((0, 13, Client110FestivalItemsModule.AvatarBagPacket188(character)));
                bodies.Add((1, 451, outcome.Result == LocalAvatarAbilityChangeStatus.Used
                    ? LocalAvatarAbilityChangePackets.Accepted(request.Avatar, request.Ability)
                    : Client110FestivalItemsPackets.AvatarAbilityChangeRejected(19)));
                bodies.Add((0, 13, Client110FestivalItemsModule.OrdinaryBagPacket188(assets)));
            }
            else
            {
                bodies.Add((1, 451, Client110FestivalItemsPackets.AvatarAbilityChangeRejected(19)));
            }

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110AvatarAbilityChange" + outcome.Result, outcome.Reason);
        }
    }

    // ======================== C99 装扮合成 ========================

    private sealed class AvatarCompound99Handler(
        Action<byte, IEnumerable<uint>>? prepare,
        Action<byte>? prepareMemory) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalAvatarCompoundRequest dto;
            try { dto = LocalAvatarCompoundPackets.Read(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, 99, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110AvatarCompoundRejected", ex.Message);
            }

            var request = new LocalAvatarCompoundCommand(packet.Sequence, dto.Source, dto.First, dto.FirstTemplate,
                dto.Second, dto.SecondTemplate, dto.Product, dto.Ability, dto.RandomStyle, dto.Kind);
            var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
            try
            {
                if (prepare is not null && account?.Selected is { } c)
                    await Task.Run(() => prepare(c.Job, [request.FirstTemplate, request.SecondTemplate]), token);
                if (prepareMemory is not null && account?.Selected is { } memoryCharacter
                    && context.Session.Snapshot.Get<LocalAssetsSnapshot>() is { } snapAssets
                    && LocalItemRules.All(snapAssets).Any(x => x.Location == 0 && x.Slot == request.Source && x.Template.TemplateId == 2683630))
                {
                    await Task.Run(() => prepareMemory(memoryCharacter.Job), token);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, 99, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110AvatarCompoundRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(request, token);
            var result = effect.Outcome as LocalAvatarCompoundOutcome
                ?? throw new ProtocolException("Compound owner omitted its result");
            if (result.Result == LocalAvatarCompoundStatus.LeaseLost)
                throw new ProtocolException("Compound account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (result.Result == LocalAvatarCompoundStatus.Used)
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                bodies.Add((1, 99, LocalAvatarCompoundPackets.Accepted(dto, result.Products.Select(x =>
                    new LocalAvatarCompoundProduct(x.Slot, x.Template.TemplateId,
                        LocalSpecialAssetsModule.AvatarRemainingSeconds(x, now), x.Attributes.Durability,
                        x.Avatar!.Sockets.ToArray(), x.Avatar.Colors.ToArray())).ToArray())));
            }
            else
            {
                bodies.Add((1, 99, Client110FestivalItemsPackets.Rejected3B(19)));
            }

            if (result.Result is LocalAvatarCompoundStatus.Used or LocalAvatarCompoundStatus.Replay)
            {
                var c = result.Account.Selected ?? throw new ProtocolException("Compound omitted committed character");
                var assets = result.Assets ?? throw new ProtocolException("Compound omitted committed bag");
                bodies.Add((0, 13, Client110FestivalItemsModule.OrdinaryBagPacket188(assets)));
                bodies.Add((0, 13, Client110FestivalItemsModule.AvatarBagPacket188(c)));
            }

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110AvatarCompound" + result.Result, result.Reason);
        }
    }

    // ======================== C1787 神器装扮升级/合成 ========================

    private sealed class UniqueAvatar1787Handler(Action<byte, IEnumerable<uint>>? prepare) : IFrameHandler
    {
        private static string FailureNotice(string? reason) => reason switch
        {
            "Unique avatar requires a ready town" => "请在城镇中使用神器装扮升级/合成功能。",
            "Unique crystal source is absent" or "Unique crystal quantity, identity or expiration changed"
                => "次元玄晶数量不足、已锁定或状态不可用。",
            "Unique avatar requires unlocked permanent PVF permitted materials"
                => "放入的装扮不满足升级/合成条件（需未锁定、永久且符合职业与合成规则）。",
            "Unique product part, clone type, season material or ability differs from PVF"
                => "目标神器装扮的部位、克隆类型、赛季材料或属性选项不匹配。",
            "Unique compound requires two different rare avatars of the same part"
                => "神器装扮合成需要放入两件不同且同部位的稀有装扮。",
            _ => "神器装扮升级/合成失败，请检查放入的装扮与材料后重试。"
        };

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalUniqueAvatarRequest dto;
            try { dto = LocalUniqueAvatarPackets.Read(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, 1787, packet.Sequence,
                    LocalUniqueAvatarPackets.Rejected(), token);
                return new("Client110UniqueAvatarRejected", ex.Message);
            }

            var request = new LocalUniqueAvatarCommand(packet.Sequence, dto.Mode, dto.Material, dto.First, dto.Second,
                dto.Target, dto.Product, dto.Ability, dto.Season);
            try
            {
                if (prepare is not null)
                {
                    var character = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected
                        ?? throw new InvalidDataException("Unique avatar has no selected character");
                    int[] slots = dto.Mode switch
                    {
                        0 => [dto.Target],
                        1 => [dto.Target, dto.First, dto.Second],
                        2 => [dto.First, dto.Second],
                        _ => []
                    };
                    var ids = character.Gameplay.SpecialAssets.Items
                        .Where(x => x.Location == 1 && slots.Contains(x.Slot))
                        .Select(x => x.Template.TemplateId)
                        .ToArray();
                    await Task.Run(() => prepare(character.Job, ids), token);
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence,
                [
                    (1, 1787, LocalUniqueAvatarPackets.Rejected()),
                    (0, LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(FailureNotice(ex.Message)))
                ], token);
                return new("Client110UniqueAvatarRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(request, token);
            var result = effect.Outcome as LocalUniqueAvatarOutcome
                ?? throw new ProtocolException("Unique avatar omitted its owner result");
            if (result.Result == LocalAvatarCompoundStatus.LeaseLost)
                throw new ProtocolException("Unique avatar owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, 1787, result.Result == LocalAvatarCompoundStatus.Used
                    ? LocalUniqueAvatarPackets.Accepted(result.Upgraded, result.Product,
                        result.Upgraded ? checked((uint)result.Ability) : result.Count)
                    : LocalUniqueAvatarPackets.Rejected())
            };
            if (result.Result is LocalAvatarCompoundStatus.Used or LocalAvatarCompoundStatus.Replay)
            {
                var c = result.Account.Selected ?? throw new ProtocolException("Unique avatar omitted committed character");
                var assets = result.Assets ?? throw new ProtocolException("Unique avatar omitted committed bag");
                bodies.Add((0, 1929, LocalUniqueAvatarPackets.Gauge(assets.UniqueAvatarGauge)));
                bodies.Add((0, 13, Client110FestivalItemsModule.OrdinaryBagPacket188(assets)));
                bodies.Add((0, 13, Client110FestivalItemsModule.AvatarBagPacket188(c)));
            }
            else
            {
                bodies.Add((0, LocalServerNoticePackets.Opcode, LocalServerNoticePackets.Announcement(FailureNotice(result.Reason))));
            }

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110UniqueAvatar" + result.Result, result.Reason);
        }
    }

    // ======================== C202 装扮分解 ========================

    private sealed class AvatarDisassembly202Handler(Action<byte, uint, IEnumerable<uint>>? prepare) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalAvatarDisassemblyRequest dto;
            try { dto = LocalAvatarDisassemblyPackets.Read(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, 202, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110AvatarDisassemblyRejected", ex.Message);
            }

            var request = new LocalAvatarDisassemblyCommand(packet.Sequence, dto.Slot, dto.Template);
            var snapshot = context.Session.Snapshot;
            var account = snapshot.Get<LocalAccountSnapshot>();
            var before = snapshot.Get<LocalAssetsSnapshot>();
            // A committed replay has no source avatar to prepare. The session
            // executor still checks the current owner and persisted revisions.
            bool knownReplay = snapshot.Get<LocalAvatarDisassemblyReplay>()?.Matches(account, before, request) == true;
            if (prepare is not null && !knownReplay)
            {
                try
                {
                    var c = account?.Selected
                        ?? throw new InvalidDataException("No disassembly character");
                    var target = c.Gameplay.SpecialAssets.Items.SingleOrDefault(
                        x => x.Location == 1 && x.Slot == dto.Slot && x.Template.TemplateId == dto.Template)
                        ?? throw new InvalidDataException("Disassembly target changed");
                    var emblems = new List<uint>();
                    if (target.Avatar is { } detail)
                    {
                        for (int at = 0; at + 6 <= detail.Sockets.Length; at += 6)
                        {
                            uint id = BinaryPrimitives.ReadUInt32LittleEndian(detail.Sockets.AsSpan(at + 2, 4));
                            if (id is not (0 or uint.MaxValue)) emblems.Add(id);
                        }
                    }
                    await Task.Run(() => prepare(c.Job, dto.Template, emblems), token);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    await Client110FestivalItemsModule.SendAckAsync(context, 202, packet.Sequence,
                        Client110FestivalItemsPackets.Rejected3B(19), token);
                    return new("Client110AvatarDisassemblyRejected", $"template={dto.Template}, slot={dto.Slot}, prepare={ex.Message}");
                }
            }

            var effect = await context.Session.SubmitAsync(request, token);
            var result = effect.Outcome as LocalAvatarDisassemblyOutcome
                ?? throw new ProtocolException("Disassembly owner omitted result");
            if (result.Result == LocalAvatarCompoundStatus.LeaseLost)
                throw new ProtocolException("Disassembly owner retired");

            byte[] ack = Client110FestivalItemsPackets.Rejected3B(19);
            if (result.Result == LocalAvatarCompoundStatus.Used)
            {
                var old = before ?? throw new ProtocolException("Disassembly omitted input inventory");
                var rewards = LocalAssetMutations.Granted(old, result.Assets!).Select(g =>
                {
                    var row = LocalItemRules.All(result.Assets!).Single(
                        x => x.Location == 0 && x.Slot == g.Slot && x.Template.TemplateId == g.TemplateId);
                    return (g.Slot, g.TemplateId, row.Count);
                }).ToArray();
                ack = LocalAvatarDisassemblyPackets.Accepted(dto.Slot, rewards);
            }

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)> { (1, 202, ack) };
            if (result.Result == LocalAvatarCompoundStatus.Used && before is not null && result.Assets is { } afterAssets)
            {
                // 110CN ACK202 (0x3f7af40) 原生在 0x3f7b29a 直接删除 sourceSlot 装扮并更新奖励槽。
                // 仅补发轻量 N14(list=0) 增量同步产出徽章槽，避免批量分解时重复灌发 17KB N13(list=0) + 9KB N13(list=1)
                // 全量重建背包导致客户端卡死、队列积压断线及后续批量 C202 目标失步。
                AppendOrdinaryBagDelta(bodies, before, afterAssets);
            }
            else if (result.Result is LocalAvatarCompoundStatus.Used or LocalAvatarCompoundStatus.Replay)
            {
                bodies.Add((0, 13, Client110FestivalItemsModule.OrdinaryBagPacket188(result.Assets!)));
                bodies.Add((0, 13, Client110FestivalItemsModule.AvatarBagPacket188(result.Account.Selected!)));
            }

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110AvatarDisassembly" + result.Result, result.Reason is null
                ? null : $"template={dto.Template}, slot={dto.Slot}, reason={result.Reason}");
        }
    }

    // ======================== C206 装扮打孔 ========================

    private sealed class AvatarDrill206Handler(Action<byte, IEnumerable<uint>>? prepare) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            (ushort Avatar, uint Template, ushort Source) request;
            try { request = LocalAvatarDrillPackets.Read(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, 206, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110AvatarDrillRejected", ex.Message);
            }

            if (prepare is not null)
            {
                try
                {
                    var character = context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected
                        ?? throw new InvalidDataException("Drill has no selected character");
                    if (!character.Gameplay.SpecialAssets.Items.Any(
                        x => x.Location == 1 && x.Slot == request.Avatar && x.Template.TemplateId == request.Template))
                        throw new InvalidDataException("Drill target no longer matches the selected avatar");
                    await Task.Run(() => prepare(character.Job, [request.Template]), token);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    await Client110FestivalItemsModule.SendAckAsync(context, 206, packet.Sequence,
                        Client110FestivalItemsPackets.Rejected3B(19), token);
                    return new("Client110AvatarDrillRejected", ex.Message);
                }
            }

            var effect = await context.Session.SubmitAsync(
                new LocalAvatarDrillCommand(packet.Sequence, request.Source, request.Avatar, request.Template), token);
            var outcome = effect.Outcome as LocalAvatarDrillOutcome
                ?? throw new ProtocolException("Drill owner omitted its result");
            if (outcome.Result == LocalAvatarDrillStatus.LeaseLost)
                throw new ProtocolException("Drill account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (outcome.Result is LocalAvatarDrillStatus.Used or LocalAvatarDrillStatus.Replay)
            {
                var character = outcome.Account.Selected ?? throw new ProtocolException("Drill omitted character");
                var assets = outcome.Assets ?? throw new ProtocolException("Drill omitted inventory");
                bodies.Add((0, 13, Client110FestivalItemsModule.AvatarBagPacket188(character)));
                bodies.Add((1, 206, outcome.Result == LocalAvatarDrillStatus.Used
                    ? LocalAvatarDrillPackets.Accepted(request.Avatar, request.Source)
                    : Client110FestivalItemsPackets.Rejected3B(19)));
                bodies.Add((0, 13, Client110FestivalItemsModule.OrdinaryBagPacket188(assets)));
            }
            else
            {
                bodies.Add((1, 206, Client110FestivalItemsPackets.Rejected3B(19)));
            }

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110AvatarDrill" + outcome.Result, outcome.Reason);
        }
    }

    // ======================== C102 宠物孵化 ========================

    private sealed class PetHatch102Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            (byte List, ushort Slot) request;
            try { request = LocalPetHatchPackets.Read(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, 102, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110PetHatchRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new LocalPetHatchCommand(packet.Sequence, request.List, request.Slot), token);
            var result = effect.Outcome as LocalPetHatchOutcome
                ?? throw new ProtocolException("Pet hatch owner omitted its outcome");
            if (result.Result == LocalPetHatchStatus.LeaseLost)
                throw new ProtocolException("Pet hatch owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, 102, result.Result == LocalPetHatchStatus.Hatched
                    ? LocalPetHatchPackets.Accepted()
                    : Client110FestivalItemsPackets.Rejected3B(19))
            };
            if (result.Result is LocalPetHatchStatus.Hatched or LocalPetHatchStatus.Replay)
            {
                var character = result.Account.Selected ?? throw new ProtocolException("Pet hatch omitted character");
                var assets = result.Assets ?? throw new ProtocolException("Pet hatch omitted inventory");
                bodies.Add((0, 13, Client110FestivalItemsModule.PetBagPacket188(character, assets)));
                bodies.Add((0, 105, Client110FestivalItemsModule.CreaturesPacket(character.Gameplay.SpecialAssets, context.PetNames)));
            }

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110PetHatch" + result.Result, result.Reason);
        }
    }

    // ======================== C100 宠物改名 ========================

    private sealed class PetRename100Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            (ushort Slot, byte Kind, string Name) request;
            try { request = LocalPetRenamePackets.Read(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, 100, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110PetRenameRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(
                new LocalPetRenameCommand(packet.Sequence, request.Slot, request.Kind, request.Name), token);
            var result = effect.Outcome as LocalPetRenameOutcome
                ?? throw new ProtocolException("Pet rename owner omitted its outcome");
            if (result.Result == LocalPetRenameStatus.LeaseLost)
                throw new ProtocolException("Pet rename owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, 100, result.Result == LocalPetRenameStatus.Used
                    ? LocalPetRenamePackets.Accepted(request.Slot)
                    : Client110FestivalItemsPackets.Rejected3B(19))
            };
            if (result.Result is LocalPetRenameStatus.Used or LocalPetRenameStatus.Replay)
            {
                var character = result.Account.Selected ?? throw new ProtocolException("Pet rename omitted character");
                var assets = result.Assets ?? throw new ProtocolException("Pet rename omitted inventory");
                var pet = character.Gameplay.SpecialAssets.Items.Single(x => x.Location == 3 && x.Slot == 26);
                bodies.Add((0, 101, LocalPetRenamePackets.Renamed(character.Id, pet.Pet!.Name)));
                bodies.Add((0, 105, Client110FestivalItemsModule.CreaturesPacket(character.Gameplay.SpecialAssets, context.PetNames)));
                bodies.Add((0, 13, Client110FestivalItemsModule.PetBagPacket188(character, assets)));
            }

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110PetRename" + result.Result, result.Reason);
        }
    }

    // ======================== C595 卡片升级 (110CN 8B ACK595) ========================

    private sealed class CardUpgrade595Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalCardUpgradeRequest request;
            try { request = LocalCardUpgradePackets.Read(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, LocalCardUpgradePackets.Opcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(22), token);
                return new("Client110CardUpgradeRejected", ex.Message);
            }

            if (context.NativeRequestIsNew == false)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, LocalCardUpgradePackets.Opcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(22), token);
                return new("Client110CardUpgradeRejected", "Old native card upgrade request");
            }

            var effect = await context.Session.SubmitAsync(
                new LocalCardUpgradeCommand(packet.Sequence, request.TargetSlot, request.MaterialSlots), token);
            var outcome = effect.Outcome as LocalCardUpgradeOutcome
                ?? throw new ProtocolException("Card upgrade owner omitted its result");
            if (outcome.LeaseLost)
                throw new ProtocolException("Card upgrade account owner was retired");

            if (outcome.Plan is not { } plan || outcome.Assets is not { } next || outcome.Before is not { } before)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, LocalCardUpgradePackets.Opcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(22), token);
                return new("Client110CardUpgradeRejected", outcome.Reason ?? "Card upgrade refused");
            }

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, LocalCardUpgradePackets.Opcode,
                    Client110FestivalItemsPackets.CardUpgradeAccepted8(plan.Upgraded, plan.TemplateId, plan.Level))
            };

            var slots = request.MaterialSlots.Append(request.TargetSlot).Append(plan.ResultSlot).Distinct().Order().ToArray();
            var oldRows = before.Items.Where(row => row.Location == 0 && slots.Contains(row.Slot)).ToDictionary(row => row.Slot);
            var newRows = next.Items.Where(row => row.Location == 0 && slots.Contains(row.Slot)).ToDictionary(row => row.Slot);
            var changes = slots.Where(slot => newRows.TryGetValue(slot, out var row)
                && (!oldRows.TryGetValue(slot, out var prior) || !LocalItemRules.Same(prior, row))).ToArray();

            if (plan.Upgraded && oldRows.TryGetValue(plan.ResultSlot, out var oldResult)
                && (oldResult.InstanceId != newRows[plan.ResultSlot].InstanceId
                    || oldResult.Attributes.EnchantUpgradeCount != plan.Level))
            {
                bodies.Add((0, 14, Client110AssetsPackets.OrdinaryBagDelta(0, [], [plan.ResultSlot])));
            }

            bodies.Add((0, 14, Client110AssetsPackets.OrdinaryBagDelta(0,
                changes.Select(slot => LocalAssetsModule.ItemView(newRows[slot])).ToArray(),
                oldRows.Keys.Except(newRows.Keys).Order().ToArray())));

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110CardUpgrade" + outcome.Status);
        }
    }

    // ======================== C256 徽章合成 ========================

    private sealed class EmblemCompound256Handler(Action<IEnumerable<uint>>? prepare) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            ImmutableArray<LocalEmblemCompoundRow> rows;
            try { rows = LocalEmblemCompoundPackets.Read(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, 256, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110EmblemCompoundRejected", ex.Message);
            }

            if (prepare is not null)
            {
                try
                {
                    var assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>()
                        ?? throw new InvalidDataException("No compound inventory");
                    var inventory = LocalItemRules.All(assets).ToArray();
                    foreach (var row in rows)
                    {
                        if (!inventory.Any(i => i.Location == 0 && i.Slot == row.Slot && i.Template.TemplateId == row.Template))
                            throw new InvalidDataException("Emblem source changed");
                    }
                    await Task.Run(() => prepare(rows.Select(r => r.Template)), token);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException)
                {
                    await Client110FestivalItemsModule.SendAckAsync(context, 256, packet.Sequence,
                        Client110FestivalItemsPackets.Rejected3B(19), token);
                    return new("Client110EmblemCompoundRejected", ex.Message);
                }
            }

            var before = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            int guildEmblemBonusBps = context.Client110Bridge
                && Client110GuildRuntimeBridge.GuildExtStore is { } guildExt
                && context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is { Gameplay.Guild: { Id: > 0 } guild } ch
                ? guildExt.GetActiveEmblemCompoundBonusBasisPoints(guild.Id, ch.Id, DateTimeOffset.UtcNow)
                : 0;
            var effect = await context.Session.SubmitAsync(new LocalEmblemCompoundCommand(
                packet.Sequence,
                rows.Select(r => new LocalEmblemCompoundInput(r.Slot, r.Template)).ToImmutableArray(),
                guildEmblemBonusBps), token);
            var result = effect.Outcome as LocalEmblemCompoundOutcome
                ?? throw new ProtocolException("Compound owner omitted its result");
            if (result.Result == LocalAvatarCompoundStatus.LeaseLost)
                throw new ProtocolException("Compound owner retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, 256, result.Result == LocalAvatarCompoundStatus.Used
                    ? LocalEmblemCompoundPackets.Accepted(result.Rewards.Select(g => (g.Template, g.Count)))
                    : Client110FestivalItemsPackets.Rejected3B(19))
            };
            if (result.Result == LocalAvatarCompoundStatus.Used && before is not null && result.Assets is { } savedUsed)
                AppendOrdinaryBagDelta(bodies, before, savedUsed);
            else if (result.Result is LocalAvatarCompoundStatus.Used or LocalAvatarCompoundStatus.Replay && result.Assets is { } saved)
                bodies.Add((0, 13, Client110FestivalItemsModule.OrdinaryBagPacket188(saved)));

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110EmblemCompound" + result.Result, result.Reason);
        }
    }

    private static void AppendOrdinaryBagDelta(
        List<(byte Class, ushort Opcode, byte[] Body)> bodies,
        LocalAssetsSnapshot before,
        LocalAssetsSnapshot after)
    {
        var oldRows = LocalItemRules.All(before)
            .Where(row => row.Location == 0)
            .ToDictionary(row => row.Slot);
        var newRows = LocalItemRules.All(after)
            .Where(row => row.Location == 0)
            .ToDictionary(row => row.Slot);

        var replacedTemplateSlots = new List<ushort>();
        var updates = new List<LocalBagItemView>();
        foreach (var (slot, row) in newRows.OrderBy(kv => kv.Key))
        {
            if (oldRows.TryGetValue(slot, out var prior))
            {
                if (LocalItemRules.Same(prior, row))
                    continue;
                if (prior.Template.TemplateId != row.Template.TemplateId)
                    replacedTemplateSlots.Add(slot);
            }
            updates.Add(LocalAssetsModule.ItemView(row));
        }

        var removed = oldRows.Keys
            .Where(slot => !newRows.ContainsKey(slot))
            .Order()
            .ToArray();

        if (replacedTemplateSlots.Count > 0)
            bodies.Add((0, 14, Client110AssetsPackets.OrdinaryBagDelta(0, [], replacedTemplateSlots)));
        if (updates.Count > 0 || removed.Length > 0)
            bodies.Add((0, 14, Client110AssetsPackets.OrdinaryBagDelta(0, updates, removed)));
    }

    // ======================== C1788 灿烂徽章升级 ========================

    private sealed class EmblemUpgrade1788Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalEmblemUpgradeRequest request;
            try { request = LocalEmblemUpgradePackets.Read(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, LocalEmblemUpgradePackets.Opcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110EmblemUpgradeRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalEmblemUpgradeCommand(
                packet.Sequence, request.TargetSlot, request.Socket, request.MaterialSlot, request.TicketSlot), token);
            var outcome = effect.Outcome as LocalEmblemUpgradeOutcome
                ?? throw new ProtocolException("Emblem upgrade owner omitted its result");
            if (outcome.Result == LocalEmblemUpgradeStatus.LeaseLost)
                throw new ProtocolException("Emblem upgrade account owner is retired");

            bool success = outcome.Result == LocalEmblemUpgradeStatus.Used && outcome.Assets is not null;
            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (success)
                bodies.Add((0, 13, Client110FestivalItemsModule.OrdinaryBagPacket188(outcome.Assets!)));
            bodies.Add((1, LocalEmblemUpgradePackets.Opcode, success
                ? LocalEmblemUpgradePackets.Accepted(outcome.TargetSlot)
                : Client110FestivalItemsPackets.Rejected3B(19)));

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110EmblemUpgrade" + outcome.Result, outcome.Reason);
        }
    }

    // ======================== C1650 护石/符文合成 ========================

    private sealed class RuneSynthesis1650Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalRuneSynthesisRequest r;
            try { r = LocalRuneSynthesisPackets.Read(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, 1650, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110RuneSynthesisRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(new LocalRuneSynthesisCommand(
                packet.Sequence, r.Group, r.Mode, r.Count, r.Rarity, r.Slots, r.TicketTemplate, r.TicketSlot)
            {
                NativeRequestPosition = context.NativeRequestPosition,
                NativeRequestIsNew = context.NativeRequestIsNew
            }, token);
            var result = effect.Outcome as LocalRuneSynthesisOutcome
                ?? throw new ProtocolException("Rune synthesis owner omitted its result");
            if (result.Result == LocalAvatarCompoundStatus.LeaseLost)
                throw new ProtocolException("Rune synthesis owner retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (result.Result is LocalAvatarCompoundStatus.Used or LocalAvatarCompoundStatus.Replay)
            {
                var c = result.Account.Selected ?? throw new ProtocolException("Rune synthesis omitted character");
                var assets = result.Assets ?? throw new ProtocolException("Rune synthesis omitted wallet");
                var replay = result.Replay ?? throw new ProtocolException("Rune synthesis omitted reward");
                bodies.Add((0, 14, r.TicketTemplate == 0
                    ? Client110FestivalItemsPackets.OrdinaryBagDeltaWithWallet188(Client110FestivalItemsModule.ClampGoldU32(assets.Gold), [])
                    : Client110FestivalItemsModule.ConsumableSlotDelta188(assets, r.TicketSlot)));
                bodies.Add((0, 13, Client110FestivalItemsModule.RuneBagPacket188(c)));
                bodies.Add((0, 14, Client110FestivalItemsModule.RuneWornPacket188(c)));
                bodies.Add((1, 1650, LocalRuneSynthesisPackets.Accepted(replay.Slot, replay.Template, replay.Upgraded)));
            }
            else
            {
                bodies.Add((1, 1650, Client110FestivalItemsPackets.Rejected3B(19)));
            }

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110RuneSynthesis" + result.Result, result.Reason);
        }
    }

    // ======================== C1818 护石槽位重调 ========================

    private sealed class RuneReconfiguration1818Handler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            LocalTalismanRerollRequest request;
            try { request = LocalRuneSocketPackets.ReadReroll(packet.Body); }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, LocalRuneSocketPackets.RerollOpcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(19), token);
                return new("Client110RuneReconfigurationRejected", ex.Message);
            }

            var command = new LocalTalismanRerollCommand(packet.Sequence, request.SourceSlot, request.TargetSlot, request.TargetTemplate);
            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalRuneReconfigurationOutcome
                ?? throw new ProtocolException("Talisman reconfiguration owner omitted its result");
            if (outcome.Result == LocalRuneReconfigurationStatus.LeaseLost)
                throw new ProtocolException("Talisman reconfiguration account owner is retired");

            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>();
            if (outcome.Result is LocalRuneReconfigurationStatus.Used or LocalRuneReconfigurationStatus.Replay)
            {
                var character = outcome.Account.Selected ?? throw new ProtocolException("Talisman reconfiguration omitted character");
                var assets = outcome.Assets ?? throw new ProtocolException("Talisman reconfiguration omitted inventory");
                var target = character.Gameplay.SpecialAssets.Items.Single(row => row.Location == 46 && row.Slot == command.TargetSlot);
                bodies.Add((0, 14, Client110FestivalItemsModule.ConsumableSlotDelta188(assets, command.SourceSlot)));
                bodies.Add((0, 14, Client110FestivalItemsPackets.RuneBagUpdate46_188(LocalSpecialAssetsModule.ItemView(target))));
                bodies.Add((1, LocalRuneSocketPackets.RerollOpcode, LocalRuneSocketPackets.RerollAccepted()));
            }
            else
            {
                bodies.Add((1, LocalRuneSocketPackets.RerollOpcode, Client110FestivalItemsPackets.Rejected3B(19)));
            }

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110RuneReconfiguration" + outcome.Result, outcome.Reason);
        }
    }

    // ======================== C501 / C135 角色改名 ========================

    private sealed class CharacterRenameHandler(ushort opcode) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            ushort sourceSlot = 0;
            SessionCommand command;
            try
            {
                if (opcode == 501)
                {
                    sourceSlot = LocalCharacterRenamePackets.ReadActivate(packet.Body);
                    command = new LocalCharacterRenameActivateCommand(packet.Sequence, sourceSlot);
                }
                else
                {
                    var request = LocalCharacterRenamePackets.ReadRename(packet.Body);
                    command = new LocalCharacterRenameCommand(packet.Sequence, request.Index, request.OldName, request.NewName, request.Reason);
                }
            }
            catch (ProtocolException ex)
            {
                await Client110FestivalItemsModule.SendAckAsync(context, opcode, packet.Sequence,
                    Client110FestivalItemsPackets.Rejected3B(opcode == 135 ? (ushort)2 : (ushort)19), token);
                return new("Client110CharacterRenameRejected", ex.Message);
            }

            var effect = await context.Session.SubmitAsync(command, token);
            var outcome = effect.Outcome as LocalCharacterRenameOutcome
                ?? throw new ProtocolException("Character rename owner omitted its outcome");
            if (outcome.Result == LocalCharacterRenameStatus.LeaseLost)
                throw new ProtocolException("Character rename owner has retired");

            bool ok = outcome.Result is LocalCharacterRenameStatus.Activated or LocalCharacterRenameStatus.Changed;
            var bodies = new List<(byte Class, ushort Opcode, byte[] Body)>
            {
                (1, opcode, ok
                    ? LocalCharacterRenamePackets.Accepted()
                    : LocalCharacterRenamePackets.Rejected(outcome.Result == LocalCharacterRenameStatus.NameTaken
                        ? (ushort)20 : opcode == 135 ? (ushort)2 : (ushort)19))
            };
            if (opcode == 501 && ok && outcome.Assets is { } assets)
                bodies.Add((0, 14, Client110FestivalItemsModule.ConsumableSlotDelta188(assets, sourceSlot)));

            await Client110FestivalItemsModule.SendAllAsync(context, packet.Sequence, bodies, token);
            return new("Client110CharacterRename" + outcome.Result, outcome.Reason);
        }
    }

    // ======================== C1302 属性分布遥测 (单向静默吸收) ========================

    private sealed class StatDistributionTelemetryHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            await context.RecordResultAsync("Client110StatDistributionObserved", JsonSerializer.Serialize(new
            {
                Length = packet.Body.Length
            }));
            return new("Client110StatDistributionObserved");
        }
    }
}

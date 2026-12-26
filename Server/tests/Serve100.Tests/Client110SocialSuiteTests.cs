using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110SocialSuiteTests
{
    private static readonly Encoding Gb18030 = CreateGb18030();
    private static readonly string ResourceHash = new('B', 64);

    private static readonly string[] StatKeys =
    [
        "hp_max", "mp_max", "strength", "vitality", "intelligence", "spirit",
        "fire_resistance", "water_resistance", "dark_resistance", "light_resistance",
        "inventory_limit", "hp_regen_speed", "mp_regen_speed", "move_speed",
        "attack_speed", "cast_speed", "hit_recovery", "jump_power", "weight"
    ];

    private static readonly LocalCharacterStats DefaultStats = new(
        StatKeys.ToImmutableDictionary(static key => key, static key => key == "inventory_limit" ? 10000L : 100L));

    private static Encoding CreateGb18030()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN B138 social party status skips a member joining during the echo",()=>CommunityStatusFlow(false,StatusInterleave.LateJoin));
        yield return ("110CN B138 social party status queue expires on leave and rejoin",()=>CommunityStatusFlow(false,StatusInterleave.Rejoin));
        yield return ("110CN B138 social party status keeps original members through a settings edit",()=>CommunityStatusFlow(false,StatusInterleave.Settings));
        yield return ("110CN B118 social entry status does not expose a former friend after removal",()=>CommunityStatusFlow(true,StatusInterleave.EntryRemove));
        yield return ("110CN B118 social entry status still shows a retained friend after a save",()=>CommunityStatusFlow(true,StatusInterleave.EntrySave));
        yield return ("110CN B117 social direct status acknowledgement stops after a reselection during echo",()=>CommunityStatusFlow(false,StatusInterleave.DirectReselect));
        yield return ("110CN B117 social direct status acknowledgement survives an ordinary save",()=>CommunityStatusFlow(false,StatusInterleave.DirectSave));
        yield return ("110CN B117 social delayed status echo and acknowledgement do not follow a reselected character",()=>CommunityStatusFlow(false,StatusInterleave.EchoReselect));
        yield return ("110CN B117 social delayed status echo and acknowledgement survive ordinary saves",()=>CommunityStatusFlow(false,StatusInterleave.EchoSave));
        yield return ("110CN B116 social queued status change cannot apply to a fresh selection",()=>CommunityStatusFlow(false,StatusInterleave.QueuedReselect));
        yield return ("110CN B116 social queued status change tolerates a normal save",()=>CommunityStatusFlow(false,StatusInterleave.QueuedSave));
        yield return ("110CN B49 social status echo cannot bind an old name to a different selected sender",()=>CommunityStatusFlow(false,StatusInterleave.Sender));
        yield return ("110CN B49 social status echo cannot follow a reselected viewer",()=>CommunityStatusFlow(true,StatusInterleave.Viewer));
        yield return ("110CN B49 social status queue cannot reuse the old guild roster after both players transfer",()=>CommunityStatusFlow(false,StatusInterleave.Guild));
        yield return ("110CN B49 social status keeps an independent friend relationship after a guild change",()=>CommunityStatusFlow(true,StatusInterleave.Guild));
        yield return ("110CN B49 social status keeps the original viewer across a regular revision",()=>CommunityStatusFlow(false,StatusInterleave.Revision));
        yield return ("110CN B49 social status guild roster reads a fresh sender revision without switching selections",()=>CommunityStatusFlow(false,StatusInterleave.SenderRevision));
        yield return ("110CN C1709 owns selected-character status and projects only the authorized N1742 audience",()=>CommunityStatusFlow(false));
        yield return ("110CN one-way friends receive N1742 without reciprocal or stranger status leakage",()=>CommunityStatusFlow(true));
        yield return ("110CN Social Codec trims trade C10(11B)/C24(1B), party C10(13/15B), batch mail C315, auction and guild C2S padding", SocialCodecTrimmingSuite);
        yield return ("110CN N2 Mode 3 inspect layout emits 67B header (+0x00 advLevel, +0x1b fame), Mode1 worn block, +8B after NameTag and tail", InspectMode3FullLayout);
        yield return ("110CN N2 Mode 0 inspect header carries account gems and medal and Mode 3 carries crystal contract and active collect box", InspectMode0FlagAndCrystalContract);
        yield return ("110CN peer Mode3 projection uses target collect box and active crystal contract selection", PeerMode3UsesTargetBoxAndCrystalContract);
        yield return ("110CN Chat full channels: private N65 (online/offline), guild N65, standard megaphone N118 + 188B N14, and linked N356/N357/N358", ChatAllChannelsAndMegaphones);
        yield return ("110CN Player trade 188B N15 offer/gold/remove layouts and C10/C24 decoding preserve 100-cap 153B isolation", Trade188And153Isolation);
        yield return ("110CN Guild wire protocols: N70 -5B, ACK261/N237 188B cargo, N59 -1B while keeping 100-cap intact", Guild110WireLayouts);
        yield return ("110CN Auction wire protocols: 186B ItemDisplay, 264B Search/MineRow (+252 avg), 38B C183, C186/C187, 212-edge tree & 4MiB catalog budget", Auction110WireAndCategoryTree);
    }

    private static byte[] PadToBlock(ushort opcode, byte[] logical)
    {
        int bs = Client110PacketCrypto.BlockSize(opcode);
        int rem = logical.Length % bs;
        if (rem == 0) return logical;
        byte[] padded = new byte[logical.Length + (bs - rem)];
        logical.CopyTo(padded, 0);
        return padded;
    }

    private static byte[] DStr(string text)
        => new PacketWriter().Block(Gb18030.GetBytes(text)).Bytes();

    private static Task SocialCodecTrimmingSuite()
    {
        // Trade C10 mode=1 (11B, bs=4 -> padded 12B) & C24 (1B, bs=4 -> padded 4B)
        byte[] c10Trade = new PacketWriter(11).U16(42).U8(1).U32(5000).U32(0x12345678).Bytes();
        Check.Bytes(c10Trade, Client110PacketCodec.TrimKnownC2SPadding(1, 10, PadToBlock(10, c10Trade)));
        var parsedTradeInvite = LocalPlayerTradePackets.ReadInvite(c10Trade);
        Check.Equal((ushort)42, parsedTradeInvite.TargetId);
        Check.Equal((byte)1, parsedTradeInvite.Mode);

        // Party C10 mode=0 non-zero 15B (bs=4 -> padded 16B) and legacy 13B (padded 16B)
        byte[] c10Party15 = new PacketWriter(15).U16(7).U8(0).U32(1).U32(0x11223344).U32(0x55667788).Bytes();
        byte[] trimmedParty15 = Client110PacketCodec.TrimKnownC2SPadding(1, 10, PadToBlock(10, c10Party15));
        Check.Bytes(c10Party15, trimmedParty15);
        var partyInvite15 = Client110PartyPackets.ReadInvite110(trimmedParty15);
        Check.Equal((ushort)7, partyInvite15.Target);
        Check.Equal((byte)0, partyInvite15.Kind);

        byte[] c24 = [5];
        Check.Bytes(c24, Client110PacketCodec.TrimKnownC2SPadding(1, 24, PadToBlock(24, c24)));

        // Multi-attachment mail C315 (slot 7, bs=8)
        byte[] c315 = new PacketWriter()
            .Raw(DStr("收件人"))
            .U32(1000)
            .U8(2)
            .U8(0).U16(3).U32(10001).U32(1)
            .U8(0).U16(4).U32(10002).U32(2)
            .Raw(DStr("测试多附件"))
            .U32(0)
            .U8(1)
            .Bytes();
        Check.Bytes(c315, Client110PacketCodec.TrimKnownC2SPadding(1, 315, PadToBlock(315, c315)));

        // Auction C182..189, C334, C284, C1837..1842
        byte[] c182Sub0 = new byte[13]; c182Sub0[0] = 0; c182Sub0[1] = 1;
        Check.Bytes(c182Sub0, Client110PacketCodec.TrimKnownC2SPadding(1, 182, PadToBlock(182, c182Sub0)));
        byte[] c182Sub1 = new byte[6]; c182Sub1[0] = 1; c182Sub1[1] = 2;
        Check.Bytes(c182Sub1, Client110PacketCodec.TrimKnownC2SPadding(1, 182, PadToBlock(182, c182Sub1)));

        byte[] c183Sub0 = new byte[38]; c183Sub0[0] = 0; c183Sub0[37] = 1;
        Check.Bytes(c183Sub0, Client110PacketCodec.TrimKnownC2SPadding(1, 183, PadToBlock(183, c183Sub0)));
        byte[] c183Sub1 = new byte[28]; c183Sub1[0] = 1; c183Sub1[4] = 9;
        Check.Bytes(c183Sub1, Client110PacketCodec.TrimKnownC2SPadding(1, 183, PadToBlock(183, c183Sub1)));

        byte[] c184 = new byte[9]; c184[8] = 1;
        Check.Bytes(c184, Client110PacketCodec.TrimKnownC2SPadding(1, 184, PadToBlock(184, c184)));
        byte[] c185 = new byte[17]; c185[16] = 2;
        Check.Bytes(c185, Client110PacketCodec.TrimKnownC2SPadding(1, 185, PadToBlock(185, c185)));
        byte[] c187Sub0 = new byte[251]; c187Sub0[0] = 0; c187Sub0[250] = 0x0e;
        Check.Bytes(c187Sub0, Client110PacketCodec.TrimKnownC2SPadding(1, 187, PadToBlock(187, c187Sub0)));
        byte[] c188 = [0];
        Check.Bytes(c188, Client110PacketCodec.TrimKnownC2SPadding(1, 188, PadToBlock(188, c188)));
        byte[] c189 = [0];
        Check.Bytes(c189, Client110PacketCodec.TrimKnownC2SPadding(1, 189, PadToBlock(189, c189)));
        byte[] c334 = new byte[20]; c334[19] = 3;
        Check.Bytes(c334, Client110PacketCodec.TrimKnownC2SPadding(1, 334, PadToBlock(334, c334)));

        byte[] c186Sub0 = new PacketWriter()
            .U8(0).I32(0).U8(0).U8(31).U8(1).U16(51017)
            .I32(10001).I32(-1)
            .U16(0).U16(0).U16(0)
            .U8(0).U8(8).U8(3)
            .Raw(new byte[168])
            .I32(0).I32(int.MaxValue).Raw(new byte[48]).U8(0xFF).U32(0).U8(0x0e)
            .Raw(DStr("无影剑"))
            .Bytes();
        Check.Bytes(c186Sub0, Client110PacketCodec.TrimKnownC2SPadding(1, 186, PadToBlock(186, c186Sub0)));

        byte[] c1841 = new byte[61 + 8 * 2]; c1841[0] = 2;
        Check.Bytes(c1841, Client110PacketCodec.TrimKnownC2SPadding(1, 1841, PadToBlock(1841, c1841)));
        byte[] c1842 = new byte[65]; c1842[64] = 1;
        Check.Bytes(c1842, Client110PacketCodec.TrimKnownC2SPadding(1, 1842, PadToBlock(1842, c1842)));

        // Guild 24 C2S opcodes spot-check across fixed and DSTR shapes
        byte[] c68 = new PacketWriter(4).U32(1).Bytes();
        Check.Bytes(c68, Client110PacketCodec.TrimKnownC2SPadding(1, 68, PadToBlock(68, c68)));
        byte[] c126 = new PacketWriter().U8(1).Raw(DStr("副会长")).U8(2).Bytes();
        Check.Bytes(c126, Client110PacketCodec.TrimKnownC2SPadding(1, 126, PadToBlock(126, c126)));
        byte[] c151 = new PacketWriter().U8(1).Raw(DStr("新人")).Bytes();
        Check.Bytes(c151, Client110PacketCodec.TrimKnownC2SPadding(1, 151, PadToBlock(151, c151)));
        byte[] c152 = [1];
        Check.Bytes(c152, Client110PacketCodec.TrimKnownC2SPadding(1, 152, PadToBlock(152, c152)));
        byte[] c153Self = new PacketWriter().U8(0).U32(0).Bytes();
        Check.Bytes(c153Self, Client110PacketCodec.TrimKnownC2SPadding(1, 153, PadToBlock(153, c153Self)));
        byte[] c247 = new byte[13]; c247[12] = 4;
        Check.Bytes(c247, Client110PacketCodec.TrimKnownC2SPadding(1, 247, PadToBlock(247, c247)));
        byte[] c248 = new byte[11]; c248[10] = 0;
        Check.Bytes(c248, Client110PacketCodec.TrimKnownC2SPadding(1, 248, PadToBlock(248, c248)));
        byte[] c249 = new byte[12]; c249[11] = 1;
        Check.Bytes(c249, Client110PacketCodec.TrimKnownC2SPadding(1, 249, PadToBlock(249, c249)));
        byte[] c348 = new PacketWriter().Raw(DStr("冒险公会")).Raw(DStr("申请加入")).Bytes();
        Check.Bytes(c348, Client110PacketCodec.TrimKnownC2SPadding(1, 348, PadToBlock(348, c348)));
        byte[] c350 = new PacketWriter(5).U32(99).U8(1).Bytes();
        Check.Bytes(c350, Client110PacketCodec.TrimKnownC2SPadding(1, 350, PadToBlock(350, c350)));
        byte[] c732 = new PacketWriter().U32(1).Raw(DStr("招收活跃玩家")).U8(0).U32(7).U8(1).Bytes();
        Check.Bytes(c732, Client110PacketCodec.TrimKnownC2SPadding(1, 732, PadToBlock(732, c732)));
        byte[] c733 = new PacketWriter().U8(1).Raw(DStr("见证人")).Bytes();
        Check.Bytes(c733, Client110PacketCodec.TrimKnownC2SPadding(1, 733, PadToBlock(733, c733)));
        byte[] c737 = new PacketWriter().Raw(DStr("冒险公会")).U32(12).Bytes();
        Check.Bytes(c737, Client110PacketCodec.TrimKnownC2SPadding(1, 737, PadToBlock(737, c737)));
        byte[] c753 = new PacketWriter(4).U32(16).Bytes();
        Check.Bytes(c753, Client110PacketCodec.TrimKnownC2SPadding(1, 753, PadToBlock(753, c753)));
        byte[] c1445Mode2 = new PacketWriter(6).U8(2).U32(0).U8(1).Bytes();
        Check.Bytes(c1445Mode2, Client110PacketCodec.TrimKnownC2SPadding(1, 1445, PadToBlock(1445, c1445Mode2)));
        byte[] c1445Mode0 = new PacketWriter().U8(0).Raw(DStr("公会")).Bytes();
        Check.Bytes(c1445Mode0, Client110PacketCodec.TrimKnownC2SPadding(1, 1445, PadToBlock(1445, c1445Mode0)));
        byte[] c1762 = new byte[69]; c1762[13] = 2;
        Check.Bytes(c1762, Client110PacketCodec.TrimKnownC2SPadding(1, 1762, PadToBlock(1762, c1762)));

        return Task.CompletedTask;
    }

    private static Task InspectMode3FullLayout()
    {
        var hero = new LocalCharacter(
            88, 0, "剑魂测试", 0, 110, 1700000000u, 1, DefaultStats, 38, 0, 500, 200, 5, 3, ResourceHash)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                Skills = [new(321, 12, 0), new(197, 4, 1)],
                SkillStyles = new(1, new([new(197, 6, 0)], 0, 0)),
                Progression = LocalProgressionState.Empty with { Hp = 100, Mp = 100 }
            }
        };
        var view = LocalEntryModule.View(hero) with
        {
            ServerGroup = 1,
            Channel = 19,
            AdventureLevel = 35,
            Fame = 45678,
            PersonalPowerWarPoints = 999
        };
        var singlePage = view with { SkillStyle = 255, Skills = [new(0, 197, 9)], SecondSkills = null };
        var singleBody = Client110EntryPackets.Mode3(singlePage);
        Check.Equal(byte.MaxValue, singleBody[5 + Client110EntryPackets.Mode3CrystalContractOffset]);
        Check.Bytes([9, 9], singleBody.AsSpan(5 + 0x0b, 2).ToArray());
        Check.Bytes([255, 1, 197, 0, 9, 1, 197, 0, 9], singleBody.AsSpan(210, 9).ToArray());
        Check.Bytes([0, 0], singleBody[^2..]);

        byte[] body = Client110EntryPackets.Mode3(view with { CrystalContractSelection = 2 }, new(13, [1234u, 4567u]));
        var self = Client110EntryPackets.Mode1(view);
        Check.Equal(byte.MaxValue, self[5 + Client110EntryPackets.Mode1CrystalContractOffset]);
        Check.Equal((byte)2, Client110EntryPackets.Mode1(view with { CrystalContractSelection = 2 })[5 + Client110EntryPackets.Mode1CrystalContractOffset]);
        Check.Bytes([6, 4], self.AsSpan(5 + 0x13, 2).ToArray());
        Check.Bytes([6, 4], body.AsSpan(5 + 0x0b, 2).ToArray());
        var reader = new PacketReader(body);
        Check.Equal((byte)3, reader.U8());
        Check.Equal((ushort)1, reader.U16());
        Check.Equal((byte)1, reader.U8());
        Check.Equal((byte)19, reader.U8());
        var header67 = reader.Raw(Client110EntryPackets.Mode3HeaderBytes);
        Check.Equal(35u, BinaryPrimitives.ReadUInt32LittleEndian(header67.Slice(Client110EntryPackets.Mode3AdventureLevelOffset, 4)));
        Check.Equal((byte)2, header67[Client110EntryPackets.Mode3CrystalContractOffset]);
        Check.Equal(45678u, BinaryPrimitives.ReadUInt32LittleEndian(header67.Slice(Client110EntryPackets.Mode3FameOffset, 4)));
        Check.Equal((ushort)88, reader.U16());
        _ = reader.U64();
        Check.Equal(LocalEntryPackets.StatsBytes, reader.Block(LocalEntryPackets.StatsBytes).Length);
        Check.Equal(view.EquipmentSlotMask, reader.U8());
        Check.Equal((byte)0, reader.U8()); // wornCount = 0
        Check.Equal(0u, reader.U32());
        Check.Equal((byte)0, reader.U8());
        _ = reader.Raw(8);
        Check.Equal((byte)0, reader.U8()); // jadeCount = 0
        // No BuffSkill here; directly NameTag (8B) + 110CN 2xU32 (8B)
        Check.Equal(0u, reader.U32());
        Check.Equal(0u, reader.U32());
        Check.Equal(0u, reader.U32());
        Check.Equal(0u, reader.U32());
        byte[] trees = [1, 1, 197, 0, 6, 2, 197, 0, 4, 0x41, 1, 12];
        Check.Bytes(trees, reader.Raw(trees.Length).ToArray());
        Check.Bytes(trees, self.AsSpan(207, trees.Length).ToArray());
        Check.Equal((byte)0, reader.U8()); // petLevel
        _ = reader.Raw(17);
        Check.Equal(0u, reader.U32());
        Check.Equal((ushort)0, reader.U16());
        Check.Equal(999u, reader.U32());
        Check.Equal(0u, reader.U32());
        Check.Equal((byte)0, reader.U8());
        Check.Equal((byte)0, reader.U8());
        Check.Equal(0u, reader.U32());
        Check.Bytes([1, 13, 1, 0, 0, 0, 0, 1, 2], reader.Raw(9).ToArray());
        Check.Equal(1234u, reader.U32());
        Check.Equal(4567u, reader.U32());
        Check.Equal((byte)0, reader.U8());
        reader.End();
        return Task.CompletedTask;
    }

    private static async Task PeerMode3UsesTargetBoxAndCrystalContract()
    {
        await using var s = new GameSession(16, new ChatTestExecutor());
        var hero = new LocalCharacter(88, 0, "目标角色", 0, 110, 1700000000u, 1, DefaultStats, 38, 0, 500, 200, 5, 3, ResourceHash)
        {
            Gameplay = LocalGameplayProfile.Empty with
            {
                Initialized = true,
                CrystalContractSelection = 2,
                Progression = LocalProgressionState.Empty with { Hp = 100, Mp = 100 }
            }
        };
        var channel = new LocalChannelState(LocalChannelKind.Town, Ready: true);
        long expires = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
        var account = new LocalAccountSnapshot("target", s.Id, 1, LocalEntryPhase.TownReady, [hero], hero)
        {
            Premium = LocalAccountPremium.Empty with { CrystalExpiresAt = expires }
        };
        await s.SubmitAsync(new TestStateCmd(account, channel));
        var ctx = new RouteContext(s, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask)
        {
            ChannelId = LocalChannelCatalog.TownId,
            Client110Bridge = true,
            NativeChannelInformation = true
        };
        var targetView = LocalEntryModule.View(account.Selected!);
        byte[] boxState = LocalCollectBoxPackets.State(13, true, 0, true, [1234u]);

        var previous = LocalActorProjection.Client110ActiveCollectBoxResolver;
        LocalActorProjection.Client110ActiveCollectBoxResolver = acc =>
            acc.OwnerGuid == s.Id ? new LocalActiveCollectBoxView(13, [1234u]) : null;
        try
        {
            byte[] peerMode3 = LocalActorProjection.Mode3(ctx, s.Snapshot, s.Id, targetView);
            Check.Equal((byte)2, peerMode3[5 + Client110EntryPackets.Mode3CrystalContractOffset]);
            Check.Equal((byte)1, peerMode3[^(boxState.Length + 2)]);
            Check.True(boxState.AsSpan().SequenceEqual(peerMode3.AsSpan(peerMode3.Length - boxState.Length - 1, boxState.Length)));
            Check.Equal((byte)0, peerMode3[^1]);

            byte[] mismatched = LocalActorProjection.Mode3(ctx, s.Snapshot, Guid.NewGuid(), targetView);
            Check.Equal(byte.MaxValue, mismatched[5 + Client110EntryPackets.Mode3CrystalContractOffset]);
            Check.Equal((byte)0, mismatched[^2]);
            Check.Equal((byte)0, mismatched[^1]);

            var expired = account with { Premium = LocalAccountPremium.Empty };
            await s.SubmitAsync(new TestStateCmd(expired, channel));
            byte[] noPremium = LocalActorProjection.Mode3(ctx, s.Snapshot, s.Id, LocalEntryModule.View(expired.Selected!));
            Check.Equal(byte.MaxValue, noPremium[5 + Client110EntryPackets.Mode3CrystalContractOffset]);
        }
        finally
        {
            LocalActorProjection.Client110ActiveCollectBoxResolver = previous;
        }
    }

    private static Task InspectMode0FlagAndCrystalContract()
    {
        var view = new LocalCharacterView(88, "剑魂测试", 0, 110, 0, 1700000000u, new byte[LocalEntryPackets.StatsBytes], true);
        byte[] emptyFlag = Client110EntryPackets.Mode0(view);
        Check.True(emptyFlag.AsSpan(5 + 0x97, 40).ToArray().All(b => b == 0));

        var flag = new LocalAccountFlagView(100380070u, 12, 90004u, 90008u, 90016u, 90024u);
        byte[] body = Client110EntryPackets.Mode0(view, default, flag);
        Check.Equal(90004u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5 + 0x97, 4)));
        Check.Equal(90008u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5 + 0x9f, 4)));
        Check.Equal(90016u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5 + 0xa7, 4)));
        Check.Equal(90024u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5 + 0xaf, 4)));
        Check.Equal(100380070u, BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5 + 0xb7, 4)));
        Check.Equal((byte)12, body[5 + 0xbb]);
        return Task.CompletedTask;
    }

    private sealed record TestStateCmd(LocalAccountSnapshot Account, LocalChannelState? Channel = null, LocalAssetsSnapshot? Assets = null) : SessionCommand;

    private sealed class ChatTestExecutor(ILocalEntryStore? communityStore=null) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken cancellationToken)
        {
            if(command is LocalCommunityStatusCommand status&&communityStore is not null)
                return LocalCommunityStatus.ExecuteAsync(communityStore,status,context,cancellationToken);
            if (command is TestStateCmd set)
            {
                var list = ImmutableArray.CreateBuilder<IModuleState>();
                list.Add(set.Account);
                if (set.Channel is { } ch) list.Add(ch);
                if (set.Assets is { } assets) list.Add(assets);
                return ValueTask.FromResult(new CommandEffect("Set", new LocalSocialOutcome("Updated", list.ToImmutable())));
            }
            if (command is LocalChatAuthorizeCommand)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
                return ValueTask.FromResult(new CommandEffect("LocalChat", new LocalChatOutcome("Authorized", acc)));
            }
            if (command is LocalChatMegaphoneCommand mega)
            {
                var acc = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
                var assets = context.Snapshot.Get<LocalAssetsSnapshot>();
                uint itemId = LocalChatRules.MegaphoneItem(mega.Kind);
                var item = assets?.Items.FirstOrDefault(i => i.Location == 0 && i.Slot == mega.Slot && i.Template.TemplateId == itemId && i.Count > 0);
                if (assets is null || item is null)
                    return ValueTask.FromResult(new CommandEffect("LocalChat", new LocalChatOutcome("Rejected", acc, Reason: "喇叭不足")));
                var nextItems = item.Count > 1
                    ? assets.Items.Replace(item, item with { Count = item.Count - 1 })
                    : assets.Items.Remove(item);
                return ValueTask.FromResult(new CommandEffect("LocalChat", new LocalChatOutcome("Consumed", acc, assets with { Revision = assets.Revision + 1, Items = nextItems }, Apply: true)));
            }
            return ValueTask.FromResult(new CommandEffect("Observe"));
        }
    }

    private sealed class CommunityStore : ILocalEntryStore, ILocalGuildStore
    {
        public readonly Dictionary<Guid,LocalAccountSnapshot> Accounts=[];
        public readonly HashSet<ushort> Members=[101,102];
        public Task InitializeLocalEntryAsync(CancellationToken token)=>Task.CompletedTask;
        public Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner,long epoch,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Accounts.TryGetValue(owner,out var account)?Task.FromResult(account):throw new LocalEntryLeaseException();
        }
        public ValueTask<ImmutableArray<ushort>> ReadGuildChatMembersAsync(LocalAccountSnapshot expected,CancellationToken token)
            =>Accounts.TryGetValue(expected.OwnerGuid,out var live)&&live.Selected?.Revision==expected.Selected?.Revision
                &&live.AssetRevision==expected.AssetRevision
                ?ValueTask.FromResult(Members.ToImmutableArray()):throw new LocalEntryLeaseException();
        public Task ReleaseOwnerAsync(Guid owner,CancellationToken token)=>Task.CompletedTask;
        public ValueTask<IPreparedLocalEntryWrite> PrepareLoginAsync(Guid owner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareCreateAsync(LocalAccountSnapshot expected,string name,
            LocalCharacterTemplate template,uint created,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalEntryWrite> PrepareSaveAsync(LocalAccountSnapshot expected,LocalAccountSnapshot next,
            bool releaseOwner,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<LocalGuildSnapshot?> ReadGuildAsync(LocalAccountSnapshot expected,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<bool> GuildNameAvailableAsync(LocalAccountSnapshot expected,string name,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask<IPreparedLocalGuildWrite> PrepareGuildCreateAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
            string name,LocalGuildDefinition definition,CancellationToken token)=>throw new NotSupportedException();
    }

    private sealed class Entered : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("LocalEntryTownReady"));
    }

    private enum StatusInterleave { None, Sender, Viewer, Guild, Revision, SenderRevision, QueuedReselect, QueuedSave,
        LateJoin, Rejoin, Settings,
        DirectReselect, DirectSave, EchoReselect, EchoSave, EntryRemove, EntrySave }
    private static async Task CommunityStatusFlow(bool friends,StatusInterleave interleave=StatusInterleave.None)
    {
        var store=new CommunityStore();
        await using var players=new LocalPlayerConnections(4);
        await using var a=new GameSession(8,new ChatTestExecutor(store));
        await using var b=new GameSession(8,new ChatTestExecutor(store));
        await using var unrelated=new GameSession(8,new ChatTestExecutor(store));
        var handler=new Client110CommunityStatusModule(null,store);
        var contexts=new List<RouteContext>();
        var frames=new Dictionary<GameSession,List<WirePacket>>();
        var queued=new List<(GameSession Target,byte[] Frame,Func<bool> Guard)>();
        var channel=new LocalChannelState(LocalChannelKind.Town,true){SelectionGeneration=1};
        async Task<RouteContext> Add(GameSession owner,ushort id,string label,uint guild)
        {
            var actor=new LocalCharacter(id,0,label,0,110,1,1,DefaultStats,1,0,100,200,1,0,ResourceHash)
            {Gameplay=LocalGameplayProfile.Empty with {Guild=new(guild,"Guild",1,1)}};
            var account=new LocalAccountSnapshot("cloud:"+id,owner.Id,1,LocalEntryPhase.TownReady,[actor],actor);
            store.Accounts.Add(owner.Id,account);
            await owner.SubmitAsync(new TestStateCmd(account,channel));
            players.Register(owner);
            players.Admit(players.BindAuthenticated(owner,TransportKind.Game,account.Account,19,
                (_,_,_)=>ValueTask.CompletedTask,()=>{}));
            frames.Add(owner,[]);
            var context=new RouteContext(owner,(frame,_)=>{frames[owner].Add(Decode(frame));return ValueTask.CompletedTask;},
                (_,_)=>ValueTask.CompletedTask)
            {
                Client110Bridge=true,Players=players,OnlinePeers=()=>contexts,
                TrySendProjection=(batch,guard,_)=>{queued.AddRange(batch.Select(frame=>(owner,frame,guard)));return true;}
            };
            contexts.Add(context);
            return context;
        }

        static WirePacket Decode(byte[] raw)=>PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);
        using var crypto=new Client110PacketCrypto(new byte[Client110PacketCrypto.CodecMaterialLength]);
        WirePacket Request(byte[] body)=>Client110PacketCodec.DecodeGameC2S(
            Client110PacketCodec.EncodeGameC2S(1,1709,1,body,crypto),crypto);
        var source=await Add(a,101,"冒险者",7);
        var target=await Add(b,102,"Guildmate",friends?8u:7u);
        await Add(unrelated,103,"Stranger",9);
        if(friends)
        {
            var sourceAccount=store.Accounts[a.Id];
            var viewer=store.Accounts[b.Id];
            var viewerCharacter=viewer.Selected! with {Gameplay=viewer.Selected!.Gameplay with
                {Client110Friends=[LocalClient110FriendIdentity.From(1,sourceAccount,sourceAccount.Selected!)]}};
            viewer=viewer with {Selected=viewerCharacter,Characters=[viewerCharacter]};
            store.Accounts[b.Id]=viewer;
            await b.SubmitAsync(new TestStateCmd(viewer,channel));
        }
        Check.Bytes([5],Client110PacketCodec.TrimKnownC2SPadding(1,1709,[5,0,0,0,0,0,0,0]));
        if(interleave is StatusInterleave.LateJoin or StatusInterleave.Rejoin or StatusInterleave.Settings)
        {
            await using var parties=new LocalPartyWorld();
            var leader=LocalPartyIdentity.Capture(a,19)!;
            var member=LocalPartyIdentity.Capture(unrelated,19)!;
            Check.True((await parties.SetAsync(leader,LocalPartyPreferences.Default)).Accepted);
            async Task Join()
            {
                Check.True((await parties.InviteAsync(leader,member,member.Character)).Accepted);
                Check.True((await parties.AnswerAsync(member,leader.Character,true)).Accepted);
            }
            if(interleave!=StatusInterleave.LateJoin)await Join();
            var delayedSource=source with {SendAsync=async (raw,ct)=>
            {
                await source.SendAsync(raw,ct);
                if(interleave==StatusInterleave.LateJoin&&Decode(raw).Opcode==1742)await Join();
            }};
            await new Client110CommunityStatusModule(parties,store).HandleAsync(Request([5]),delayedSource,default);
            if(interleave==StatusInterleave.Rejoin)
            {
                Check.True((await parties.LeaveAsync(member)).Accepted);
                await Join();
            }
            if(interleave==StatusInterleave.Settings)
                Check.True((await parties.SetAsync(leader,LocalPartyPreferences.Default with {Capacity=3})).Accepted);
            Check.True(queued.Single(row=>row.Target==b).Guard());
            Check.Equal(interleave==StatusInterleave.Settings?1:0,queued.Count(row=>row.Target==unrelated&&row.Guard()));
            return;
        }
        if(interleave is StatusInterleave.QueuedReselect or StatusInterleave.QueuedSave)
        {
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            bool reselect=interleave==StatusInterleave.QueuedReselect;
            var original=store.Accounts[a.Id];
            var updated=original.Selected! with {Revision=original.Selected!.Revision+1};
            var next=original with {Selected=updated,Characters=[updated]};
            Task<SessionResult> preceding;
            Task<RouteResult> status;
            await using(await a.ReserveAsync(deadline.Token))
            {
                store.Accounts[a.Id]=next;
                preceding=a.SubmitAsync(new TestStateCmd(next,channel with {SelectionGeneration=reselect?2:1}),deadline.Token);
                status=handler.HandleAsync(Request([5]),source,deadline.Token).AsTask();
                Check.Equal(2,a.QueuedCommands);
            }
            await preceding;
            Check.Equal(reselect?"Client110CommunityStatusRejected":"Client110CommunityStatusChanged",(await status).Outcome);
            Check.Equal(reselect?0:5,(int)(LocalCommunityStatus.Current(a.Snapshot)?.Value??0));
            Check.Equal(reselect?0:1,queued.Count);
            return;
        }
        Check.Equal("Client110CommunityStatusChanged",(await handler.HandleAsync(Request([5]),source,default)).Outcome);
        Check.Equal((byte)5,LocalCommunityStatus.Current(a.Snapshot)!.Value);
        Check.Equal((ushort)1742,frames[a][0].Opcode);
        Check.Bytes([1],frames[a][1].Body);
        byte[] expected=[1,0xC3,0xB0,0xCF,0xD5,0xD5,0xDF,..new byte[24],5];
        Check.Bytes(expected,frames[a][0].Body);
        Check.Equal(1,queued.Count);
        Check.True(queued[0].Target==b&&queued[0].Guard());
        Check.Bytes(expected,Decode(queued[0].Frame).Body);

        if(interleave!=StatusInterleave.None)
        {
            async Task Change(GameSession session,Func<LocalCharacter,LocalCharacter> change,long generation)
            {
                var current=store.Accounts[session.Id];
                var selected=change(current.Selected!);
                var changed=current with {Selected=selected,Characters=[selected]};
                store.Accounts[session.Id]=changed;
                await session.SubmitAsync(new TestStateCmd(changed,channel with {SelectionGeneration=generation}));
            }

            if(interleave is StatusInterleave.EntryRemove or StatusInterleave.EntrySave)
            {
                bool remove=interleave==StatusInterleave.EntryRemove;
                int attempts=0;
                async ValueTask WriteEntry(byte[] raw,Func<bool>? guard,CancellationToken ct)
                {
                    attempts++;
                    await Change(b,c=>c with {Revision=c.Revision+1,
                        Gameplay=remove?c.Gameplay with {Client110Friends=[]}:c.Gameplay},1);
                    if(guard is not null&&!guard())throw new LocalPlayerProjectionStaleException();
                    await target.SendAsync(raw,ct);
                }
                var entering=target with {SendAsync=(raw,ct)=>WriteEntry(raw,null,ct),SendCompletedAsync=WriteEntry};
                await handler.WrapEntry(new Entered()).HandleAsync(Request([]),entering,default);
                Check.Equal(1,attempts);
                Check.Equal(remove?0:1,frames[b].Count);
                if(!remove)Check.Bytes(expected,frames[b].Single().Body);
                return;
            }

            if(interleave is StatusInterleave.EchoReselect or StatusInterleave.EchoSave)
            {
                bool reselect=interleave==StatusInterleave.EchoReselect;
                frames[a].Clear();
                queued.Clear();
                async ValueTask Write(byte[] raw,Func<bool>? guard,CancellationToken ct)
                {
                    if(Decode(raw).Opcode==1742)
                        await Change(a,c=>c with {Revision=c.Revision+1},reselect?2:1);
                    if(guard is not null&&!guard())throw new LocalPlayerProjectionStaleException();
                    await source.SendAsync(raw,ct);
                }
                var sending=source with {NativeRequestPosition=2,SendAsync=(raw,ct)=>Write(raw,null,ct),SendCompletedAsync=Write};
                Check.Equal("Client110CommunityStatusChanged",(await handler.HandleAsync(Request([4]),sending,default)).Outcome);
                Check.Equal(reselect?0:2,frames[a].Count);
                Check.Equal(reselect?0:1,queued.Count(row=>row.Guard()));
                if(!reselect)
                {
                    Check.Equal((ushort)1742,frames[a][0].Opcode);
                    Check.Bytes([1],frames[a][1].Body);
                }
                return;
            }

            if(interleave==StatusInterleave.Guild)
            {
                foreach(var session in new[] {a,b})
                    await Change(session,c=>c with {Gameplay=c.Gameplay with {Guild=new(10,"Other",1,1)}},1);
                Check.Equal(friends,queued.Single().Guard());
                return;
            }

            queued.Clear();
            frames[a].Clear();
            var delayed=source with { NativeRequestPosition=2, SendAsync=async (raw,ct)=>
            {
                await source.SendAsync(raw,ct);
                if(Decode(raw).Opcode!=1742)return;
                if(interleave==StatusInterleave.DirectReselect)
                    await Change(a,c=>c,2);
                else if(interleave==StatusInterleave.Sender)
                {
                    store.Members.Add(104);
                    await Change(a,c=>c with {Id=104,Name="OtherHero"},2);
                }
                else if(interleave==StatusInterleave.Viewer)
                    await Change(b,c=>c,2);
                else if(interleave is StatusInterleave.SenderRevision or StatusInterleave.DirectSave)
                    await Change(a,c=>c with {Revision=c.Revision+1},1);
                else
                    await Change(b,c=>c with {Revision=c.Revision+1},1);
            }};
            var changedStatus=await handler.HandleAsync(Request([1]),delayed,default);
            Check.Equal("Client110CommunityStatusChanged",changedStatus.Outcome);
            if(interleave is StatusInterleave.Sender or StatusInterleave.DirectReselect)
                Check.Equal((ushort)1742,frames[a].Single().Opcode);
            else
                Check.Bytes([1],frames[a][^1].Body);
            Check.Equal(interleave is StatusInterleave.Revision or StatusInterleave.SenderRevision or StatusInterleave.DirectSave
                ?1:0,queued.Count(row=>row.Guard()));
            return;
        }

        Check.Equal("Client110CommunityStatusUnchanged",(await handler.HandleAsync(Request([5]),
            source with {NativeRequestIsNew=false},default)).Outcome);
        Check.Equal("Client110CommunityStatusRejected",(await handler.HandleAsync(Request([4]),
            source with {NativeRequestIsNew=false},default)).Outcome);
        Check.Equal("Client110CommunityStatusRejected",(await handler.HandleAsync(Request([3]),source,default)).Outcome);
        Check.Equal("Client110CommunityStatusRejected",(await handler.HandleAsync(Request([5,0,0,0,0,0,0,1]),source,default)).Outcome);
        Check.Bytes([0,3,0],frames[a][^1].Body);
        Check.Equal(1,queued.Count);
        Check.Equal((byte)5,LocalCommunityStatus.Current(a.Snapshot)!.Value);

        await handler.WrapEntry(new Entered()).HandleAsync(Request([]),target,default);
        Check.Bytes(expected,frames[b].Single().Body);
        Check.Equal(friends?1:2,queued.Count);
        if(!friends)
        {
            Check.True(queued[1].Target==a&&queued[1].Guard());
            Check.Equal((byte)1,Decode(queued[1].Frame).Body[^1]);
        }
        var account=store.Accounts[a.Id];
        await a.SubmitAsync(new TestStateCmd(account,channel with {SelectionGeneration=2}));
        Check.True(LocalCommunityStatus.Current(a.Snapshot) is null);
        Check.True(!queued[0].Guard());
        Check.Equal("Client110CommunityStatusRejected",(await handler.HandleAsync(Request([5]),
            source with {NativeRequestIsNew=false},default)).Outcome);

        using var canceled=new CancellationTokenSource();
        canceled.Cancel();
        try {await handler.HandleAsync(Request([4]),source,canceled.Token);throw new InvalidOperationException("Expected canceled request.");}
        catch(OperationCanceledException) {Check.True(LocalCommunityStatus.Current(a.Snapshot) is null);}

        var longName=account.Selected! with {Name=new string('甲',16)};
        var longNameAccount=account with {Selected=longName,Characters=[longName]};
        store.Accounts[a.Id]=longNameAccount;
        await a.SubmitAsync(new TestStateCmd(longNameAccount,channel with {SelectionGeneration=3}));
        Check.Equal("Client110CommunityStatusRejected",(await handler.HandleAsync(Request([2]),source,default)).Outcome);
        Check.True(LocalCommunityStatus.Current(a.Snapshot) is null);
        await a.SubmitAsync(new TestStateCmd(account with {Selected=null,Phase=LocalEntryPhase.CharacterList},channel with {SelectionGeneration=4}));
        Check.Equal("Client110CommunityStatusRejected",(await handler.HandleAsync(Request([2]),source,default)).Outcome);
        await players.RetireAsync(b);
        Check.True(!queued[0].Guard());
        Check.True(frames[unrelated].Count==0);
    }

    private static async Task ChatAllChannelsAndMegaphones()
    {
        var sessions = new List<GameSession>();
        var online = new List<RouteContext>();
        var frames = new Dictionary<GameSession, List<WirePacket>>();
        var registry = new RouteRegistry(Client110SocialModule.CommandRoutes());

        async Task<RouteContext> AddAsync(ushort id, string name, int channelId, LocalGuildMembership? guild = null, LocalItemAsset[]? items = null)
        {
            var s = new GameSession(16, new ChatTestExecutor());
            sessions.Add(s);
            var sent = new List<WirePacket>();
            frames[s] = sent;
            var ch = new LocalCharacter(id, 0, name, 0, 110, 1700000000u, 1, DefaultStats, 38, 0, 500, 200, 5, 3, ResourceHash)
            {
                Gameplay = LocalGameplayProfile.Empty with
                {
                    Initialized = true,
                    Guild = guild,
                    Progression = LocalProgressionState.Empty with { Hp = 100, Mp = 100 }
                }
            };
            var acc = new LocalAccountSnapshot("acc:" + id, s.Id, 1, LocalEntryPhase.TownReady, [ch], ch);
            var assets = new LocalAssetsSnapshot(s.Id, 1, id, 1, []) { Items = items is null ? [] : [..items], Gold = 10000 };
            await s.SubmitAsync(new TestStateCmd(acc, new LocalChannelState(LocalChannelKind.Town, Ready: true), assets));
            var ctx = new RouteContext(
                s,
                (raw, _) => { sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient)); return ValueTask.CompletedTask; },
                (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = channelId,
                Client110Bridge = true,
                NativeChannelInformation = true,
                OnlinePeers = () => online.ToArray(),
                TrySendBatch = (batch, guard) =>
                {
                    if (!guard()) return false;
                    foreach (var b in batch) sent.Add(PacketCodec.Decode(b, TransportKind.Game, PacketDirection.ServerToClient));
                    return true;
                }
            };
            online.Add(ctx);
            return ctx;
        }

        try
        {
            var guild1 = new LocalGuildMembership(7001, "曙光公会", 1, 1);
            var guild2 = new LocalGuildMembership(7002, "夜影公会", 2, 1);
            var smallMega = new LocalItemAsset(Guid.NewGuid(), new LocalItemTemplate(37u, LocalItemKind.Stackable, 65, 120, 0, 100, 0, 1, 0xFFFF, ResourceHash), 1, 0, 65, new LocalItemAttributes(0, 0), ImmutableArray.Create(new byte[119]), ImmutableArray<byte>.Empty);
            var bigMega = new LocalItemAsset(Guid.NewGuid(), new LocalItemTemplate(36u, LocalItemKind.Stackable, 65, 120, 0, 100, 0, 1, 0xFFFF, ResourceHash), 2, 0, 66, new LocalItemAttributes(0, 0), ImmutableArray.Create(new byte[119]), ImmutableArray<byte>.Empty);

            var alice = await AddAsync(1, "爱丽丝", 19, guild1, [smallMega, bigMega]);
            var bob = await AddAsync(2, "鲍勃", 20, guild1);
            var charlie = await AddAsync(3, "查理", 19, guild2);

            async Task Dispatch(RouteContext ctx, ushort op, byte[] body, ushort seq)
            {
                var pkt = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, op, seq, body), TransportKind.Game, PacketDirection.ClientToServer);
                Check.True(registry.TryGet(pkt.Key, out var handler), $"Missing route for opcode {op}");
                await handler.HandleAsync(pkt, ctx, CancellationToken.None);
            }

            // 1. Private chat across channels -> N65 to Alice (outgoing kind=7) & Bob (incoming kind=1), 0 to Charlie
            byte[] c17Private = new PacketWriter().U8(1).U16(0).U32(0).Raw(DStr("跨频私聊")).Raw(DStr("鲍勃")).U8(1).Bytes();
            await Dispatch(alice, 17, c17Private, 1);
            Check.Equal(2, frames[alice.Session].Count);
            Check.Equal((ushort)65, frames[alice.Session][1].Opcode);
            Check.Equal(1, frames[bob.Session].Count);
            Check.Equal((ushort)65, frames[bob.Session][0].Opcode);
            Check.Equal(0, frames[charlie.Session].Count);

            // Offline private target returns ACK17 [1] + N65 result=1
            foreach (var list in frames.Values) list.Clear();
            byte[] c17Offline = new PacketWriter().U8(1).U16(0).U32(0).Raw(DStr("在吗")).Raw(DStr("离线人")).U8(1).Bytes();
            await Dispatch(alice, 17, c17Offline, 2);
            Check.Equal(2, frames[alice.Session].Count);
            Check.Equal((ushort)65, frames[alice.Session][1].Opcode);
            Check.Equal((byte)1, frames[alice.Session][1].Body[1]); // result = 1 (offline)

            // 2. Guild chat (kind=6) -> N65 only to same-guild members (Alice + cross-channel Bob), never Charlie
            foreach (var list in frames.Values) list.Clear();
            byte[] c17Guild = new PacketWriter().U8(6).U16(0).U32(0).Raw(DStr("公会集合")).Bytes();
            await Dispatch(alice, 17, c17Guild, 3);
            Check.Equal(2, frames[alice.Session].Count);
            Check.Equal((ushort)65, frames[alice.Session][1].Opcode);
            Check.Equal(1, frames[bob.Session].Count);
            Check.Equal((ushort)65, frames[bob.Session][0].Opcode);
            Check.Equal(0, frames[charlie.Session].Count);

            // 3. Small megaphone (kind=13, slot=65 -> item 37) consumes item, emits 188B N14 delete row, channel-only N118 (Alice + Charlie, NOT cross-channel Bob)
            foreach (var list in frames.Values) list.Clear();
            byte[] c17Small = new PacketWriter().U8(13).U16(0).U32(65).Raw(DStr("本频喊话")).Bytes();
            await Dispatch(alice, 17, c17Small, 4);
            Check.Equal(3, frames[alice.Session].Count);
            Check.Equal((ushort)118, frames[alice.Session][1].Opcode);
            Check.Equal((ushort)14, frames[alice.Session][2].Opcode);
            Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, frames[alice.Session][2].Body.Length);
            Check.Equal(1, frames[charlie.Session].Count);
            Check.Equal((ushort)118, frames[charlie.Session][0].Opcode);
            Check.Equal(0, frames[bob.Session].Count);

            // Reusing depleted slot 65 must be rejected under standard deduction rule
            foreach (var list in frames.Values) list.Clear();
            await Dispatch(alice, 17, c17Small, 5);
            Check.Equal(2, frames[alice.Session].Count);
            Check.Bytes([0, 0, 0], frames[alice.Session][0].Body);
            Check.Equal((ushort)488, frames[alice.Session][1].Opcode);

            // 4. Big megaphone (kind=11, slot=66 -> item 36) reaches ALL channels (Alice + Bob + Charlie)
            foreach (var list in frames.Values) list.Clear();
            byte[] c17Big = new PacketWriter().U8(11).U16(0).U32(66).Raw(DStr("全服大喇叭")).Bytes();
            await Dispatch(alice, 17, c17Big, 6);
            Check.Equal(3, frames[alice.Session].Count);
            Check.Equal((ushort)118, frames[alice.Session][1].Opcode);
            Check.Equal(1, frames[bob.Session].Count);
            Check.Equal((ushort)118, frames[bob.Session][0].Opcode);
            Check.Equal(1, frames[charlie.Session].Count);
            Check.Equal((ushort)118, frames[charlie.Session][0].Opcode);

            // 5. Linked chat C416: area -> N356 (no trailing U32), private -> N357 (no trailing peer/U32)
            byte[] link240 = new byte[Client110SocialPackets.ItemLinkBytes];
            link240[0] = 0x5A;
            foreach (var list in frames.Values) list.Clear();
            byte[] c416Area = new PacketWriter().U8(3).U16(0).U32(0).U8(1).Raw(link240).Raw(DStr("看装备")).Bytes();
            await Dispatch(alice, 416, c416Area, 7);
            Check.Equal((ushort)356, frames[alice.Session][1].Opcode);
            Check.Equal((ushort)356, frames[charlie.Session][0].Opcode);
            Check.Equal(0, frames[bob.Session].Count);

            foreach (var list in frames.Values) list.Clear();
            byte[] c416Priv = new PacketWriter().U8(1).U16(0).U32(0).Raw(DStr("鲍勃")).U8(1).U8(1).Raw(link240).Raw(DStr("私发装备")).Bytes();
            await Dispatch(alice, 416, c416Priv, 8);
            Check.Equal((ushort)357, frames[alice.Session][1].Opcode);
            Check.Equal((ushort)357, frames[bob.Session][0].Opcode);
            Check.Equal(0, frames[charlie.Session].Count);
        }
        finally
        {
            foreach (var s in sessions) await s.DisposeAsync();
        }
    }

    private static Task Trade188And153Isolation()
    {
        byte[] gold100 = LocalPlayerTradePackets.GoldOffer(12345);
        byte[] gold110 = LocalPlayerTradePackets.GoldOffer110(12345);
        Check.Equal(153, gold100.Length);
        Check.Equal(188, gold110.Length);
        Check.Equal(12345u, BinaryPrimitives.ReadUInt32LittleEndian(gold110.AsSpan(6, 4)));

        byte[] rm100 = LocalPlayerTradePackets.OfferRemoved(3);
        byte[] rm110 = LocalPlayerTradePackets.OfferRemoved110(3);
        Check.Equal(153, rm100.Length);
        Check.Equal(188, rm110.Length);
        Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(rm110.AsSpan(0, 2)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(rm110.AsSpan(2, 4)));

        byte[] core188 = new byte[188];
        BinaryPrimitives.WriteUInt16LittleEndian(core188, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(core188.AsSpan(2), 10001u);
        byte[] offer110 = LocalPlayerTradePackets.OfferChanged110(core188);
        Check.Equal(188, offer110.Length);
        Check.Throws<ProtocolException>(() => LocalPlayerTradePackets.OfferChanged110(new byte[153]));

        // 110CN Mailbox N97 188B attachment preserves 35B Client110Extension and IsMistGear(0x40)
        var mailItem = new LocalCommerceItemView(0, 10001u, 1, 0, new byte[119]);
        var mailAttachment = new LocalMailAttachmentView(9001, mailItem, false)
        {
            Client110Extension = new Client110ItemExtensionView(OptionExp: 0x0102030405060708UL, Option0: 505, Option1: 606, IsMistGear: true, ExtraFlags: 0xE7)
        };
        var mailView = new LocalMailView(9001, "寄件人", "附件测试", 0, 1770000000, [mailAttachment], false, false, false, false);
        byte[] n97 = Client110SkillsMailPackets.MailboxPages([mailView]).Single();
        var n97Reader = new PacketReader(n97);
        Check.Equal((byte)1, n97Reader.U8());
        Check.Equal((byte)0, n97Reader.U8());
        _ = n97Reader.I64(); // claimId
        _ = n97Reader.I32(); // senderCharId
        _ = n97Reader.Block(29); // sender name (length-prefixed)
        _ = n97Reader.U32(); // gold
        Check.Equal(10001u, n97Reader.U32());
        Check.Equal((byte)1, n97Reader.U8());
        _ = n97Reader.U32(); _ = n97Reader.U16(); _ = n97Reader.U8(); _ = n97Reader.U32(); _ = n97Reader.U8(); _ = n97Reader.U8(); _ = n97Reader.U16();
        var core188Span = n97Reader.Raw(Client110AssetsPackets.ItemRowBytes);
        Check.True((core188Span[119] & 0x40) != 0);
        Check.Equal((ushort)505, BinaryPrimitives.ReadUInt16LittleEndian(core188Span.Slice(154, 2)));
        Check.Equal((ushort)606, BinaryPrimitives.ReadUInt16LittleEndian(core188Span.Slice(156, 2)));
        Check.Equal(0x0102030405060708UL, BinaryPrimitives.ReadUInt64LittleEndian(core188Span.Slice(167, 8)));
        Check.Equal((byte)0xE7, core188Span[187]);
        return Task.CompletedTask;
    }

    private static Task Guild110WireLayouts()
    {
        var view = new LocalGuildView(5001, "曙光公会", 3, [new LocalGuildMemberView(1, "会长", 0, 1, 110, 1, 19)])
        {
            Notice = "欢迎加入",
            Promotion = "长期招新",
            Tags = 0x15,
            RecruitmentMode = 1,
            Reform = new LocalGuildReformView(1, 2, 1000, 100, 5000, 200, 0)
        };
        byte[] n70Legacy = LocalGuildPackets.Info(view, 1, client110: false);
        byte[] n70110 = LocalGuildPackets.Info(view, 1, client110: true);
        Check.Equal(n70Legacy.Length - 5, n70110.Length);

        var item = new LocalBagItemView(0, 10001u, 10, 0, new byte[119], false);
        byte[] cargo100 = LocalGuildCargoPackets.Snapshot(16, [item], accepted: true, client110: false);
        byte[] cargo110 = LocalGuildCargoPackets.Snapshot(16, [item], accepted: true, client110: true);
        Check.Equal(1 + 4 + 2 + 153, cargo100.Length);
        Check.Equal(1 + 4 + 2 + 188, cargo110.Length);

        byte[] n59Legacy = LocalGuildPackets.MemberLeft(view, 1, "会长", 1, client110: false);
        byte[] n59110 = LocalGuildPackets.MemberLeft(view, 1, "会长", 1, client110: true);
        Check.Equal(n59Legacy.Length - 1, n59110.Length);
        return Task.CompletedTask;
    }

    private static Task Auction110WireAndCategoryTree()
    {
        var item = new LocalBagItemView(0, 10001u, 5, 0, new byte[119], false);
        byte[] display186 = LocalAuctionPackets.ItemDisplay110(item);
        Check.Equal(186, display186.Length);

        byte[] searchRow = LocalAuctionPackets.SearchRow110(900001, 50000, 24, item, averagePrice: 12000);
        Check.Equal(264, searchRow.Length);
        Check.Equal(900001L, BinaryPrimitives.ReadInt64LittleEndian(searchRow.AsSpan(0, 8)));
        Check.Equal(50000, BinaryPrimitives.ReadInt32LittleEndian(searchRow.AsSpan(16, 4)));
        Check.Equal(12000, BinaryPrimitives.ReadInt32LittleEndian(searchRow.AsSpan(20, 4)));
        Check.Bytes(display186, searchRow.AsSpan(25, 186).ToArray());

        byte[] mineRow = LocalAuctionPackets.MineRow110(900001, 50000, "卖家", 24, item, averagePrice: 12345);
        Check.Equal(264, mineRow.Length);
        Check.Equal(12345, BinaryPrimitives.ReadInt32LittleEndian(mineRow.AsSpan(252, 4)));
        Check.Equal(264 * 1 + 8, LocalAuctionPackets.SearchReply110(0, 1, [searchRow]).Length);
        Check.Equal(264 * 1 + 4, LocalAuctionPackets.MineReply110(0, 0, [mineRow]).Length);

        // 38B C183 Sub0
        byte[] c183 = new PacketWriter(38).U8(0).U8(0).U16(3).I32(10001).I32(5).I32(-1).I32(50000).I32(10000).I32(24).Raw(new byte[9]).U8(1).Bytes();
        var listReq = LocalAuctionPackets.ReadList110(c183);
        Check.Equal(10001, listReq.TemplateId);
        Check.Equal(5, listReq.Quantity);

        // 251B C187 Sub0 with default ExtraFlags3[2]==3
        byte[] c187 = new PacketWriter(251)
            .U8(0).I32(0).U16(LocalAuctionCategories.Root110).U8(8).U8(0).U8(31).U8(0).U8(110)
            .U16(0).U16(0).U16(0)
            .U8(0).U8(8).U8(3)
            .Raw(new byte[168])
            .I32(100).I32(999999).Raw(new byte[48]).U8(0xFF).U32(0).U8(0x0e)
            .Bytes();
        var catReq = LocalAuctionPackets.ReadSearch110(187, c187);
        Check.Equal(LocalAuctionCategories.Root110, catReq.Category);
        Check.Equal((byte)3, catReq.ExtraFlags3[2]);
        Check.Equal(100, catReq.MinPrice);
        Check.Equal(999999, catReq.MaxPrice);

        // 110CN 212-edge category tree includes Archer weapons (10101 -> 10102/10103) and 60000 cards
        Check.True(LocalAuctionCategories.Matches110(LocalAuctionCategories.Root110, 10102), "110CN root must match Archer bow 10102");
        Check.True(LocalAuctionCategories.Matches110(10000, 10103), "110CN weapon root must match Archer weapon 10103");
        Check.True(LocalAuctionCategories.Matches110(LocalAuctionCategories.Root110, 60028), "110CN root must match card leaf 60028");
        Check.True(!LocalAuctionCategories.Matches(LocalAuctionCategories.Root, 10102) || LocalAuctionCategories.Root != LocalAuctionCategories.Root110, "100-cap root remains 50031");

        // LocalAuctionCatalog.ParseItemInfo honors explicit 4 MiB budget for 110CN while keeping 2 MiB default
        string bigWhitespace = new(' ', 2 * 1024 * 1024 + 64);
        Check.Throws<InvalidDataException>(() => LocalAuctionCatalog.ParseItemInfo(bigWhitespace));
        var parsedBig = LocalAuctionCatalog.ParseItemInfo("10001 2 100 `a` `b` 10102 0 0 0" + bigWhitespace, 4 * 1024 * 1024);
        Check.Equal((ushort)10102, parsedBig[10001u].Category);

        return Task.CompletedTask;
    }
}

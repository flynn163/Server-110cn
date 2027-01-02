using System.Buffers.Binary;

namespace Serve100.Protocol;

/// <summary>
/// 110CN native game-socket framing and 100<->110 wire transcoding.
/// S2C (16B header): [0]=class, [1..2]=opcode, [3..6]=totalLen, [7..10]=0,
///                   [11..14]=CRC32(encryptedBody), [15]=compressedFlag(0/1).
///   - N1 (class=0, op=1): body encrypted with ror8(b ^ 0xB5, 6), no block padding.
///   - Other frames: optional zlib compress -> zero-pad & encrypt via slot[op % 14] -> CRC32(encryptedBody).
/// C2S (13B header): [0]=class, [1..2]=opcode, [3..6]=totalLen, [7..10]=CRC32(seq + paddedPlaintext),
///                   [11..12]=seq, [13..]=encryptedBody(slot[op % 14]).
/// </summary>
public static class Client110PacketCodec
{
    public const int S2CHeaderSize = 16;
    public const int C2SHeaderSize = 13;

    public static byte[] EncodeGameS2C(byte @class, ushort opcode, ReadOnlySpan<byte> plaintextBody,
        Client110PacketCrypto? crypto, bool compressed = false)
    {
        if (@class > 1) throw new ProtocolException("Invalid 110CN S2C class");
        if (compressed && @class == 0 && opcode == LocalChannelInformationPackets.Opcode)
            throw new ProtocolException("110CN N1 must not be compressed");

        ReadOnlySpan<byte> payload = plaintextBody;
        byte[]? compressedBuf = null;
        if (compressed && !plaintextBody.IsEmpty)
        {
            compressedBuf = Compression.Compress(plaintextBody);
            payload = compressedBuf;
        }

        return EncodeGameS2CPayload(@class, opcode, payload, crypto, compressed);
    }

    private static byte[] EncodeGameS2CPayload(byte @class, ushort opcode, ReadOnlySpan<byte> payload,
        Client110PacketCrypto? crypto, bool compressed)
    {
        byte[] encrypted;
        if (@class == 0 && opcode == LocalChannelInformationPackets.Opcode)
        {
            encrypted = Client110PacketCrypto.EncryptN1(payload);
        }
        else if (payload.IsEmpty)
        {
            encrypted = [];
        }
        else
        {
            if (crypto is null)
                throw new ProtocolException("110CN game crypto not initialized before sending encrypted S2C frame");
            encrypted = crypto.Encrypt(opcode, payload);
        }

        int totalLen = S2CHeaderSize + encrypted.Length;
        if (totalLen > WireRules.MaximumFrameBytes)
            throw new ProtocolException("110CN outgoing frame exceeds maximum length");

        byte[] raw = new byte[totalLen];
        raw[0] = @class;
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(1), opcode);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(3), totalLen);
        // raw[7..11] = 0 (AntiBot disabled in N1)
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(11), PacketCodec.Checksum(encrypted));
        raw[15] = compressed ? (byte)1 : (byte)0;
        encrypted.CopyTo(raw.AsSpan(S2CHeaderSize));
        return raw;
    }

    public static WirePacket DecodeGameC2S(ReadOnlySpan<byte> raw, Client110PacketCrypto? crypto,
        int maximum = WireRules.MaximumFrameBytes)
    {
        int declared = WireRules.ValidateDeclaredLength(raw, TransportKind.Game, PacketDirection.ClientToServer, maximum);
        if (declared != raw.Length)
            throw new ProtocolException("110CN C2S frame length differs from header");

        byte cls = raw[0];
        ushort opcode = BinaryPrimitives.ReadUInt16LittleEndian(raw.Slice(1, 2));
        uint wireCrc = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(7, 4));
        ushort sequence = BinaryPrimitives.ReadUInt16LittleEndian(raw.Slice(11, 2));
        var cipherBody = raw.Slice(C2SHeaderSize);

        byte[] plainBody;
        if (cipherBody.IsEmpty)
        {
            plainBody = [];
        }
        else
        {
            if (crypto is null)
                throw new ProtocolException("110CN game crypto not initialized before receiving encrypted C2S frame");
            plainBody = crypto.Decrypt(opcode, cipherBody);
        }

        // C2S CRC32 covers [seq(2B) + paddedPlaintextBody]
        byte[] crcSpan = new byte[2 + plainBody.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(crcSpan, sequence);
        plainBody.CopyTo(crcSpan.AsSpan(2));
        uint expectedCrc = PacketCodec.Checksum(crcSpan);
        if (expectedCrc != wireCrc)
            throw new ProtocolException($"110CN C2S CRC mismatch for op={opcode}: expected 0x{expectedCrc:X8}, got 0x{wireCrc:X8}");

        byte[] logicalBody = TrimKnownC2SPadding(cls, opcode, plainBody);
        return new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, cls, opcode, sequence, false, logicalBody, raw.ToArray());
    }

    /// <summary>
    /// 110CN clients zero-pad every non-empty C2S body up to BlockSize(opcode) before
    /// computing CRC and encrypting. Only trim trailing zero padding for opcodes whose
    /// logical length is known and only when every trimmed byte is strictly 0x00 and
    /// strictly fewer than BlockSize(opcode) bytes are removed.
    /// </summary>
    public static byte[] TrimKnownC2SPadding(byte @class, ushort opcode, byte[] decryptedBody)
    {
        if (@class != 1 || decryptedBody.Length == 0) return decryptedBody;
        int bs = Client110PacketCrypto.BlockSize(opcode);
        int? logicalLength = opcode switch
        {
            2 => TryUdpReportLength(decryptedBody),
            3 => 1,
            4 => 2,
            5 when decryptedBody.Length >= 5 => TryCreateCharacterLength(decryptedBody, bs),
            6 => TryDynamicStringLength(decryptedBody, 2, 30),
            8 => 3,
            10 => TryPartyPeerLength(decryptedBody),
            11 => TryPartyAnswerLength(decryptedBody),
            12 => TryPartyCreateLength(decryptedBody, bs),
            13 => 4,
            14 => 1,
            15 => TrySelectorLength(decryptedBody),
            16 => TryDungeonEnterLength(decryptedBody),
            17 => Client110SocialPackets.TryChatLength(decryptedBody),
            18 => Client110AssetsPackets.TryDiscardRequestLength(decryptedBody),
            19 => 28,
            20 => Client110AssetsPackets.TrySortRequestLength(decryptedBody),
            21 => 17,
            22 when decryptedBody.Length >= 9 && decryptedBody[8] > 0 => 9 + 11 * decryptedBody[8],
            23 => 8,
            24 => 1,
            26 when decryptedBody.Length >= 8 && decryptedBody[7] is >= 1 and <= 56 => 8 + 2 * decryptedBody[7],
            27 => TryLotteryLength(decryptedBody),
            28 => 12,
            29 => Client110SkillsMailPackets.TrySkillTrainingLength(decryptedBody),
            30 => Client110CommercePackets.ExperienceBookRequestBytes,
            31 when decryptedBody.Length >= 4 => TryQuestAcceptLength(decryptedBody),
            32 => 4,
            33 => Client110QuestPackets.TryTriggerRequestLength(decryptedBody),
            34 => 10,
            35 => 7,
            36 => Client110EntryPackets.TownChangeRequestBytes,
            37 => 8,
            38 => decryptedBody.Length >= 15 && decryptedBody.AsSpan(11, 4).IndexOfAnyExcept((byte)0) >= 0 ? 15 : 11,
            39 => Client110DungeonPackets.TryMonsterDeathLength(decryptedBody),
            40 => Client110DungeonPackets.TryPlayerDeathLength(decryptedBody),
            41 => Client110DungeonPackets.ReviveRequestBytes,
            43 => Client110DungeonPackets.TryGroundPickupLength(decryptedBody),
            44 => 15,
            45 => Client110DungeonPackets.TryMoveRoomLength(decryptedBody),
            46 => Client110DungeonPackets.TryPlayResultLength(decryptedBody),
            Client110ItemLockPackets.DropItemOpcode => Client110ItemLockPackets.DropItemRequestBytes,
            48 => 1,
            64 when decryptedBody.Length >= 4 && decryptedBody[1] == 0 && decryptedBody[2] > 0 => 4 + 15 * decryptedBody[2],
            Client110PreferencePackets.GenCeraTicketOpcode when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            68 => 4,
            71 => Client110DungeonPackets.TryCardSelectionLength(decryptedBody),
            72 => Client110DungeonPackets.SettlementExitRequestBytes,
            80 => TryEquipmentUpgradeLength(decryptedBody),
            81 => 11,
            94 => TryPlayerMailSendLength(decryptedBody),
            95 => Client110SkillsMailPackets.TryReceiveMailLength(decryptedBody),
            96 => 1,
            99 => 22,
            100 => TryDynamicStringLength(decryptedBody, 3, 30),
            102 => 3,
            117 => Client110DungeonPackets.BossConfirmationRequestBytes,
            Client110FriendPackets.RemoveOpcode => TryDynamicStringLength(decryptedBody, 0, Client110FriendPackets.MaximumNameBytes) is int friendNameEnd
                ? TryDynamicStringLength(decryptedBody, friendNameEnd + 1, Client110FriendPackets.MaximumNameBytes) : null,
            121 => 1,
            122 when decryptedBody.Length >= 11 && decryptedBody[0] is 2 or 3 && decryptedBody[1] == 0 && decryptedBody[2] == 0
                => TryDynamicStringLength(decryptedBody, 7, LocalClientReportPackets.MaximumBody - 11),
            123 => 24,
            125 => TryDynamicStringLength(decryptedBody, 0, 64) is int s125
                ? TryDynamicStringLength(decryptedBody, s125, 64) : null,
            126 => TryDynamicStringLength(decryptedBody, 1, 19) is int s126 ? s126 + 1 : null,
            134 => Client110SkillsMailPackets.TryMailStateChangeLength(decryptedBody),
            135 => TryDynamicStringLength(decryptedBody, 1, 30) is int s135
                && TryDynamicStringLength(decryptedBody, s135, 30) is int e135 ? e135 + 1 : null,
            140 => 4,
            143 => 6,
            151 => TryDynamicStringLength(decryptedBody, 1, 19),
            152 => 1,
            153 => TryDynamicStringLength(decryptedBody, 1, 19),
            154 => TryDynamicStringLength(decryptedBody, 0, 255),
            155 => TryDynamicStringLength(decryptedBody, 1, 19),
            156 => TryDynamicStringLength(decryptedBody, 0, 64),
            160 => TryGiftBoxUseLength(decryptedBody, bs),
            Client110PartyPackets.RealtimeInfoCallOpcode when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            171 when decryptedBody.Length >= 3 && decryptedBody[2] == 4 => 39,
            179 => TryDynamicStringLength(decryptedBody, 3, 64),
            182 => decryptedBody[0] switch { 0 => 13, 1 => 6, _ => null },
            183 => decryptedBody[0] switch { 0 => 38, 1 => 28, _ => null },
            184 => 9,
            185 => 17,
            186 => TryAuctionSearchLength(decryptedBody),
            187 => decryptedBody[0] switch { 0 => 251, 1 => 12, _ => null },
            188 => 1,
            189 => 1,
            191 => 2,
            194 when decryptedBody.Length >= LocalClientReportPackets.PerformanceTelemetryBytes && decryptedBody[361] <= 64
                => LocalClientReportPackets.PerformanceTelemetryBytes + decryptedBody[361] * 5,
            LocalGameOptionPackets.SaveOpcode => Client110PreferencePackets.GameOptionBytes + 4,
            LocalHotkeyPackets.SaveOpcode when decryptedBody.Length >= 7 => TryHotkeySaveLength(decryptedBody),
            201 when decryptedBody.Length >= 9 && decryptedBody[7] is >= 1 and <= 32 => 9 + 7 * decryptedBody[7],
            202 => 6,
            204 => 12,
            205 => 18,
            206 => 8,
            208 => 5,
            211 => 9,
            212 when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            Client110PreferencePackets.UdpCharacteristicOpcode => Client110PreferencePackets.UdpCharacteristicBytes,
            217 => 3,
            224 => TryDynamicStringLength(decryptedBody, 0, 20),
            235 when decryptedBody.Length >= 4 && decryptedBody[3] is >= 1 and <= 56 => 4 + 2 * decryptedBody[3],
            236 when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            237 => TryTeleportLength(decryptedBody),
            Client110RecipeEnchantPackets.RecipeOpcode => Client110RecipeEnchantPackets.RecipeLength,
            Client110RecipeEnchantPackets.PortableEnchantOpcode => Client110RecipeEnchantPackets.PortableEnchantLength,
            238 => 8,
            239 when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            240 when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            247 => 13,
            248 => 11,
            249 => 12,
            251 => 6,
            Client110SkinStoragePackets.ChangeEmotionOpcode => Client110SkinStoragePackets.ChangeEmotionRequestBytes,
            256 when decryptedBody.Length >= 1 && decryptedBody[0] is >= 1 and <= 32 => 1 + 6 * decryptedBody[0],
            260 => 5,
            Client110ItemLockPackets.ItemLockOpcode
                or Client110ItemLockPackets.ItemUnlockOpcode
                or Client110ItemLockPackets.ItemUnlockCancelOpcode => Client110ItemLockPackets.RequestBytes,
            272 => 10,
            283 => TryObservedGate283Length(decryptedBody),
            284 => 6,
            Client110FriendPackets.AddOpcode => TryDynamicStringLength(decryptedBody, 3, Client110FriendPackets.MaximumNameBytes),
            LocalRosterLayoutPackets.Opcode => decryptedBody[0] switch { 0 => 12, 1 => 11, _ => (int?)null },
            307 or 308 => 4,
            310 => Client110CommercePackets.RepurchaseRequestBytes,
            315 => TryPlayerMailBatchSendLength(decryptedBody),
            Client110PreferencePackets.OperateRidableObjectOpcode => Client110PreferencePackets.OperateRidableObjectBytes,
            324 => TryMailRecipientLength(decryptedBody),
            331 => Client110SkillsMailPackets.TryManualCommandSaveLength(decryptedBody),
            Client110SkillsMailPackets.ManualCommandAllDefaultOpcode when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            334 => 20,
            Client110ItemLockPackets.UseLimitCubeOpcode => Client110ItemLockPackets.UseLimitCubeRequestBytes,
            339 when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            346 => 4,
            348 => TryDynamicStringLength(decryptedBody, 0, 14) is int s348 ? TryDynamicStringLength(decryptedBody, s348, 160) : null,
            349 => 4,
            350 => 5,
            351 => 8,
            LocalQuickChatPackets.SaveOpcode => Client110SocialPackets.QuickChatSaveBytes,
            400 => 2,
            Client110PreferencePackets.TitleBookPutOpcode => Client110PreferencePackets.TitleBookPutBytes,
            Client110TitleBookPackets.GetOpcode => Client110TitleBookPackets.GetRequestBytes,
            408 => 6,
            375 => 8,
            410 => 3,
            Client110TitleBookPackets.CloneOpcode => Client110TitleBookPackets.CloneRequestBytes,
            Client110TitleBookPackets.OtherUserListOpcode => Client110TitleBookPackets.OtherUserListRequestBytes,
            416 => Client110SocialPackets.TryLinkedChatLength(decryptedBody),
            417 when decryptedBody.Length >= 5 && decryptedBody[0] == 0
                => TryDynamicStringLength(decryptedBody, 1, LocalClientReportPackets.MaximumBody - 5),
            422 => 2,
            430 => TryForgeLength(decryptedBody),
            433 => 1 + decryptedBody[0],
            439 => Client110SkillsMailPackets.CommandLockPacketBytes,
            449 when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            450 => 2,
            451 => 13,
            462 => 18,
            465 => TryClientReport465Length(decryptedBody),
            Client110CommercePackets.ImageCommunicationUseOpcode when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            468 => 16,
            469 => 4,
            483 => 2,
            490 => 4,
            494 => Client110CommercePackets.TryClassChangeScrollLength(decryptedBody),
            495 => 5,
            LocalClientPreferencePackets.QuestNotificationsOpcode when decryptedBody[0] <= 4 => 1 + 4 * decryptedBody[0],
            LocalComboPackets.UploadOpcode => TryComboSkillInfoLength(decryptedBody),
            501 => 2,
            507 => 19,
            510 => TryCashPackageOpenLength(decryptedBody),
            527 => 2,
            Client110CargoTransportPackets.Opcode => Client110CargoTransportPackets.RequestBytes,
            585 => TrySecurityReportLength(decryptedBody),
            590 => TryDynamicStringLength(decryptedBody, 1, 1) is int s590 ? s590 + 10 : null,
            591 => 2,
            592 => 1,
            593 => 13,
            595 when decryptedBody.Length >= 4 && decryptedBody[3] is >= 1 and <= 32 => 4 + 3 * decryptedBody[3],
            603 when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            623 => 13,
            650 => 1,
            651 => 1,
            652 => 2,
            654 => 9,
            656 => TryRaidCreateLength(decryptedBody),
            657 => 2,
            659 => 2,
            660 => 4,
            661 => 12,
            662 => TryRaidModifyLength(decryptedBody),
            679 => 2,
            LocalFatePackets.RankShopOpcode when LocalFatePackets.IsEvent110(decryptedBody)
                => LocalFatePackets.EventRequestLength110(decryptedBody),
            Client110AttendanceEventPackets.EventSpecialRewardOpcode => Client110AttendanceEventPackets.EventSpecialRewardRequestBytes,
            682 => 1,
            684 or 692 when decryptedBody.Length >= 4 => TryDynamicStringLength(decryptedBody, 0, 30),
            705 or 706 => Client110AssetsPackets.BagSortLockRequestLength,
            707 => 4,
            731 => TryDynamicStringLength(decryptedBody, 0, 255),
            Client110QuestPackets.OpenHiddenQuestOpcode => Client110QuestPackets.OpenHiddenQuestBytes,
            732 => TryDynamicStringLength(decryptedBody, 4, 255) is int s732 ? s732 + 6 : null,
            733 => TryDynamicStringLength(decryptedBody, 1, 255),
            734 => 1,
            735 when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            737 => TryDynamicStringLength(decryptedBody, 0, 64) is int s737 ? s737 + 4 : null,
            740 => 5,
            741 => TryDynamicStringLength(decryptedBody, 1, 64),
            Client110CommercePackets.MaterialBuyOpcode => Client110CommercePackets.TryMaterialBuy742Length(decryptedBody, bs),
            744 => decryptedBody.Length >= 844 ? null : 744,
            753 => 4,
            777 => 15,
            778 => 28,
            779 => 4,
            Client110EpicBookCraftPackets.Opcode => Client110EpicBookCraftPackets.RequestBytes,
            781 => 1,
            Client110WeeklyDungeonPackets.RequestInfoOpcode => Client110WeeklyDungeonPackets.TryRequestInfoLength(decryptedBody),
            Client110WeeklyDungeonPackets.SetConfigOpcode => Client110WeeklyDungeonPackets.ColumnCount,
            Client110PreferencePackets.RequestUserChannelOpcode => TryDynamicStringLength(decryptedBody, 1, Client110PreferencePackets.RequestUserChannelMaxNameBytes),
            825 => TryRaidSearchLength(decryptedBody),
            826 => 8,
            857 => 4,
            862 => 1,
            863 => 4,
            874 => 10,
            883 => 4,
            Client110CommercePackets.TradingSystemOpcode => Client110CommercePackets.TradingSystemRequestBytes,
            897 => 76,
            907 when decryptedBody.Length >= 8 && decryptedBody[6] is >= 1 and <= 32 => 8 + 7 * decryptedBody[6],
            908 => 8,
            943 => 15,
            972 => 14,
            1015 => 1,
            1016 => 8,
            1017 => 5,
            1018 => 8,
            Client110AttendanceEventPackets.WeeklyAttendanceCommandOpcode => Client110AttendanceEventPackets.WeeklyAttendanceRequestBytes,
            1122 => 15,
            1134 => TryU32RowCountLength(decryptedBody, LocalClientReportPackets.MaximumLagRows, 17),
            1256 => 21,
            1280 => 4,
            1281 => TryU16RowCountLength(decryptedBody, 0, 2, 64, 11),
            Client110AttendanceEventPackets.DailyAttendanceCommandOpcode => Client110AttendanceEventPackets.DailyAttendanceRequestBytes,
            1289 => 10,
            Client110GuildSocialExtPackets.HongbaoListOpcode when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            1297 => 18,
            1299 => 2,
            Client110GuildSocialExtPackets.SpecInfoOpcode when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            1302 => 24,
            1314 => 29,
            1353 => Client110BakalRaidPackets.TryResolveC2SPaddingLength(opcode, decryptedBody),
            1396 => decryptedBody.Length >= Client110PartyPackets.SearchRequest80Bytes
                    && decryptedBody.AsSpan(Client110PartyPackets.SearchRequestBytes, 4).IndexOfAnyExcept((byte)0) >= 0
                ? Client110PartyPackets.SearchRequest80Bytes
                : decryptedBody.Length >= Client110PartyPackets.SearchRequestShortBytes
                    && decryptedBody.Length < Client110PartyPackets.SearchRequestBytes
                ? Client110PartyPackets.SearchRequestShortBytes
                : Client110PartyPackets.SearchRequestBytes,
            LocalAdventurePackets.ProfileRequest => decryptedBody.Length >= 6
                    && decryptedBody.AsSpan(2, 4).IndexOfAnyExcept((byte)0) >= 0
                ? 6
                : 2,
            1406 => 9,
            LocalClientPreferencePackets.CinematicSkipOpcode => 2,
            1419 => TryU16RowCountLength(decryptedBody, 4, 6, 64, 42),
            1421 => 6,
            1422 => 4,
            Client110AccountFriendPackets.AddRequestOpcode => Client110AccountFriendPackets.TryAddRequestLength(decryptedBody),
            Client110AccountFriendPackets.AcceptOpcode => Client110AccountFriendPackets.TryAcceptLength(decryptedBody),
            Client110AccountFriendPackets.DeleteOpcode => Client110AccountFriendPackets.TryDeleteLength(decryptedBody),
            Client110AccountFriendPackets.RefuseCancelOpcode => Client110AccountFriendPackets.TryRefuseCancelLength(decryptedBody),
            Client110AccountFriendPackets.UpdateInfoOpcode => Client110AccountFriendPackets.TryUpdateInfoLength(decryptedBody),
            1445 => decryptedBody[0] switch
            {
                2 => 6,
                0 or 1 => TryDynamicStringLength(decryptedBody, 1, 60),
                _ => null
            },
            LocalAdventurePackets.CreateName when decryptedBody.Length >= 4 => TryDynamicStringLength(decryptedBody, 0, 16),
            LocalAdventurePackets.CheckName when decryptedBody.Length >= 4 => TryDynamicStringLength(decryptedBody, 0, 16),
            LocalAdventurePackets.Candidates => 2,
            LocalAdventurePackets.Register => 7,
            LocalAdventurePackets.Remove => 2,
            1491 => 1,
            1492 => 2,
            1498 => 2,
            1499 => 4,
            1500 => TryDynamicStringLength(decryptedBody, 5, 64),
            Client110PreferencePackets.TrainingRoomBaseInfoOpcode when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            Client110TrainingRoomPackets.DetailInfoOpcode => Client110TrainingRoomPackets.DetailInfoRequestBytes,
            Client110TrainingRoomPackets.DetailDamageReportOpcode => Client110TrainingRoomPackets.TryDetailDamageLength(decryptedBody),
            Client110TrainingRoomPackets.StopwatchOpcode => Client110TrainingRoomPackets.StopwatchReportBytes,
            Client110TrainingRoomPackets.DamageLogOpcode => Client110TrainingRoomPackets.TryDamageLogLength(decryptedBody),
            1532 when decryptedBody[0] is >= 1 and <= 64 => 1 + decryptedBody[0] * 4,
            1538 => 20,
            Client110DungeonPackets.AssaultModeSelectOpcode => Client110DungeonPackets.AssaultModeSelectRequestBytes,
            Client110SkinStoragePackets.SendEmoticonOpcode => Client110SkinStoragePackets.SendEmoticonRequestBytes,
            1561 => 34,
            1563 => TryU32RowCountLength(decryptedBody, LocalClientReportPackets.MaximumMemoryRows, 8),
            1565 => 44,
            1566 => 4,
            Client110SkinStoragePackets.MakeSkinOpcode => Client110SkinStoragePackets.MakeSkinRequestBytes,
            1634 => 12,
            1645 => 1,
            1647 => 24,
            Client110PartyPackets.RejoinPartyOpcode => Client110PartyPackets.RejoinPartyRequestBytes,
            1650 => 39,
            1651 => 8,
            1652 => 2,
            Client110AccountFriendPackets.UpdateGroupOpcode => Client110AccountFriendPackets.UpdateGroupRequestBytes,
            Client110PreferencePackets.AccountFriendRefreshOpcode when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            1703 => 18,
            1715 => 17,
            1719 => 20,
            1721 => Client110EquipmentBookPackets.CarvingRequestBytes,
            1722 => 23,
            LocalAdventurePackets.SelectChallenge => 2,
            1724 => 3,
            Client110QuestPackets.QuestSkipByButtonOpcode => Client110QuestPackets.QuestSkipByButtonBytes,
            1733 => 5,
            1734 => 9,
            1738 => Client110EquipmentBookPackets.FusionRequestBytes,
            1739 => Client110EquipmentBookPackets.SeparationRequestBytes,
            1740 => Client110EquipmentBookPackets.FusionRerollRequestBytes,
            Client110GuildHallPackets.HallPopupOpcode when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            1762 => 69,
            1767 => 29,
            1768 => 19,
            Client110SocialPackets.CommunityStatusOpcode => 1,
            1772 => 15,
            Client110GuildCelebrationPackets.MiniGameRoomOpcode => decryptedBody.Length >= 25 ? 25 : 12,
            Client110GuildCelebrationPackets.MiniGameDanceOpcode => decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 ? 0 : 13,
            1782 => 18,
            1783 => 34,
            1784 => 25,
            1786 => 20,
            1787 => 45,
            1788 => 29,
            1793 => 68,
            1794 => 4,
            1795 => 8,
            1798 => 73,
            1799 when decryptedBody.Length >= 8 => TryDynamicStringLength(decryptedBody, 4, 24),
            1800 => 1,
            1801 => 4,
            1802 => 13,
            LocalAradGabrielPackets.BuyOpcode => 4,
            LocalAradGabrielPackets.CloseOpcode => 0,
            1818 => 21,
            1822 => 45,
            1823 => 29,
            Client110ChnWeeklyMissionPackets.CommandOpcode => Client110ChnWeeklyMissionPackets.RequestBytes,
            1826 => 6,
            1829 => 24,
            1830 => 13,
            1831 => 13,
            1833 => 104,
            1834 or 1835 => 8,
            1836 => 9,
            1837 or 1838 => 4,
            1840 => 8,
            1841 when decryptedBody[0] <= 100 => 61 + 8 * decryptedBody[0],
            1842 => 65,
            1847 => 23,
            1854 => 11,
            1855 => 6,
            1856 => 16,
            Client110ReturnPackets.Opcode => Client110ReturnPackets.RequestBytes,
            1875 => 37,
            1876 => 4,
            1880 => 14,
            1891 => 17,
            LocalFatePackets.ResultOpcode or LocalFatePackets.EquipmentOpcode => 8,
            LocalFatePackets.AbilityReportOpcode => 12,
            LocalFatePackets.AuthorizeOpcode110 => 0,
            LocalFatePackets.NodeOpcode110 => 19,
            1901 => Client110BakalRaidPackets.TryResolveC2SPaddingLength(opcode, decryptedBody),
            1902 => 25,
            1903 => Client110EquipmentBookPackets.BakalAutoRollRequestBytes,
            Client110SkillsMailPackets.SkillAdditionalDataOpcode => Client110SkillsMailPackets.SkillAdditionalDataBytes,
            Client110PreferencePackets.DungeonAndLifeTutorialOpcode => Client110PreferencePackets.DungeonAndLifeTutorialBytes,
            Client110DungeonAndLifePackets.RemoveTreeOpcode => Client110DungeonAndLifePackets.RemoveTreeRequestBytes,
            Client110DungeonAndLifePackets.ConvertItemsOpcode => Client110DungeonAndLifePackets.ConvertItemsRequestBytes,
            Client110DungeonAndLifePackets.MoveItemSlotOpcode => Client110DungeonAndLifePackets.MoveItemSlotRequestBytes,
            Client110DungeonAndLifePackets.ExpandInvenSlotOpcode when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            Client110DungeonAndLifePackets.DonateItemsOpcode => Client110DungeonAndLifePackets.DonateItemsRequestBytes,
            Client110DungeonAndLifePackets.RequestNpcOpcode => Client110DungeonAndLifePackets.RequestNpcRequestBytes,
            Client110DungeonAndLifePackets.CollectionOfPlantsOpcode => Client110DungeonAndLifePackets.CollectionOfPlantsRequestBytes,
            Client110DungeonAndLifePackets.GetMissionRewardOpcode => Client110DungeonAndLifePackets.GetMissionRewardRequestBytes,
            Client110DungeonAndLifePackets.SetClothesForNpcOpcode => Client110DungeonAndLifePackets.SetClothesForNpcRequestBytes,
            Client110DungeonAndLifePackets.UseFountainOpcode => Client110DungeonAndLifePackets.UseFountainRequestBytes,
            Client110DungeonAndLifePackets.SummonNpcOpcode => Client110DungeonAndLifePackets.SummonNpcRequestBytes,
            Client110DungeonAndLifePackets.GetRewardFromFountainOpcode when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            Client110DungeonAndLifePackets.GetFountainBuffOpcode when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            Client110PreferencePackets.DungeonAndLifeBuildOpcode => Client110PreferencePackets.DungeonAndLifeBuildBytes,
            Client110DungeonAndLifePackets.ItemManufacturerOpcode => Client110DungeonAndLifePackets.ItemManufacturerRequestBytes,
            Client110DungeonAndLifePackets.CropsOpcode => Client110DungeonAndLifePackets.CropsRequestBytes,
            Client110DungeonAndLifePackets.ShopOpcode => Client110DungeonAndLifePackets.ShopRequestBytes,
            Client110DungeonAndLifePackets.FishingOpcode => Client110DungeonAndLifePackets.FishingRequestBytes,
            1927 or 1952 => 17,
            1931 => 9,
            1934 or 1935 => 21,
            Client110SummerStageV1.IsolatedCommandOpcode => Client110SummerStageV1.RequestBytes,
            1946 => 6,
            1947 => 6,
            1978 => 36,
            1984 when decryptedBody.AsSpan().IndexOfAnyExcept((byte)0) < 0 => 0,
            Client110MainMissionPackets.Command => Client110MainMissionPackets.RequestBytes,
            1987 or 1988 or 1989 or 1990 or 1991 or 2008 or 2009 or 2036 or 2098 or 2099 or 2127 or 2130 or 2132
                => Client110AdvancedDungeonPackets.TryKnownC2SLength(opcode, decryptedBody),
            1992 or 1993 or 1994 or 1995 or 1998 or 1999 or 2000 or 2001 or 2004 or 2005
                => Client110NoblesseCodePackets.TryKnownC2SLength(opcode, decryptedBody),
            2012 => 37,
            2013 => 38,
            Client110ElvenmerePackets.TeleportMapOpcode => Client110ElvenmerePackets.TeleportMapRequestBytes,
            Client110MonsterCollectionPackets.ConversionOpcode => Client110MonsterCollectionPackets.ConversionRequestBytes,
            Client110MonsterCollectionPackets.UpgradeOpcode => Client110MonsterCollectionPackets.UpgradeRequestBytes,
            Client110MonsterCollectionPackets.GroupRewardOpcode => Client110MonsterCollectionPackets.GroupRewardRequestBytes,
            Client110ItemDictionaryBookmarkPackets.RequestOpcode => Client110ItemDictionaryBookmarkPackets.RequestBytes,
            Client110SkinStoragePackets.EmoticonShortcutOpcode => Client110SkinStoragePackets.TryEmoticonShortcutLength(decryptedBody),
            2039 => 20,
            2042 or 2043 or 2044 or 2045 or 2046 or 2079 or 2142 => Client110LegionPreBakalPackets.TryKnownC2SLength(opcode, decryptedBody),
            2053 => 21,
            2054 => 20,
            2055 => 25,
            2061 or 2069 or 2070 or 2071 or 2072 or 2073 or 2088 or 2120 => Client110BakalRaidPackets.TryResolveC2SPaddingLength(opcode, decryptedBody),
            2068 => 121,
            2074 => Client110EquipmentBookPackets.BakalWeaponCraftRequestBytes,
            2075 => Client110EquipmentBookPackets.BakalWeaponOptionChangeRequestBytes,
            2077 => 48,
            2082 => 130,
            Client110SkillsMailPackets.FedExMailStateChangeOpcode => Client110SkillsMailPackets.TryMailStateChangeLength(decryptedBody),
            2091 => Client110EquipmentBookPackets.BakalWeaponFlameRollRequestBytes,
            2092 => Client110EquipmentBookPackets.BakalWeaponFlameApplyRequestBytes,
            Client110FestivalItemsPackets.ExchangePaymentItemOpcode => Client110FestivalItemsPackets.ExchangePaymentItemRequestBytes,
            LocalAdventurePackets.AccountFlagUpgradeOpcode => 21,
            Client110PartyPackets.ConnectReportOpcode => Client110PartyPackets.ConnectReportBytes,
            2134 => Client110EquipmentBookPackets.SeonUpgradeRequestBytes,
            2135 => 8,
            2136 => 12,
            Client110SkinStoragePackets.UseSprayOpcode => Client110SkinStoragePackets.UseSprayRequestBytes,
            Client110AdventureCollectionPackets.RequestOpcode => Client110AdventureCollectionPackets.RequestLogicalBytes,
            Client110GrowthPackets.EquipmentSpecificitySaveOpcode => Client110GrowthPackets.EquipmentSpecificitySaveRequestBytes,
            Client110PreferencePackets.SynopsisReadOpcode => Client110PreferencePackets.SynopsisReadBytes,
            Client110PreferencePackets.GrowthGuideUiInfoCommandOpcode => Client110PreferencePackets.GrowthGuideUiInfoBytes,
            Client110GrowthPackets.BakalWeaponEffectOpcode => Client110GrowthPackets.BakalWeaponEffectRequestBytes,
            Client110AttendanceEventPackets.EventCenterCommandOpcode => Client110AttendanceEventPackets.EventCenterRequestBytes,
            Client110PartyPackets.ExpandingPartyUserInfoOpcode => Client110PartyPackets.ExpandingPartyUserInfoRequestBytes,
            Client110PartyPackets.ExpandingPartyJoinOrInviteOpcode => Client110PartyPackets.ExpandingPartyJoinOrInviteRequestBytes,
            2154 => 33,
            2155 => 173,
            2158 => 36,
            2159 or 2161 => TryDynamicStringLength(decryptedBody, 0, WireRules.MaximumFrameBytes - 17),
            Client110AchievementPackets.RequestOpcode => Client110AchievementPackets.RequestBytes,
            _ => null
        };
        if (logicalLength is not int target || target < 0 || target > decryptedBody.Length)
            return decryptedBody;
        int pad = decryptedBody.Length - target;
        if (pad <= 0 || pad > bs || (pad == bs && target > 0))
            return decryptedBody;
        for (int i = target; i < decryptedBody.Length; i++)
        {
            if (decryptedBody[i] != 0)
                return decryptedBody;
        }
        return decryptedBody.AsSpan(0, target).ToArray();
    }

    private static int? TrySecurityReportLength(ReadOnlySpan<byte> body)
    {
        if (body.Length < 4) return null;
        return BinaryPrimitives.ReadUInt32LittleEndian(body) switch
        {
            48 when body.Length >= 40 && body.Slice(8, 32).IndexOfAnyExcept((byte)0) >= 0 => 40,
            0 or 1 or 2 or 3 or 6 or 15 or 19 or 41 or 42 or 48 or 49 or 56 or 58 or 61 or 79 or 84 => 8,
            14 or 55 or 62 or 63 => 12,
            50 => TryDynamicStringLength(body, 4, 1024),
            78 => TryDynamicStringLength(body, 4, 256),
            _ => null
        };
    }

    private static int? TryU32RowCountLength(ReadOnlySpan<byte> body, uint maxRows, int rowWidth)
    {
        if (body.Length < 4) return null;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body);
        if (count > maxRows) return null;
        return 4 + (int)count * rowWidth;
    }

    private static int? TryU16RowCountLength(ReadOnlySpan<byte> body, int countOffset, int headerBytes, ushort maxRows, int rowWidth)
    {
        if (body.Length < headerBytes) return null;
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(countOffset, 2));
        if (count > maxRows) return null;
        return headerBytes + count * rowWidth;
    }

    private static int? TryClientReport465Length(ReadOnlySpan<byte> body)
    {
        if (body.Length is 6 or 10) return body.Length;
        if (body.Length < 10) return null;
        // Native 110CN C465 (0x5952cc8): U16(kind) + U32(value) = 6B; kind==0x20 appends U32(elapsed) = 10B.
        // Also preserve 10B whenever bytes [6..10) carry any non-zero payload.
        if (BinaryPrimitives.ReadUInt16LittleEndian(body) == 0x20 || body.Slice(6, 4).IndexOfAnyExcept((byte)0) >= 0)
            return 10;
        return 6;
    }

    private static int? TrySelectorLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C15 (slot 1, bs=8) has two verified forms: 4B U32(target) and 6B U32(target)+U16(0).
        // Unpadded 6B with zero U16 stays 6B; 8B padded frames with zero [4..6) trim to 4B (matching
        // LocalDungeonPackets.ReadSelector and transport tests), while any non-zero [4..6) stays untrimmed.
        if (body.Length == 4) return 4;
        if (body.Length < 6) return null;
        if (body[4] != 0 || body[5] != 0) return null;
        return body.Length == 6 ? 6 : 4;
    }

    private static int? TryLotteryLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C27 (slot 13, bs=8): 8 sites write 4B U16(mode)+U16(slot) (slot != 0),
        // and 1 site (0x52a2123) writes 2B U16(slot).
        if (body.Length < 2) return null;
        if (body.Length is 2 or 4) return body.Length;
        if (body.Length < 4) return null;
        return (body[2] != 0 || body[3] != 0) ? 4 : 2;
    }

    /// <summary>
    /// Derives the logical length of a native 110CN C160 gift-box request (slot 6, bs=8) before
    /// stripping trailing zero block padding. Supports 6B single random, 8B random/batch, and
    /// variable selection boxes (10 + 4*N + 5*A + 16*R bytes, requiring non-zero unique item IDs).
    /// </summary>
    public static int? TryGiftBoxUseLength(ReadOnlySpan<byte> body, int blockSize = 8)
    {
        if (blockSize <= 0 || body.Length < 6 || body.Length > 6385 + blockSize - 1)
            return null;
        ushort slot = BinaryPrimitives.ReadUInt16LittleEndian(body);
        uint opens = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2, 4));
        if (slot is not ((>= 3 and <= 8) or (>= 65 and <= 120)) || opens == 0)
            return null;
        if (body.Length == 6)
            return opens == 1 ? 6 : null;
        if (body.Length == 8)
            return body[6] == 0 && body[7] == 0 ? 8 : null;
        if (opens != 1 || body.Length < 14)
            return null;

        int maxPad = Math.Min(blockSize - 1, body.Length - 14);
        for (int pad = 0; pad <= maxPad; pad++)
        {
            if (pad > 0 && body[body.Length - pad] != 0)
                break;
            int candidateLength = body.Length - pad;
            if (IsValidGiftBoxSelection(body.Slice(0, candidateLength)))
                return candidateLength;
        }
        return null;
    }

    private static bool IsValidGiftBoxSelection(ReadOnlySpan<byte> body)
    {
        if (body.Length < 14 || body.Length > 6385) return false;
        for (int count = 1; count <= 255 && 10 + 4 * count <= body.Length; count++)
        {
            int at = 8 + 4 * count;
            int attributes = body[at];
            int runesAt = at + 1 + 5 * attributes;
            if (attributes > count || runesAt >= body.Length) continue;
            int runes = body[runesAt];
            if (runes > count || body.Length != runesAt + 1 + 16 * runes) continue;

            var unique = new HashSet<uint>(count);
            bool valid = true;
            for (int i = 0; i < count; i++)
            {
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(8 + 4 * i, 4));
                if (id is 0 or uint.MaxValue || !unique.Add(id))
                {
                    valid = false;
                    break;
                }
            }
            if (!valid) continue;

            HashSet<uint>? seen = attributes > 0 || runes > 0 ? new HashSet<uint>(count) : null;
            for (int i = 0; i < attributes; i++)
            {
                int offset = at + 1 + 5 * i;
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset, 4));
                if (!unique.Contains(id) || !seen!.Add(id))
                {
                    valid = false;
                    break;
                }
            }
            if (!valid) continue;

            seen?.Clear();
            for (int i = 0; i < runes; i++)
            {
                int offset = runesAt + 1 + 16 * i;
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset, 4));
                uint first = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset + 4, 4));
                uint second = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset + 8, 4));
                uint third = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset + 12, 4));
                if (!unique.Contains(id) || !seen!.Add(id)
                    || first > byte.MaxValue || second > byte.MaxValue || third > byte.MaxValue)
                {
                    valid = false;
                    break;
                }
            }
            if (valid) return true;
        }
        return false;
    }

    private static int? TryEquipmentUpgradeLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C80 (0x468e31d / 0x468eb6f, slot 10, bs=4):
        // 12B fixed prefix + DSTR(name, max 512) + U16(npc) + U16(npcMat) + U8(110CN tail) = strEnd + 5.
        if (TryDynamicStringLength(body, 12, 512) is not int strEnd) return null;
        int total = strEnd + 5;
        return total <= body.Length ? total : null;
    }

    private static int? TryForgeLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C430 (0x468773f, slot 10, bs=4):
        // 9B fixed prefix + DSTR(name, max 512) + U8(mode) = strEnd + 1.
        if (TryDynamicStringLength(body, 9, 512) is not int strEnd) return null;
        int total = strEnd + 1;
        return total <= body.Length ? total : null;
    }

    private static int? TryCashPackageOpenLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C510 (0x414e8a3 / 0x444f128, slot 6, bs=8):
        // U16(slot) + U8(count) + count * (U32(itemId) + U8(option)) = 3 + 5 * count.
        if (body.Length < 3) return null;
        int total = 3 + 5 * body[2];
        return total <= body.Length ? total : null;
    }

    private static int? TryTeleportLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C237 (slot 13, bs=8): 16B (block-aligned, no padding) or 17B with non-zero NativeMode (1..3, padded to 24B).
        if (body.Length is 16 or 17) return body.Length;
        return body.Length > 17 && body[16] != 0 ? 17 : null;
    }

    private static int? TryMailRecipientLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C324 (0x4ae34a5, slot 2, bs=16): DSTR(name, max 19) + U8(server) = strEnd + 1.
        if (TryDynamicStringLength(body, 0, 19) is not int strEnd) return null;
        int total = strEnd + 1;
        return total <= body.Length ? total : null;
    }

    private static int? TryPlayerMailSendLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C94 (0x4aeb4bd, slot 10, bs=4):
        // DSTR(recipient, max 19) + U32(gold) + 11B(single attachment) + DSTR(body, max 510) + U32(special) + U8(server).
        if (TryDynamicStringLength(body, 0, 19) is not int nameEnd) return null;
        if (TryDynamicStringLength(body, nameEnd + 15, 510) is not int textEnd) return null;
        int total = textEnd + 5;
        return total <= body.Length ? total : null;
    }

    private static int? TryPlayerMailBatchSendLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C315 (0x4aeb3b0, slot 7, bs=8):
        // DSTR(recipient, max 19) + U32(gold) + U8(count 1..10) + count*11B + DSTR(body, max 510) + U32(special) + U8(server).
        if (TryDynamicStringLength(body, 0, 19) is not int nameEnd) return null;
        int countOffset = nameEnd + 4;
        if (countOffset >= body.Length) return null;
        byte count = body[countOffset];
        if (count is 0 or > 10) return null;
        int textOffset = countOffset + 1 + count * 11;
        if (TryDynamicStringLength(body, textOffset, 510) is not int textEnd) return null;
        int total = textEnd + 5;
        return total <= body.Length ? total : null;
    }

    private static int? TryAuctionSearchLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C186 (slot 4, bs=16):
        // Sub=1 (gold): 10 + 4 * cnt.
        // Sub=0 (ordinary): 10 + 8 * cnt + 6 + 3 + 168 + 62 (= 249 + 8 * cnt) + DSTR(keyword, max 320B).
        if (body.Length < 10) return null;
        byte subtype = body[0];
        byte count = body[7];
        if (subtype == 1)
        {
            int goldTotal = 10 + 4 * count;
            return goldTotal <= body.Length ? goldTotal : null;
        }
        if (subtype != 0 || count > 100) return null;
        return TryDynamicStringLength(body, 249 + 8 * count, 320);
    }

    private static int? TryDungeonEnterLength(ReadOnlySpan<byte> body)
    {
        if (body.Length is 21 or 25) return body.Length;
        if (body.Length < 25) return null;
        return body.Slice(21, 4).IndexOfAnyExcept((byte)0) >= 0 ? 25 : 21;
    }

    private static int? TryUdpReportLength(ReadOnlySpan<byte> body)
    {
        // Native C2 (0x51fb150): U8 + U32 + U32 + 3xU16 (15B) + DSTR(mac, max 256)
        return TryDynamicStringLength(body, 15, 256);
    }

    private static int? TryPartyPeerLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C10 (slot 10, bs=4):
        // - 11B (padded 12B): mode 1 (trade), 2, 3, 4, 0x0d, 0x11
        // - 15B (padded 16B): mode 0 (party invite, 0x144a5be90), 0x0a, 0x0c, 0x10
        // - 13B (padded 16B): mode 0x0f (nearby menu), 0x12
        if (body.Length < 3) return null;
        int target = body[2] switch
        {
            1 or 2 or 3 or 4 or 0x0d or 0x11 => 11,
            0 or 0x0a or 0x0c or 0x10 => body.Length == 13 ? 13 : 15,
            _ => 13
        };
        return target <= body.Length ? target : null;
    }

    private static int? TryPartyAnswerLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C11 (slot 11, bs=8): accept 7B pads to 8B; decline 9B pads to 16B.
        return body.Length switch
        {
            8 => 7,
            16 => 9,
            _ => null
        };
    }

    private static int? TryPartyCreateLength(ReadOnlySpan<byte> padded, int blockSize)
    {
        if (padded.Length < 18) return null;
        byte style = padded[1];
        int cursor = 2;
        if (style == 0)
        {
            if (padded.Length < 6) return null;
            uint titleLen = BinaryPrimitives.ReadUInt32LittleEndian(padded.Slice(2, 4));
            if (titleLen > 128) return null;
            cursor = checked(6 + (int)titleLen);
        }
        int fixedEnd = cursor + 12; // cap(1)+dungeon(4)+diff(1)+d6(2)+d8(1)+semiType(1)+semiMode(2)
        // Pass 1: match confirmed 110CN C12 variants with 0xFFFFFFFF sentinel longest-first:
        // 30+t (UI 8B roles), 23+t (standard), 22+t (no options).
        ReadOnlySpan<int> deltas = [12, 5, 4];
        foreach (int delta in deltas)
        {
            int cand = fixedEnd + delta;
            if (cand > padded.Length || padded.Length - cand >= blockSize) continue;
            if (BinaryPrimitives.ReadUInt32LittleEndian(padded.Slice(cand - 4, 4)) != 0xFFFF_FFFFu) continue;
            if (IsAllZero(padded[cand..])) return cand;
        }
        // Pass 2: live 110CN Variant 2 (fixedEnd + 12 = 8B slot roles + U32 trailing field) may carry
        // a non-0xFFFFFFFF trailing U32 (e.g. 17 on style=2 quick/dungeon party create).
        int uiCand = fixedEnd + 12;
        if (uiCand <= padded.Length
            && padded.Length - uiCand < blockSize
            && IsAllZero(padded[uiCand..])
            && !IsAllZero(padded.Slice(fixedEnd, 12)))
        {
            return uiCand;
        }
        return null;

        static bool IsAllZero(ReadOnlySpan<byte> span)
        {
            for (int i = 0; i < span.Length; i++)
                if (span[i] != 0) return false;
            return true;
        }
    }

    private static int? TryRaidCreateLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C656 (0x3da19a2, bs=16): U8(type) + DSTR(title, max 255B) + 5B (+1 U8 over 100-cap).
        if (TryDynamicStringLength(body, 1, 255) is not int strEnd) return null;
        int total = strEnd + 5;
        return total <= body.Length ? total : null;
    }

    private static int? TryRaidModifyLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C662 (0x3da0337, bs=16): U8(type) + DSTR(title, max 255B) + 2B (+1 U8 over 100-cap).
        if (TryDynamicStringLength(body, 1, 255) is not int strEnd) return null;
        int total = strEnd + 2;
        return total <= body.Length ? total : null;
    }

    private static int? TryRaidSearchLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C825 (bs=8): kind=1 => 1B; kind=0 => 13B + DSTR(title, max 255B).
        if (body.Length == 0) return null;
        return body[0] == 1 ? 1 : TryDynamicStringLength(body, 13, 255);
    }

    private static int? TryHotkeySaveLength(ReadOnlySpan<byte> body)
    {
        // Native 110CN C198 (0x428a746): U32(len) + Raw(len) + U8(isPerChar) + U8(layout) => 6 + len.
        if (TryDynamicStringLength(body, 0, LocalHotkeyPackets.MaximumDataLength) is not int strEnd || strEnd < 5)
            return null;
        int ext = strEnd + 2;
        return ext <= body.Length ? ext : null;
    }

    private static int? TryQuestAcceptLength(ReadOnlySpan<byte> body)
    {
        // Native C31 (slot 3, Twofish 16B) carries either U16(questId) or U16(questId)+U16(extra)
        // followed by zero block padding.
        return (body[2] != 0 || body[3] != 0) ? 4 : 2;
    }

    private static int? TryObservedGate283Length(ReadOnlySpan<byte> body)
    {
        // Native 110CN C283 (slot 3, Twofish 16B): 4B payload + 4B VerificationTail + 8B zero padding.
        // Only trim when length is 16, tail [8..16) is strictly zero, and [0..8) passes VerificationTail(businessLength: 4).
        if (body.Length != 16 || body[8..].IndexOfAnyExcept((byte)0) >= 0)
            return null;
        return VerificationTail.Compute(body[..4]).AsSpan().SequenceEqual(body.Slice(4, 4))
            ? 8
            : null;
    }

    private static int? TryDynamicStringLength(ReadOnlySpan<byte> body, int offset, int maxStringBytes)
    {
        if (offset + 4 > body.Length) return null;
        int len = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(offset, 4));
        if (len < 0 || len > maxStringBytes || offset + 4 + len > body.Length) return null;
        return offset + 4 + len;
    }

    private static int? TryCreateCharacterLength(ReadOnlySpan<byte> body, int blockSize)
    {
        if (TryDynamicStringLength(body, 1, 30) is not int afterName) return null;
        // Native 110CN C5 sends 12-byte options (0x6f0b90 ordinary / 0x2eaeeb0 event create) or 9-byte variant (0x420660).
        foreach (int optLen in new[] { 12, 9 })
        {
            int candidate = afterName + optLen;
            int pad = body.Length - candidate;
            if (pad >= 0 && pad < blockSize)
            {
                bool allZero = true;
                for (int i = candidate; i < body.Length; i++)
                    if (body[i] != 0) { allZero = false; break; }
                if (allZero && Client110EntryPackets.IsSupportedCreateOptions(body[0], body.Slice(afterName, optLen)))
                    return candidate;
            }
        }
        return null;
    }

    public static byte[] EncodeGameC2S(byte @class, ushort opcode, ushort sequence, ReadOnlySpan<byte> plaintextBody,
        Client110PacketCrypto? crypto)
    {
        byte[] paddedPlain;
        byte[] encrypted;
        if (plaintextBody.IsEmpty)
        {
            paddedPlain = [];
            encrypted = [];
        }
        else
        {
            if (crypto is null)
                throw new ProtocolException("110CN game crypto not initialized");
            int paddedLen = Client110PacketCrypto.PaddedLength(opcode, plaintextBody.Length);
            paddedPlain = new byte[paddedLen];
            plaintextBody.CopyTo(paddedPlain);
            encrypted = crypto.Encrypt(opcode, paddedPlain);
        }

        byte[] crcSpan = new byte[2 + paddedPlain.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(crcSpan, sequence);
        paddedPlain.CopyTo(crcSpan.AsSpan(2));

        int totalLen = C2SHeaderSize + encrypted.Length;
        byte[] raw = new byte[totalLen];
        raw[0] = @class;
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(1), opcode);
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(3), totalLen);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(7), PacketCodec.Checksum(crcSpan));
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(11), sequence);
        encrypted.CopyTo(raw.AsSpan(C2SHeaderSize));
        return raw;
    }

    public static bool TryExtractN1CodecMaterial(ReadOnlySpan<byte> n1PlaintextBody, out byte[] material)
    {
        material = [];
        if (n1PlaintextBody.Length < 4) return false;
        int protoLen = BinaryPrimitives.ReadInt32LittleEndian(n1PlaintextBody.Slice(0, 4));
        if (protoLen <= 0 || 4 + protoLen > n1PlaintextBody.Length) return false;
        var proto = n1PlaintextBody.Slice(4, protoLen);
        int pos = 0;
        while (pos < proto.Length)
        {
            if (!TryReadVarint(proto, ref pos, out ulong tag)) return false;
            uint fieldNumber = (uint)(tag >> 3);
            uint wireType = (uint)(tag & 7);
            if (wireType == 0)
            {
                if (!TryReadVarint(proto, ref pos, out _)) return false;
            }
            else if (wireType == 2)
            {
                if (!TryReadVarint(proto, ref pos, out ulong len) || len > (ulong)(proto.Length - pos)) return false;
                if (fieldNumber == 3 && len == Client110PacketCrypto.CodecMaterialLength)
                {
                    material = proto.Slice(pos, (int)len).ToArray();
                    return true;
                }
                pos += (int)len;
            }
            else if (wireType == 1)
            {
                if (pos + 8 > proto.Length) return false;
                pos += 8;
            }
            else if (wireType == 5)
            {
                if (pos + 4 > proto.Length) return false;
                pos += 4;
            }
            else return false;
        }
        return false;
    }

    public static byte[] TranscodeS2CFrom100(ReadOnlySpan<byte> frame100, Client110PacketCrypto? crypto,
        int maximum = WireRules.MaximumFrameBytes, int compressThresholdBytes = 0)
    {
        var packet = PacketCodec.Decode(frame100, TransportKind.Game, PacketDirection.ServerToClient, maximum);
        if (packet.Compressed)
        {
            byte[] plain = Compression.Expand(packet.Body);
            return EncodeGameS2C(packet.Class, packet.Opcode, plain, crypto, compressed: true);
        }

        if (compressThresholdBytes > 0
            && !(packet.Class == 0 && packet.Opcode == LocalChannelInformationPackets.Opcode)
            && packet.Body.Length >= compressThresholdBytes)
        {
            byte[] compressed = Compression.Compress(packet.Body);
            if (compressed.Length < packet.Body.Length)
                return EncodeGameS2CPayload(packet.Class, packet.Opcode, compressed, crypto, compressed: true);
        }

        return EncodeGameS2CPayload(packet.Class, packet.Opcode, packet.Body, crypto, compressed: false);
    }

    private static int? TryComboSkillInfoLength(ReadOnlySpan<byte> body)
    {
        // Native 0x4a3d980: U8(presetIdx) + U8(count) + count * (U16 root + U8 n + n*U16) + U8(tailModeFlag: 0 or 2).
        if (body.Length < 3) return null;
        int count = body[1], at = 2;
        if (count > 16) return null;
        for (int i = 0; i < count; i++)
        {
            if (at + 3 > body.Length) return null;
            int sub = body[at + 2];
            if (sub > 16) return null;
            at += 3 + sub * 2;
            if (at > body.Length) return null;
        }
        return at + 1 <= body.Length ? at + 1 : null;
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int pos, out ulong value)
    {
        value = 0;
        int shift = 0;
        while (pos < data.Length && shift < 64)
        {
            byte b = data[pos++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
        }
        return false;
    }
}

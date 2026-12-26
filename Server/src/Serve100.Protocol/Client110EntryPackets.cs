using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public readonly record struct Client110ServerCharacterRow(string Name, byte Level, byte Job, byte PackedGrowType);

/// <summary>
/// Native 110CN entry/roster/town packet layouts verified against unpacked 110CN DNF.exe consumers.
/// Only packets whose wire format differs from the 100-cap protocol live here; identical packets
/// reuse LocalEntryPackets directly.
/// </summary>
public static class Client110EntryPackets
{
    public const ushort SceneIndexInitializeOpcode = 362; // Native 0x447cb70 (3x U8)
    public const ushort ServerCharacterListRequestOpcode = 781;
    public const ushort ServerCharacterListNoticeOpcode = 705;
    public const ushort CargoNoticeOpcode = 13;           // Native 0x3fdda00 (registered at 0x3ff9119)
    public const ushort GuideCharacterCompletedNoticeOpcode = 402; // Native N402 (0x192, 0x144007a90): GuideMgr Set A (0..127)
    public const ushort GuideAccountNotifiedNoticeOpcode = 426;    // Native N426 (0x1aa, 0x144007b00): GuideMgr Set B (0..127)
    public const ushort FameUpdateNoticeOpcode = 2265;             // Native N2265 (0x8d9, 0x143fd1220): U16(actorId)+U16(0)+U32(fame)+U32(second)
    public const byte GuideIdCount = 128;                 // Native 0x1442c5e10 / 0x1442c5cf0 bounds: id <= 0x7f
    public const byte MaximumJob = 16;                    // 0..15 legacy jobs + 16 (110CN Archer)
    public const int TownChangeRequestBytes = 25;         // Native 0x3a3f87a / 0x58b92e9 producer
    public const int Mode0ProfileBytes = 196;             // Native 0x4306452 ReadRaw(0xC4)
    public const int Mode0PartyFrameOffset = 0x3a;        // Native 0x430759d -> 0x14b00135a -> UserInfo+0x4f0 (U32 main party frame subType==0)
    public const int Mode0PartyRequestFrameOffset = 0x3e; // Native 0x43075c3 -> 0x14b00135e -> UserInfo+0x4f8 (U32 party request frame subType==2)
    public const int Mode0WeaponSkinOffset = 0x6f;        // Native 0x43071e1 -> 0x14b00138f -> UserInfo+0x50c (U32 weapon skin type==4)
    public const int Mode0FameOffset = 0x8a;              // Native 0x4307f4e -> 0x14b0013aa (U32 adventurer fame)
    public const int Mode0CharacterInfoBgOffset = 0x92;   // Native 0x4306ab5/0x430706b -> 0x14b0013b2 -> UserInfo+0x590 (U32 character info bg subType==1)
    private const int Mode0AccountFlagOffset = 0x97;      // 0x4306a00..0x4306a77: four gems, then the account flag (+0xb7).
    public const int Mode0PartyListFrameOffset = 0xbf;    // Native 0x43075b0 -> 0x14b0013df -> UserInfo+0x5c0 (U32 party list frame subType==3)
    public const int Mode1HeaderBytes = 61;               // Native 0x4304eef ReadRaw(0x3D)
    public const int Mode1MasteryLevelOffset = 0x02;      // Native 0x430562d -> 0x14b0013ea (U32 mastery level)
    public const int Mode1MasteryExperienceOffset = 0x06; // Native 0x4305633 -> 0x14b0013ee (U64 mastery exp)
    public const int Mode1CrystalContractOffset = 0x12;   // Native 0x4305a98 -> 0x14b0013fa -> 0x14489dab0 (U8 CUser+0x119b1; 0=Dark, 0xFF=none)
    public const int Mode1FameOffset = 0x15;              // Native 0x4305bd4 -> 0x14b0013fd (U32 adventurer fame)
    public const int Mode1EquipmentSpecificityOffset = 0x19; // Native 0x430575d..0x43057ad -> 0x14b001401..0x14b001424 (36B aligned)
    public const int Mode3HeaderBytes = 67;               // Native 0x4308098 ReadRaw(0x43)
    public const int Mode3AdventureLevelOffset = 0x00;    // Native 0x43084e8 -> 0x14489a770 (U32 adventure level)
    public const int Mode3CrystalContractOffset = 0x0a;   // Native 0x43088d3 -> 0x14b00143a -> 0x14489dab0 (U8 CUser+0x119b1; 0=Dark, 0xFF=none)
    public const int Mode3FameOffset = 0x1b;              // Native 0x43087e7 -> 0x144a4d220 (U32 adventurer fame)
    public const int Mode3EquipmentSpecificityOffset = 0x1f; // Native 0x430871c..0x4308784 -> 0x14b00144f..0x14b001472 (36B aligned)
    public const int RosterEntryTailBytes = 80;           // Native 0x4305ea8..0x43062ce
    public const int RosterShowcaseOffset = 64;           // Native 0x4306212 -> [rbp+0x468] (1-based showcase slot)
    public const int RosterFameOffset = 67;               // Native 0x4306269 -> [rbp+0x4d4] -> struct+0x584 (U32 adventurer fame)
    public const int RosterBuffFameOffset = 71;           // Native 0x4306281 -> [rbp+0x4d8] -> struct+0x588 (U32 buff fame)
    public const int RosterWeaponAppearanceOffset = 75;   // Native 0x4306299 -> 0x143d038d0 -> 0x144786a90 (U32 Avatar+0xf4c)
    public const int EquipmentSummaryBytes = 35;          // Native 0x4301710 base entry (19B + 12B + 4B)

    private static readonly Encoding CharacterEncoding = CreateEncoding();

    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    // Native class1 dispatcher (0x45ca255 / 0x45ca296) consumes U8(result), and when result==0 consumes U16(errorCode).
    public static byte[] Failure(ushort errorCode) => new PacketWriter(3).U8(0).U16(errorCode).Bytes();

    // Native ACK120 (0x3f91f10) returns cleanly on result==0 after dispatcher consumes U16(0).
    public static byte[] SyncAccepted() => [0, 0, 0];

    // Native ACK7 (0x3f5f6a0) consumes U32 after result==1.
    public static byte[] ReturnAccepted() => [1, 0, 0, 0, 0];

    // Native ACK36 (0x3f9ce70) consumes U32(town) + U32(area) on result==0 after dispatcher U16(errorCode).
    public static byte[] TownChangeRejected(uint town, uint area)
        => new PacketWriter(11).U8(0).U16(0).U32(town).U32(area).Bytes();

    // Native N124 (0x4001550) consumes one U32 from the wire.
    public static byte[] SceneComplete(uint state = 0) => new PacketWriter(4).U32(state).Bytes();

    // Native N2265 (0x8d9, 0x143fd1220): ReadRaw(12) -> U16(actorId) + U16(0) + U32(fame) + U32(buffFame).
    public static byte[] FameUpdate(ushort actorId, uint fame, uint buffFame = 0)
    {
        if (actorId == 0)
            throw new ProtocolException("110CN fame update requires a nonzero character ID");
        return new PacketWriter(12).U16(actorId).U16(0).U32(fame).U32(buffFame).Bytes();
    }

    // Native 0x430575d..0x43057ad (Mode1 +0x19) and 0x430871c..0x4308784 (Mode3 +0x1f):
    // 4-byte aligned 36B struct: U32(totalLevel) + U8(cat) + 3B pad + U8(cnt) + 3B pad + 6*U32(slots).
    private static void WriteAlignedEquipmentSpecificity36(Span<byte> dest, LocalEquipmentSpecificityView? spec)
    {
        if (spec is null)
            return;
        BinaryPrimitives.WriteUInt32LittleEndian(dest[..4], spec.TotalOptionLevel);
        dest[4] = spec.Category;
        dest[8] = spec.SelectedCount;
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(12, 4), spec.Slot0);
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(16, 4), spec.Slot1);
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(20, 4), spec.Slot2);
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(24, 4), spec.Slot3);
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(28, 4), spec.Slot4);
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(32, 4), spec.Slot5);
    }

    // Native N402 (0x144007a90) & N426 (0x144007b00): U8(count) + count * U8(id <= 0x7f).
    // Marks all character/account GuideMgr popups (0..127) completed/notified with sendPacket=false.
    public static byte[] AllGuidesCompleted()
    {
        var writer = new PacketWriter(1 + GuideIdCount).U8(GuideIdCount);
        for (byte id = 0; id < GuideIdCount; id++)
            writer.U8(id);
        return writer.Bytes();
    }

    // Native N13 (0x3fdda00):
    // - list=2 (personal cargo): U8(2) + U16(capacity) + U16(itemCount=0) + U8(0) (0x3fde556 -> 0x43013d0) = 6B
    // - list=0x31 (extended cargo tier): U8(0x31) + U16(capacity) + U16(itemCount=0) = 5B
    // Sets 1-based cargo tier globals (0x14bdca154/0x14bdca158) required before Seria room renders vault UI.
    public static byte[] EmptyCargo(byte list, ushort capacity = 8)
    {
        if (list == 2)
            return new PacketWriter(6).U8(2).U16(capacity).U16(0).U8(0).Bytes();
        if (list == 0x31)
            return new PacketWriter(5).U8(0x31).U16(capacity).U16(0).Bytes();
        throw new ProtocolException("Unsupported 110CN empty cargo list");
    }

    // Native N13 (0x3fdda00) list=12 (0x0C, account cargo):
    // U8(12) + U16(capacity) + U32(gold) + U16(itemCount=0) = 9B.
    public static byte[] AccountCargo(ushort capacity = 8, uint gold = 0)
        => new PacketWriter(9).U8(12).U16(capacity).U32(gold).U16(0).Bytes();

    // Native N1378 (0x4007e30) is LAST_CONVENIENCE_WARPGATE (3x U32: regionId, town, area), NOT character level.
    // Sending regionId = 0xFFFFFFFF causes 0x4007e76 to skip writing [CNTown+0x5ac/+0x5b0], avoiding destination pollution.
    public static byte[] ConvenienceWarpgateReset()
        => [0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0, 0, 0];

    // Legacy compatibility helper for N1378 (12B).
    // Note: in 110CN N1378 (0x4007e30) is LAST_CONVENIENCE_WARPGATE rather than character level;
    // new 110CN entry paths should omit N1378 or emit ConvenienceWarpgateReset() instead.
    public static byte[] Level(LocalCharacterView character)
    {
        ArgumentNullException.ThrowIfNull(character);
        return new PacketWriter(12).U32(character.Level).U32(0).U32(0).Bytes();
    }

    // Native N23 (0x400ea60): U16(id) + U32(town) + U32(area) + U16(x) + U16(y) + U8(dir) + U8(state).
    public static byte[] Area(LocalCharacterView character)
    {
        ArgumentNullException.ThrowIfNull(character);
        return Area(character.Id, character.Town, character.Area, character.X, character.Y, character.Direction, character.AreaState);
    }

    public static byte[] Area(ushort id, uint town, uint area, ushort x, ushort y, byte direction, byte state)
    {
        if (id == 0) throw new ProtocolException("110CN town area requires a character ID");
        return new PacketWriter(16).U16(id).U32(town).U32(area).U16(x).U16(y).U8(direction).U8(state).Bytes();
    }

    // Native N24 (0x3ffcc30): U32(town) + U32(area) + U16(count) + count * [U16(id)+U16(x)+U16(y)+U8(dir)+U8(state)+U8(1)].
    public static byte[] Town(LocalCharacterView character)
    {
        ArgumentNullException.ThrowIfNull(character);
        return Town([character]);
    }

    public static byte[] Town(IReadOnlyList<LocalCharacterView> characters)
    {
        ArgumentNullException.ThrowIfNull(characters);
        if (characters.Count == 0)
            throw new ProtocolException("110CN town projection requires at least one character");
        var first = characters[0];
        ArgumentNullException.ThrowIfNull(first);
        uint town = first.Town;
        uint area = first.Area;
        for (int index = 1; index < characters.Count; index++)
        {
            var character = characters[index];
            ArgumentNullException.ThrowIfNull(character);
            if (character.Town != town || character.Area != area)
                throw new ProtocolException("110CN town projection requires characters in the same town and area");
        }
        return Town(town, area, characters);
    }

    public static byte[] Town(uint town, uint area, IReadOnlyList<LocalCharacterView> characters)
    {
        ArgumentNullException.ThrowIfNull(characters);
        if (characters.Count > ushort.MaxValue)
            throw new ProtocolException("110CN town projection exceeds native actor count boundary");

        var writer = new PacketWriter(10 + characters.Count * 9)
            .U32(town).U32(area).U16((ushort)characters.Count);
        var ids = new HashSet<ushort>();
        for (int index = 0; index < characters.Count; index++)
        {
            var character = characters[index];
            ArgumentNullException.ThrowIfNull(character);
            if (character.Id == 0 || !ids.Add(character.Id))
                throw new ProtocolException("110CN town projection requires unique nonzero character IDs");
            writer.U16(character.Id).U16(character.X).U16(character.Y)
                .U8(character.Direction).U8(character.AreaState).U8(1);
        }
        return writer.Bytes();
    }

    // Native N36 (0x3fd8b00): 5x U16 + 1x U8.
    public static byte[] Fatigue(LocalCharacterView character)
    {
        ArgumentNullException.ThrowIfNull(character);
        return new PacketWriter(11).U16(character.FatigueUsed).U16(character.FatigueLimit)
            .U16(0).U16(0).U16(0).U8(0).Bytes();
    }

    // Native 0x4301949..0x4301960: ecx = reinfFlags >> 1 (level -> [rsi+slot*8+0x24]),
    // edx = reinfFlags & 1 (isAmplified -> [rsi+slot*4+0x284]).
    internal static byte EncodeMode0ReinforcementFlags(LocalEquipmentView row)
    {
        if (row.Slot <= 11)
            return 0;
        byte level = (byte)(row.Reinforcement & 0x1F);
        bool amplified = row.AmplificationType is >= 1 and <= 4;
        if (level == 0 && !amplified)
            return 0;
        return unchecked((byte)((level << 1) | (amplified ? 1 : 0)));
    }

    // Native 0x4301710 (shared by N2 Mode 0 and N2 Mode 2 Roster):
    // U8(slot) + U32(templateId) + Block(avatarColors) + U8(reinfFlags) + U8(0) + U8(0) + Raw[10](0)
    // + U32(linkedTemplateId) + U32(0) + [if slot==9 && linked>0: Block(linkedRaw)] + U32(0) + U8(0).
    // Standard size (no colors, non-slot9 clone) is 35 bytes (+16B over 100-cap 19B).
    public static void WriteEquipmentSummary35(PacketWriter writer, LocalEquipmentView row)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(row);
        LocalEquipmentPackets.Validate(row);
        // 0x4301710 -> 0x3FDBA50: weapon appearance in town/roster/profile renders from summary templateId.
        // For fused weapons (slot 12 with FusionSource), send the fusion source template here while keeping
        // the base template in Mode1/N13/N14 188B item rows for stats, options, and tooltips.
        bool fusedWeapon = row.Slot == 12 && row.FusionSource != 0;
        uint appearanceTemplateId = fusedWeapon ? row.FusionSource : row.TemplateId;
        uint linkedTemplateId = fusedWeapon ? 0u : row.LinkedTemplateId;
        writer.U8(row.Slot)
            .U32(appearanceTemplateId)
            .Block(row.AvatarColors)
            .U8(EncodeMode0ReinforcementFlags(row))
            .U8(0)
            .U8(0)
            .Raw(new byte[10])
            .U32(linkedTemplateId)
            .U32(0);
        if (linkedTemplateId > 0 && row.Slot == 9)
            writer.Block(row.LinkedRaw);
        writer.U32(0).U8(0);
    }

    public static byte[] EquipmentSummary35(LocalEquipmentView row)
    {
        var writer = new PacketWriter(128);
        WriteEquipmentSummary35(writer, row);
        return writer.Bytes();
    }

    // Native N2 Mode 1 worn item row (0x143fc92e0..0x143fc988c -> 188B ItemRow at [rbp+0x60..0x11c]).
    public static void WriteMode1WornItem(PacketWriter writer, LocalEquipmentView row)
    {
        bool mistGearDirty = false;
        bool extraFlagsDirty = false;
        WriteMode1WornItemCore(writer, row, creatureRemainingSeconds: null, ref mistGearDirty, ref extraFlagsDirty);
    }

    public static void WriteMode1Creature(PacketWriter writer, LocalCreatureView pet, byte slot = 26)
    {
        bool mistGearDirty = false;
        bool extraFlagsDirty = false;
        WriteMode1CreatureCore(writer, pet, slot, ref mistGearDirty, ref extraFlagsDirty);
    }

    private static void WriteMode1CreatureCore(
        PacketWriter writer,
        LocalCreatureView pet,
        byte slot,
        ref bool mistGearFlagDirty,
        ref bool extraFlagsDirty)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(pet);
        _ = LocalSpecialAssetsPackets.Creatures([pet]);
        if (pet.RemainingSeconds < -1)
            throw new ProtocolException("Invalid 110CN creature remaining lifetime");
        byte[] raw = pet.Core119 ?? new byte[119];
        var row = new LocalEquipmentView(slot, pet.TemplateId, pet.NativeSerial, 0, raw);
        WriteMode1WornItemCore(writer, row, unchecked((uint)pet.RemainingSeconds), ref mistGearFlagDirty, ref extraFlagsDirty);
    }

    private static void WriteMode1WornItemCore(
        PacketWriter writer,
        LocalEquipmentView row,
        uint? creatureRemainingSeconds,
        ref bool mistGearFlagDirty,
        ref bool extraFlagsDirty)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(row);
        LocalEquipmentPackets.Validate(row, creature: creatureRemainingSeconds.HasValue);

        byte[] raw = row.Raw119;
        var ext = row.Client110Extension;
        uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at, 4));
        ushort U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(at, 2));
        void Late(int at, int width)
        {
            var data = raw.AsSpan(at, width);
            writer.Block(data.IndexOfAnyExcept((byte)0) >= 0 ? data : ReadOnlySpan<byte>.Empty);
        }

        writer
            .U8(row.Slot)                                                               // 0x143fc9338
            .U32(row.TemplateId)                                                        // 0x143fc9342
            .U32(row.Slot <= 11 ? unchecked((uint)row.AvatarLifetimeSeconds) : row.QualitySeed) // 0x143fc934b
            .U8(row.Reinforcement)                                                      // 0x143fc935a
            .U16(row.Durability)                                                        // 0x143fc9363
            .U8(0).U8(0)                                                                // 0x143fc9381..9390
            .Raw(ext?.VisualExtra10 is { Length: 10 } visual ? visual : new byte[10])   // 0x143fc93c0..93d4 -> [rbp+0x10f..0x118]
            .U32(row.LinkedTemplateId)                                                  // 0x143fc93db
            .U32(0);                                                                    // 0x143fc93e9
        if (row.LinkedTemplateId > 0 && row.Slot == 9)
            writer.Block(row.LinkedRaw);                                                // 0x143fc9408
        writer
            .U32(U32(14))                                                               // 0x143fc9411
            .U8(raw[18])                                                                // 0x143fc9420
            .U8(row.AmplificationType)                                                  // 0x143fc942f
            .U16(row.AmplificationValue);                                               // 0x143fc9438
        if (row.Slot <= 11)
            writer.Block(row.AvatarSockets).Block(row.AvatarColors);                    // 0x143fc944e..946c
        if (creatureRemainingSeconds is { } petRemaining)
            writer.U32(petRemaining).U8(0);                                             // 0x143fc94cf U32 + 0x143fc9565 U8 (type 0x1a creature)

        writer.U8(raw[0x27]);                                                           // 0x143fc95a4
        for (int i = 0; i < raw[0x27]; i++)
            writer.U32(U32(0x28 + i * 4)).U8(raw[0x30 + i]).U8(raw[0x32 + i]).U8(raw[0x34 + i]).U8(raw[0x36 + i]);

        writer
            .U32(U32(0x38))                                                             // 0x143fc96bf expiration
            .U8(raw[0x3c]).Raw(raw.AsSpan(0x3d, raw[0x3c] * 4))                         // 0x143fc96cb
            .U16(U16(0x45))                                                             // 0x143fc96d8 -> 0x1440df260
            .U8(raw[0x47]);                                                             // 0x143fc96e5 -> 0x143ec5f10
        for (int i = 0; i < raw[0x47]; i++)
            writer.U8(raw[0x48 + i]).U8(raw[0x4b + i]).U8(raw[0x4e + i]);
        if (raw[0x47] > 0)
        {
            writer.U8(raw[0x51]).U8(raw[0x52]);
            if (raw[0x52] != 255)
                writer.U8(raw[0x53]).Raw(raw.AsSpan(0x54, 3));
        }

        writer
            .U8(row.Forge)                                                              // 0x143fc96f9
            .U8(raw[0x58])                                                              // 0x143fc970d
            .U8(raw[0x59])                                                              // 0x143fc9721
            .U16(U16(0x5a))                                                             // 0x143fc972f
            .U8(raw[0x5c])                                                              // 0x143fc9743
            .U8(ext is { UsedCount: > 0 } ? ext.UsedCount : raw[0x5d])                   // 0x143fc9752: material option changes
            .U8(raw[0x5e])                                                              // 0x143fc9778
            .U8(raw[0x5f])                                                              // 0x143fc978c
            .U8(raw[0x60]);                                                             // 0x143fc97a0
        Late(0x61, 4);                                                                  // 0x143fc97b2
        Late(0x65, 8);                                                                  // 0x143fc97ca
        writer.U8(raw[0x6d]);                                                           // 0x143fc97de
        Late(0x72, 5);                                                                  // 0x143fc97e7 -> [rbp-0xc]

        // 0x143fc97f1 -> [rsp+0x71] -> 188B[119] (MistGear bit6 0x40; stack slot is reused across rows).
        byte mistFlag = ext?.IsMistGear == true ? (byte)0x40 : (byte)0;
        if (mistFlag != 0)
        {
            writer.Block([mistFlag]);
            mistGearFlagDirty = true;
        }
        else if (mistGearFlagDirty)
        {
            writer.Block([0]);
            mistGearFlagDirty = false;
        }
        else
        {
            writer.Block(ReadOnlySpan<byte>.Empty);
        }

        writer.Block(ReadOnlySpan<byte>.Empty);                                         // 0x143fc9805 -> [rsp+0x62]
        byte flags = (byte)((row.FusionSource != 0 ? 4 : 0) | (row.Inherited ? 2 : 0));
        writer.Block(flags == 0 ? ReadOnlySpan<byte>.Empty : [flags]);                  // 0x143fc980f -> [rsp+0x7c]
        writer.U32(row.FusionSource);                                                   // 0x143fc981c -> [rbp-0x14]
        if (LocalEquipmentSelectionPackets.HasAbilities(row.SelectionAbilities))
            writer.Block(row.SelectionAbilities);                                       // 0x143fc9825 -> [rbp-0x30]
        else
            writer.U32(4).U32(0);                                                       // Clear reused 4B destination
        writer
            .Block(ReadOnlySpan<byte>.Empty)                                            // 0x143fc9837 -> [rbp-0x2c]
            .U8(0);                                                                     // 0x143fc9846 -> [rsp+0x72] -> 188B[153]

        // 0x143fc986e -> [rbp+0x128] -> 188B[154..174] (21B: Option0..5 + TransferredMask + OptionExp; zeroed per row).
        if (ext is not null
            && ((ext.Option0 | ext.Option1 | ext.Option2 | ext.Option3 | ext.Option4 | ext.Option5 | ext.TransferredMask) != 0
                || ext.OptionExp != 0))
        {
            Span<byte> options21 = stackalloc byte[21];
            BinaryPrimitives.WriteUInt16LittleEndian(options21[0..2], ext.Option0);
            BinaryPrimitives.WriteUInt16LittleEndian(options21[2..4], ext.Option1);
            BinaryPrimitives.WriteUInt16LittleEndian(options21[4..6], ext.Option2);
            BinaryPrimitives.WriteUInt16LittleEndian(options21[6..8], ext.Option3);
            BinaryPrimitives.WriteUInt16LittleEndian(options21[8..10], ext.Option4);
            BinaryPrimitives.WriteUInt16LittleEndian(options21[10..12], ext.Option5);
            options21[12] = ext.TransferredMask;
            BinaryPrimitives.WriteUInt64LittleEndian(options21[13..21], ext.OptionExp);
            writer.Block(options21);
        }
        else
        {
            writer.Block(ReadOnlySpan<byte>.Empty);
        }

        writer.U8(ext?.SpecialEquipMode ?? 0);                                          // 0x143fc9882 -> [rsp+0x63] -> 188B[185]

        // 0x143fc988c -> [rsp+0x73] -> 188B[187] (ExtraFlags; stack slot is reused across rows).
        byte extraFlags = ext?.ExtraFlags ?? 0;
        if (extraFlags != 0)
        {
            writer.Block([extraFlags]);
            extraFlagsDirty = true;
        }
        else if (extraFlagsDirty)
        {
            writer.Block([0]);
            extraFlagsDirty = false;
        }
        else
        {
            writer.Block(ReadOnlySpan<byte>.Empty);
        }
    }

    private static void WriteActorEquippedRunes(PacketWriter writer, IReadOnlyList<uint>? equippedRunes)
    {
        if (equippedRunes is null || equippedRunes.Count == 0)
        {
            writer.U8(0);
            return;
        }
        if (equippedRunes.Count != 9)
            throw new ProtocolException("110CN actor equipped runes must contain exactly 9 socket entries (320..328)");
        bool any = false;
        for (int i = 0; i < 9; i++)
        {
            if (equippedRunes[i] is not (0 or uint.MaxValue))
            {
                any = true;
                break;
            }
        }
        if (!any)
        {
            writer.U8(0);
            return;
        }
        writer.U8(9);
        for (int i = 0; i < 9; i++)
        {
            uint tid = equippedRunes[i];
            writer.U32(tid == 0 ? uint.MaxValue : tid);
        }
    }

    // Native 0x143fca5c4 -> 0x1448a5600 -> CUser+0x11b48:
    //   +0 (I32): pocket gold (bag + account vault, read at 0x143c7dda6)
    //   +4 (I16): avatar count in pocket (read at 0x143c753c9)
    //   +6 (I16): hatched creature count in pocket (read at 0x144628a50)
    private static void WriteActorPocketCounts8(PacketWriter writer, LocalCharacterView character)
    {
        uint gold = Math.Min(character.PocketGold, (uint)int.MaxValue);
        ushort avatars = Math.Min(character.PocketAvatarCount, (ushort)short.MaxValue);
        ushort creatures = Math.Min(character.PocketCreatureCount, (ushort)short.MaxValue);
        writer.U32(gold).U16(avatars).U16(creatures);
    }

    private static IReadOnlyList<LocalEquipmentView> Equipment(LocalCharacterView character)
    {
        if (character.Worn is null)
            throw new ProtocolException("Invalid 110CN worn equipment projection");
        if (character.Worn.Count != 0)
        {
            if (character.Worn.Count > 33 || character.Worn.Select(row => row.Slot).Distinct().Count() != character.Worn.Count)
                throw new ProtocolException("Invalid 110CN worn equipment projection");
            return character.Worn.OrderBy(row => row.Slot).ToArray();
        }
        if (character.Weapon is { } weapon)
        {
            if (weapon.TemplateId is 0 or uint.MaxValue || weapon.QualitySeed is 0 or >= 999_999_999)
                throw new ProtocolException("Invalid 110CN plain weapon projection");
            return [new(12, weapon.TemplateId, weapon.QualitySeed, weapon.Durability, new byte[119])];
        }
        return [];
    }

    // Native N2 Mode 2 (0x42ff409 + 0x4305cb0).
    public static byte[] Roster(IReadOnlyList<LocalCharacterView> characters, byte capacity = 32)
    {
        ArgumentNullException.ThrowIfNull(characters);
        if (capacity is < 32 or > LocalEntryPackets.MaximumCharacters || characters.Count > capacity)
            throw new ProtocolException("110CN roster exceeds purchased character capacity");

        // 每个角色携带完整穿戴摘要+尾部，100 个角色（扩展后容量上限）时旧预算
        // 64 + count*1024 会提前触发 Field writer budget exceeded，导致角色列表整包被拒。
        var writer = new PacketWriter(WireRules.MaximumFrameBytes - 16)
            .U8(2).U8((byte)characters.Count).U8(5)
            .U16(capacity).U16(capacity).U16((ushort)characters.Count).U32(0).U16((ushort)characters.Count);

        var ids = new HashSet<ushort>();
        var showcaseSlots = new HashSet<byte>();
        for (int index = 0; index < characters.Count; index++)
        {
            var character = characters[index];
            ArgumentNullException.ThrowIfNull(character);
            if (character.Id == 0 || character.Job > MaximumJob || character.Level == 0 || !ids.Add(character.Id))
                throw new ProtocolException("Invalid 110CN roster character entry");

            byte showcase = character.ShowcasePosition ?? 0;
            if (showcase != 0 && !showcaseSlots.Add(showcase))
                throw new ProtocolException("110CN roster showcase positions conflict");

            var worn = Equipment(character);
            byte[] nameBytes = LocalEntryPackets.EncodeCharacterName(character.Name);
            writer.U16((ushort)index).Block(nameBytes)
                .U8(character.RenamePending ? (byte)1 : (byte)0)
                .U8(character.PurchasedRename ? (byte)1 : (byte)0)
                .U8(character.Job).U8(character.GrowType).U8(character.Level).U8(0).U8(0)
                .U8(checked((byte)worn.Count)); // Equipment summary count (0x4301710)
            foreach (var row in worn)
                WriteEquipmentSummary35(writer, row);

            byte[] tail = new byte[RosterEntryTailBytes];
            tail[RosterShowcaseOffset] = showcase; // 0x4306212 -> [rbp+0x468]
            BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(RosterFameOffset, 4), character.Fame); // 0x4306269 -> struct+0x584
            if (character.WeaponSkinId != 0)
                BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(RosterWeaponAppearanceOffset, 4), character.WeaponSkinId); // 0x4306299 -> Avatar+0xf4c
            writer.Raw(tail);
        }

        return writer.U8(1).U8(0).U32(0).U32(0).Bytes();
    }

    // Native ACK4 (0x3f60a40..0x3f6183e): U32 initialTown + U8(cnt1=0) + U8(0) + U32(cnt2=0) tail.
    public static byte[] Select(LocalCharacterView character, uint initialTown = 0, ulong conquerorRemaining = 0,
        ulong skillMasterRemaining = 0, ulong crystalRemaining = 0, bool nativeOpening = false,
        IReadOnlyList<ushort>? questNotifications = null, ulong growthRemaining = 0, ulong blackDiamondRemaining = 0)
    {
        ArgumentNullException.ThrowIfNull(character);
        if (conquerorRemaining > 253402300799UL || skillMasterRemaining > 253402300799UL
            || blackDiamondRemaining > 253402300799UL
            || crystalRemaining > 253402300799UL || growthRemaining > 253402300799UL)
            throw new ProtocolException("Premium duration exceeds supported native range");

        byte count = (byte)((conquerorRemaining == 0 ? 0 : 1) + (skillMasterRemaining == 0 ? 0 : 1)
            + (blackDiamondRemaining == 0 ? 0 : 1)
            + (growthRemaining == 0 ? 0 : 1) + (crystalRemaining == 0 ? 0 : 1));
        var writer = new PacketWriter(512 + count * 9)
            .U8(1).U32(0).U32(character.Created).U16(character.Id)
            .U16(character.FatigueUsed).U16(character.FatigueLimit).U16(0).U8(count);
        if (conquerorRemaining != 0) writer.U8(22).U64(conquerorRemaining);
        if (skillMasterRemaining != 0) writer.U8(27).U64(skillMasterRemaining);
        if (blackDiamondRemaining != 0) writer.U8(56).U64(blackDiamondRemaining);
        if (growthRemaining != 0) writer.U8(84).U64(growthRemaining);
        if (crystalRemaining != 0) writer.U8(97).U64(crystalRemaining);

        writer.U32(0);
        for (int index = 0; index < 30; index++) writer.U16(ushort.MaxValue).U32(0);
        if (questNotifications is { Count: > 4 } || questNotifications?.Any(id => id is 0 or ushort.MaxValue) == true
            || questNotifications is not null && questNotifications.Distinct().Count() != questNotifications.Count)
            throw new ProtocolException("Invalid saved quest notification projection");
        writer.U32(0); // Additional quest rows
        for (int index = 0; index < 4; index++)
            writer.U32(index < (questNotifications?.Count ?? 0) ? questNotifications![index] : 0U);

        // 0x3f60f7d reads U32 initialTown.
        writer.U32(nativeOpening ? initialTown : 38U);
        // 0x587d5d0 reads U8(flag=0) + U8(count <= 0x66) + count * U8(key),
        // and marks all beginner hints completed when maxKey >= 0x62 (98).
        writer.U8(0);
        if (character.TutorialDone)
        {
            writer.U8(102);
            for (byte key = 0; key < 102; key++)
                writer.U8(key);
        }
        else
        {
            writer.U8(0);
        }

        // 0x3f6128e..0x3f617e0 tail: U16(0) + U16(0) + U8(0) + U16(0) + U8(cnt1=0) + U8(0) + U32(cnt2=0).
        return writer.U16(0).U16(0).U8(0).U16(0).U8(0).U8(0).U32(0).Bytes();
    }

    // Native N2 Mode 0 (0x42ff296 + 0x43063e0..0x4307b66).
    public static byte[] Mode0(LocalCharacterView character)
        => Mode0(character, default);

    public static byte[] Mode0(LocalCharacterView character, ReadOnlySpan<byte> gameOptions, LocalAccountFlagView? accountFlag = null)
    {
        ArgumentNullException.ThrowIfNull(character);
        if (character.Id == 0 || character.Job > MaximumJob || character.Level == 0
            || character.Stats is null || character.Stats.Length != LocalEntryPackets.StatsBytes)
            throw new ProtocolException("Invalid 110CN Mode0 character projection");

        var raw = new byte[Mode0ProfileBytes];
        raw[7] = 1;
        if (character.AdventureName is { } adventureName)
        {
            byte[] adv = CharacterEncoding.GetBytes(adventureName);
            if (adv.Length is > 0 and <= 16) adv.CopyTo(raw, 41);
        }
        if (character.PartyFrameId != 0)
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(Mode0PartyFrameOffset, 4), character.PartyFrameId);
        if (character.PartyRequestFrameId != 0)
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(Mode0PartyRequestFrameOffset, 4), character.PartyRequestFrameId);
        if (character.WeaponSkinId != 0)
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(Mode0WeaponSkinOffset, 4), character.WeaponSkinId);
        if (character.CharacterInfoBgId != 0)
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(Mode0CharacterInfoBgOffset, 4), character.CharacterInfoBgId);
        if (character.PartyListFrameId != 0)
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(Mode0PartyListFrameOffset, 4), character.PartyListFrameId);
        // 0x4307823/0x4307845 -> userInfo+0x527/0x528. Kind 0 is a real set, -1 means absent.
        if (character.UniqueAvatarAction is { Action: < 1 or > 3 } or { Kind: > 42 })
            throw new ProtocolException("Invalid 110CN unique avatar state");
        raw[0x7a] = character.UniqueAvatarAction?.Action ?? 0;
        raw[0x7b] = character.UniqueAvatarAction?.Kind ?? byte.MaxValue;
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(Mode0FameOffset, 4), character.Fame);
        if (accountFlag is { } flag)
        {
            var rows =
                new (uint Id, byte Level)[]
                {
                    (flag.Gem0ItemId, 0), (flag.Gem1ItemId, 0), (flag.Gem2ItemId, 0), (flag.Gem3ItemId, 0), (flag.FlagItemId, flag.UpgradeLevel)
                };
            for (int i = 0; i < rows.Length; i++)
            {
                var row = raw.AsSpan(Mode0AccountFlagOffset + i * 8, 8);
                BinaryPrimitives.WriteUInt32LittleEndian(row, rows[i].Id);
                row[4] = rows[i].Level;
            }
        }

        var worn = Equipment(character);
        var writer = new PacketWriter(1024 + worn.Count * 80)
            .U8(0).U16(1).U8(character.ServerGroup).U8(character.Channel)
            .Raw(raw)                                             // 0x4306452 ReadRaw(196)
            .U16(character.Id)                                    // 0x430647d ReadU16
            .Block(LocalEntryPackets.EncodeCharacterName(character.Name)) // 0x4306523 ReadDSTR
            .U8(character.Job).U8(character.GrowType).U8(character.Level).U8(0).U8(0) // 0x430654c..66e4
            .U8(checked((byte)worn.Count));                       // 0x43066f5 -> 0x4301710 (35B per worn item)
        foreach (var row in worn)
            WriteEquipmentSummary35(writer, row);

        writer
            .U32(character.CloneTitleId).Raw(new byte[4])         // 0x4306704..6774 (U32 + 4xU8)
            .U32(character.NameTag?.TemplateId ?? 0)              // 0x4306780 -> 0x4302150 (Raw 8)
            .U32(character.NameTag?.ExpiresAt ?? 0)
            .U32(0).U32(0).U8(0)                                  // 0x430678a..67bc
            .U32(character.Guild?.Id ?? 0).U8(0);                 // 0x43067d6..67f4
        // 0x4306809 -> 0x43012e0: U32(templateId) + DSTR(name) + U8(aliveFlag: 1=alive, 0=dead/none; 0x144301362 sete writes petIsDead to userInfo+0x3f8).
        if (character.Pet is { TownDisplay: true } townPet)
        {
            uint appearanceTemplate = character.PetSkin is { RemainingSeconds: not 0 } skin ? skin.TemplateId : townPet.TemplateId;
            byte aliveFlag = townPet.Satiety > 0 ? (byte)1 : (byte)0;
            writer.U32(appearanceTemplate).Block(CharacterEncoding.GetBytes(townPet.Name)).U8(aliveFlag);
        }
        else
            writer.U32(0).U32(0).U8(0);
        writer
            .U8(0)                                                // 0x4306812 -> 0x4303cd0 (U8)
            .U8(character.BlackDiamond ? (byte)1 : (byte)0).U32(0); // 0x4306826..6840 (U8: userInfo+0x400 == 1 -> #FADC64 yellow name + black diamond badge)

        // 0x4306853 -> 0x4301db0 (Guild: DSTR + U32 + U16)
        if (character.Guild is { } guild)
            writer.Block(CharacterEncoding.GetBytes(guild.Name)).U32(guild.Mark).U16(0);
        else
            writer.U32(0).U32(0).U16(0);

        return writer
            .U32(1).U8(0).U8(0).U8(0)                             // 0x4306862..68f0
            .U8(character.ExpertJob).U32(character.ExpertExperience) // 0x430693a -> 0x4301ba0
            .U8(character.Disguise?.Kind ?? 0).U32(character.Disguise?.TemplateId ?? 0) // 0x4306953..695d
            .U32(0).U16(0)                                        // 0x430698e..69a8
            .U32(character.MasteryLevel).U64(character.MasteryExperience) // 0x43069c0 -> 0x4301eb0
            .U8(Client110PreferencePackets.GrowthEffectFlags(gameOptions, character.GrowType)) // 0x4306f21
            .U32(0).U8(character.Stats[84]).U16(0).U8(character.ServerGroup) // 0x43073fa Set4b4 (CUser::GetServerGroup)
            .U16(0).U8(0)                                         // 0x4307474 -> 0x4303c30
            .U16(0)                                               // 0x430747c -> 0x4301620
            .U8(character.SkillStyle)                             // 0x4307485 -> 0x4302040
            .U8(0).U8(0)                                          // 0x4307499..74bd
            .U32(0).Raw(new byte[3]).Raw(new byte[5]).U32(0).U8(0) // 0x43079d0..7b5c
            .Bytes();
    }

    private static void WriteSkill197Levels(Span<byte> levels, LocalCharacterView character)
    {
        levels[0] = character.Skills.FirstOrDefault(skill => skill.Id == 197)?.Level ?? 0;
        levels[1] = character.SecondSkills is null
            ? levels[0]
            : character.SecondSkills.FirstOrDefault(skill => skill.Id == 197)?.Level ?? 0;
    }

    private static void WriteActorSkillTrees(PacketWriter writer, LocalCharacterView character)
    {
        writer.U8(character.SkillStyle);
        for (int tree = 0; tree < 2; tree++)
        {
            var skills = tree == 0 ? character.Skills : character.SecondSkills ?? character.Skills;
            writer.U8(checked((byte)skills.Count));
            foreach (var skill in skills.OrderBy(s => s.Id))
                writer.U16(skill.Id).U8(skill.Level);
        }
    }

    // Native N2 Mode 1 (0x42ff835 + 0x4304e60..0x43056ef).
    public static byte[] Mode1(LocalCharacterView character)
    {
        ArgumentNullException.ThrowIfNull(character);
        if (character.Id == 0 || character.Job > MaximumJob || character.Level == 0
            || character.Stats is null || character.Stats.Length != LocalEntryPackets.StatsBytes)
            throw new ProtocolException("Invalid 110CN Mode1 character projection");

        var worn = Equipment(character);
        var mode1Header = new byte[Mode1HeaderBytes];
        // Native 0x430562d/0x4305633 unconditionally overwrites mastery level/exp from +0x02/+0x06.
        // Mirror Mode0's mastery baseline so Mode1 never resets mastery to 0 in town or before N37.
        BinaryPrimitives.WriteUInt32LittleEndian(mode1Header.AsSpan(Mode1MasteryLevelOffset, 4), character.MasteryLevel);
        BinaryPrimitives.WriteUInt64LittleEndian(mode1Header.AsSpan(Mode1MasteryExperienceOffset, 8), character.MasteryExperience);
        mode1Header[Mode1CrystalContractOffset] = character.CrystalContractSelection; // 0x4305a98 -> CUser+0x119b1
        WriteSkill197Levels(mode1Header.AsSpan(0x13, 2), character); // 0x4305af1/0x4305afe
        BinaryPrimitives.WriteUInt32LittleEndian(mode1Header.AsSpan(Mode1FameOffset, 4), character.Fame);
        WriteAlignedEquipmentSpecificity36(mode1Header.AsSpan(Mode1EquipmentSpecificityOffset, 36), character.EquipmentSpecificity);
        var writer = new PacketWriter(4096 + worn.Count * 224)
            .U8(1).U16(1).U8(character.ServerGroup).U8(character.Channel)
            .Raw(mode1Header)                                     // 0x4304eef ReadRaw(61); +0x15 = U32 fame
            .U16(character.Id)                                    // 0x4304ef9 ReadU16
            .U64(character.Experience)                            // 0x430500e -> 0x4301a40 -> 0x5921460
            .U32(LocalEntryPackets.StatsBytes).Raw(character.Stats) // 0x4305020 -> 0x5921420 (U32 len + 92B)
            .U8(character.EquipmentSlotMask)                      // 0x4305066 ReadU8
            // 0x43050b5 -> 0x3fc9220: U8(wornCount) + worn rows (incl. slot 26/33 creatures) + U32(0) + U8(0) + Raw(8) + jade[200..208]
            .U8(checked((byte)(worn.Count + (character.Pet is null ? 0 : 1) + (character.PetSkin is null ? 0 : 1))));
        bool mistGearFlagDirty = false;
        bool extraFlagsDirty = false;
        foreach (var row in worn)
            WriteMode1WornItemCore(writer, row, creatureRemainingSeconds: null, ref mistGearFlagDirty, ref extraFlagsDirty);
        if (character.Pet is not null)
            WriteMode1CreatureCore(writer, character.Pet, 26, ref mistGearFlagDirty, ref extraFlagsDirty);
        if (character.PetSkin is not null)
            WriteMode1CreatureCore(writer, character.PetSkin, 33, ref mistGearFlagDirty, ref extraFlagsDirty);
        var jade = character.WeiyangWorn ?? [];
        if (jade.Count > 9 || jade.Any(row => row is null || row.Slot is < 200 or > 208
            || row.TemplateId is 0 or uint.MaxValue || row.Native16 is not { Length: 16 })
            || jade.Select(row => row.Slot).Distinct().Count() != jade.Count)
        {
            throw new ProtocolException("110CN actor jade requires unique worn slots 200..208 and complete native16 rows");
        }
        writer.U32(character.CloneTitleId); // Same appearance field in both dungeon actor modes.
        WriteActorEquippedRunes(writer, character.EquippedRunes); // 0x143fca47e..0x143fca5ad -> 0x141eb5530 -> 0x14465cff0
        WriteActorPocketCounts8(writer, character);               // 0x143fca5c4 -> 0x1448a5600 -> CUser+0x11b48
        writer.U8(checked((byte)jade.Count));                     // 0x143fca7e5
        foreach (var row in jade.OrderBy(r => r.Slot))
            writer.U8(row.Slot).U32(row.TemplateId).Raw(row.Native16);
        writer
            .U16(character.BuffSkill).U8(0)                       // 0x43050bd -> 0x4304060
            .U32(character.NameTag?.TemplateId ?? 0)              // 0x43050c5 -> 0x4302440 (Raw 8)
            .U32(character.NameTag?.ExpiresAt ?? 0)
            .U32(0).U32(0);                                       // 0x43050ce..50e0
        WriteActorSkillTrees(writer, character);                   // 0x4305137..5265

        return writer
            .U8(character.Pet?.Level ?? 0)                        // 0x43052bc
            .U8(0)                                                // 0x430535d (count=0)
            .U8(0).U8(0).U8(0)                                    // 0x43053eb..5433
            .U8(0)                                                // 0x43054cc (count=0)
            .U32(0)                                               // 0x430554a (count=0)
            .U32(character.AdventureLevel)                        // 0x43055a0
            .U32(0)                                               // 0x43055c2
            .U8(0)                                                // 0x43056b3 -> 0x43013d0 (count=0)
            .U8(0)                                                // 0x43056c7
            .U8(0)                                                // 0x43056ef -> 0x4300d00 (count=0)
            .Bytes();
    }

    // Native N2 Mode 3 (0x14430019f -> 0x144307ff0): inspect peer equipment/detail popup (UI event 0x19b).
    // Uses 67B header (+0x00 AdventureLevel, +0x1b Fame), shares 0x143fc9220 worn/pet/jade block with Mode 1,
    // skips Mode 1 BuffSkill, appends 2xU32 after NameTag, and matches verified post-skill blocks.
    public static byte[] Mode3(LocalCharacterView character, LocalActiveCollectBoxView? activeBox = null)
    {
        ArgumentNullException.ThrowIfNull(character);
        if (character.Id == 0 || character.Job > MaximumJob || character.Level == 0
            || character.Stats is null || character.Stats.Length != LocalEntryPackets.StatsBytes)
            throw new ProtocolException("Invalid 110CN Mode3 character projection");

        var worn = Equipment(character);
        var mode3Header = new byte[Mode3HeaderBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(mode3Header.AsSpan(Mode3AdventureLevelOffset, 4), character.AdventureLevel);
        mode3Header[Mode3CrystalContractOffset] = character.CrystalContractSelection; // 0x43088d3 -> CUser+0x119b1
        WriteSkill197Levels(mode3Header.AsSpan(0x0b, 2), character); // 0x43085a7/0x43085b3
        BinaryPrimitives.WriteUInt32LittleEndian(mode3Header.AsSpan(Mode3FameOffset, 4), character.Fame);
        WriteAlignedEquipmentSpecificity36(mode3Header.AsSpan(Mode3EquipmentSpecificityOffset, 36), character.EquipmentSpecificity);

        var writer = new PacketWriter(4096 + worn.Count * 224)
            .U8(3).U16(1).U8(character.ServerGroup).U8(character.Channel)
            .Raw(mode3Header)                                     // 0x144308098 ReadRaw(0x43 = 67B)
            .U16(character.Id)                                    // 0x1443080a2 ReadU16
            .U64(character.Experience)                            // 0x144308181 -> 0x144301a40 ReadU64
            .U32(LocalEntryPackets.StatsBytes).Raw(character.Stats) // 0x144308199 ReadLenBytes (4 + 92B)
            .U8(character.EquipmentSlotMask)                      // 0x1443081ce ReadU8
            // 0x1443081f5 -> 0x143fc9220(actor, 1, 0, 0): identical worn/pet/jade block to Mode 1
            .U8(checked((byte)(worn.Count + (character.Pet is null ? 0 : 1) + (character.PetSkin is null ? 0 : 1))));
        bool mistGearFlagDirty = false;
        bool extraFlagsDirty = false;
        foreach (var row in worn)
            WriteMode1WornItemCore(writer, row, creatureRemainingSeconds: null, ref mistGearFlagDirty, ref extraFlagsDirty);
        if (character.Pet is not null)
            WriteMode1CreatureCore(writer, character.Pet, 26, ref mistGearFlagDirty, ref extraFlagsDirty);
        if (character.PetSkin is not null)
            WriteMode1CreatureCore(writer, character.PetSkin, 33, ref mistGearFlagDirty, ref extraFlagsDirty);
        var jade = character.WeiyangWorn ?? [];
        if (jade.Count > 9 || jade.Any(row => row is null || row.Slot is < 200 or > 208
            || row.TemplateId is 0 or uint.MaxValue || row.Native16 is not { Length: 16 })
            || jade.Select(row => row.Slot).Distinct().Count() != jade.Count)
        {
            throw new ProtocolException("110CN actor jade requires unique worn slots 200..208 and complete native16 rows");
        }
        writer.U32(character.CloneTitleId); // Same appearance field in both dungeon actor modes.
        WriteActorEquippedRunes(writer, character.EquippedRunes); // 0x143fca47e..0x143fca5ad -> 0x141eb5530 -> 0x14465cff0
        WriteActorPocketCounts8(writer, character);               // 0x143fca5c4 -> 0x1448a5600 -> CUser+0x11b48
        writer.U8(checked((byte)jade.Count));
        foreach (var row in jade.OrderBy(r => r.Slot))
            writer.U8(row.Slot).U32(row.TemplateId).Raw(row.Native16);

        writer
            .U32(character.NameTag?.TemplateId ?? 0)              // 0x1443081fd -> 0x144302440 ReadRaw(8)
            .U32(character.NameTag?.ExpiresAt ?? 0)
            .U32(0).U32(0);                                       // 0x144308207, 0x14430821b (+8B vs 100-cap)
        WriteActorSkillTrees(writer, character);                  // 0x144308264 -> 0x144304880
        writer
            .U8(character.Pet?.Level ?? 0)                        // 0x144308273 ReadU8
            .Raw(new byte[17])                                    // 0x144308322 -> 0x144300910 (3*U32 + 4*U8 + U8 cnt=0)
            .U32(0)                                               // 0x14430847e ReadU32
            .U16(0).U32(character.PersonalPowerWarPoints).U32(0).U8(0).U8(0) // 0x144308486 -> 0x144302730 (12B)
            .U32(0)                                               // 0x144308498 U32(cnt=0)
            .U8(activeBox is null ? (byte)0 : (byte)1);           // 0x1443084e3 -> 0x144300fb0
        if (activeBox is { } box)
            writer.Raw(LocalCollectBoxPackets.State(box.Box, true, 0, true, box.Items));
        return writer.U8(0).Bytes();                              // 0x144308550 -> 0x1443013d0
    }

    public static (ushort Index, string Confirmation) ReadDeleteRequest(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        ushort index = reader.U16();
        string confirmation = LocalEntryPackets.ReadName(ref reader);
        reader.End();
        return (index, confirmation);
    }

    public static byte ReadServerCharacterListRequest(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        byte server = reader.U8();
        reader.End();
        return server;
    }

    public static byte[] ServerCharacterList(byte server, IReadOnlyList<Client110ServerCharacterRow> characters)
    {
        if (characters.Count > LocalEntryPackets.MaximumCharacters)
            throw new ProtocolException("110CN server character list exceeds the local roster capacity");
        var writer = new PacketWriter(2 + characters.Count * 42).U8(server).U8((byte)characters.Count);
        foreach (var character in characters)
        {
            int grow = character.PackedGrowType & 15;
            int awakening = character.PackedGrowType >> 4;
            if (character.Job > MaximumJob || character.Level == 0 || grow > 5 || awakening > 3)
                throw new ProtocolException("Invalid 110CN server character list row");

            // Ordinary ungrouped name without a secondary list flag. The 4th
            // byte after level is a presence gate: only FF skips the panel.
            writer.Block(LocalEntryPackets.EncodeCharacterName(character.Name))
                .U8(0).U16(character.Level).U8(character.Job).U8((byte)grow).U8((byte)awakening)
                .U8(0).U8(0);
        }
        return writer.Bytes();
    }

    public static byte[] DeleteAccepted(ushort index)
        => new PacketWriter(4).U8(1).U8(0).U16(index).Bytes();

    // Native C679 producer (0x36ef90e) writes U8(0) + U8(0); also tolerate 100-cap [32, 0].
    public static void ReadEmptyRosterProbeRequest(ReadOnlySpan<byte> body)
    {
        if (!body.SequenceEqual(new byte[] { 0, 0 }) && !body.SequenceEqual(new byte[] { 32, 0 }))
            throw new ProtocolException("110CN empty roster probe must be 00 00 or 20 00");
    }

    public static byte[] CreateAccepted(LocalCharacterView character)
    {
        ArgumentNullException.ThrowIfNull(character);
        if (character.Id == 0 || character.Job > MaximumJob || character.Level == 0)
            throw new ProtocolException("Invalid 110CN character creation projection");
        return new PacketWriter(37).U8(1).U16(character.Id).Block(LocalEntryPackets.EncodeCharacterName(character.Name)).Bytes();
    }

    public static byte[] Position(LocalCharacterView character)
    {
        ArgumentNullException.ThrowIfNull(character);
        if (character.Id == 0 || character.Job > MaximumJob)
            throw new ProtocolException("Invalid 110CN town position projection");
        return LocalEntryPackets.Position(character.Id, character.X, character.Y, character.Direction);
    }

    // Native C5 request parser supporting jobs 0..MaximumJob (including 110CN Archer job=16).
    public static LocalCreateCharacterRequest ReadCreateRequest(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        byte job = reader.U8();
        if (job > MaximumJob)
            throw new ProtocolException("110CN character creation job exceeds the native field range");
        ReadOnlySpan<byte> rawName = reader.Block(30);
        if (rawName.Length < 2)
            throw new ProtocolException("Character name must contain 2 to 30 encoded bytes");
        string name;
        try { name = CharacterEncoding.GetString(rawName).TrimEnd('\0'); }
        catch (DecoderFallbackException) { throw new ProtocolException("Character name is invalid GB18030"); }
        if (reader.Remaining > 64)
            throw new ProtocolException("Character creation options exceed the opaque boundary");
        return new(job, name, reader.Raw(reader.Remaining).ToArray());
    }

    // Native C684 (0x140420825): DString(name, 0..30B). Short (<2B) names return "" so LocalEntryRules.ValidName rejects cleanly with ACK 684 error 23 instead of disconnecting.
    public static string ReadNameCheckRequest(ReadOnlySpan<byte> body)
    {
        var reader = new PacketReader(body);
        ReadOnlySpan<byte> raw = reader.Block(30);
        reader.End();
        if (raw.Length < 2)
            return string.Empty;
        try { return CharacterEncoding.GetString(raw).TrimEnd('\0'); }
        catch (DecoderFallbackException) { return string.Empty; }
    }

    // Native C5 producers: 12B standard (0x6f0b90 ordinary / 0x2eaeeb0 event create, may carry 1..7 zero bytes of 8B cipher-block padding => 12..19B)
    // or 9B variant (0x420660); job <= 16 includes 110CN Archer.
    // 12B+ options layout: [0..5]=0, [6]=0xFF, [7]=0, [8]=growType(0..5), [9]=eventCreateMode(0=ordinary, 1=Event368, 2=Event851+368), [10..]=0.
    public static bool IsSupportedCreateOptions(byte job, ReadOnlySpan<byte> options)
    {
        if (LocalEntryPackets.IsSupportedCreateOptions(job, options)) return true;
        return job <= MaximumJob && (
            options.IsEmpty
            || options.Length is >= 12 and <= 19 && options[..8].SequenceEqual(new byte[] { 0, 0, 0, 0, 0, 0, 255, 0 })
                && options[8] <= 5 && options[9] <= 2 && options[10..].IndexOfAnyExcept((byte)0) < 0
            || options.Length == 9
                && options[3] == 0 && options[4] == 0 && options[5] == 255
                && options[6] == 0 && options[7] == 0 && options[8] == 0);
    }

    public static byte ReadCreateGrowType(byte job, ReadOnlySpan<byte> options)
    {
        if (LocalEntryPackets.IsSupportedCreateOptions(job, options))
            return LocalEntryPackets.ReadCreateGrowType(job, options);
        if (IsSupportedCreateOptions(job, options))
            return options.Length >= 12 ? options[8] : (byte)0;
        throw new ProtocolException("Unsupported 110CN character creation options");
    }

    public static byte ReadCreateEventMode(byte job, ReadOnlySpan<byte> options)
    {
        if (!IsSupportedCreateOptions(job, options))
            throw new ProtocolException("Unsupported 110CN character creation options");
        return options.Length >= 12 ? options[9] : (byte)0;
    }

    // Native C36 producers (0x3a3f87a / 0x58b92e9):
    // U32(town) + U32(area) + U16(x) + U16(y) + U8(dir) + U32(prevTown) + U16(prevArea)
    // + U32(opaque/npcId) + U8([r14+0x18] body[23]) + U8([r14+0x19] body[24] warpKind) = 25B.
    public static LocalTownChangeRequest ReadTownChangeRequest(ReadOnlySpan<byte> body)
    {
        if (body.Length == 21) return LocalEntryPackets.ReadTownChangeRequest(body);
        if (body.Length != TownChangeRequestBytes)
            throw new ProtocolException("110CN town change request must contain 25 bytes");

        var reader = new PacketReader(body);
        uint town = reader.U32();
        uint area = reader.U32();
        ushort x = reader.U16();
        ushort y = reader.U16();
        byte direction = reader.U8();
        uint previousTown = reader.U32();
        ushort previousArea = reader.U16();
        uint opaqueOrNpc = reader.U32();
        _ = reader.U8();             // body[23]: [r14+0x18] (default 0)
        byte warpKind = reader.U8(); // body[24]: [r14+0x19] (verified Seria/convenience warpgate kind 5/6)
        reader.End();

        // 110CN widens area from U8 to U32; reserved sentinels (0xFFFFFFFE airship / 0xFFFFFFFF unset)
        // project to the canonical 100-cap U8 sentinels (254 / 255).
        byte projectedArea;
        if (town == uint.MaxValue - 1 && area is (byte.MaxValue - 1) or (uint.MaxValue - 1) or uint.MaxValue)
            projectedArea = byte.MaxValue - 1;
        else if (area == uint.MaxValue)
            projectedArea = byte.MaxValue;
        else if (area <= byte.MaxValue)
            projectedArea = (byte)area;
        else
            throw new ProtocolException("110CN town change area exceeds supported byte range");
        if (previousArea > byte.MaxValue && previousArea != ushort.MaxValue)
            throw new ProtocolException("110CN town change previous area exceeds supported byte range");
        byte projectedPreviousArea = previousArea == ushort.MaxValue ? byte.MaxValue : (byte)previousArea;

        // Project into canonical 6-byte OpaqueTail so CanonicalSeriaWarpKind and CanonicalTargetNpcId work identically.
        // When previousArea == 0xFFFF (unset currentArea at 0x58b9371), keep opaqueTail[0] = 0 so warp/NPC detection stays intact.
        byte[] opaqueTail = new byte[6];
        opaqueTail[0] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(opaqueTail.AsSpan(1, 4), opaqueOrNpc);
        opaqueTail[5] = warpKind;

        var request = new LocalTownChangeRequest(town, projectedArea, x, y, direction, previousTown, projectedPreviousArea, opaqueTail);
        bool unsetDestination = town == uint.MaxValue && area == uint.MaxValue;
        if (previousTown > int.MaxValue && previousTown != uint.MaxValue
            || town > int.MaxValue && !request.IsAirshipReservedDestination && !unsetDestination)
            throw new ProtocolException("110CN town request exceeds signed identifier boundary");
        return request;
    }
}

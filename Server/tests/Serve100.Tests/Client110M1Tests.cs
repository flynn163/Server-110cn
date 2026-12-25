using System.Buffers.Binary;
using System.Text;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110M1Tests
{
    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN N13 EmptyCargo personal(6B), extended(5B) and AccountCargo(9B) wire layouts", CargoWireLayouts);
        yield return ("110CN C36 ReadTownChangeRequest reads warpKind from body[24] and accepts prevArea=0xFFFF", TownChangeRequestBody24AndUnsetPrevArea);
        yield return ("110CN N1378 ConvenienceWarpgateReset emits sentinel 0xFFFFFFFF and Level stays compatible", ConvenienceWarpgateAndLevel);
        yield return ("110CN Roster tail[64] ShowcasePosition, Job 16 Archer compatibility and Select questId bounds", RosterShowcaseJob16AndSelectBounds);
        yield return ("110CN N24 Town supports multi-character batch and single-character reuse", TownMultiCharacterBatch);
        yield return ("110CN Mode0 and Roster emit 35B equipment summaries and preserve 0-item byte identity", Mode0AndRosterEquipmentSummary35);
        yield return ("110CN C197/N173 GameOptions 506B save validation and 518B/1118B restore layouts", GameOptions506RoundTrip);
        yield return ("110CN C198 Hotkey 6+len and C368 QuickChat 306B decoders enforce tail flags and bounds", HotkeyAndQuickChatDecoders);
        yield return ("110CN C1417/N1352 Cinematic 40000-bit bitmap and C498 QuestNotifications <65535 bounds", CinematicAndQuestNotificationBounds);
        yield return ("110CN live-capture auxiliary ACK constants (op 2, 140, 666, 707)", AuxiliaryAckConstants);
    }

    private static LocalCharacterView CreateHero(ushort id = 7, string name = "Hero110", byte job = 0, byte town = 38, byte area = 1, ushort x = 450, ushort y = 234)
    {
        byte[] stats = new byte[LocalEntryPackets.StatsBytes];
        stats[84] = 100;
        return new LocalCharacterView(id, name, job, 1, 0, 1700000000, stats, TutorialDone: true,
            Town: town, Area: area, X: x, Y: y, Direction: 5, AreaState: 3)
        { ServerGroup = 1, Channel = 19 };
    }

    private static byte[] MakeValidQuickChatBlock(string firstSlot)
    {
        var block = new byte[Client110PreferencePackets.QuickChatBlockBytes];
        Encoding.ASCII.GetBytes(firstSlot).CopyTo(block, 0);
        return block;
    }

    private static Task CargoWireLayouts()
    {
        // list=2 (personal cargo): 6B with trailing U8(0) for 0x43013d0
        Check.Bytes([2, 8, 0, 0, 0, 0], Client110EntryPackets.EmptyCargo(2));
        Check.Bytes([2, 24, 0, 0, 0, 0], Client110EntryPackets.EmptyCargo(2, 24));

        // list=0x31 (extended cargo): 5B without trailing U8
        Check.Bytes([0x31, 8, 0, 0, 0], Client110EntryPackets.EmptyCargo(0x31));
        Check.Bytes([0x31, 0x08, 0x01, 0, 0], Client110EntryPackets.EmptyCargo(0x31, 264));

        // unsupported lists rejected
        Check.Throws<ProtocolException>(() => Client110EntryPackets.EmptyCargo(0));
        Check.Throws<ProtocolException>(() => Client110EntryPackets.EmptyCargo(12));

        // list=12 (account cargo): 9B = U8(12) + U16(cap) + U32(gold) + U16(0)
        Check.Bytes([12, 8, 0, 0, 0, 0, 0, 0, 0], Client110EntryPackets.AccountCargo());
        byte[] acct = Client110EntryPackets.AccountCargo(40, 0x12345678u);
        Check.Equal(9, acct.Length);
        Check.Equal((byte)12, acct[0]);
        Check.Equal((ushort)40, BinaryPrimitives.ReadUInt16LittleEndian(acct.AsSpan(1, 2)));
        Check.Equal(0x12345678u, BinaryPrimitives.ReadUInt32LittleEndian(acct.AsSpan(3, 4)));
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(acct.AsSpan(7, 2)));
        return Task.CompletedTask;
    }

    private static Task TownChangeRequestBody24AndUnsetPrevArea()
    {
        byte[] BuildC36(uint town, uint area, ushort x, ushort y, byte dir, uint prevTown, ushort prevArea, uint npcOrOpaque, byte flag23, byte warpKind24)
            => new PacketWriter(25)
                .U32(town).U32(area).U16(x).U16(y).U8(dir)
                .U32(prevTown).U16(prevArea).U32(npcOrOpaque).U8(flag23).U8(warpKind24)
                .Bytes();

        // Verified warpKind=5 in body[24]
        var warp5 = Client110EntryPackets.ReadTownChangeRequest(BuildC36(38, 0, 600, 300, 5, 38, 1, 0, 0, 5));
        Check.Equal(38u, warp5.Town);
        Check.Equal((byte)0, warp5.Area);
        Check.Equal((byte)1, warp5.PreviousArea);
        Check.Equal((byte)5, warp5.CanonicalSeriaWarpKind);
        Check.Equal((byte)5, warp5.OpaqueTail[5]);

        // Verified warpKind=6 in body[24]
        var warp6 = Client110EntryPackets.ReadTownChangeRequest(BuildC36(38, 0, 600, 300, 5, 38, 1, 0, 0, 6));
        Check.Equal((byte)6, warp6.CanonicalSeriaWarpKind);

        // Non-zero body[23] with body[24]==0 must NOT be misread as SeriaWarpKind
        var flagOnly = Client110EntryPackets.ReadTownChangeRequest(BuildC36(38, 0, 600, 300, 5, 38, 1, 0, 5, 0));
        Check.Equal((byte)0, flagOnly.CanonicalSeriaWarpKind);
        Check.Equal((byte)0, flagOnly.OpaqueTail[5]);

        // prevArea == 0xFFFF maps safely to 0xFF without throwing and keeps warp/NPC canonical helpers working
        var unsetPrevWarp = Client110EntryPackets.ReadTownChangeRequest(BuildC36(38, 0, 600, 300, 5, 38, ushort.MaxValue, 0, 0, 5));
        Check.Equal(byte.MaxValue, unsetPrevWarp.PreviousArea);
        Check.Equal((byte)0, unsetPrevWarp.OpaqueTail[0]);
        Check.Equal((byte)5, unsetPrevWarp.CanonicalSeriaWarpKind);

        var unsetPrevNpc = Client110EntryPackets.ReadTownChangeRequest(BuildC36(38, 0, 600, 300, 5, 38, ushort.MaxValue, 9001u, 0, 0));
        Check.Equal(byte.MaxValue, unsetPrevNpc.PreviousArea);
        Check.Equal(9001u, unsetPrevNpc.CanonicalTargetNpcId);

        // Other prevArea > 255 still rejected
        Check.Throws<ProtocolException>(() => Client110EntryPackets.ReadTownChangeRequest(BuildC36(38, 0, 600, 300, 5, 38, 256, 0, 0, 0)));
        // Invalid lengths rejected
        Check.Throws<ProtocolException>(() => Client110EntryPackets.ReadTownChangeRequest(new byte[24]));
        Check.Throws<ProtocolException>(() => Client110EntryPackets.ReadTownChangeRequest(new byte[26]));

        // 21B legacy fallback still accepted
        byte[] legacy21 = new PacketWriter(21).U32(38).U8(0).U16(600).U16(300).U8(5).U32(38).U8(1).Raw([0, 0, 0, 0, 0, 5]).Bytes();
        var legacyReq = Client110EntryPackets.ReadTownChangeRequest(legacy21);
        Check.Equal((byte)5, legacyReq.CanonicalSeriaWarpKind);
        return Task.CompletedTask;
    }

    private static Task ConvenienceWarpgateAndLevel()
    {
        byte[] reset = Client110EntryPackets.ConvenienceWarpgateReset();
        Check.Equal(12, reset.Length);
        Check.Bytes([0xFF, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0, 0, 0], reset);

        var hero = CreateHero();
        byte[] lvl = Client110EntryPackets.Level(hero);
        Check.Equal(12, lvl.Length);
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(lvl.AsSpan(0, 4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(lvl.AsSpan(4, 4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(lvl.AsSpan(8, 4)));
        return Task.CompletedTask;
    }

    private static Task RosterShowcaseJob16AndSelectBounds()
    {
        var heroA = CreateHero(id: 1, name: "SlayerA", job: 0) with { ShowcasePosition = 1 };
        var archer = CreateHero(id: 2, name: "ArcherB", job: 16) with { ShowcasePosition = 3 };

        byte[] roster = Client110EntryPackets.Roster([heroA, archer]);
        // Entry layout (0 worn): U16(index) + U32(len) + name(7B) + 2B flags + 5B job..0 + U8(0) + 80B tail = 101B each
        const int headerBytes = 15;
        const int entryPrefixBytes = 2 + 4 + 7 + 2 + 5 + 1;
        const int entryBytes = entryPrefixBytes + Client110EntryPackets.RosterEntryTailBytes;
        Check.Equal(headerBytes + 2 * entryBytes + 10, roster.Length);

        int tailA = headerBytes + entryPrefixBytes;
        int tailB = headerBytes + entryBytes + entryPrefixBytes;
        Check.Equal((byte)1, roster[tailA + Client110EntryPackets.RosterShowcaseOffset]);
        Check.Equal((byte)3, roster[tailB + Client110EntryPackets.RosterShowcaseOffset]);
        for (int i = 0; i < Client110EntryPackets.RosterEntryTailBytes; i++)
        {
            if (i == Client110EntryPackets.RosterShowcaseOffset) continue;
            Check.Equal((byte)0, roster[tailA + i]);
            Check.Equal((byte)0, roster[tailB + i]);
        }

        // Duplicate showcase slot rejected
        var dupShowcase = CreateHero(id: 3, name: "DupShow", job: 1) with { ShowcasePosition = 1 };
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Roster([heroA, dupShowcase]));

        // Job 16 (Archer) accepted in Mode0, Mode1 and create options; Job 17 rejected everywhere
        Check.True(Client110EntryPackets.Mode0(archer).Length > 0, "Archer Mode0 accepted");
        Check.True(Client110EntryPackets.Mode1(archer).Length > 0, "Archer Mode1 accepted");
        Check.True(Client110EntryPackets.IsSupportedCreateOptions(16, []), "Archer empty C5 options");
        Check.True(Client110EntryPackets.IsSupportedCreateOptions(16, [0, 0, 0, 0, 0, 0, 255, 0, 2, 0, 0, 0]), "Archer 12B C5 options");
        Check.Equal((byte)2, Client110EntryPackets.ReadCreateGrowType(16, [0, 0, 0, 0, 0, 0, 255, 0, 2, 0, 0, 0]));
        Check.True(Client110EntryPackets.IsSupportedCreateOptions(16, [1, 2, 0, 0, 0, 255, 0, 0, 0]), "Archer 9B C5 options");
        Check.Equal((byte)0, Client110EntryPackets.ReadCreateGrowType(16, [1, 2, 0, 0, 0, 255, 0, 0, 0]));

        var badJob = CreateHero(id: 4, name: "BadJobX", job: 17);
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Roster([badJob]));
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Mode0(badJob));
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Mode1(badJob));
        Check.True(!Client110EntryPackets.IsSupportedCreateOptions(17, []), "Job 17 options rejected");
        Check.Throws<ProtocolException>(() => Client110EntryPackets.ReadCreateGrowType(17, []));

        // Select ACK4 relaxes questNotifications up to 65534 (< 65535)
        byte[] selHighQuest = Client110EntryPackets.Select(archer, questNotifications: [1, 30000, 65534]);
        Check.True(selHighQuest.Length > 230, "Select accepts high 110CN quest IDs");
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Select(archer, questNotifications: [ushort.MaxValue]));
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Select(archer, questNotifications: [0]));
        return Task.CompletedTask;
    }

    private static Task TownMultiCharacterBatch()
    {
        var hero1 = CreateHero(id: 10, name: "ActorOne", town: 38, area: 0, x: 500, y: 210);
        var hero2 = CreateHero(id: 20, name: "ActorTwo", town: 38, area: 0, x: 640, y: 260) with { Direction = 3, AreaState = 1 };
        var hero3 = CreateHero(id: 30, name: "ActorTri", town: 38, area: 0, x: 720, y: 300) with { Direction = 7, AreaState = 2 };

        // Single overload reuses batch overload identically
        byte[] single = Client110EntryPackets.Town(hero1);
        byte[] batchOne = Client110EntryPackets.Town([hero1]);
        Check.Equal(19, single.Length);
        Check.Bytes(single, batchOne);

        // Multi-character batch: 10B header + 3 * 9B = 37B
        byte[] multi = Client110EntryPackets.Town([hero1, hero2, hero3]);
        Check.Equal(10 + 3 * 9, multi.Length);
        Check.Equal(38u, BinaryPrimitives.ReadUInt32LittleEndian(multi.AsSpan(0, 4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(multi.AsSpan(4, 4)));
        Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(multi.AsSpan(8, 2)));

        LocalCharacterView[] expectedActors = [hero1, hero2, hero3];
        for (int i = 0; i < expectedActors.Length; i++)
        {
            int at = 10 + i * 9;
            Check.Equal(expectedActors[i].Id, BinaryPrimitives.ReadUInt16LittleEndian(multi.AsSpan(at, 2)));
            Check.Equal(expectedActors[i].X, BinaryPrimitives.ReadUInt16LittleEndian(multi.AsSpan(at + 2, 2)));
            Check.Equal(expectedActors[i].Y, BinaryPrimitives.ReadUInt16LittleEndian(multi.AsSpan(at + 4, 2)));
            Check.Equal(expectedActors[i].Direction, multi[at + 6]);
            Check.Equal(expectedActors[i].AreaState, multi[at + 7]);
            Check.Equal((byte)1, multi[at + 8]);
        }

        // Explicit town/area overload supports empty actor list (10B)
        byte[] emptyExplicit = Client110EntryPackets.Town(38, 0, []);
        Check.Equal(10, emptyExplicit.Length);
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(emptyExplicit.AsSpan(8, 2)));

        // Validation errors
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Town(Array.Empty<LocalCharacterView>()));
        var otherArea = CreateHero(id: 40, name: "OtherMap", town: 38, area: 1);
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Town([hero1, otherArea]));
        var duplicateId = CreateHero(id: 10, name: "DupActor", town: 38, area: 0);
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Town([hero1, duplicateId]));
        var zeroId = CreateHero(id: 0, name: "ZeroHero", town: 38, area: 0);
        Check.Throws<ProtocolException>(() => Client110EntryPackets.Town(zeroId));
        return Task.CompletedTask;
    }

    private static Task Mode0AndRosterEquipmentSummary35()
    {
        var bareHero = CreateHero();
        byte[] bareMode0 = Client110EntryPackets.Mode0(bareHero);
        byte[] bareRoster = Client110EntryPackets.Roster([bareHero]);
        // Must remain 100% byte-length compatible with existing 0-item tests (344B Mode0, 126B Roster)
        Check.Equal(344, bareMode0.Length);
        Check.Equal(126, bareRoster.Length);

        var weapon = new LocalEquipmentView(12, 1002003, 12345, 35, new byte[119])
        {
            Reinforcement = 12,
            LinkedTemplateId = 500600
        };
        byte[] weaponSummary = Client110EntryPackets.EquipmentSummary35(weapon);
        Check.Equal(Client110EntryPackets.EquipmentSummaryBytes, weaponSummary.Length);
        Check.Equal((byte)12, weaponSummary[0]);
        Check.Equal(1002003u, BinaryPrimitives.ReadUInt32LittleEndian(weaponSummary.AsSpan(1, 4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(weaponSummary.AsSpan(5, 4))); // empty AvatarColors
        Check.Equal((byte)(12 << 1), weaponSummary[9]);                                      // reinfFlags
        for (int i = 10; i < 22; i++) Check.Equal((byte)0, weaponSummary[i]);                // 12B zero insert
        Check.Equal(500600u, BinaryPrimitives.ReadUInt32LittleEndian(weaponSummary.AsSpan(22, 4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(weaponSummary.AsSpan(26, 4))); // linkedTemplateId2 = 0
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(weaponSummary.AsSpan(30, 4))); // tail U32 = 0
        Check.Equal((byte)0, weaponSummary[34]);                                              // tail U8 = 0

        // Amplified weapon (+12, AmplificationType=3) sets bit 0 -> (12 << 1) | 1 = 25;
        // Amplified armor (slot 14, +10, AmplificationType=2) also encodes level + bit 0 -> (10 << 1) | 1 = 21.
        var ampWeapon = weapon with { AmplificationType = 3, AmplificationValue = 6 };
        byte[] ampWeaponSummary = Client110EntryPackets.EquipmentSummary35(ampWeapon);
        Check.Equal((byte)((12 << 1) | 1), ampWeaponSummary[9]);

        var ampArmor = new LocalEquipmentView(14, 1002004, 12345, 35, new byte[119])
        {
            Reinforcement = 10,
            AmplificationType = 2,
            AmplificationValue = 6
        };
        byte[] ampArmorSummary = Client110EntryPackets.EquipmentSummary35(ampArmor);
        Check.Equal((byte)((10 << 1) | 1), ampArmorSummary[9]);

        // Avatar with 2-byte dye colors: 35 + 2 = 37B
        var dyedAvatar = new LocalEquipmentView(1, 2003004, 100, 0, new byte[119]) { AvatarColors = [0xAA, 0xBB] };
        byte[] dyedSummary = Client110EntryPackets.EquipmentSummary35(dyedAvatar);
        Check.Equal(37, dyedSummary.Length);
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(dyedSummary.AsSpan(5, 4)));
        Check.Equal((byte)0xAA, dyedSummary[9]);
        Check.Equal((byte)0xBB, dyedSummary[10]);
        Check.Equal((byte)0, dyedSummary[11]); // non-weapon reinfFlags == 0

        // Slot 9 skin clone with LinkedRaw: 35 + 4 + 3 = 42B
        var clonedSkin = new LocalEquipmentView(9, 3004005, 100, 0, new byte[119])
        {
            LinkedTemplateId = 3004009,
            LinkedRaw = [7, 8, 9]
        };
        byte[] skinSummary = Client110EntryPackets.EquipmentSummary35(clonedSkin);
        Check.Equal(42, skinSummary.Length);
        Check.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(skinSummary.AsSpan(30, 4)));
        Check.Bytes([7, 8, 9], skinSummary.AsSpan(34, 3).ToArray());

        // Mode0 and Roster with 2 standard worn items add exactly 2 * 35B = 70B
        var title = new LocalEquipmentView(13, 4005006, 200, 0, new byte[119]);
        var dressedHero = bareHero with { Worn = [title, weapon] }; // unsorted input should be ordered by slot
        byte[] dressedMode0 = Client110EntryPackets.Mode0(dressedHero);
        Check.Equal(bareMode0.Length + 2 * Client110EntryPackets.EquipmentSummaryBytes, dressedMode0.Length);
        int equipCountOffset = 5 + Client110EntryPackets.Mode0ProfileBytes + 2 + (4 + 7) + 5;
        Check.Equal((byte)2, dressedMode0[equipCountOffset]);
        Check.Bytes(weaponSummary, dressedMode0.AsSpan(equipCountOffset + 1, 35).ToArray());
        Check.Bytes(Client110EntryPackets.EquipmentSummary35(title), dressedMode0.AsSpan(equipCountOffset + 36, 35).ToArray());

        byte[] dressedRoster = Client110EntryPackets.Roster([dressedHero]);
        Check.Equal(bareRoster.Length + 2 * Client110EntryPackets.EquipmentSummaryBytes, dressedRoster.Length);

        // Fused weapon (slot 12 with FusionSource) emits FusionSource as 35B appearance templateId and clears linkedTemplateId,
        // while Mode1 worn item row retains the base TemplateId for stats/tooltip/icon.
        var fusedWeapon = new LocalEquipmentView(12, 101011250, 12345, 35, new byte[119])
        {
            Reinforcement = 12,
            AmplificationType = 3,
            AmplificationValue = 6,
            FusionSource = 101011241,
            LinkedTemplateId = 500600
        };
        byte[] fusedWeaponSummary = Client110EntryPackets.EquipmentSummary35(fusedWeapon);
        Check.Equal(Client110EntryPackets.EquipmentSummaryBytes, fusedWeaponSummary.Length);
        Check.Equal((byte)12, fusedWeaponSummary[0]);
        Check.Equal(101011241u, BinaryPrimitives.ReadUInt32LittleEndian(fusedWeaponSummary.AsSpan(1, 4)));
        Check.Equal((byte)((12 << 1) | 1), fusedWeaponSummary[9]);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(fusedWeaponSummary.AsSpan(22, 4)));
        Check.Bytes(fusedWeaponSummary, Client110AssetsPackets.Mode0EquipmentSummary(fusedWeapon));

        var mode1Writer = new PacketWriter(256);
        Client110EntryPackets.WriteMode1WornItem(mode1Writer, fusedWeapon);
        byte[] fusedMode1Row = mode1Writer.Bytes();
        Check.Equal((byte)12, fusedMode1Row[0]);
        Check.Equal(101011250u, BinaryPrimitives.ReadUInt32LittleEndian(fusedMode1Row.AsSpan(1, 4)));

        // Non-weapon fused equipment (e.g. slot 14 armor) keeps its base TemplateId in 35B summary.
        var fusedArmor = new LocalEquipmentView(14, 1002004, 12345, 35, new byte[119])
        {
            FusionSource = 1009999
        };
        byte[] fusedArmorSummary = Client110EntryPackets.EquipmentSummary35(fusedArmor);
        Check.Equal(1002004u, BinaryPrimitives.ReadUInt32LittleEndian(fusedArmorSummary.AsSpan(1, 4)));
        return Task.CompletedTask;
    }

    private static Task GameOptions506RoundTrip()
    {
        var opts = new byte[Client110PreferencePackets.GameOptionBytes];
        for (int i = 0; i < opts.Length; i++) opts[i] = (byte)((i * 7 + 3) & 0xFF);

        // C197 valid 510B payload
        byte[] save510 = new PacketWriter(510).U32(506).Raw(opts).Bytes();
        byte[] parsed = Client110PreferencePackets.ReadGameOptionsSave(save510);
        Check.Bytes(opts, parsed);

        // Reject 100-cap 376B, wrong length, and wrong length prefix
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadGameOptionsSave(new PacketWriter(376).U32(372).Raw(new byte[372]).Bytes()));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadGameOptionsSave(new byte[509]));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadGameOptionsSave(new byte[511]));
        byte[] badPrefix = new PacketWriter(510).U32(505).Raw(opts).Bytes();
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadGameOptionsSave(badPrefix));

        // N173 without quick-chat: 518B
        byte[] restore518 = Client110PreferencePackets.RestoreGameOptions(opts);
        Check.Equal(518, restore518.Length);
        Check.Equal(506u, BinaryPrimitives.ReadUInt32LittleEndian(restore518.AsSpan(0, 4)));
        Check.Bytes(opts, restore518.AsSpan(4, 506).ToArray());
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(restore518.AsSpan(510, 4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(restore518.AsSpan(514, 4)));

        // N173 with both quick-chat blocks: 1118B
        byte[] qc0 = MakeValidQuickChatBlock("hi0");
        byte[] qc1 = MakeValidQuickChatBlock("hi1");
        byte[] restore1118 = Client110PreferencePackets.RestoreGameOptions(opts, qc0, qc1);
        Check.Equal(1118, restore1118.Length);
        Check.Equal(300u, BinaryPrimitives.ReadUInt32LittleEndian(restore1118.AsSpan(510, 4)));
        Check.Bytes(qc0, restore1118.AsSpan(514, 300).ToArray());
        Check.Equal(300u, BinaryPrimitives.ReadUInt32LittleEndian(restore1118.AsSpan(814, 4)));
        Check.Bytes(qc1, restore1118.AsSpan(818, 300).ToArray());

        // N173 with only first quick-chat block: 1118B with second zeroed
        byte[] restoreHalf = Client110PreferencePackets.RestoreGameOptions(opts, qc0, []);
        Check.Equal(1118, restoreHalf.Length);
        Check.Equal(300u, BinaryPrimitives.ReadUInt32LittleEndian(restoreHalf.AsSpan(814, 4)));
        Check.Bytes(new byte[300], restoreHalf.AsSpan(818, 300).ToArray());

        // Invalid option or quick-chat inputs throw ArgumentException
        Check.Throws<ArgumentException>(() => Client110PreferencePackets.RestoreGameOptions(new byte[372]));
        byte[] unterminatedQc = Enumerable.Repeat((byte)'A', 300).ToArray();
        Check.Throws<ArgumentException>(() => Client110PreferencePackets.RestoreGameOptions(opts, unterminatedQc, []));
        return Task.CompletedTask;
    }

    private static Task HotkeyAndQuickChatDecoders()
    {
        // C198 Hotkey: U32(len) + Raw(len) + U8(accountWide) + U8(layout)
        byte[] keyData = Encoding.ASCII.GetBytes("KEYMAP_110CN");
        byte[] c198PerChar = new PacketWriter(6 + keyData.Length).Block(keyData).U8(0).U8(1).Bytes();
        var hk1 = Client110PreferencePackets.ReadHotkeySave(c198PerChar);
        Check.Bytes(keyData, hk1.Data);
        Check.Equal(true, hk1.PerCharacter);
        Check.Equal((byte)1, hk1.Layout);

        byte[] c198Account = new PacketWriter(6 + 1).Block([0x41]).U8(1).U8(0).Bytes();
        var hkMin = Client110PreferencePackets.ReadHotkeySave(c198Account);
        Check.Bytes([0x41], hkMin.Data);
        Check.Equal(false, hkMin.PerCharacter);
        Check.Equal((byte)0, hkMin.Layout);
        Check.Bytes([1,1,0,0,0,0x41],Client110PreferencePackets.RestoreHotkeys(1,hkMin.Data));
        Check.Bytes([1,1,0,0,0,0x41,0],Client110PreferencePackets.RestoreCharacterHotkeys(hkMin.Data));
        Check.Bytes([0,0],Client110PreferencePackets.RestoreCharacterHotkeys([]));
        Check.Throws<ProtocolException>(()=>Client110PreferencePackets.RestoreCharacterHotkeys(new byte[1400]));

        byte[] maxKeys = Enumerable.Repeat((byte)'K', Client110PreferencePackets.HotkeyMaxDataLength).ToArray();
        var hkMax = Client110PreferencePackets.ReadHotkeySave(new PacketWriter(6 + maxKeys.Length).Block(maxKeys).U8(1).U8(0).Bytes());
        Check.Equal(Client110PreferencePackets.HotkeyMaxDataLength, hkMax.Data.Length);

        // C198 invalid cases: empty, 100-cap 4+len, >1399, prefix mismatch, isPerChar=2
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadHotkeySave([0, 0, 0, 0, 0, 0]));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadHotkeySave(new PacketWriter(4 + keyData.Length).Block(keyData).Bytes()));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadHotkeySave(new PacketWriter(6 + 1400).U32(1400).Raw(new byte[1400]).U8(0).U8(0).Bytes()));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadHotkeySave(new PacketWriter(6 + keyData.Length).Block(keyData).U8(2).U8(0).Bytes()));

        // C368 QuickChat: U8(block) + U32(300) + Raw(300) + U8(isPerChar) = 306B
        byte[] qcData = MakeValidQuickChatBlock("party!");
        byte[] c368 = new PacketWriter(306).U8(1).U32(300).Raw(qcData).U8(1).Bytes();
        var qc = Client110PreferencePackets.ReadQuickChatSave(c368);
        Check.Equal((byte)1, qc.Block);
        Check.Bytes(qcData, qc.Data);
        Check.Equal(true, qc.PerCharacter);

        byte[] c368Acct = new PacketWriter(306).U8(0).U32(300).Raw(qcData).U8(0).Bytes();
        var qcAcct = Client110PreferencePackets.ReadQuickChatSave(c368Acct);
        Check.Equal((byte)0, qcAcct.Block);
        Check.Equal(false, qcAcct.PerCharacter);

        // C368 invalid cases: 100-cap 305B, block=2, isPerChar=2, unterminated slot, wrong len prefix
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadQuickChatSave(new PacketWriter(305).U8(0).U32(300).Raw(qcData).Bytes()));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadQuickChatSave(new PacketWriter(306).U8(2).U32(300).Raw(qcData).U8(0).Bytes()));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadQuickChatSave(new PacketWriter(306).U8(0).U32(300).Raw(qcData).U8(2).Bytes()));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadQuickChatSave(new PacketWriter(306).U8(0).U32(300).Raw(Enumerable.Repeat((byte)'X', 300).ToArray()).U8(0).Bytes()));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadQuickChatSave(new PacketWriter(306).U8(0).U32(299).Raw(qcData).U8(0).Bytes()));
        return Task.CompletedTask;
    }

    private static Task CinematicAndQuestNotificationBounds()
    {
        // C1417 CinematicSkip: U16 < 40000
        Check.Equal((ushort)0, Client110PreferencePackets.ReadCinematicSkip([0, 0]));
        Check.Equal((ushort)30000, Client110PreferencePackets.ReadCinematicSkip(new PacketWriter(2).U16(30000).Bytes()));
        Check.Equal((ushort)39999, Client110PreferencePackets.ReadCinematicSkip(new PacketWriter(2).U16(39999).Bytes()));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadCinematicSkip(new PacketWriter(2).U16(40000).Bytes()));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadCinematicSkip([0]));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadCinematicSkip([0, 0, 0]));

        // N1352 CinematicBitmap: U32(5000) + Raw(5000) = 5004B
        byte[] emptyBmp = Client110PreferencePackets.CinematicBitmap([]);
        Check.Equal(5004, emptyBmp.Length);
        Check.Equal(5000u, BinaryPrimitives.ReadUInt32LittleEndian(emptyBmp.AsSpan(0, 4)));
        Check.True(emptyBmp.AsSpan(4).IndexOfAnyExcept((byte)0) < 0, "Empty cinematic bitmap is all zeros");

        byte[] bmp = Client110PreferencePackets.CinematicBitmap([0, 7, 8, 30000, 39999]);
        Check.Equal(5004, bmp.Length);
        Check.Equal((byte)0x81, bmp[4 + 0]);     // bits 0 and 7
        Check.Equal((byte)0x01, bmp[4 + 1]);     // bit 8
        Check.Equal((byte)0x01, bmp[4 + 3750]);  // bit 30000
        Check.Equal((byte)0x80, bmp[4 + 4999]);  // bit 39999
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.CinematicBitmap([40000]));

        // C498 QuestNotifications: <= 4 unique U32 IDs in 1..65534
        Check.Equal(0, Client110PreferencePackets.ReadQuestNotifications([0]).Length);
        var quests = Client110PreferencePackets.ReadQuestNotifications(
            new PacketWriter(13).U8(3).U32(1).U32(30000).U32(65534).Bytes());
        Check.Equal(3, quests.Length);
        Check.Equal((ushort)1, quests[0]);
        Check.Equal((ushort)30000, quests[1]);
        Check.Equal((ushort)65534, quests[2]);

        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadQuestNotifications([]));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadQuestNotifications(new PacketWriter(5).U8(1).U32(0).Bytes()));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadQuestNotifications(new PacketWriter(5).U8(1).U32(65535).Bytes()));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadQuestNotifications(new PacketWriter(5).U8(1).U32(70000).Bytes()));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadQuestNotifications(new PacketWriter(9).U8(2).U32(500).U32(500).Bytes()));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadQuestNotifications(new PacketWriter(21).U8(5).U32(1).U32(2).U32(3).U32(4).U32(5).Bytes()));
        Check.Throws<ProtocolException>(() => Client110PreferencePackets.ReadQuestNotifications(new PacketWriter(6).U8(1).U32(1).U8(0).Bytes()));
        return Task.CompletedTask;
    }

    private static Task AuxiliaryAckConstants()
    {
        Check.Bytes([1], Client110PreferencePackets.UdpReportAccepted());
        Check.Bytes([0, 0, 0], Client110PreferencePackets.GuildAllMembersUnavailable());
        Check.Bytes([1, 0, 0, 0, 0], Client110PreferencePackets.RecentFriendsEmpty());

        byte[] shopA = Client110PreferencePackets.ShopPurchaseCountEmpty();
        byte[] shopB = Client110PreferencePackets.ShopPurchaseCountEmpty();
        Check.Equal(25, shopA.Length);
        Check.Equal((byte)1, shopA[0]);
        Check.True(shopA.AsSpan(1).IndexOfAnyExcept((byte)0) < 0, "Shop purchase count empty has 24 trailing zero bytes");
        Check.True(!ReferenceEquals(shopA, shopB), "ShopPurchaseCountEmpty returns fresh array per call");
        return Task.CompletedTask;
    }
}

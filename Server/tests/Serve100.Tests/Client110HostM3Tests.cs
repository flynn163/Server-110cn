using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110HostM3Tests
{
    private const ushort QuestMeetId = 3145;
    private const ushort QuestIncrementId = 3201;
    private const ushort QuestQuestionId = 3868;
    private static readonly string SampleHash = new('A', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Host C876 routes hidden opening and sends ACK before N810", HiddenQuestOpening);
        yield return ("110CN Host M3 entry C120/C143 projects N561 + N342 (<40000) + N292 and exposes ProjectQuestsAsync",
            EntryProjectionAndPublicProjectQuests);
        yield return ("110CN Host town unlock collision stays out of N342 after C120 C143 C777 and allows C31",
            TownUnlockCollisionAfterEntryAndClassChange);
        yield return ("110CN Host M3 quest lifecycle C31/C32/C33(9B+10B+question)/C34 emits ACK + N561 + N342 + 188B N13 + N37",
            QuestLifecycleFlow);
        yield return ("110CN Host C34 projects the committed quest pet bag and creature identity",
            QuestPetProjection);
        yield return ("110CN Host M3 NPC buy C21 emits 206B ACK21 (188B item row) + 188B N13 and 3B rejection",
            NpcBuyAck206AndBag188);
        yield return ("110CN Host M3 NPC sell C22 -> N292 -> repurchase C310 loop and graceful error handling",
            NpcSellAndRepurchaseLoop);
        yield return ("110CN Host M3 experience book C30 (3B) commits LocalExperienceBookCommand and refreshes 188B N13",
            ExperienceBookC30Flow);
        yield return ("110CN Host M3 C30 mastery capsule sends display ACK then N37 with unchanged SP and TP",
            MasteryCapsuleC30Flow);
        yield return ("110CN Host M3 gift box C160 emits 19B U16 displayMode header + 11B*n rewards + 188B N13",
            GiftBoxOpenAck160Flow);
        yield return ("110CN Host M3 class change C494(3B/4B)/C777/C1880 and level ticket C410(16B U64)",
            ClassChangeScrollAndLevelTicketFlow);
    }

    private static async Task HiddenQuestOpening()
    {
        await using var harness = await Harness.CreateAsync(LocalEntryPhase.TownReady);
        byte[] request = Convert.FromHexString("38530000FFFFFFFFFFFFFFFF00000000FFFFFFFFFFFFFFFF00000000");
        var accepted = await harness.DispatchAsync(876, request, seq: 75);
        Check.Equal("Client110QuestsAccepted", accepted.Outcome);
        Check.True(harness.LastCommand is LocalQuestAcceptCommand { Id: 21304, OpenHidden: true });
        Check.Equal((byte)1, harness.Sent[0].Class);
        Check.Equal((ushort)876, harness.Sent[0].Opcode);
        Check.Equal("0138530000", Convert.ToHexString(harness.Sent[0].Body));
        Check.Equal((byte)0, harness.Sent[1].Class);
        Check.Equal((ushort)810, harness.Sent[1].Opcode);
        Check.Equal("0100000038530000", Convert.ToHexString(harness.Sent[1].Body));

        harness.ClearSent();
        harness.HiddenQuestRejected = true;
        var rejected = await harness.DispatchAsync(876, request, seq: 76);
        Check.Equal("Client110QuestsRejected", rejected.Outcome);
        var failure = harness.Sent.Single();
        Check.Equal((byte)1, failure.Class);
        Check.Equal((ushort)876, failure.Opcode);
        Check.Equal("00120038530000", Convert.ToHexString(failure.Body));

        harness.ClearSent();
        harness.HiddenQuestRejected = false;
        byte[] auraRequest = Convert.FromHexString("49530000FFFFFFFFFFFFFFFF00000000FFFFFFFFFFFFFFFF00000000");
        var aura = await harness.DispatchAsync(876, auraRequest, seq: 77);
        Check.Equal("Client110QuestsAccepted", aura.Outcome);
        Check.True(harness.LastCommand is LocalQuestAcceptCommand { Id: 21321, OpenHidden: true });
        Check.Equal("0149530000", Convert.ToHexString(harness.Sent[0].Body));
        Check.Equal((ushort)810, harness.Sent[1].Opcode);
        Check.Equal("0100000049530000", Convert.ToHexString(harness.Sent[1].Body));

        harness.ClearSent();
        BinaryPrimitives.WriteUInt32LittleEndian(auraRequest, 0x00015349);
        Check.Equal("Client110QuestsRejected", (await harness.DispatchAsync(876, auraRequest, seq: 78)).Outcome);
        Check.Equal("00120049530100", Convert.ToHexString(harness.Sent.Single().Body));

        var saved = ImmutableDictionary<ushort, LocalActiveQuest>.Empty
            .Add(21321, new LocalActiveQuest("B337C020B28A103DB1485648FC10DA28A279BE5AEB878D18769EF55A0B267AF8", [1u], []))
            .Add(21304, new LocalActiveQuest(SampleHash, [1u], []));
        await using var returning = await Harness.CreateAsync(LocalEntryPhase.TownReady, activeQuests: saved);
        await returning.DispatchAsync(143, [], seq: 79);
        var restored = returning.Sent.Single(p => p.Class == 0 && p.Opcode == 810);
        Check.Equal("0100000049530000", Convert.ToHexString(restored.Body));
    }

    private static async Task QuestPetProjection()
    {
        await using var harness = await Harness.CreateAsync(LocalEntryPhase.TownReady, grantQuestPet: true);
        byte[] body = new PacketWriter(10).U16(34).U16(QuestMeetId).U16(ushort.MaxValue).U16(1).U16(ushort.MaxValue).Bytes();
        var result = await harness.DispatchAsync(34, body, seq: 27);
        Check.Equal("Client110QuestsCompleted", result.Outcome);
        int ack = harness.Sent.FindIndex(packet => packet.Class == 1 && packet.Opcode == 34);
        int bag = harness.Sent.FindIndex(packet => packet.Class == 0 && packet.Opcode == 13 && packet.Body[0] == 7);
        Check.True(ack >= 0 && bag > ack, "Committed pet inventory must follow ACK34");
        Check.Equal(3 + Client110AssetsPackets.ItemRowBytes, harness.Sent[bag].Body.Length);
        var creatures = harness.Sent.Single(packet => packet.Class == 0 && packet.Opcode == 105);
        Check.Equal((byte)1, creatures.Body[0]);
        Check.Equal(51u, BinaryPrimitives.ReadUInt32LittleEndian(creatures.Body.AsSpan(1)));
        var satiety = harness.Sent.Single(packet => packet.Class == 0 && packet.Opcode == 103);
        Check.Equal(51u, BinaryPrimitives.ReadUInt32LittleEndian(satiety.Body));

        harness.ClearSent();
        harness.QuestCompletionError = 4;
        var refused = await harness.DispatchAsync(34, body, seq: 28);
        Check.Equal("Client110QuestsRejected", refused.Outcome);
        var rejection = harness.Sent.Single();
        Check.Equal((ushort)34, rejection.Opcode);
        Check.Bytes([0, 4, 0], rejection.Body);
    }

    private static async Task EntryProjectionAndPublicProjectQuests()
    {
        await using var harness = await Harness.CreateAsync(
            phase: LocalEntryPhase.TownReady,
            activeQuests: ImmutableDictionary<ushort, LocalActiveQuest>.Empty
                .Add(QuestMeetId, new LocalActiveQuest(SampleHash, [1u], ImmutableHashSet<string>.Empty)),
            clearedQuests: ImmutableDictionary<ushort, byte>.Empty
                .Add(100, 1)
                .Add(35000, 1)
                .Add(40000, 1)
                .Add(45000, 1));

        // 1) C120 in 110CN bridge mode executes inner entry handler then emits N561 + N342 + N292
        var result120 = await harness.DispatchAsync(120, [], seq: 11);
        Check.Equal("LocalEntryTownReady", result120.Outcome);
        Check.True(harness.InnerEntryCalls == 1, "inner C120 handler must run first");

        var n561 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode);
        var r561 = new PacketReader(n561.Body);
        Check.Equal(1u, r561.U32());
        Check.Equal(QuestMeetId, r561.U16());
        Check.Equal(1u, r561.U32());
        Check.Equal(0u, r561.U32()); // 110CN group 2 count
        Check.Equal(0u, r561.U32()); // 110CN group 3 count
        r561.End();

        var n342 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ClearedQuestsOpcode);
        Check.True(!n342.Compressed, "110CN N342 sparse cleared list is sent uncompressed");
        var r342 = new PacketReader(n342.Body);
        Check.Equal(2u, r342.U32()); // IDs >= 40000 must be filtered out
        Check.Equal(100u, r342.U32());
        Check.Equal(35000u, r342.U32());
        r342.End();

        var n292 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110CommercePackets.RepurchaseListOpcode);
        Check.Bytes([0], n292.Body);

        // 2) C143 when Client110Bridge == false does not emit 110CN projections
        harness.ClearSent();
        var result143Legacy = await harness.DispatchAsync(143, [], seq: 12, client110Bridge: false);
        Check.Equal("LocalEntryTownReady", result143Legacy.Outcome);
        Check.Equal(0, harness.Sent.Count);

        // 3) Direct public ProjectQuestsAsync helper works standalone
        harness.ClearSent();
        await Client110QuestsCommerceModule.ProjectQuestsAsync(
            harness.CreateContext(client110Bridge: true),
            sequence: 13,
            harness.Account.Selected!,
            CancellationToken.None);
        Check.Equal(2, harness.Sent.Count);
        Check.Equal(Client110QuestPackets.ActiveQuestsOpcode, harness.Sent[0].Opcode);
        Check.Equal(Client110QuestPackets.ClearedQuestsOpcode, harness.Sent[1].Opcode);
    }

    private static async Task TownUnlockCollisionAfterEntryAndClassChange()
    {
        var previous = Client110QuestsCommerceModule.TownUnlockQuestIdsResolver;
        try
        {
            Client110QuestsCommerceModule.TownUnlockQuestIdsResolver = _ => [QuestMeetId, 7000];
            await using var harness = await Harness.CreateAsync(LocalEntryPhase.TownReady, relaxedQuests: true);
            foreach (ushort opcode in new ushort[] { 120, 143, 777 })
            {
                harness.ClearSent();
                byte[] body = opcode == 777 ? new byte[15] : [];
                if (opcode == 777) { body[13] = 2; body[14] = 1; }
                await harness.DispatchAsync(opcode, body, seq: opcode);
                var frame = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 342);
                var reader = new PacketReader(frame.Body);
                uint count = reader.U32();
                var cleared = new HashSet<uint>();
                for (int i = 0; i < count; i++) cleared.Add(reader.U32());
                reader.End();
                Check.True(!cleared.Contains(QuestMeetId), $"C{opcode} must not poison native acceptance with a town flag");
                Check.True(cleared.Contains(7000), $"C{opcode} must retain absent legacy town compatibility");
                Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 21));
            }
            harness.ClearSent();
            var result = await harness.DispatchAsync(31, new PacketWriter(4).U16(31).U16(QuestMeetId).Bytes(), seq: 900);
            Check.Equal("Client110QuestsAccepted", result.Outcome);
            Check.True(harness.Account.Selected!.Gameplay.Quests.Active.ContainsKey(QuestMeetId));
            Check.True(harness.Sent.Any(p => p.Class == 1 && p.Opcode == 31 && p.Body[0] == 1));
        }
        finally { Client110QuestsCommerceModule.TownUnlockQuestIdsResolver = previous; }
    }

    private static async Task QuestLifecycleFlow()
    {
        await using var harness = await Harness.CreateAsync(phase: LocalEntryPhase.TownReady, gold: 1000);

        // C31 replaces LocalEntryModule's default C31 rejection
        byte[] c31Meet = new PacketWriter(4).U16(31).U16(QuestMeetId).Bytes();
        var acceptResult = await harness.DispatchAsync(31, c31Meet, seq: 20);
        Check.Equal("Client110QuestsAccepted", acceptResult.Outcome);
        Check.True(!harness.LegacyC31Called, "110CN module must replace LocalEntryModule C31");
        Check.True(harness.LastCommand is LocalQuestAcceptCommand { Id: QuestMeetId });
        var ack31 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 31);
        Check.Equal((byte)1, ack31.Body[0]);
        Check.Equal(QuestMeetId, BinaryPrimitives.ReadUInt16LittleEndian(ack31.Body.AsSpan(1)));
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode));

        // C32 abandon
        harness.ClearSent();
        byte[] c32Meet = new PacketWriter(4).U16(32).U16(QuestMeetId).Bytes();
        var abandonResult = await harness.DispatchAsync(32, c32Meet, seq: 21);
        Check.Equal("Client110QuestsAbandoned", abandonResult.Outcome);
        Check.True(harness.LastCommand is LocalQuestAbandonCommand { Id: QuestMeetId });
        Check.Bytes(LocalQuestsPackets.Abandoned(QuestMeetId), harness.Sent.Single(p => p.Class == 1 && p.Opcode == 32).Body);
        var activeAfterAbandon = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode);
        Check.Bytes(new byte[12], activeAfterAbandon.Body);

        // Re-accept and run 9B ordinary C33 trigger (trigger = 0xFFFFFFFF -> HasExplicitTrigger = false)
        harness.ClearSent();
        await harness.DispatchAsync(31, c31Meet, seq: 22);
        harness.ClearSent();
        byte[] c33Ordinary9B = new PacketWriter(9).U16(33).U16(QuestMeetId).U32(uint.MaxValue).U8(0).Bytes();
        var trig9 = await harness.DispatchAsync(33, c33Ordinary9B, seq: 23);
        Check.Equal("Client110QuestsProgressed", trig9.Outcome);
        var cmd9 = harness.LastCommand as LocalQuestTriggerCommand;
        Check.True(cmd9 is not null && cmd9.Id == QuestMeetId && cmd9.Trigger == 0 && cmd9.Increment == 0 && !cmd9.HasExplicitTrigger);
        Check.Bytes(LocalQuestsPackets.Triggered(QuestMeetId, 0), harness.Sent.Single(p => p.Class == 1 && p.Opcode == 33).Body);
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode));

        // 10B increment C33 trigger (trigger = 0x10, increment = 2)
        harness.ClearSent();
        byte[] c33Inc10B = new PacketWriter(10).U16(33).U16(QuestIncrementId).U32(0x10).U8(2).U8(0).Bytes();
        var trig10 = await harness.DispatchAsync(33, c33Inc10B, seq: 24);
        Check.Equal("Client110QuestsProgressed", trig10.Outcome);
        var cmd10 = harness.LastCommand as LocalQuestTriggerCommand;
        Check.True(cmd10 is not null && cmd10.Id == QuestIncrementId && cmd10.Trigger == 0x10 && cmd10.Increment == 2 && cmd10.HasExplicitTrigger);

        // 9B question answer C33 routes to LocalQuestAnswerCommand
        harness.ClearSent();
        byte[] c33Question = new PacketWriter(9).U16(33).U16(QuestQuestionId).U32(0).U8(2).Bytes();
        var answerRes = await harness.DispatchAsync(33, c33Question, seq: 25);
        Check.Equal("Client110QuestsProgressed", answerRes.Outcome);
        Check.True(harness.LastCommand is LocalQuestAnswerCommand { Id: QuestQuestionId, Answer: 2 });

        // C34 completion with gold/item reward and level-up: ACK34 + N561 + N342 + 188B N13 + 91B N37 before N2 Mode0
        harness.ClearSent();
        byte[] c34Complete = new PacketWriter(10).U16(34).U16(QuestMeetId).U16(ushort.MaxValue).U16(1).U16(ushort.MaxValue).Bytes();
        var completeRes = await harness.DispatchAsync(34, c34Complete, seq: 26);
        Check.Equal("Client110QuestsCompleted", completeRes.Outcome);
        Check.True(harness.LastCommand is LocalQuestCompleteCommand { Id: QuestMeetId });

        Check.Bytes(LocalQuestsPackets.Completed(QuestMeetId, 500u), harness.Sent.Single(p => p.Class == 1 && p.Opcode == 34).Body);
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode));

        var n342 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ClearedQuestsOpcode);
        var r342 = new PacketReader(n342.Body);
        Check.Equal(1u, r342.U32());
        Check.Equal((uint)QuestMeetId, r342.U32());
        r342.End();

        var n13 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13);
        Check.Equal((byte)0, n13.Body[0]);
        ushort bagCount = BinaryPrimitives.ReadUInt16LittleEndian(n13.Body.AsSpan(3));
        Check.Equal(5 + bagCount * Client110AssetsPackets.ItemRowBytes, n13.Body.Length);

        int idxN37 = harness.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 37);
        int idxN2 = harness.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 2);
        Check.True(idxN37 >= 0 && idxN2 > idxN37, "N37 level-up must precede N2 Mode 0");
        Check.Equal(91, harness.Sent[idxN37].Body.Length);
        Check.Equal((byte)2, harness.Sent[idxN37].Body[0]);
    }

    private static async Task NpcBuyAck206AndBag188()
    {
        await using var harness = await Harness.CreateAsync(phase: LocalEntryPhase.TownReady, gold: 5000, cera: 300);

        byte[] c21 = new PacketWriter(17).U32(2600001u).U32(3u).U32(2u).U32(1u).U8(0).Bytes();
        var buyResult = await harness.DispatchAsync(21, c21, seq: 30);
        Check.Equal("Client110CommerceBought", buyResult.Outcome);
        Check.True(harness.LastCommand is LocalNpcBuyCommand { Template: 2600001u, Count: 3u, Npc: 1u, Shop: 2u });

        var ack21 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 21);
        Check.Equal(Client110CommercePackets.BuyAcceptedFixedBytes, ack21.Body.Length);
        Check.Equal((byte)1, ack21.Body[0]);
        Check.Equal(4700u, BinaryPrimitives.ReadUInt32LittleEndian(ack21.Body.AsSpan(1))); // remaining gold
        Check.Equal(300u, BinaryPrimitives.ReadUInt32LittleEndian(ack21.Body.AsSpan(13))); // cera
        Check.Equal((ushort)65, BinaryPrimitives.ReadUInt16LittleEndian(ack21.Body.AsSpan(17))); // item slot
        Check.Equal(2600001u, BinaryPrimitives.ReadUInt32LittleEndian(ack21.Body.AsSpan(19))); // templateId
        Check.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(ack21.Body.AsSpan(23))); // count
        Check.True(ack21.Body.AsSpan(17 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "trailing 35B of 188B row must be zero");
        Check.Equal((byte)0, ack21.Body[205]);

        var n13 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13);
        Check.Equal((byte)0, n13.Body[0]);
        Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(n13.Body.AsSpan(3))); // 2 wallets + 1 bought item
        Check.Equal(5 + 3 * Client110AssetsPackets.ItemRowBytes, n13.Body.Length);

        // Failure path returns standard 3B LocalCommercePackets.Rejected
        harness.ClearSent();
        harness.RejectNextCommerce = true;
        var failResult = await harness.DispatchAsync(21, c21, seq: 31);
        Check.Equal("Client110CommerceRejected", failResult.Outcome);
        Check.Bytes(LocalCommercePackets.Rejected(4), harness.Sent.Single(p => p.Class == 1 && p.Opcode == 21).Body);
    }

    private static async Task NpcSellAndRepurchaseLoop()
    {
        var item = Harness.MakeStackable(slot: 65, templateId: 2600001u, count: 5u);
        await using var harness = await Harness.CreateAsync(phase: LocalEntryPhase.TownReady, gold: 1000, initialItems: [item]);

        // Sell 2 units from slot 65 for +400 gold
        uint checksum = unchecked((0u + 65u + 2u) * 2u);
        byte[] c22 = new PacketWriter(20).U32(1u).U32(2u).U8(1).U8(0).U16(65).U32(2u).U32(checksum).Bytes();
        var sellResult = await harness.DispatchAsync(22, c22, seq: 40);
        Check.Equal("Client110CommerceSold", sellResult.Outcome);
        Check.True(harness.LastCommand is LocalSellCommand { Npc: 1u, Shop: 2u });

        var ack22 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 22);
        Check.Equal((byte)1, ack22.Body[0]);
        Check.Equal(1400u, BinaryPrimitives.ReadUInt32LittleEndian(ack22.Body.AsSpan(1)));

        var n13 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13);
        ushort bagCount = BinaryPrimitives.ReadUInt16LittleEndian(n13.Body.AsSpan(3));
        Check.Equal(5 + bagCount * Client110AssetsPackets.ItemRowBytes, n13.Body.Length);

        // N292 must carry 1 repurchase entry: price=400 + 188B item row with count=2
        var n292 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110CommercePackets.RepurchaseListOpcode);
        Check.Equal(1 + Client110CommercePackets.RepurchaseEntryBytes, n292.Body.Length);
        Check.Equal((byte)1, n292.Body[0]);
        Check.Equal(400u, BinaryPrimitives.ReadUInt32LittleEndian(n292.Body.AsSpan(1)));
        Check.Equal(2600001u, BinaryPrimitives.ReadUInt32LittleEndian(n292.Body.AsSpan(5 + 2)));
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(n292.Body.AsSpan(5 + 6)));

        // C310 repurchase index 0 succeeds with 3B ACK310 (targetSlot != 65 because slot 65 still holds remaining 3) + empty N292
        harness.ClearSent();
        byte[] c310 = new PacketWriter(5).U8(0).U32(1u).Bytes();
        var repurchaseRes = await harness.DispatchAsync(Client110CommercePackets.RepurchaseOpcode, c310, seq: 41);
        Check.Equal("Client110RepurchaseAccepted", repurchaseRes.Outcome);

        var ack310 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == Client110CommercePackets.RepurchaseOpcode);
        Check.Equal(3, ack310.Body.Length);
        Check.Equal((byte)1, ack310.Body[0]);
        ushort targetSlot = BinaryPrimitives.ReadUInt16LittleEndian(ack310.Body.AsSpan(1));
        Check.Equal((ushort)66, targetSlot);

        var n292Empty = harness.Sent.Single(p => p.Class == 0 && p.Opcode == Client110CommercePackets.RepurchaseListOpcode);
        Check.Bytes([0], n292Empty.Body);

        // Out-of-range index and malformed 4B C310 both return graceful 3B rejection without throwing
        harness.ClearSent();
        var missingRes = await harness.DispatchAsync(Client110CommercePackets.RepurchaseOpcode, c310, seq: 42);
        Check.Equal("Client110RepurchaseRejected", missingRes.Outcome);
        Check.Bytes(Client110CommercePackets.RepurchaseRejected(3),
            harness.Sent.Single(p => p.Class == 1 && p.Opcode == Client110CommercePackets.RepurchaseOpcode).Body);

        harness.ClearSent();
        var malformedRes = await harness.DispatchAsync(Client110CommercePackets.RepurchaseOpcode, new byte[4], seq: 43);
        Check.Equal("Client110RepurchaseRejected", malformedRes.Outcome);
        Check.Bytes(Client110CommercePackets.RepurchaseRejected(0),
            harness.Sent.Single(p => p.Class == 1 && p.Opcode == Client110CommercePackets.RepurchaseOpcode).Body);
    }

    private static async Task ExperienceBookC30Flow()
    {
        var book = Harness.MakeStackable(slot: 68, templateId: 1034u, count: 2u);
        await using var harness = await Harness.CreateAsync(phase: LocalEntryPhase.TownReady, gold: 500, initialItems: [book]);

        // 110CN C30 is 3B: U16(slot) + U8(countOrFlag)
        byte[] c30 = new PacketWriter(3).U16(68).U8(1).Bytes();
        var useRes = await harness.DispatchAsync(Client110CommercePackets.ExperienceBookOpcode, c30, seq: 50);
        Check.Equal("Client110ExperienceBookUsed", useRes.Outcome);
        Check.True(harness.LastCommand is LocalExperienceBookCommand { Sequence: 50, Slot: 68 });

        var ack30 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 30);
        // Native 110 ACK30: kind 1 is EXP; kind 0 adds SP to both skill pages.
        Check.Bytes(Convert.FromHexString("014400016400000000000000"), ack30.Body);

        // Level increased 1 -> 2: N37 (91B) must appear before N2 Mode0 + 188B N13
        int idxN37 = harness.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 37);
        int idxMode0 = harness.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 2 && p.Body[0] == 0);
        Check.True(idxN37 >= 0 && idxMode0 > idxN37, "N37 must precede N2 Mode0 on experience book level-up");
        Check.Equal(91, harness.Sent[idxN37].Body.Length);
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 19));
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode));
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ClearedQuestsOpcode));

        var n13 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13);
        ushort bagCount = BinaryPrimitives.ReadUInt16LittleEndian(n13.Body.AsSpan(3));
        Check.Equal(5 + bagCount * Client110AssetsPackets.ItemRowBytes, n13.Body.Length);

        // Legacy 2B C30 is rejected gracefully
        harness.ClearSent();
        var badRes = await harness.DispatchAsync(Client110CommercePackets.ExperienceBookOpcode, [68, 0], seq: 51);
        Check.Equal("Client110ExperienceBookRejected", badRes.Outcome);
        Check.Bytes(LocalExperienceBookPackets.Rejected(), harness.Sent.Single(p => p.Class == 1 && p.Opcode == 30).Body);
    }

    private static async Task MasteryCapsuleC30Flow()
    {
        var capsule = Harness.MakeStackable(slot: 104, templateId: 10327268u, count: 1);
        await using var harness = await Harness.CreateAsync(
            LocalEntryPhase.TownReady, initialItems: [capsule], masteryBook: true);
        var before = harness.Account.Selected!.Gameplay.Progression;
        var result = await harness.DispatchAsync(Client110CommercePackets.ExperienceBookOpcode, [104, 0, 1], seq: 52);
        Check.Equal("Client110ExperienceBookUsed", result.Outcome);
        Check.True(harness.LastCommand is LocalExperienceBookCommand { Sequence: 52, Slot: 104 });

        int ackIndex = harness.Sent.FindIndex(p => p.Class == 1 && p.Opcode == 30);
        int stateIndex = harness.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 37);
        int bagIndex = harness.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 13);
        Check.True(ackIndex >= 0 && stateIndex > ackIndex && bagIndex > stateIndex);
        Check.Bytes(Convert.FromHexString("0168001980F0FA0200000000"), harness.Sent[ackIndex].Body);

        byte[] state = harness.Sent[stateIndex].Body;
        Check.Equal(91, state.Length);
        Check.Equal((byte)110, state[0]);
        Check.Equal(before.Experience, BinaryPrimitives.ReadUInt64LittleEndian(state.AsSpan(1)));
        Check.Equal(before.Sp, BinaryPrimitives.ReadUInt16LittleEndian(state.AsSpan(13)));
        Check.Equal(before.Sp, BinaryPrimitives.ReadUInt16LittleEndian(state.AsSpan(15)));
        Check.Equal(before.Tp, BinaryPrimitives.ReadUInt16LittleEndian(state.AsSpan(17)));
        Check.Equal(before.Tp, BinaryPrimitives.ReadUInt16LittleEndian(state.AsSpan(19)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(59)));
        Check.Equal(50_000_000UL, BinaryPrimitives.ReadUInt64LittleEndian(state.AsSpan(63)));
        // Empty ordinary bag still carries the two native wallet rows.
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(harness.Sent[bagIndex].Body.AsSpan(3)));
        Check.Equal(5 + 2 * Client110AssetsPackets.ItemRowBytes, harness.Sent[bagIndex].Body.Length);
        Check.Equal(before.Sp, harness.Account.Selected!.Gameplay.Progression.Sp);
        Check.Equal(before.Tp, harness.Account.Selected.Gameplay.Progression.Tp);
    }

    private static async Task GiftBoxOpenAck160Flow()
    {
        var box = Harness.MakeStackable(slot: 70, templateId: 1000500u, count: 1u);
        await using var harness = await Harness.CreateAsync(phase: LocalEntryPhase.TownReady, gold: 1000, initialItems: [box]);

        // Random batch C160 body: U16(slot) + U32(openCount=1) + U8(0) + U8(0) = 8B
        byte[] c160 = new PacketWriter(8).U16(70).U32(1u).U8(0).U8(0).Bytes();
        var openRes = await harness.DispatchAsync(Client110CommercePackets.BoxOpenOpcode, c160, seq: 60);
        Check.Equal("Client110BoxOpenPackageOpened", openRes.Outcome);
        Check.True(harness.LastCommand is LocalCashPackageOpenCommand { Slot: 70, RequestOpcode: 160, OpenCount: 1u });

        var ack160 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 160);
        // 19B header (U16 displayMode) + 2 * 11B rewards = 41B
        Check.Equal(Client110CommercePackets.BoxOpenHeaderBytes + 2 * Client110CommercePackets.BoxOpenRewardBytes, ack160.Body.Length);
        var r = new PacketReader(ack160.Body);
        Check.Equal((byte)1, r.U8());
        Check.Equal((ushort)0, r.U16()); // 110CN U16 displayMode
        Check.Equal(1000500u, r.U32());  // opened box templateId
        Check.Equal((ushort)70, r.U16());
        Check.Equal(1u, r.U32());
        Check.Equal(0u, r.U32());
        Check.Equal((ushort)2, r.U16()); // 2 rewards
        // Reward 0 (11B): stackable item
        Check.Equal(2600001u, r.U32());
        Check.Equal(10u, r.U32());
        Check.Equal((byte)0, r.U8());
        Check.Equal((byte)2, r.U8());
        Check.Equal((byte)0, r.U8());
        // Reward 1 (11B): gold wallet reward
        Check.Equal(0u, r.U32());
        Check.Equal(2500u, r.U32());
        Check.Equal((byte)0, r.U8());
        Check.Equal((byte)0, r.U8());
        Check.Equal((byte)0, r.U8());
        r.End();

        var n13 = harness.Sent.Single(p => p.Class == 0 && p.Opcode == 13);
        ushort bagCount = BinaryPrimitives.ReadUInt16LittleEndian(n13.Body.AsSpan(3));
        Check.Equal(5 + bagCount * Client110AssetsPackets.ItemRowBytes, n13.Body.Length);
    }

    private static async Task ClassChangeScrollAndLevelTicketFlow()
    {
        var scroll = Harness.MakeStackable(slot: 71, templateId: 490001001u, count: 2u);
        var ticket = Harness.MakeStackable(slot: 72, templateId: 490001002u, count: 1u);
        await using var harness = await Harness.CreateAsync(
            phase: LocalEntryPhase.TownReady,
            gold: 2000,
            initialItems: [scroll, ticket]);

        // 1) C1880 first class change (14B) -> N2 Mode0 + N19 + N561 + N342 BEFORE ACK 1880 [1]
        byte[] c1880 = new byte[14];
        c1880[13] = 1;
        var res1880 = await harness.DispatchAsync(LocalClassChangePackets.Opcode, c1880, seq: 70);
        Check.Equal("Client110ClassChangeClassChanged", res1880.Outcome);
        Check.True(harness.LastCommand is LocalClassChangeCommand { Grow: 1 });
        int idxAck1880 = harness.Sent.FindIndex(p => p.Class == 1 && p.Opcode == 1880);
        int idxMode01880 = harness.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 2 && p.Body[0] == 0);
        int idxN191880 = harness.Sent.FindIndex(p => p.Class == 0 && p.Opcode == 19);
        Check.True(idxMode01880 >= 0 && idxN191880 > idxMode01880 && idxAck1880 > idxN191880,
            "C1880 must project actor/skills before ACK 1880");
        Check.Bytes(LocalClassChangePackets.Accepted(), harness.Sent[idxAck1880].Body);

        // 2) C494 3B form (U16 slot + U8 grow, implicit mode = 0)
        harness.ClearSent();
        byte[] c494Three = new PacketWriter(3).U16(71).U8(2).Bytes();
        var res494Three = await harness.DispatchAsync(Client110CommercePackets.ClassChangeScrollOpcode, c494Three, seq: 71);
        Check.Equal("Client110ClassChangeClassChanged", res494Three.Outcome);
        Check.True(harness.LastCommand is LocalClassTicketCommand { Slot: 71, Grow: 2, Mode: 0 });
        Check.Bytes(LocalClassChangePackets.Accepted(), harness.Sent.Single(p => p.Class == 1 && p.Opcode == 494).Body);
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 13 && p.Body.Length >= 5
            && p.Body.Length == 5 + BinaryPrimitives.ReadUInt16LittleEndian(p.Body.AsSpan(3)) * Client110AssetsPackets.ItemRowBytes));

        // 3) C494 4B form (U16 slot + U8 grow + U8 mode=1)
        harness.ClearSent();
        byte[] c494Four = new PacketWriter(4).U16(71).U8(3).U8(1).Bytes();
        var res494Four = await harness.DispatchAsync(Client110CommercePackets.ClassChangeScrollOpcode, c494Four, seq: 72);
        Check.Equal("Client110ClassChangeClassChanged", res494Four.Outcome);
        Check.True(harness.LastCommand is LocalClassTicketCommand { Slot: 71, Grow: 3, Mode: 1 });
        Check.Bytes(LocalClassChangePackets.Accepted(), harness.Sent.Single(p => p.Class == 1 && p.Opcode == 494).Body);

        // 4) C777 class replacement (15B) -> 6B ReplacementResult
        harness.ClearSent();
        byte[] c777 = new byte[15];
        c777[13] = 4;
        c777[14] = 1;
        var res777 = await harness.DispatchAsync(LocalClassChangePackets.ReplacementOpcode, c777, seq: 73);
        Check.Equal("Client110ClassChangeClassChanged", res777.Outcome);
        Check.True(harness.LastCommand is LocalClassReplacementCommand { Grow: 4, Mode: 1 });
        Check.Bytes(LocalClassChangePackets.ReplacementResult(0, 1), harness.Sent.Single(p => p.Class == 1 && p.Opcode == 777).Body);

        // 5) C410 level ticket -> 16B U64 ACK410 + N37 + 188B N13
        harness.ClearSent();
        byte[] c410 = new PacketWriter(3).U16(72).U8(0).Bytes();
        var res410 = await harness.DispatchAsync(Client110CommercePackets.LevelTicketOpcode, c410, seq: 74);
        Check.Equal("Client110LevelTicketUsed", res410.Outcome);
        Check.True(harness.LastCommand is LocalLevelTicketCommand { Sequence: 74, Slot: 72, List: 0 });
        var ack410 = harness.Sent.Single(p => p.Class == 1 && p.Opcode == 410);
        Check.Equal(Client110CommercePackets.LevelTicketAcceptedBytes, ack410.Body.Length);
        Check.Equal(12345UL, BinaryPrimitives.ReadUInt64LittleEndian(ack410.Body.AsSpan(4)));
        Check.Equal((ushort)25, BinaryPrimitives.ReadUInt16LittleEndian(ack410.Body.AsSpan(12)));
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(ack410.Body.AsSpan(14)));
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 37 && p.Body.Length == 91));
        Check.True(harness.Sent.Any(p => p.Class == 0 && p.Opcode == 13));
    }

    private sealed class SyntheticQuestCatalog : ILocalQuestCatalog
    {
        private readonly Dictionary<ushort, LocalQuestDefinition> _byId;

        public SyntheticQuestCatalog()
        {
            var meet = MakeQuest(QuestMeetId, LocalQuestKind.MeetNpc);
            var inc = MakeQuest(QuestIncrementId, LocalQuestKind.SeekAndMeetNpc);
            var question = MakeQuest(QuestQuestionId, LocalQuestKind.Question) with { QuestionChoices = 3 };
            _byId = new Dictionary<ushort, LocalQuestDefinition>
            {
                [meet.Id] = meet,
                [inc.Id] = inc,
                [question.Id] = question
            };
            foreach (var quest in new AccountStoryQuestTests.HiddenQuestCatalog().All.Where(q => q.AccountStory))
                _byId.Add(quest.Id, quest);
            All = _byId.Values.ToImmutableArray();
        }

        public LocalQuestDefinition? Get(ushort id) => _byId.GetValueOrDefault(id);
        public ImmutableArray<LocalQuestDefinition> All { get; }
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 500u;

        private static LocalQuestDefinition MakeQuest(ushort id, LocalQuestKind kind)
            => new(
                Id: id,
                Kind: kind,
                Subtype: -1,
                Data: [331],
                Hash: SampleHash,
                MinimumLevel: 1,
                MaximumLevel: 100,
                Job: -1,
                Grow: -1,
                GrowNumber: 0,
                Grade: "epic",
                Parent: 0,
                Required: [],
                Answers: [],
                Collisions: [],
                Targets: [],
                NonTargets: [],
                Children: [],
                Materials: [],
                Rewards: [],
                AwakeningAward: null);
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly GameSession _session;
        private readonly RouteRegistry _routes;
        private readonly SyntheticExecutor _executor;

        public List<WirePacket> Sent { get; } = [];
        public int InnerEntryCalls { get; private set; }
        public bool LegacyC31Called { get; private set; }
        public SessionCommand? LastCommand => _executor.LastCommand;
        public LocalAccountSnapshot Account => _session.Snapshot.Get<LocalAccountSnapshot>()!;
        public ushort? QuestCompletionError
        {
            get => _executor.QuestCompletionError;
            set => _executor.QuestCompletionError = value;
        }

        public bool HiddenQuestRejected { set => _executor.HiddenQuestRejected = value; }

        public bool RejectNextCommerce
        {
            get => _executor.RejectNextCommerce;
            set => _executor.RejectNextCommerce = value;
        }

        private Harness(GameSession session, RouteRegistry routes, SyntheticExecutor executor)
        {
            _session = session;
            _routes = routes;
            _executor = executor;
        }

        public static async Task<Harness> CreateAsync(
            LocalEntryPhase phase,
            long gold = 1000,
            long cera = 0,
            ImmutableDictionary<ushort, LocalActiveQuest>? activeQuests = null,
            ImmutableDictionary<ushort, byte>? clearedQuests = null,
            IReadOnlyList<LocalItemAsset>? initialItems = null,
            bool grantQuestPet = false,
            bool relaxedQuests = false,
            bool masteryBook = false)
        {
            var executor = new SyntheticExecutor { GrantQuestPet = grantQuestPet };
            var session = new GameSession(16, executor);
            var catalog = new SyntheticQuestCatalog();
            Harness? holder = null;

            KeyValuePair<RouteKey, IFrameHandler>[] entryRoutes =
            [
                new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 120),
                    new DelegateHandler((_, _, _) =>
                    {
                        holder!.InnerEntryCalls++;
                        return ValueTask.FromResult(new RouteResult("LocalEntryTownReady"));
                    })),
                new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 143),
                    new DelegateHandler((_, _, _) =>
                    {
                        holder!.InnerEntryCalls++;
                        return ValueTask.FromResult(new RouteResult("LocalEntryTownReady"));
                    })),
                new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 31),
                    new DelegateHandler((_, _, _) =>
                    {
                        holder!.LegacyC31Called = true;
                        return ValueTask.FromResult(new RouteResult("PENDING_QuestRejected"));
                    }))
            ];

            var handlers = Client110QuestsCommerceModule.Routes(entryRoutes, catalog).ToDictionary(x => x.Key, x => x.Value);
            if (relaxedQuests)
            {
                foreach (var item in Client110QuestsCommerceModule.BuildCommandHandlers(catalog, true))
                    handlers[new(TransportKind.Game, PacketDirection.ClientToServer, 1, item.Key)] = item.Value;
                foreach (var entry in entryRoutes.Where(x => x.Key.Opcode is 120 or 143))
                    handlers[entry.Key] = new DelegateHandler(async (packet, context, token) =>
                    {
                        var result = await entry.Value.HandleAsync(packet, context, token);
                        await Client110QuestsCommerceModule.ProjectEntryAsync(packet, context, result, catalog, token, true);
                        return result;
                    });
            }
            var routes = new RouteRegistry(handlers);
            holder = new Harness(session, routes, executor);

            var stats = new LocalCharacterStats(new Dictionary<string, long>
            {
                ["hp_max"] = 1000,
                ["mp_max"] = 800,
                ["strength"] = 50,
                ["vitality"] = 40,
                ["intelligence"] = 35,
                ["spirit"] = 30,
                ["fire_resistance"] = 0,
                ["water_resistance"] = 0,
                ["dark_resistance"] = 0,
                ["light_resistance"] = 0,
                ["inventory_limit"] = 50000,
                ["hp_regen_speed"] = 10,
                ["mp_regen_speed"] = 10,
                ["move_speed"] = 1000,
                ["attack_speed"] = 1000,
                ["cast_speed"] = 1000,
                ["hit_recovery"] = 500,
                ["jump_power"] = 100,
                ["weight"] = 1000
            }.ToImmutableDictionary());

            var progression = new LocalProgressionState(
                Experience: 0,
                Sp: 50,
                Tp: 0,
                GrowType: 0,
                Fatigue: 156,
                FatigueLimit: 156,
                FatigueDay: 20261123,
                Hp: 1000,
                Mp: 800);
            if (masteryBook)
                progression = progression with
                {
                    Experience = 10_785_378_357UL,
                    ExperiencePresentation = new LocalExperiencePresentationPolicy(10_785_378_357UL, [100_000_000UL], 110),
                    GrowType = 1,
                    Tp = 7
                };

            var quests = new LocalQuestState(
                activeQuests ?? ImmutableDictionary<ushort, LocalActiveQuest>.Empty,
                clearedQuests ?? ImmutableDictionary<ushort, byte>.Empty);

            var profile = new LocalGameplayProfile(
                Skills: [new LocalLearnedSkill(1, 1, 0)],
                Progression: progression,
                Quests: quests,
                Initialized: true);

            var character = new LocalCharacter(
                Id: 101,
                StorageSlot: 0,
                Name: "Hero110",
                Job: 0,
                Level: masteryBook ? (byte)110 : (byte)1,
                Created: 1700000000,
                Revision: 1,
                Stats: stats,
                Town: 38,
                Area: 0,
                X: 300,
                Y: 200,
                Direction: 0,
                State: 0,
                StoredResourceHash: SampleHash)
            {
                Gameplay = profile
            };

            var account = new LocalAccountSnapshot(
                LocalAccountSnapshot.LocalAccount,
                session.Id,
                Epoch: 1,
                phase,
                [character],
                character,
                Cera: cera);

            var assets = new LocalAssetsSnapshot(
                session.Id,
                Epoch: 1,
                character.Id,
                Revision: 1,
                Weapons: [])
            {
                Items = initialItems is null ? [] : initialItems.ToImmutableArray(),
                Gold = gold,
                Coin = 10,
                Cera = cera,
                BagExpansion = 24
            };

            await session.SubmitAsync(new SeedCommand(account, assets));
            return holder;
        }

        public static LocalItemTemplate MakeStackableTemplate(uint templateId)
            => new(
                TemplateId: templateId,
                Kind: LocalItemKind.Stackable,
                FirstBagSlot: 65,
                LastBagSlot: 120,
                WornSlot: 0,
                NativeStackLimit: 1000,
                MaximumDurability: 0,
                MinimumLevel: 1,
                UsableJobs: ushort.MaxValue,
                ResourceHash: SampleHash);

        public static LocalItemAsset MakeStackable(ushort slot, uint templateId, uint count)
        {
            byte[] raw = new byte[119];
            BinaryPrimitives.WriteUInt16LittleEndian(raw, slot);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(2), templateId);
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6), count);
            return new LocalItemAsset(
                Guid.NewGuid(),
                MakeStackableTemplate(templateId),
                count,
                Location: 0,
                Slot: slot,
                new LocalItemAttributes(QualitySeed: 0, Durability: 0),
                raw.ToImmutableArray(),
                []);
        }

        public RouteContext CreateContext(bool client110Bridge = true)
            => new(
                _session,
                (raw, _) =>
                {
                    Sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = client110Bridge
            };

        public async Task<RouteResult> DispatchAsync(ushort opcode, byte[] body, ushort seq, bool client110Bridge = true)
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode);
            Check.True(_routes.TryGet(key, out var handler), $"Route 1/{opcode} must be registered");
            var packet = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, body);
            return await handler.HandleAsync(packet, CreateContext(client110Bridge), CancellationToken.None);
        }

        public void ClearSent() => Sent.Clear();

        public ValueTask DisposeAsync() => _session.DisposeAsync();
    }

    private sealed class DelegateHandler(Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult>> run) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken cancellationToken)
            => run(packet, context, cancellationToken);
    }

    private sealed record SeedCommand(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : SessionCommand;

    private sealed record SeedOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets];
    }

    private sealed class SyntheticExecutor : ICommandExecutor
    {
        public SessionCommand? LastCommand { get; private set; }
        public bool RejectNextCommerce { get; set; }
        public bool GrantQuestPet { get; init; }
        public ushort? QuestCompletionError { get; set; }
        public bool HiddenQuestRejected { get; set; }

        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken cancellationToken)
        {
            if (command is SeedCommand seed)
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(seed.Account, seed.Assets)));

            LastCommand = command;
            var account = context.Snapshot.Get<LocalAccountSnapshot>()!;
            var assets = context.Snapshot.Get<LocalAssetsSnapshot>()!;
            var character = account.Selected!;

            switch (command)
            {
                case LocalQuestAcceptCommand { OpenHidden: true } rejected when HiddenQuestRejected:
                    return ValueTask.FromResult(new CommandEffect("QuestAccept",
                        new LocalGameplayOutcome(LocalGameplayStatus.Rejected, account, assets, QuestId: rejected.Id, Error: 0)));
                case LocalQuestAcceptCommand accept:
                {
                    var nextQuests = character.Gameplay.Quests with
                    {
                        Active = character.Gameplay.Quests.Active.SetItem(
                            accept.Id, new LocalActiveQuest(SampleHash, [1u], ImmutableHashSet<string>.Empty))
                    };
                    var (nextAcc, nextAssets) = AdvanceCharacter(account, assets,
                        character with { Gameplay = character.Gameplay with { Quests = nextQuests } });
                    return ValueTask.FromResult(new CommandEffect("QuestAccept",
                        new LocalGameplayOutcome(LocalGameplayStatus.Accepted, nextAcc, nextAssets, QuestId: accept.Id, Remaining: 1u, Apply: true)));
                }
                case LocalQuestAbandonCommand abandon:
                {
                    var nextQuests = character.Gameplay.Quests with
                    {
                        Active = character.Gameplay.Quests.Active.Remove(abandon.Id)
                    };
                    var (nextAcc, nextAssets) = AdvanceCharacter(account, assets,
                        character with { Gameplay = character.Gameplay with { Quests = nextQuests } });
                    return ValueTask.FromResult(new CommandEffect("QuestAbandon",
                        new LocalGameplayOutcome(LocalGameplayStatus.Abandoned, nextAcc, nextAssets, QuestId: abandon.Id, Apply: true)));
                }
                case LocalQuestTriggerCommand trigger:
                {
                    var nextQuests = character.Gameplay.Quests with
                    {
                        Active = character.Gameplay.Quests.Active.SetItem(
                            trigger.Id, new LocalActiveQuest(SampleHash, [0u], ImmutableHashSet<string>.Empty, NpcMet: true))
                    };
                    var (nextAcc, nextAssets) = AdvanceCharacter(account, assets,
                        character with { Gameplay = character.Gameplay with { Quests = nextQuests } });
                    return ValueTask.FromResult(new CommandEffect("QuestTrigger",
                        new LocalGameplayOutcome(LocalGameplayStatus.Progressed, nextAcc, nextAssets, QuestId: trigger.Id, Remaining: 0u, Apply: true)));
                }
                case LocalQuestAnswerCommand answer:
                {
                    var nextQuests = character.Gameplay.Quests with
                    {
                        Active = character.Gameplay.Quests.Active.SetItem(
                            answer.Id, new LocalActiveQuest(SampleHash, [0u], ImmutableHashSet<string>.Empty, Answer: answer.Answer))
                    };
                    var (nextAcc, nextAssets) = AdvanceCharacter(account, assets,
                        character with { Gameplay = character.Gameplay with { Quests = nextQuests } });
                    return ValueTask.FromResult(new CommandEffect("QuestAnswer",
                        new LocalGameplayOutcome(LocalGameplayStatus.Progressed, nextAcc, nextAssets, QuestId: answer.Id, Remaining: 0u, Apply: true)
                        {
                            QuestReply = LocalQuestReply.AckOnly
                        }));
                }
                case LocalQuestCompleteCommand complete:
                {
                    if (QuestCompletionError is { } error)
                        return ValueTask.FromResult(new CommandEffect("QuestComplete",
                            new LocalGameplayOutcome(LocalGameplayStatus.Rejected, account, assets, QuestId: complete.Id, Error: error)));
                    var nextQuests = character.Gameplay.Quests with
                    {
                        Active = character.Gameplay.Quests.Active.Remove(complete.Id),
                        Cleared = character.Gameplay.Quests.Cleared.SetItem(complete.Id, 1)
                    };
                    var nextProg = character.Gameplay.Progression with
                    {
                        Experience = character.Gameplay.Progression.Experience + 500UL,
                        Sp = (ushort)(character.Gameplay.Progression.Sp + 20)
                    };
                    var profile = character.Gameplay with { Progression = nextProg, Quests = nextQuests };
                    var receipts = assets.Receipts;
                    if (GrantQuestPet)
                    {
                        var template = SpecialAssetsTests.Template(LocalSpecialItemKind.Pet, id: 63493);
                        var reward = LocalGiftSpecialRewards.Pet(template, DateTimeOffset.UnixEpoch, "Quest pet");
                        profile = LocalSpecialAssetsRules.PlanGrant(profile, [reward])
                            .MaterializeSpecialAssets(Guid.NewGuid, () => 51);
                        string key = $"quest:{complete.Id}";
                        receipts = receipts.Add(key, new(key, "{}", "{}", assets.Revision + 1)
                        {
                            SpecialGrants = profile.SpecialAssets.Items
                        });
                    }
                    var rewardItem = Harness.MakeStackable(slot: 65, templateId: 2600009u, count: 1u);
                    var (nextAcc, nextAssets) = AdvanceCharacter(account, assets with
                    {
                        Gold = assets.Gold + 250,
                        Items = assets.Items.Add(rewardItem),
                        Receipts = receipts
                    }, character with
                    {
                        Level = (byte)(character.Level + 1),
                        Gameplay = profile
                    });
                    return ValueTask.FromResult(new CommandEffect("QuestComplete",
                        new LocalGameplayOutcome(LocalGameplayStatus.Completed, nextAcc, nextAssets,
                            QuestId: complete.Id, ExperienceAward: 500u, Apply: true)));
                }
                case LocalNpcBuyCommand buy:
                {
                    if (RejectNextCommerce)
                    {
                        RejectNextCommerce = false;
                        return ValueTask.FromResult(new CommandEffect("NpcBuy",
                            new LocalCommerceOutcome(LocalCommerceStatus.Rejected, account, assets, Error: 4, Reason: "Synthetic reject")));
                    }
                    var granted = Harness.MakeStackable(slot: 65, templateId: buy.Template, count: buy.Count);
                    var (nextAcc, nextAssets) = AdvanceCharacter(account, assets with
                    {
                        Gold = assets.Gold - 100L * buy.Count,
                        Items = assets.Items.Add(granted)
                    }, character);
                    var grantRow = new LocalAssetGrantResult(granted.InstanceId, granted.Template.TemplateId, 0, granted.Slot, buy.Count);
                    return ValueTask.FromResult(new CommandEffect("NpcBuy",
                        new LocalCommerceOutcome(LocalCommerceStatus.Bought, nextAcc, nextAssets, Grants: [grantRow], Apply: true)));
                }
                case LocalSellCommand sale:
                {
                    var updatedItems = assets.Items.ToList();
                    long credit = 0;
                    foreach (var line in sale.Rows)
                    {
                        int idx = updatedItems.FindIndex(r => r.Location == line.List && r.Slot == line.Slot);
                        var source = updatedItems[idx];
                        credit += 200L * line.Count;
                        if (source.Count <= line.Count)
                            updatedItems.RemoveAt(idx);
                        else
                            updatedItems[idx] = source with { Count = source.Count - line.Count };
                    }
                    var (nextAcc, nextAssets) = AdvanceCharacter(account, assets with
                    {
                        Gold = assets.Gold + credit,
                        Items = updatedItems.ToImmutableArray()
                    }, character);
                    return ValueTask.FromResult(new CommandEffect("NpcSell",
                        new LocalCommerceOutcome(LocalCommerceStatus.Sold, nextAcc, nextAssets, Apply: true)));
                }
                case LocalExperienceBookCommand book:
                {
                    var updatedItems = assets.Items.ToList();
                    int idx = updatedItems.FindIndex(r => r.Location == 0 && r.Slot == book.Slot);
                    var source = updatedItems[idx];
                    if (source.Count <= 1)
                        updatedItems.RemoveAt(idx);
                    else
                        updatedItems[idx] = source with { Count = source.Count - 1 };

                    bool mastery = source.Template.TemplateId == 10327268u;
                    uint award = mastery ? 50_000_000u : 100u;
                    var nextProg = character.Gameplay.Progression with
                    {
                        Experience = character.Gameplay.Progression.Experience + award,
                        Sp = mastery ? character.Gameplay.Progression.Sp : (ushort)(character.Gameplay.Progression.Sp + 10)
                    };
                    var (nextAcc, nextAssets) = AdvanceCharacter(account, assets with
                    {
                        Items = updatedItems.ToImmutableArray()
                    }, character with
                    {
                        Level = mastery ? character.Level : (byte)(character.Level + 1),
                        Gameplay = character.Gameplay with { Progression = nextProg }
                    });
                    var replay = new LocalExperienceItemReplay(
                        "town",
                        new LocalExperienceItemCommand(book.Sequence, book.Slot, 0, 0, source.Template.TemplateId) { NativeBook = true },
                        nextAssets.Revision,
                        nextAssets.AccountRevision);
                    return ValueTask.FromResult(new CommandEffect("ExperienceBook",
                        new LocalExperienceItemOutcome(LocalExperienceItemStatus.Used, nextAcc, nextAssets,
                            Apply: true, Replay: replay, ExperienceAward: award, MasteryAward: mastery)));
                }
                case LocalCashPackageOpenCommand box:
                {
                    var updatedItems = assets.Items.RemoveAll(r => r.Location == 0 && r.Slot == box.Slot);
                    var rewardItem = Harness.MakeStackable(slot: 75, templateId: 2600001u, count: 10u);
                    updatedItems = updatedItems.Add(rewardItem);
                    var (nextAcc, nextAssets) = AdvanceCharacter(account, assets with
                    {
                        Gold = assets.Gold + 2500,
                        Items = updatedItems
                    }, character);
                    var grantRow = new LocalAssetGrantResult(rewardItem.InstanceId, rewardItem.Template.TemplateId, 0, rewardItem.Slot, 10u);
                    var rewards = ImmutableArray.Create(
                        new LocalGiftBoxReward(2600001u, 10u, rewardItem.Template) { AttachType = 2 },
                        new LocalGiftBoxReward(0u, 1u, null) { Wallet = new LocalWalletChange(Gold: 2500) });
                    return ValueTask.FromResult(new CommandEffect("BoxOpen",
                        new LocalCommerceOutcome(LocalCommerceStatus.PackageOpened, nextAcc, nextAssets, Grants: [grantRow], Apply: true)
                        {
                            OpenedBoxTemplate = 1000500u,
                            GiftRewards = rewards,
                            GiftRewardAttachTypes = ImmutableDictionary<uint, byte>.Empty.Add(2600001u, 2)
                        }));
                }
                case LocalLevelTicketCommand ticket:
                {
                    var updatedItems = assets.Items.RemoveAll(r => r.Location == ticket.List && r.Slot == ticket.Slot);
                    var nextProg = character.Gameplay.Progression with
                    {
                        Experience = character.Gameplay.Progression.Experience + 12345UL,
                        Sp = (ushort)(character.Gameplay.Progression.Sp + 25),
                        Tp = (ushort)(character.Gameplay.Progression.Tp + 2)
                    };
                    var (nextAcc, nextAssets) = AdvanceCharacter(account, assets with { Items = updatedItems }, character with
                    {
                        Level = (byte)(character.Level + 1),
                        Gameplay = character.Gameplay with { Progression = nextProg }
                    });
                    var replay = new LocalLevelTicketReplay("town", ticket, nextAssets.Revision, nextAssets.AccountRevision);
                    return ValueTask.FromResult(new CommandEffect("LevelTicket",
                        new LocalLevelTicketOutcome(LocalExperienceItemStatus.Used, nextAcc, nextAssets,
                            Replay: replay, Experience: 12345u, Sp: 25, Tp: 2)));
                }
                case LocalClassChangeCommand change:
                {
                    var nextProg = character.Gameplay.Progression with { GrowType = change.Grow };
                    var (nextAcc, nextAssets) = AdvanceCharacter(account, assets,
                        character with { Gameplay = character.Gameplay with { Progression = nextProg } });
                    return ValueTask.FromResult(new CommandEffect("ClassChange",
                        new LocalGameplayOutcome(LocalGameplayStatus.ClassChanged, nextAcc, nextAssets, Apply: true)));
                }
                case LocalClassTicketCommand scroll:
                {
                    var updatedItems = assets.Items.ToList();
                    int idx = updatedItems.FindIndex(r => r.Location == 0 && r.Slot == scroll.Slot);
                    if (idx >= 0)
                    {
                        var src = updatedItems[idx];
                        if (src.Count <= 1) updatedItems.RemoveAt(idx);
                        else updatedItems[idx] = src with { Count = src.Count - 1 };
                    }
                    var nextProg = character.Gameplay.Progression with { GrowType = scroll.Grow };
                    var (nextAcc, nextAssets) = AdvanceCharacter(account, assets with { Items = updatedItems.ToImmutableArray() },
                        character with { Gameplay = character.Gameplay with { Progression = nextProg } });
                    return ValueTask.FromResult(new CommandEffect("ClassTicket",
                        new LocalGameplayOutcome(LocalGameplayStatus.ClassChanged, nextAcc, nextAssets, Apply: true)));
                }
                case LocalClassReplacementCommand replace:
                {
                    var nextProg = character.Gameplay.Progression with { GrowType = replace.Grow };
                    var nextProfile = character.Gameplay with
                    {
                        Progression = nextProg,
                        ClassReplacementCount = (byte)(character.Gameplay.ClassReplacementCount + 1)
                    };
                    var (nextAcc, nextAssets) = AdvanceCharacter(account, assets,
                        character with { Gameplay = nextProfile });
                    return ValueTask.FromResult(new CommandEffect("ClassReplace",
                        new LocalGameplayOutcome(LocalGameplayStatus.ClassChanged, nextAcc, nextAssets, Apply: true)));
                }
                default:
                    throw new InvalidOperationException("Unexpected command in M3 synthetic executor: " + command.GetType().Name);
            }
        }

        private static (LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) AdvanceCharacter(
            LocalAccountSnapshot account,
            LocalAssetsSnapshot assets,
            LocalCharacter updated)
        {
            long nextRev = updated.Revision + 1;
            var committedChar = updated with { Revision = nextRev };
            var nextAccount = account with
            {
                Characters = [committedChar],
                Selected = committedChar
            };
            var nextAssets = assets with { Revision = nextRev };
            return (nextAccount, nextAssets);
        }
    }
}

using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

public static partial class Client110HostM4Tests
{
    private const uint DungeonId = 3;
    private const uint HighLevelDungeonId = 99;
    private const int GateId = 2;

    private static readonly string ResourceHash = new('A', 64);

    private static readonly LocalItemTemplate WeaponTemplate =
        new(120, LocalItemKind.Weapon, 9, 64, 12, 1, 45, 1, ushort.MaxValue, ResourceHash);

    private static readonly LocalItemTemplate MaterialTemplate =
        new(121, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, ResourceHash);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN town bag delta preserves expiry, deletes old slots and keeps entry recovery full", TownBagDeltaPreservesExpiryAndEntryFull);
        yield return ("110CN town bag delta replaces same-template instances and fences stale baselines", TownBagDeltaReplacesInstancesAndFencesBaselines);
        yield return ("110CN M4 Host C15 selector emits 1B ACK15, 11B N36, N5 and 44B N27, rejects invalid target with 3B ACK15, and cancels via C132+C35",
            SelectorOpenRejectAndCancel);
        yield return ("110CN M4 Host C16 entry emits 1B ACK16, 41B N28 and 41+22*n N29, C37 loads room, and fatigue/level rejections emit 4B ACK16",
            EntryLoadedAndRejections);
        yield return ("110CN M4 Host C45 strict 118B room move emits ACK45 and 110CN N29 (create & 34B cached), rejecting 100B legacy body and blocked room",
            MoveRoom118CreateAndCached);
        yield return ("110CN M4 Host C39 70+14*n monster kill emits 9+200*n N38, 110CN N561 quest progress, 0B N31 on boss clear, and 5B ACK39 on reject",
            MonsterDeathDropsQuestAndBossClear);
        yield return ("110CN M4 Host C43 20B ground pickup emits ACK43, N39 and 188B N14 bag updates for item and gold drops",
            GroundPickupItemAndGold188BagSync);
        yield return ("110CN M4 Host C43 gold carry-limit rejection acknowledges every pickup but shows one modal warning per full wallet",
            GroundPickupGoldCarryLimitEmitsSilentError21AndN488Notice);
        yield return ("110CN M4 Host C40 4B/6B player death, C41 coin revival (3B ACK41 + 191B N14) and C42 town return (16B N23 + 19B N24 + 1B N42, unchanged bag)",
            PlayerDeathRevivalAndTownReturn);
        yield return ("110CN M4 Host full settlement C117(39B) -> C46(N35 277+29*own) -> C69/C70/C71(188B N14) -> C72(3B) retry and town exit",
            FullSettlementCardsRetryAndTownExit);
        yield return ("110CN M4 Host death countdown expiry pushes 110CN N23/N24 without a bag reset, and unsettled/late C72 [1,2,0] retreats safely without disconnect",
            DeathCountdownExpiryAndUnsettledC72Retreat);
        yield return ("110CN M4 Host adjacent odd/even monster drops emit collision-free low-16-bit wire ObjectKeys preventing N39->C217 lockup",
            AdjacentOddEvenMonsterDropsEmitCollisionFree16BitObjectKeys);
        yield return ("110CN M4 Host 110 normal dungeon difficulty progression unlocks 0..4 step-by-step and unlocks heroic pair (-3) after normal slayer clear",
            Client110NormalDungeonDifficultyProgressionAndHeroicUnlock);
    }

    // -------------------------------------------------------------------------
    // Case 1: C15 Selector Open, Rejection, C132 Cancel & C35 Town Recovery
    // -------------------------------------------------------------------------

    private static async Task SelectorOpenRejectAndCancel()
    {
        await using var host = await HostHarness.CreateAsync();

        // Invalid dungeon target -> 3B ACK15 [0, 4, 0]
        var (badResult, badSent) = await host.SendAsync(15, BuildSelectorBody(9999), seq: 1);
        Check.Equal("LocalDungeonRejected", badResult.Outcome);
        Check.Equal(1, badSent.Count);
        Check.Equal((byte)1, badSent[0].Class);
        Check.Equal((ushort)15, badSent[0].Opcode);
        Check.Bytes([0, 4, 0], badSent[0].Body);

        // Valid C15 selector -> ACK15 [1] + N36 (11B) + N5 (permission for DungeonId) + N27 (44B all-zero)
        var (okResult, okSent) = await host.SendAsync(15, BuildSelectorBody(0), seq: 2);
        Check.Equal("LocalDungeonSelectorOpened", okResult.Outcome);
        Check.True(okSent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[]
        {
            (1, 15), (0, 36), (0, 5), (0, 27)
        }), "C15 SelectorOpened must emit ACK15, N36, N5, N27");

        Check.Bytes([1], okSent[0].Body);
        Check.Equal(11, okSent[1].Body.Length);
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(okSent[1].Body.AsSpan(0, 2)));
        Check.Equal((ushort)156, BinaryPrimitives.ReadUInt16LittleEndian(okSent[1].Body.AsSpan(2, 2)));
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(okSent[2].Body.AsSpan(0, 2)));
        Check.Equal(DungeonId, BinaryPrimitives.ReadUInt32LittleEndian(okSent[2].Body.AsSpan(2, 4)));
        Check.Equal((byte)1, okSent[2].Body[6]);
        Check.Equal(44, okSent[3].Body.Length);
        Check.True(okSent[3].Body.All(b => b == 0), "110CN N27 must be 44 zero bytes");

        // C132 selector cancel -> 16B N23 + 19B N24, unchanged bag
        var (cancelResult, cancelSent) = await host.SendAsync(132, [], seq: 3);
        Check.Equal("LocalRevivalReturned", cancelResult.Outcome);
        Check.True(cancelSent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[]
        {
            (0, 23), (0, 24)
        }), "C132 must keep the existing bag and emit only 110CN N23/N24");
        Check.Equal(16, cancelSent[0].Body.Length);
        Check.Equal(19, cancelSent[1].Body.Length);
        Check.True(!cancelSent.Any(p => p.Class == 0 && p.Opcode == 13), "Selector cancel must not rebuild the bag");

        // C35 town position clears LocalTownRecovery barrier and emits N120
        var (_, c35Sent) = await host.SendAsync(35, BuildPositionBody(84, 249, 5), seq: 4);
        Check.True(c35Sent.Any(p => p.Class == 0 && p.Opcode == 120), "C35 after C132 must emit N120");
        Check.True(host.Session.Snapshot.Get<LocalTownRecovery>()?.Current(host.Account) != true,
            "C35 must clear LocalTownRecovery");

        // Can reopen C15 cleanly after recovery confirmation
        var (reopenResult, reopenSent) = await host.SendAsync(15, BuildSelectorBody(0), seq: 5);
        Check.Equal("LocalDungeonSelectorOpened", reopenResult.Outcome);
        Check.Equal(44, reopenSent.Single(p => p.Class == 0 && p.Opcode == 27).Body.Length);
    }

    // -------------------------------------------------------------------------
    // Case 2: C16 Entry (1B ACK16, 41B N28, 41+22*n N29), C37 Loaded & Rejections
    // -------------------------------------------------------------------------

    private static async Task EntryLoadedAndRejections()
    {
        // Happy path: C15 -> C16 -> C37
        await using (var host = await HostHarness.CreateAsync())
        {
            var (selResult, _) = await host.SendAsync(15, BuildSelectorBody(0), seq: 1);
            Check.Equal("LocalDungeonSelectorOpened", selResult.Outcome);

            // Level-too-low rejection on HighLevelDungeonId (min level 50 vs char level 1) -> 4B ACK16 [0, 14, 0, 0]
            var (lvlResult, lvlSent) = await host.SendAsync(16, BuildEnterBody(HighLevelDungeonId), seq: 2);
            Check.Equal("LocalDungeonRejected", lvlResult.Outcome);
            Check.Equal(1, lvlSent.Count);
            Check.Bytes([0, 14, 0, 0], lvlSent[0].Body);

            // Generic rejection on unknown dungeon -> 4B ACK16 [0, 4, 0, 0]
            var (unkResult, unkSent) = await host.SendAsync(16, BuildEnterBody(777), seq: 3);
            Check.Equal("LocalDungeonRejected", unkResult.Outcome);
            Check.Bytes([0, 4, 0, 0], unkSent[0].Body);

            // Valid C16 enter -> 1B ACK16 + N5 + N2(Mode0) + N2(Mode1) + 41B N28 + (41+22*1)B N29 + 11B N36 + 2B N120
            var (enterResult, enterSent) = await host.SendAsync(16, BuildEnterBody(DungeonId), seq: 4);
            Check.Equal("LocalDungeonEntryStarted", enterResult.Outcome);

            var ack16 = enterSent.Single(p => p.Class == 1 && p.Opcode == 16);
            Check.Bytes([1], ack16.Body);

            var n28 = enterSent.Single(p => p.Class == 0 && p.Opcode == 28).Body;
            Check.Equal(41, n28.Length);
            Check.Equal(DungeonId, BinaryPrimitives.ReadUInt32LittleEndian(n28.AsSpan(0, 4)));
            Check.Equal((byte)1, n28[8]); // BossX = 1
            Check.Equal((byte)0, n28[9]); // BossY = 0
            Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(n28.AsSpan(16, 2)));
            Check.Equal((byte)0, n28[18]);
            Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(n28.AsSpan(19, 4)));
            Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(n28.AsSpan(31, 2))); // +0x808 110CN 规则 0x0D 药品次数
            Check.True(n28.AsSpan(33, 8).IndexOfAnyExcept((byte)0) < 0, "110CN N28 trailing 2xU16+U32 after +31..+32 must be zero");

            var n1584 = enterSent.Single(p => p.Class == 0 && p.Opcode == Client110DungeonPackets.ConsumableUseLimitNoticeOpcode).Body;
            Check.Equal(4, n1584.Length);
            Check.Equal((uint)Client110DungeonPackets.DefaultConsumableUseLimit, BinaryPrimitives.ReadUInt32LittleEndian(n1584));
            int idxN28 = enterSent.FindIndex(p => p.Class == 0 && p.Opcode == 28);
            int idxN1584 = enterSent.FindIndex(p => p.Class == 0 && p.Opcode == Client110DungeonPackets.ConsumableUseLimitNoticeOpcode);
            int idxN29 = enterSent.FindIndex(p => p.Class == 0 && p.Opcode == 29);
            Check.True(idxN28 >= 0 && idxN1584 == idxN28 + 1 && idxN29 > idxN1584, "110CN N1584 must be emitted immediately after N28 and before N29");

            var n29 = enterSent.Single(p => p.Class == 0 && p.Opcode == 29).Body;
            Check.Equal(41 + 22, n29.Length);
            Check.Equal((byte)0, n29[0]); // Start X
            Check.Equal((byte)0, n29[1]); // Start Y
            Check.Bytes(Client110DungeonPackets.DefaultRoomExtension.ToArray(), n29.AsSpan(13, 18).ToArray());
            Check.Equal((byte)1, n29[31]); // CreateRoom == 1
            Check.Equal(100u, BinaryPrimitives.ReadUInt32LittleEndian(n29.AsSpan(32, 4))); // Start MapId = 100
            Check.Equal((byte)1, n29[36]); // 1 monster
            Check.Equal((ushort)402, BinaryPrimitives.ReadUInt16LittleEndian(n29.AsSpan(37 + 6, 2)));
            Check.Equal(1001u, BinaryPrimitives.ReadUInt32LittleEndian(n29.AsSpan(37 + 8, 4)));
            Check.Equal((byte)0xFF, n29[37 + 16]); // Explicit 0xFF sentinel in 110CN 22B spawn row
            Check.Equal((byte)0xFF, n29[^1]);      // Solo recipient

            var n36 = enterSent.Single(p => p.Class == 0 && p.Opcode == 36).Body;
            Check.Equal(11, n36.Length);
            Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(n36.AsSpan(0, 2))); // 1 fatigue consumed

            // C37 loaded -> ACK37 [1] + N37 (91B) + N30 (5B) + N120 (2B) + N36 (11B) + N3 (4B)
            var (loadResult, loadSent) = await host.SendAsync(37, new byte[8], seq: 5);
            Check.Equal("LocalDungeonLoaded", loadResult.Outcome);
            Check.Bytes([1], loadSent.Single(p => p.Class == 1 && p.Opcode == 37).Body);
            Check.Equal(91, loadSent.Single(p => p.Class == 0 && p.Opcode == 37).Body.Length);
            Check.Equal(5, loadSent.Single(p => p.Class == 0 && p.Opcode == 30).Body.Length);
            Check.Equal(11, loadSent.Single(p => p.Class == 0 && p.Opcode == 36).Body.Length);
            Check.Equal(4, loadSent.Single(p => p.Class == 0 && p.Opcode == 3).Body.Length);
        }

        // Fatigue exhausted rejection -> 4B ACK16 [0, 22, 0, 0]
        await using (var tiredHost = await HostHarness.CreateAsync(initialFatigue: 0))
        {
            var (selResult, _) = await tiredHost.SendAsync(15, BuildSelectorBody(0), seq: 1);
            Check.Equal("LocalDungeonSelectorOpened", selResult.Outcome);

            var (fatResult, fatSent) = await tiredHost.SendAsync(16, BuildEnterBody(DungeonId), seq: 2);
            Check.Equal("LocalDungeonRejected", fatResult.Outcome);
            Check.Equal(1, fatSent.Count);
            Check.Bytes([0, 22, 0, 0], fatSent[0].Body);
        }
    }

    // -------------------------------------------------------------------------
    // Case 3: C45 Strict 118B Move Room (Create & Cached 34B, Legacy 100B Reject)
    // -------------------------------------------------------------------------

    private static async Task MoveRoom118CreateAndCached()
    {
        // Use a 3-room layout (0,0) -> (1,0) -> (2,0 boss) so backtracking from (1,0) to cached (0,0)
        // runs before DungeonCleared locks room transitions (LocalDungeon.cs:1097).
        await using var host = await HostHarness.CreateAsync(includeMiddleRoom: true);
        await host.EnterAndLoadAsync();

        // Legacy 100-cap 100B move request must be rejected with ProtocolException
        await Check.ThrowsAsync<ProtocolException>(async () =>
            await host.SendAsync(45, new byte[100], seq: 10));

        // Moving to middle room (1, 0) while room (0, 0) still has living blocker -> ACK45 [0, 4, 0]
        var (blockedResult, blockedSent) = await host.SendAsync(45, BuildMoveRoom118(1, 0), seq: 11);
        Check.Equal("LocalDungeonRejected", blockedResult.Outcome);
        Check.Equal(1, blockedSent.Count);
        Check.Bytes([0, 4, 0], blockedSent[0].Body);

        // Kill blocker actor 402 in room (0, 0)
        ushort room0Actor = LocalDungeonNavigation.ActorBase(host.Run);
        var (killResult, _) = await host.SendAsync(39, BuildMonsterDeath110(room0Actor, host.Character.Id), seq: 12);
        Check.Equal("LocalDungeonCombatAccepted", killResult.Outcome);

        // Move to unvisited middle room (1, 0) via 118B C45 -> ACK45 [1] + N29 (41+22*1 = 63B) + N36 (11B)
        var (moveResult, moveSent) = await host.SendAsync(45, BuildMoveRoom118(1, 0), seq: 13);
        Check.Equal("LocalDungeonRoomStarted", moveResult.Outcome);
        Check.Bytes([1], moveSent.Single(p => p.Class == 1 && p.Opcode == 45).Body);
        var n29Create = moveSent.Single(p => p.Class == 0 && p.Opcode == 29).Body;
        Check.Equal(41 + 22, n29Create.Length);
        Check.Equal((byte)1, n29Create[0]); // X = 1
        Check.Equal((byte)0, n29Create[1]); // Y = 0
        Check.Bytes(Client110DungeonPackets.DefaultRoomExtension.ToArray(), n29Create.AsSpan(13, 18).ToArray());
        Check.Equal((byte)1, n29Create[31]); // CreateRoom == 1
        Check.Equal(101u, BinaryPrimitives.ReadUInt32LittleEndian(n29Create.AsSpan(32, 4))); // Middle MapId = 101
        Check.Equal((byte)1, n29Create[36]); // 1 monster
        Check.Equal((ushort)403, BinaryPrimitives.ReadUInt16LittleEndian(n29Create.AsSpan(37 + 6, 2)));
        Check.Equal(1002u, BinaryPrimitives.ReadUInt32LittleEndian(n29Create.AsSpan(37 + 8, 4)));
        Check.Equal((byte)0, n29Create[37 + 13]); // Normal monster type = 0
        Check.Equal((byte)0xFF, n29Create[37 + 16]);
        Check.Equal(11, moveSent.Single(p => p.Class == 0 && p.Opcode == 36).Body.Length);

        // Confirm middle room loaded
        var (loadMiddle, _) = await host.SendAsync(37, new byte[8], seq: 14);
        Check.Equal("LocalDungeonLoaded", loadMiddle.Outcome);

        // Clear middle room (1, 0), then backtrack to cached room (0, 0) -> N29 34B (CreateRoom == 0)
        ushort middleActor = LocalDungeonNavigation.ActorBase(host.Run);
        var (middleKill, _) = await host.SendAsync(39, BuildMonsterDeath110(middleActor, host.Character.Id), seq: 15);
        Check.Equal("LocalDungeonCombatAccepted", middleKill.Outcome);
        Check.True(!host.Run.DungeonCleared, "Middle room clear must not mark DungeonCleared");

        var (backResult, backSent) = await host.SendAsync(45, BuildMoveRoom118(0, 0), seq: 16);
        Check.Equal("LocalDungeonRoomStarted", backResult.Outcome);
        Check.Bytes([1], backSent.Single(p => p.Class == 1 && p.Opcode == 45).Body);
        var n29Cached = backSent.Single(p => p.Class == 0 && p.Opcode == 29).Body;
        Check.Equal(34, n29Cached.Length);
        Check.Equal((byte)0, n29Cached[0]);
        Check.Equal((byte)0, n29Cached[1]);
        Check.Bytes(Client110DungeonPackets.DefaultRoomExtension.ToArray(), n29Cached.AsSpan(13, 18).ToArray());
        Check.Equal((byte)0, n29Cached[31]);    // CreateRoom == 0 (cached)
        Check.Equal((byte)0, n29Cached[32]);    // groupCount == 0
        Check.Equal((byte)0xFF, n29Cached[33]); // solo recipient
    }

    // -------------------------------------------------------------------------
    // Case 4: C39 70+14*n Combat Kill, 9+200*n N38 Drops, 110CN N561, 0B N31, 5B ACK39
    // -------------------------------------------------------------------------

    private static async Task MonsterDeathDropsQuestAndBossClear()
    {
        var clearRoomQuest = LocalQuestCatalog.Parse(
            3145,
            LocalGameplayRulesTests.MeetNpc
                .Replace("meet npc", "clear map", StringComparison.Ordinal)
                + "[dungeon info]\n3 -1\n[/dungeon info]\n");
        var quests = new LocalGameplayRulesTests.QuestCatalog(clearRoomQuest);
        var drops = new FixedDropCatalog(
            new LocalDungeonDropReward(1500),
            new LocalDungeonDropReward(0, MaterialTemplate) { StackCount = 3 },
            new LocalDungeonDropReward(0, WeaponTemplate, QualitySeed: 345678901, Durability: 45));

        await using var host = await HostHarness.CreateAsync(quests: quests, activeQuest: clearRoomQuest, drops: drops);
        await host.EnterAndLoadAsync();

        // Invalid C39 length (75B) must fail strict 110CN reader (70|74 + 14*n)
        await Check.ThrowsAsync<ProtocolException>(async () =>
            await host.SendAsync(39, new byte[75], seq: 10));

        // Live 110CN C39 with automatic 4B pre-send trailer (74 + 14*1 = 88B) killing unknown actor 998
        byte[] trailerKill998 = [.. BuildMonsterDeath110(998, host.Character.Id, entryCount: 1), 0xB7, 0xAD, 0xF4, 0x80];
        Check.Equal(88, trailerKill998.Length);
        var (rejTrailerResult, rejTrailerSent) = await host.SendAsync(39, trailerKill998, seq: 10);
        Check.Equal("LocalDungeonCombatRejected", rejTrailerResult.Outcome);
        Check.Bytes(Client110DungeonPackets.MonsterDeathRejected(4, 998), rejTrailerSent.Single().Body);

        // Unknown actor 999 -> 5B ACK39 [0, 4, 0, actorLo, actorHi]
        var (rejResult, rejSent) = await host.SendAsync(39, BuildMonsterDeath110(999, host.Character.Id), seq: 11);
        Check.Equal("LocalDungeonCombatRejected", rejResult.Outcome);
        Check.Equal(1, rejSent.Count);
        Check.Equal((byte)1, rejSent[0].Class);
        Check.Equal((ushort)39, rejSent[0].Opcode);
        Check.Bytes(Client110DungeonPackets.MonsterDeathRejected(4, 999), rejSent[0].Body);
        Check.Equal(5, rejSent[0].Body.Length);

        // Valid 110CN C39 (70 + 14*1 = 84B) killing normal mob in room (0, 0)
        ushort mobActor = LocalDungeonNavigation.ActorBase(host.Run);
        byte[] killMobBody = BuildMonsterDeath110(mobActor, host.Character.Id, entryCount: 1);
        Check.Equal(84, killMobBody.Length);
        var (mobResult, mobSent) = await host.SendAsync(39, killMobBody, seq: 12);
        Check.Equal("LocalDungeonCombatAccepted", mobResult.Outcome);

        // N38: 9 + 200*3 = 609B with 188B item cores + U32(0) + 0xFFFF + owner + 5B tail
        var n38Mob = mobSent.Single(p => p.Class == 0 && p.Opcode == 38).Body;
        Check.Equal(9 + 200 * 3, n38Mob.Length);
        Check.Equal(mobActor, BinaryPrimitives.ReadUInt16LittleEndian(n38Mob.AsSpan(0, 2)));
        Check.Equal((ushort)3, BinaryPrimitives.ReadUInt16LittleEndian(n38Mob.AsSpan(2, 2)));
        for (int i = 0; i < 3; i++)
        {
            int off = 4 + i * 200;
            Check.True(BinaryPrimitives.ReadUInt32LittleEndian(n38Mob.AsSpan(off, 4)) != 0, "Drop ObjectKey nonzero");
            Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n38Mob.AsSpan(off + 192, 4)));
            Check.Equal(ushort.MaxValue, BinaryPrimitives.ReadUInt16LittleEndian(n38Mob.AsSpan(off + 196, 2)));
            Check.Equal(host.Character.Id, BinaryPrimitives.ReadUInt16LittleEndian(n38Mob.AsSpan(off + 198, 2)));
        }
        Check.Bytes([0, 0, 255, 0, 0], n38Mob.AsSpan(4 + 600, 5).ToArray());

        // N37 experience update (91B)
        Check.Equal(91, mobSent.Single(p => p.Class == 0 && p.Opcode == 37).Body.Length);

        // N561 110CN active quests (3 groups: group1 has quest 3145 with remaining 0, group2=0, group3=0)
        var n561 = mobSent.Single(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode).Body;
        Check.Equal(12 + 6, n561.Length);
        var qr = new PacketReader(n561);
        Check.Equal(1u, qr.U32());
        Check.Equal((ushort)3145, qr.U16());
        Check.Equal(0u, qr.U32());
        Check.Equal(0u, qr.U32());
        Check.Equal(0u, qr.U32());
        qr.End();

        // Normal mob kill must NOT emit N31
        Check.True(mobSent.All(p => !(p.Class == 0 && p.Opcode == 31)), "Non-boss kill must not emit N31");

        // Move to boss room (1, 0), load, and kill boss -> N38 + 0B N31!
        var (moveRes, _) = await host.SendAsync(45, BuildMoveRoom118(1, 0), seq: 13);
        Check.Equal("LocalDungeonRoomStarted", moveRes.Outcome);
        var (loadRes, _) = await host.SendAsync(37, new byte[8], seq: 14);
        Check.Equal("LocalDungeonLoaded", loadRes.Outcome);

        ushort bossActor = LocalDungeonNavigation.ActorBase(host.Run);
        var (early, earlySent) = await host.SendAsync(117, BuildBossConfirm39(host.Character.Id, bossActor), seq: 15);
        Check.Equal("LocalDungeonSettlementPendingConfirmation", early.Outcome);
        Check.True(earlySent.All(p => p.Opcode != 31));
        var (bossResult, bossSent) = await host.SendAsync(39, BuildMonsterDeath110(bossActor, host.Character.Id, entryCount: 1), seq: 16);
        Check.Equal("LocalDungeonCombatAccepted", bossResult.Outcome);
        Check.True(host.Run.DungeonCleared, "Boss kill must mark DungeonCleared");

        var n31 = bossSent.Single(p => p.Class == 0 && p.Opcode == 31).Body;
        Check.Equal(0, n31.Length);
    }

    // -------------------------------------------------------------------------
    // Case 5: C43 20B Ground Pickup -> ACK43 + N39 + 188B N14 Bag Updates
    // -------------------------------------------------------------------------

    private static async Task GroundPickupItemAndGold188BagSync()
    {
        var drops = new FixedDropCatalog(
            new LocalDungeonDropReward(2500),
            new LocalDungeonDropReward(0, MaterialTemplate) { StackCount = 4 });

        await using var host = await HostHarness.CreateAsync(drops: drops);
        await host.EnterAndLoadAsync();

        ushort mobActor = LocalDungeonNavigation.ActorBase(host.Run);
        var (killRes, _) = await host.SendAsync(39, BuildMonsterDeath110(mobActor, host.Character.Id), seq: 10);
        Check.Equal("LocalDungeonCombatAccepted", killRes.Outcome);

        var goldDrop = host.Run.GroundDrops.Values.Single(d => d.Reward.IsGold);
        var itemDrop = host.Run.GroundDrops.Values.Single(d => !d.Reward.IsGold);

        // 1) Pick up stackable item (20B C43 using 110CN low-16-bit wire ObjectKey = SceneSlot) -> ACK43 [1] + N39 (19B) + N14 (3 + 188 = 191B)
        var (itemRes, itemSent) = await host.SendAsync(43, BuildPickup20(itemDrop.SceneSlot), seq: 11);
        Check.Equal("LocalDungeonPickupAccepted", itemRes.Outcome);
        Check.True(itemSent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[]
        {
            (1, 43), (0, 39), (0, 14)
        }), "Item pickup must emit ACK43, N39 and 188B N14 delta");
        Check.Bytes([1], itemSent[0].Body);
        Check.Equal(19, itemSent[1].Body.Length);
        Check.Equal((uint)itemDrop.SceneSlot, BinaryPrimitives.ReadUInt32LittleEndian(itemSent[1].Body.AsSpan(0, 4)));

        var itemN14 = itemSent[2].Body;
        Check.Equal(3 + 188, itemN14.Length);
        Check.Equal((byte)0, itemN14[0]);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(itemN14.AsSpan(1, 2)));
        Check.Equal((ushort)121, BinaryPrimitives.ReadUInt16LittleEndian(itemN14.AsSpan(3, 2)));    // Slot 121
        Check.Equal(121u, BinaryPrimitives.ReadUInt32LittleEndian(itemN14.AsSpan(5, 4)));           // TemplateId 121
        Check.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(itemN14.AsSpan(9, 4)));             // Stack count 4
        Check.True(itemN14.AsSpan(3 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "188B item tail 35B must be zero");

        // 2) Pick up gold (20B C43) -> ACK43 [1] + N39 (55B) + N14 (3 + 188 = 191B wallet row)
        var (goldRes, goldSent) = await host.SendAsync(43, BuildPickup20(goldDrop.ObjectKey), seq: 12);
        Check.Equal("LocalDungeonPickupAccepted", goldRes.Outcome);
        Check.True(goldSent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[]
        {
            (1, 43), (0, 39), (0, 14)
        }), "Gold pickup must emit ACK43, 55B N39 and 191B N14");
        Check.Bytes([1], goldSent[0].Body);
        Check.Equal(55, goldSent[1].Body.Length);

        var goldN14 = goldSent[2].Body;
        Check.Equal(3 + 188, goldN14.Length);
        Check.Equal((byte)0, goldN14[0]);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(goldN14.AsSpan(1, 2)));
        Check.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(goldN14.AsSpan(3, 2))); // Gold slot 0
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(goldN14.AsSpan(5, 4)));        // Gold template 0
        Check.Equal(2500u, BinaryPrimitives.ReadUInt32LittleEndian(goldN14.AsSpan(9, 4)));     // Gold balance 2500

        // 3) Pick up unknown objectKey -> ACK43 3B [0, 21, 0] (silent pending cleanup without false 9999999 prompt)
        var (badRes, badSent) = await host.SendAsync(43, BuildPickup20(0x0192000F), seq: 13);
        Check.Equal("LocalDungeonPickupRejected", badRes.Outcome);
        Check.Equal(1, badSent.Count);
        Check.Bytes([0, 21, 0], badSent[0].Body);
    }

    private sealed class FixedGoldCarryPolicy(long goldLimit) : ILocalAssetCarryPolicy
    {
        public long GoldCarryLimit(byte level) => goldLimit;
        public long ItemWeight(uint templateId) => 0;
    }

    private static async Task GroundPickupGoldCarryLimitEmitsSilentError21AndN488Notice()
    {
        var drops = new FixedDropCatalog(
            new LocalDungeonDropReward(400_000_000),
            new LocalDungeonDropReward(5_000),
            new LocalDungeonDropReward(4_000));

        await using var host = await HostHarness.CreateAsync(drops: drops, carryPolicy: new FixedGoldCarryPolicy(400_000_000L));
        await host.EnterAndLoadAsync();

        ushort mobActor = LocalDungeonNavigation.ActorBase(host.Run);
        var (killRes, _) = await host.SendAsync(39, BuildMonsterDeath110(mobActor, host.Character.Id), seq: 10);
        Check.Equal("LocalDungeonCombatAccepted", killRes.Outcome);

        var goldDrops = host.Run.GroundDrops.Values.Where(d => d.Reward.IsGold).OrderByDescending(d => d.Reward.Gold).ToArray();
        Check.Equal(3, goldDrops.Length);

        // 1) 首次拾取 4 亿金币刚好达到 110 原版默认上限 -> 成功
        var (firstRes, firstSent) = await host.SendAsync(43, BuildPickup20(goldDrops[0].ObjectKey), seq: 11);
        Check.Equal("LocalDungeonPickupAccepted", firstRes.Outcome);
        Check.Bytes([1], firstSent[0].Body);

        // 2) 再次拾取 5000 金币超携带上限 -> 静默 ACK43 [0, 21, 0] + N488 系统公告提示真实上限（4亿），不发 error=4 避免误报 9999999
        var (capRes, capSent) = await host.SendAsync(43, BuildPickup20(goldDrops[1].ObjectKey), seq: 12);
        Check.Equal("LocalDungeonPickupRejected", capRes.Outcome);
        Check.True(capSent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[]
        {
            (1, 43), (0, 488)
        }), "Gold carry-limit rejection must emit ACK43(21) and N488 system notice");
        Check.Bytes([0, 21, 0], capSent[0].Body);
        Check.Bytes(
            LocalServerNoticePackets.Announcement("持有金币已达当前携带上限（4亿），无法拾取更多金币。"),
            capSent[1].Body);

        var full=host.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        // Holding pickup across different gold objects must not queue modal
        // dialogs. Each request still releases the client's pending pickup.
        for(ushort seq=13;seq<45;seq++)
        {
            var (again,sent)=await host.SendAsync(43,BuildPickup20(goldDrops[1+seq%2].ObjectKey),seq);
            Check.Equal("LocalDungeonPickupRejected",again.Outcome);
            Check.Equal(1,sent.Count);Check.Equal((byte)1,sent[0].Class);Check.Equal((ushort)43,sent[0].Opcode);
            Check.Equal(seq,sent[0].Sequence);Check.Bytes([0,21,0],sent[0].Body);
        }
        var stillFull=host.Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(full.Gold,stillFull.Gold);Check.Equal(full.Revision,stillFull.Revision);
        Check.Equal(400_000_000L,stillFull.Gold);
        Check.True(goldDrops.Skip(1).All(d=>host.Run.GroundDrops.ContainsKey(d.ObjectKey)),"Rejected gold must remain available, without fake pickup notices or asset loss");
    }

    // -------------------------------------------------------------------------
    // Case 6: C40 (4B & 6B) Player Death, C41 Coin Revival (3B ACK41 + 191B N14) & C42 Return
    // -------------------------------------------------------------------------

    private static async Task PlayerDeathRevivalAndTownReturn()
    {
        await using var host = await HostHarness.CreateAsync();
        await host.EnterAndLoadAsync();

        // 1) Rare 4B C40 player death -> N32 (4B, alive=0)
        byte[] c40Four = new PacketWriter(4).U16(300).U16(200).Bytes();
        var (deadRes1, deadSent1) = await host.SendAsync(40, c40Four, seq: 10);
        Check.Equal("LocalRevivalDead", deadRes1.Outcome);
        Check.Equal(1, deadSent1.Count);
        Check.Equal((byte)0, deadSent1[0].Class);
        Check.Equal((ushort)32, deadSent1[0].Opcode);
        Check.Bytes(LocalRevivalPackets.State(host.Character.Id, alive: false), deadSent1[0].Body);

        // 2) C41 coin revival (2B) -> 3B ACK41 [1, charLo, charHi] + 4B N32 (alive=1) + 191B N14 coin update
        byte[] c41 = new PacketWriter(2).U16(host.Character.Id).Bytes();
        var (reviveRes, reviveSent) = await host.SendAsync(41, c41, seq: 11);
        Check.Equal("LocalRevivalRevived", reviveRes.Outcome);
        Check.True(reviveSent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[]
        {
            (1, 41), (0, 32), (0, 14)
        }), "C41 revival must emit 3B ACK41, 4B N32 and 191B N14");

        Check.Equal(3, reviveSent[0].Body.Length);
        Check.Bytes(Client110DungeonPackets.ReviveAccepted(host.Character.Id), reviveSent[0].Body);
        Check.Bytes(LocalRevivalPackets.State(host.Character.Id, alive: true), reviveSent[1].Body);

        var coinN14 = reviveSent[2].Body;
        Check.Equal(191, coinN14.Length);
        Check.Equal((byte)0, coinN14[0]);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(coinN14.AsSpan(1, 2)));
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(coinN14.AsSpan(3, 2))); // Coin slot 1
        Check.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(coinN14.AsSpan(5, 4)));        // Coin template 1
        Check.Equal((uint)(LocalEntryRules.InitialRevivalCoins - 1), BinaryPrimitives.ReadUInt32LittleEndian(coinN14.AsSpan(9, 4)));

        // Duplicate C41 while alive -> 3B ACK41 [0, 0, 0]
        var (dupRes, dupSent) = await host.SendAsync(41, c41, seq: 12);
        Check.Equal("LocalRevivalReplay", dupRes.Outcome);
        Check.Equal(1, dupSent.Count);
        Check.Bytes([0, 0, 0], dupSent[0].Body);

        // 3) Standard 6B C40 player death -> N32 (4B, alive=0)
        byte[] c40Six = new PacketWriter(6).U16(320).U16(210).U16(host.Character.Id).Bytes();
        var (deadRes2, deadSent2) = await host.SendAsync(40, c40Six, seq: 13);
        Check.Equal("LocalRevivalDead", deadRes2.Outcome);
        Check.Bytes(LocalRevivalPackets.State(host.Character.Id, alive: false), deadSent2[0].Body);

        // 4) C42 abandon dungeon & return to town -> 16B N23 + 19B N24 + class-1 1B opcode 42, unchanged bag
        var (retRes, retSent) = await host.SendAsync(42, [], seq: 14);
        Check.Equal("LocalRevivalReturned", retRes.Outcome);
        Check.True(retSent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[]
        {
            (0, 23), (0, 24), (1, 42)
        }), "C42 return must preserve unchanged bag rows");
        Check.Equal(16, retSent[0].Body.Length);
        Check.Equal(19, retSent[1].Body.Length);
        Check.Bytes(LocalRevivalPackets.GiveUpPenaltyApplied(), retSent[2].Body);
        Check.True(!retSent.Any(p => p.Class == 0 && p.Opcode == 13), "C42 must not rebuild the bag");
    }

    // -------------------------------------------------------------------------
    // Case 6b: Death Countdown Expiry (LocalDeathLifecycle) & Unsettled/Late C72 [1,2,0] Retreat
    // -------------------------------------------------------------------------

    private static async Task DeathCountdownExpiryAndUnsettledC72Retreat()
    {
        long nowTicks = 100L * System.Diagnostics.Stopwatch.Frequency;
        await using var host = await HostHarness.CreateAsync(deathClock: () => nowTicks);
        await host.EnterAndLoadAsync();

        // 1) Active unsettled dungeon retreat via C72 [1, 2, 0] (e.g., Legion retreat button) -> ACK72 [1, 1, 2] + 16B N23 + 19B N24, unchanged bag
        var (retreatRes, retreatSent) = await host.SendAsync(72, [1, 2, 0], seq: 10);
        Check.Equal("LocalRevivalReturned", retreatRes.Outcome);
        Check.True(retreatSent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[]
        {
            (1, 72), (0, 23), (0, 24)
        }), "Unsettled C72 retreat must keep unchanged inventory");
        Check.Bytes(LocalDungeonSettlementPackets.Exit(1, 2), retreatSent[0].Body);
        Check.Equal(16, retreatSent[1].Body.Length);
        Check.Equal(19, retreatSent[2].Body.Length);
        Check.Equal(LocalDungeonPhase.Idle, host.Run.Phase);

        // Complete town recovery C35 so a new run can be entered cleanly
        await host.SendAsync(35, new PacketWriter(7).U16(84).U16(249).U8(5).U16(100).Bytes(), seq: 11);

        // 2) Enter again, die via C40, then let LocalDeathLifecycle expire after 10 seconds
        await host.EnterAndLoadAsync();
        byte[] c40Six = new PacketWriter(6).U16(320).U16(210).U16(host.Character.Id).Bytes();
        var (deadRes, deadSent) = await host.SendAsync(40, c40Six, seq: 20);
        Check.Equal("LocalRevivalDead", deadRes.Outcome);
        Check.Bytes(LocalRevivalPackets.State(host.Character.Id, alive: false), deadSent.Single().Body);

        var lifecycleSent = new System.Collections.Concurrent.ConcurrentQueue<WirePacket>();
        var returnedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lifecycleCtx = new RouteContext(
            host.Session,
            (frame, _) =>
            {
                var decoded = PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient);
                lifecycleSent.Enqueue(decoded);
                if (decoded.Class == 0 && decoded.Opcode == 24)
                    returnedSignal.TrySetResult();
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true
        };

        var lifecycle = new LocalDeathLifecycle(new NoopConnectionLifecycle());
        await lifecycle.OpenedAsync(TransportKind.Game, lifecycleCtx, default);
        try
        {
            // Advance death clock past the 10-second revival countdown
            Interlocked.Add(ref nowTicks, 11L * System.Diagnostics.Stopwatch.Frequency);
            var completed = await Task.WhenAny(returnedSignal.Task, Task.Delay(5000));
            Check.True(completed == returnedSignal.Task, "110CN LocalDeathLifecycle must push N23/N24 when death countdown expires");
        }
        finally
        {
            await lifecycle.ClosedAsync(TransportKind.Game, host.Session);
        }

        var pushed = lifecycleSent.ToArray();
        Check.True(pushed.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[]
        {
            (0, 23), (0, 24)
        }), "110CN death expiry must retain the bag while pushing N23/N24");
        Check.Equal(16, pushed[0].Body.Length);
        Check.Equal(19, pushed[1].Body.Length);
        Check.Equal(LocalDungeonPhase.Idle, host.Run.Phase);

        // 3) Late C72 [1, 2, 0] clicked while awaiting C35 town confirmation must replay safely instead of disconnecting
        var (lateRes, lateSent) = await host.SendAsync(72, [1, 2, 0], seq: 21);
        Check.Equal("LocalRevivalReturned", lateRes.Outcome);
        Check.Bytes(LocalDungeonSettlementPackets.Exit(1, 2), lateSent[0].Body);
        Check.True(lateSent.Any(p => p.Class == 0 && p.Opcode == 23 && p.Body.Length == 16), "Late C72 retreat must still emit 16B N23");
        Check.True(lateSent.Any(p => p.Class == 0 && p.Opcode == 24 && p.Body.Length == 19), "Late C72 retreat must still emit 19B N24");
    }

    private sealed class NoopConnectionLifecycle : IConnectionLifecycle
    {
        public ValueTask OpenedAsync(TransportKind transport, RouteContext context, CancellationToken token) => ValueTask.CompletedTask;
        public ValueTask ClosedAsync(TransportKind transport, GameSession session) => ValueTask.CompletedTask;
    }

    // -------------------------------------------------------------------------
    // Case 7: Full Settlement C117 (39B) -> C46 (N35 277+29*own) -> C69/C70/C71 -> C72 (3B) Retry & Town Exit
    // -------------------------------------------------------------------------

    private static async Task FullSettlementCardsRetryAndTownExit()
    {
        var freeCardPlan = new LocalDungeonCardRewardPlan(
            "SyntheticFreeCard/v1",
            new string('B', 64),
            Gold: 5000,
            Items:
            [
                new LocalDungeonPaidCardItemReward(
                    MaterialTemplate,
                    new LocalItemAttributes(0, 0),
                    new byte[119].ToImmutableArray(),
                    [])
                {
                    StackCount = 2
                }
            ]);

        await using var host = await HostHarness.CreateAsync(cardRewards: new FixedCardCatalog(freeCardPlan));
        await host.EnterAndLoadAsync();

        // Clear room 0, move to boss room 1, load, kill boss
        ushort mobActor = LocalDungeonNavigation.ActorBase(host.Run);
        Check.Equal("LocalDungeonCombatAccepted", (await host.SendAsync(39, BuildMonsterDeath110(mobActor, host.Character.Id), seq: 10)).Result.Outcome);
        Check.Equal("LocalDungeonRoomStarted", (await host.SendAsync(45, BuildMoveRoom118(1, 0), seq: 11)).Result.Outcome);
        Check.Equal("LocalDungeonLoaded", (await host.SendAsync(37, new byte[8], seq: 12)).Result.Outcome);
        ushort bossActor = LocalDungeonNavigation.ActorBase(host.Run);
        var (kill, killSent) = await host.SendAsync(39, BuildMonsterDeath110(bossActor, host.Character.Id), seq: 13);
        Check.Equal("LocalDungeonCombatAccepted", kill.Outcome);
        Check.Equal(0, killSent.Single(p => p.Class == 0 && p.Opcode == 31).Body.Length);

        // 1) A separate C117 still confirms the boss, without opening the score window twice.
        var (c117Res, c117Sent) = await host.SendAsync(117, BuildBossConfirm39(host.Character.Id, bossActor), seq: 14);
        Check.Equal("LocalDungeonSettlementEntered", c117Res.Outcome);
        Check.Bytes(LocalDungeonSettlementPackets.BossConfirmed(bossActor), c117Sent.Single(p => p.Class == 0 && p.Opcode == 115).Body);
        Check.True(c117Sent.All(p => p.Class != 0 || p.Opcode != 31));

        // A new connection projecting the same run did not receive the original C39 result.
        await using (var fresh = new GameSession(8, new FoundationExecutor()))
        {
            var freshFrames = new List<WirePacket>();
            var freshContext = new RouteContext(fresh, (frame, _) =>
            {
                freshFrames.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
            var entered = new LocalDungeonSettlementOutcome(LocalDungeonSettlementStatus.Entered,
                host.Account, host.Run, host.Session.Snapshot.Get<LocalDungeonSettlementState>());
            await Client110DungeonModule.ProjectConfirmationAsync(entered, freshContext, 14, default);
            Check.True(freshFrames.Select(p => p.Opcode).SequenceEqual(new ushort[] { 115, 31 }));
        }

        // 2) C46 (49B = 42+7*1) play result -> N34 (16B) + N37 (91B) + N35 (277 + 29*2 = 335B) + N36 (11B)
        var (c46Res, c46Sent) = await host.SendAsync(46, BuildPlayResult(rankPoint: 92, memberCount: 1), seq: 15);
        Check.Equal("LocalDungeonSettlementCompleted", c46Res.Outcome);
        Check.Equal(16, c46Sent.Single(p => p.Class == 0 && p.Opcode == 34).Body.Length);
        Check.Equal(91, c46Sent.Single(p => p.Class == 0 && p.Opcode == 37).Body.Length);
        var n35 = c46Sent.Single(p => p.Class == 0 && p.Opcode == 35).Body;
        Check.Equal(277 + 29 * 2, n35.Length); // Gold row + 1 free item, each 29B (+21B tail), +56B 7x8 trailing empty groups
        Check.Equal((byte)2, n35[159]);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(n35.AsSpan(160, 4)));
        Check.Equal(5000u, BinaryPrimitives.ReadUInt32LittleEndian(n35.AsSpan(164, 4)));
        Check.True(n35.AsSpan(168, 21).IndexOfAnyExcept((byte)0) < 0, "N35 free gold 21B tail must be zero");
        Check.Equal(121u, BinaryPrimitives.ReadUInt32LittleEndian(n35.AsSpan(189, 4)));
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(n35.AsSpan(193, 4)));
        Check.True(n35.AsSpan(197, 21).IndexOfAnyExcept((byte)0) < 0, "N35 free item 21B tail must be zero");
        Check.True(n35.AsSpan(n35.Length - 56, 56).IndexOfAnyExcept((byte)0) < 0, "N35 trailing 7x8 empty groups must be zero");
        Check.Equal(11, c46Sent.Single(p => p.Class == 0 && p.Opcode == 36).Body.Length);

        // 3) C69 scroll & C70 card layout
        var (c69Res, c69Sent) = await host.SendAsync(69, [], seq: 16);
        Check.Equal("LocalDungeonSettlementScroll", c69Res.Outcome);
        Check.Bytes([1], c69Sent.Single(p => p.Class == 1 && p.Opcode == 69).Body);

        var (c70Res, c70Sent) = await host.SendAsync(70, [], seq: 17);
        Check.Equal("LocalDungeonSettlementLayout", c70Res.Outcome);
        Check.Equal(17, c70Sent.Single(p => p.Class == 1 && p.Opcode == 70).Body.Length);

        // 4) C71 free card -> ACK71 (33B) + 188B-row N14 (gold wallet row + material item row = 3 + 2*188 = 379B)
        var (c71Res, c71Sent) = await host.SendAsync(71, [0, 0], seq: 18);
        Check.Equal("LocalDungeonSettlementFreeCard", c71Res.Outcome);
        Check.Equal(33, c71Sent.Single(p => p.Class == 1 && p.Opcode == 71).Body.Length);
        var cardN14 = c71Sent.Single(p => p.Class == 0 && p.Opcode == 14).Body;
        Check.Equal(3 + 2 * 188, cardN14.Length);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(cardN14.AsSpan(1, 2)));
        Check.Equal(5000u, BinaryPrimitives.ReadUInt32LittleEndian(cardN14.AsSpan(3 + 6, 4))); // Gold row
        Check.Equal(121u, BinaryPrimitives.ReadUInt32LittleEndian(cardN14.AsSpan(3 + 188 + 2, 4)));
        Check.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(cardN14.AsSpan(3 + 188 + 6, 4)));

        // 5) C72 option=0 (3B [1, 0, 1]) retry -> N36 (11B) + ACK72 (3B) + N23 (16B) + N24 (19B), unchanged bag
        var (retryExitRes, retryExitSent) = await host.SendAsync(72, [1, 0, 1], seq: 19);
        Check.Equal("LocalDungeonSettlementExited", retryExitRes.Outcome);
        Check.Equal(11, retryExitSent.Single(p => p.Class == 0 && p.Opcode == 36).Body.Length);
        Check.Bytes([1, 1, 0], retryExitSent.Single(p => p.Class == 1 && p.Opcode == 72).Body);
        Check.Equal(16, retryExitSent.Single(p => p.Class == 0 && p.Opcode == 23).Body.Length);
        Check.Equal(19, retryExitSent.Single(p => p.Class == 0 && p.Opcode == 24).Body.Length);
        Check.True(!retryExitSent.Any(p => p.Class == 0 && p.Opcode == 13), "Retry must not resend the settled bag");

        // Immediately replay dungeon via C15 + C16 (no town C35 required for option=0) -> N28 (41B) + N29 (63B)
        Check.Equal("LocalDungeonSelectorOpened", (await host.SendAsync(15, BuildSelectorBody(0), seq: 20)).Result.Outcome);
        var (replayEnterRes, replayEnterSent) = await host.SendAsync(16, BuildEnterBody(DungeonId), seq: 21);
        Check.Equal("LocalDungeonEntryStarted", replayEnterRes.Outcome);
        Check.Equal(41, replayEnterSent.Single(p => p.Class == 0 && p.Opcode == 28).Body.Length);
        Check.Equal(41 + 22, replayEnterSent.Single(p => p.Class == 0 && p.Opcode == 29).Body.Length);
        Check.Equal("LocalDungeonLoaded", (await host.SendAsync(37, new byte[8], seq: 22)).Result.Outcome);

        // Complete second run and exit to town via C72 option=2 (3B [1, 2, 1])
        ushort mob2 = LocalDungeonNavigation.ActorBase(host.Run);
        Check.Equal("LocalDungeonCombatAccepted", (await host.SendAsync(39, BuildMonsterDeath110(mob2, host.Character.Id), seq: 23)).Result.Outcome);
        Check.Equal("LocalDungeonRoomStarted", (await host.SendAsync(45, BuildMoveRoom118(1, 0), seq: 24)).Result.Outcome);
        Check.Equal("LocalDungeonLoaded", (await host.SendAsync(37, new byte[8], seq: 25)).Result.Outcome);
        ushort boss2 = LocalDungeonNavigation.ActorBase(host.Run);
        var (retryKill, retryKillSent) = await host.SendAsync(39, BuildMonsterDeath110(boss2, host.Character.Id), seq: 26);
        Check.Equal("LocalDungeonCombatAccepted", retryKill.Outcome);
        Check.Equal(1, retryKillSent.Count(p => p.Class == 0 && p.Opcode == 31));
        var (retryConfirm, retryConfirmSent) = await host.SendAsync(117, BuildBossConfirm39(host.Character.Id, boss2), seq: 27);
        Check.Equal("LocalDungeonSettlementEntered", retryConfirm.Outcome);
        Check.True(retryConfirmSent.Any(p => p.Class == 0 && p.Opcode == 115));
        Check.True(retryConfirmSent.All(p => p.Class != 0 || p.Opcode != 31));
        Check.Equal("LocalDungeonSettlementCompleted", (await host.SendAsync(46, BuildPlayResult(rankPoint: 88, memberCount: 1), seq: 28)).Result.Outcome);

        var (townExitRes, townExitSent) = await host.SendAsync(72, [1, 2, 1], seq: 29);
        Check.Equal("LocalDungeonSettlementExited", townExitRes.Outcome);
        Check.Bytes([1, 1, 2], townExitSent.Single(p => p.Class == 1 && p.Opcode == 72).Body);
        Check.Equal(16, townExitSent.Single(p => p.Class == 0 && p.Opcode == 23).Body.Length);
        Check.Equal(19, townExitSent.Single(p => p.Class == 0 && p.Opcode == 24).Body.Length);
        Check.True(!townExitSent.Any(p => p.Class == 0 && p.Opcode == 13), "C72 town return must not rebuild the bag");

        // C35 town position clears full dungeon recovery barrier and restores 110CN actor/bag/worn/quests
        var (_, recoverySent) = await host.SendAsync(35, BuildPositionBody(84, 249, 5), seq: 30);
        Check.Equal(2, recoverySent.Count(p => p.Class == 0 && p.Opcode == 2)); // Mode 0 + Mode 1
        Check.True(!recoverySent.Any(p => p.Class == 0 && p.Opcode == 13), "C35 return confirmation must not rebuild the bag a second time");
        Client110M2Tests.AssertOrdinaryWornRestore(recoverySent.Single(p => p.Class == 0 && p.Opcode == 14).Body);
        Check.True(recoverySent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ActiveQuestsOpcode), "C35 recovery must emit 110CN N561");
        Check.True(recoverySent.Any(p => p.Class == 0 && p.Opcode == Client110QuestPackets.ClearedQuestsOpcode), "C35 recovery must emit 110CN N342");
        Check.True(recoverySent.Any(p => p.Class == 0 && p.Opcode == 120), "C35 recovery must emit N120");
        Check.True(host.Session.Snapshot.Get<LocalTownRecovery>()?.Current(host.Account) != true,
            "Full town C35 must clear LocalTownRecovery");
    }

    // -------------------------------------------------------------------------
    // Case 9: Adjacent Odd/Even Monster Drops -> Low-16-bit Collision-Free ObjectKey
    // -------------------------------------------------------------------------

    private sealed class TwoMonsterNormalRoomCatalog : ILocalDungeonCatalog
    {
        private readonly LocalDungeonDefinition _definition;

        public TwoMonsterNormalRoomCatalog()
        {
            var start = new LocalDungeonRoom(0, 0, 100,
                [new LocalDungeonMonster(1001, 5, 0), new LocalDungeonMonster(1002, 5, 0)]);
            var boss = new LocalDungeonRoom(1, 0, 101, [new LocalDungeonMonster(2001, 5, 3)]);
            _definition = new LocalDungeonDefinition(DungeonId, 1, 0, 1, 0, start)
            {
                Rooms = [start, boss],
                ResourceHash = ResourceHash,
                ExperienceMultiplier = 1m
            };
        }

        public byte? MinimumEntryLevel(int gate, uint id, LocalCharacter character) => null;
        public ImmutableArray<uint> Available(int gate, byte level) => gate == GateId ? [DungeonId] : [];
        public LocalDungeonDefinition? Get(int gate, uint id, byte level) => gate == GateId && id == DungeonId ? _definition : null;
    }

    private sealed class ActorSpecificDropCatalog : ILocalDungeonDropCatalog
    {
        public string Hash => new('F', 64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run, ushort actor, LocalDungeonMonster monster)
            => monster.Code == 1001u
                ? [new LocalDungeonDropReward(0, WeaponTemplate, QualitySeed: 777777, Durability: 45)]
                : [new LocalDungeonDropReward(2925)];
    }

    private static async Task AdjacentOddEvenMonsterDropsEmitCollisionFree16BitObjectKeys()
    {
        await using var host = await HostHarness.CreateAsync(
            drops: new ActorSpecificDropCatalog(),
            customDungeons: new TwoMonsterNormalRoomCatalog());
        await host.EnterAndLoadAsync();

        // Adjacent even/odd actors (e.g. 402 & 403): (402 | 0x0121) == (403 | 0x0121).
        // Under the old (actor<<16)|1 wire encoding, DNF.exe 0x4958800 (0x0121<<16)|objectKey collided them 100%.
        ushort evenActor = LocalDungeonNavigation.ActorBase(host.Run);
        ushort oddActor = checked((ushort)(evenActor + 1));
        Check.Equal(evenActor | 0x0121u, oddActor | 0x0121u);

        var (kill1Res, kill1Sent) = await host.SendAsync(39, BuildMonsterDeath110(evenActor, host.Character.Id), seq: 10);
        Check.Equal("LocalDungeonCombatAccepted", kill1Res.Outcome);
        var n38Weapon = kill1Sent.Single(p => p.Class == 0 && p.Opcode == 38).Body;
        uint wireWeaponKey = BinaryPrimitives.ReadUInt32LittleEndian(n38Weapon.AsSpan(4, 4));

        var (kill2Res, kill2Sent) = await host.SendAsync(39, BuildMonsterDeath110(oddActor, host.Character.Id), seq: 11);
        Check.Equal("LocalDungeonCombatAccepted", kill2Res.Outcome);
        var n38Gold = kill2Sent.Single(p => p.Class == 0 && p.Opcode == 38).Body;
        uint wireGoldKey = BinaryPrimitives.ReadUInt32LittleEndian(n38Gold.AsSpan(4, 4));

        // Both wire keys must be strictly in 1..65534 (high 16 bits zero) and produce distinct CDungeonStage hash keys.
        Check.True(wireWeaponKey is > 0 and < ushort.MaxValue, $"Weapon wireObjectKey must be 16-bit, got 0x{wireWeaponKey:X8}");
        Check.True(wireGoldKey is > 0 and < ushort.MaxValue, $"Gold wireObjectKey must be 16-bit, got 0x{wireGoldKey:X8}");
        Check.True(wireWeaponKey != wireGoldKey, "Adjacent monster drops must have distinct 16-bit wire ObjectKeys");
        uint clientHashWeapon = (0x0121u << 16) | wireWeaponKey;
        uint clientHashGold = (0x0121u << 16) | wireGoldKey;
        Check.True(clientHashWeapon != clientHashGold, "DNF.exe CDungeonStage hash keys must never collide");

        // Reproduce the exact crash order: pick up the weapon first while gold is still on the ground -> 19B N39, then gold -> 55B N39.
        var (pick1Res, pick1Sent) = await host.SendAsync(43, BuildPickup20(wireWeaponKey), seq: 12);
        Check.Equal("LocalDungeonPickupAccepted", pick1Res.Outcome);
        var n39Weapon = pick1Sent.Single(p => p.Class == 0 && p.Opcode == 39).Body;
        Check.Equal(19, n39Weapon.Length);
        Check.Equal(wireWeaponKey, BinaryPrimitives.ReadUInt32LittleEndian(n39Weapon.AsSpan(0, 4)));

        var (pick2Res, pick2Sent) = await host.SendAsync(43, BuildPickup20(wireGoldKey), seq: 13);
        Check.Equal("LocalDungeonPickupAccepted", pick2Res.Outcome);
        var n39Gold = pick2Sent.Single(p => p.Class == 0 && p.Opcode == 39).Body;
        Check.Equal(55, n39Gold.Length);
        Check.Equal(wireGoldKey, BinaryPrimitives.ReadUInt32LittleEndian(n39Gold.AsSpan(0, 4)));
    }

    // -------------------------------------------------------------------------
    // Case 10: 110 Normal Dungeon Difficulty Progression (0..4) & Heroic Unlock (-3)
    // -------------------------------------------------------------------------

    private sealed class Client110NormalPairTestCatalog : ILocalDungeonCatalog
    {
        public const uint NormalId = 100002962u; // 柯涅恩山（普通）
        public const uint HeroicId = 100002963u; // 柯涅恩山（英豪）
        public const uint LevelingId = 100002977u; // 升级白图（最高王者 3）

        private static LocalDungeonDefinition Build(uint id, byte maxDiff)
        {
            var bossRoom = new LocalDungeonRoom(0, 0, 200, [new LocalDungeonMonster(2001, 5, 3)]);
            var selectable = Enumerable.Range(0, maxDiff + 1).Select(d => (byte)d).ToImmutableArray();
            return new LocalDungeonDefinition(id, 1, 0, 0, 0, bossRoom)
            {
                Rooms = [bossRoom],
                SelectableDifficulties = selectable,
                ResourceHash = ResourceHash,
                ExperienceMultiplier = 1m
            };
        }

        private readonly LocalDungeonDefinition _normal = Build(NormalId, 4);
        private readonly LocalDungeonDefinition _heroic = Build(HeroicId, 4);
        private readonly LocalDungeonDefinition _leveling = Build(LevelingId, 3);

        public byte? MinimumEntryLevel(int gate, uint id, LocalCharacter character)
            => gate == GateId && id is NormalId or HeroicId or LevelingId ? (byte)1 : null;

        public ImmutableArray<uint> Available(int gate, byte level)
            => gate == GateId ? [NormalId, HeroicId, LevelingId] : [];

        public LocalDungeonDefinition? Get(int gate, uint id, byte level) => gate != GateId ? null : id switch
        {
            NormalId => _normal,
            HeroicId => _heroic,
            LevelingId => _leveling,
            _ => null
        };
    }

    private static Dictionary<uint, sbyte> DecodePermissionsN5(byte[] body)
    {
        ushort count = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(0, 2));
        Check.Equal(2 + count * 5, body.Length);
        var map = new Dictionary<uint, sbyte>(count);
        for (int i = 0; i < count; i++)
        {
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(2 + i * 5, 4));
            sbyte level = unchecked((sbyte)body[2 + i * 5 + 4]);
            map[id] = level;
        }
        return map;
    }

    private static async Task Client110NormalDungeonDifficultyProgressionAndHeroicUnlock()
    {
        const uint normalId = Client110NormalPairTestCatalog.NormalId;
        const uint heroicId = Client110NormalPairTestCatalog.HeroicId;
        const uint levelingId = Client110NormalPairTestCatalog.LevelingId;

        await using var host = await HostHarness.CreateAsync(
            customDungeons: new Client110NormalPairTestCatalog());

        ushort seq = 1;

        // 1) Initial C15 selector -> N5 reports normal=0, leveling=0, heroic=0 (locked on DNF.exe 0x3f17bb8).
        var (selRes, selSent) = await host.SendAsync(15, BuildSelectorBody(0), seq++);
        Check.Equal("LocalDungeonSelectorOpened", selRes.Outcome);
        var initialPerms = DecodePermissionsN5(selSent.Single(p => p.Class == 0 && p.Opcode == 5).Body);
        Check.Equal((sbyte)0, initialPerms[normalId]);
        Check.Equal((sbyte)0, initialPerms[levelingId]);
        Check.Equal(LocalDungeonDifficultyRules.HeroicLockedWireLevel, initialPerms[heroicId]);

        // 2) Entering locked difficulty (normal expert=1) or locked heroic (heroic normal=0) is rejected with Client110DifficultyLocked.
        var (lockedNormalRes, lockedNormalSent) = await host.SendAsync(16, BuildEnterBody(normalId, difficulty: 1), seq++);
        Check.Equal("LocalDungeonRejected", lockedNormalRes.Outcome);
        Check.True(lockedNormalSent.Any(p => p.Class == 0 && p.Opcode == LocalServerNoticePackets.Opcode),
            "Difficulty lock rejection should emit a user-facing notice");

        var (lockedHeroicRes, _) = await host.SendAsync(16, BuildEnterBody(heroicId, difficulty: 0), seq++);
        Check.Equal("LocalDungeonRejected", lockedHeroicRes.Outcome);

        // Helper: run one full clear (C16 -> C37 -> C39 -> C117 -> C46 -> C72 exit -> C15 reopen) and return incremental N5 map.
        async Task<Dictionary<uint, sbyte>?> ClearDifficultyAsync(uint dungeonId, byte difficulty)
        {
            var (enterRes, _) = await host.SendAsync(16, BuildEnterBody(dungeonId, difficulty), seq++);
            Check.Equal("LocalDungeonEntryStarted", enterRes.Outcome);
            Check.Equal("LocalDungeonLoaded", (await host.SendAsync(37, new byte[8], seq++)).Result.Outcome);
            ushort bossActor = LocalDungeonNavigation.ActorBase(host.Run);
            Check.Equal("LocalDungeonCombatAccepted", (await host.SendAsync(39, BuildMonsterDeath110(bossActor, host.Character.Id), seq++)).Result.Outcome);
            Check.Equal("LocalDungeonSettlementEntered", (await host.SendAsync(117, BuildBossConfirm39(host.Character.Id, bossActor), seq++)).Result.Outcome);
            var (playRes, playSent) = await host.SendAsync(46, BuildPlayResult(rankPoint: 100, memberCount: 1), seq++);
            Check.Equal("LocalDungeonSettlementCompleted", playRes.Outcome);

            var n5Frame = playSent.FirstOrDefault(p => p.Class == 0 && p.Opcode == 5);
            var delta = n5Frame is null ? null : DecodePermissionsN5(n5Frame.Body);

            // Exit to town, complete town recovery via C35, and reopen selector for the next run
            Check.Equal("LocalDungeonSettlementExited", (await host.SendAsync(72, [1, 2, 0], seq++)).Result.Outcome);
            Check.Equal("LocalEntryPositionSaved", (await host.SendAsync(35, BuildPositionBody(84, 249, 5), seq++)).Result.Outcome);
            Check.Equal("LocalDungeonSelectorOpened", (await host.SendAsync(15, BuildSelectorBody(0), seq++)).Result.Outcome);
            return delta;
        }

        // 3) Clear normal 0 -> 1 -> 2 -> 3 -> 4 step-by-step:
        for (byte d = 0; d <= 3; d++)
        {
            var delta = await ClearDifficultyAsync(normalId, d);
            Check.True(delta is not null, $"Clearing normal difficulty {d} must push incremental N5");
            Check.Equal((sbyte)(d + 1), delta![normalId]);
            Check.True(!delta.ContainsKey(heroicId), "Heroic must not unlock before normal slayer (4) clear");
        }

        // 4) Clear normal slayer (4) -> unlocks heroic normal with wire level -3 (0xFD)!
        var slayerDelta = await ClearDifficultyAsync(normalId, 4);
        Check.True(slayerDelta is not null, "Clearing normal slayer (4) must push heroic unlock N5");
        Check.Equal(LocalDungeonDifficultyRules.HeroicNormalWireLevel, slayerDelta![heroicId]);
        Check.Equal((byte)0, host.Character.Gameplay.DungeonUnlockedDifficulties![heroicId]);

        // Re-check C15 selector N5 shows normal=4 and heroic=-3 (0xFD)
        Check.Equal("LocalRevivalReturned", (await host.SendAsync(132, [], seq++)).Result.Outcome);
        Check.Equal("LocalEntryPositionSaved", (await host.SendAsync(35, BuildPositionBody(84, 249, 5), seq++)).Result.Outcome);
        var (reSelRes, reSelSent) = await host.SendAsync(15, BuildSelectorBody(0), seq++);
        Check.Equal("LocalDungeonSelectorOpened", reSelRes.Outcome);
        var afterSlayerPerms = DecodePermissionsN5(reSelSent.Single(p => p.Class == 0 && p.Opcode == 5).Body);
        Check.Equal((sbyte)4, afterSlayerPerms[normalId]);
        Check.Equal(LocalDungeonDifficultyRules.HeroicNormalWireLevel, afterSlayerPerms[heroicId]);

        // 5) Heroic expert (1) still locked until heroic normal (0) is cleared; clearing heroic 0..3 unlocks 1..4; clearing 4 emits no extra N5.
        Check.Equal("LocalDungeonRejected", (await host.SendAsync(16, BuildEnterBody(heroicId, difficulty: 1), seq++)).Result.Outcome);
        for (byte d = 0; d <= 3; d++)
        {
            var hDelta = await ClearDifficultyAsync(heroicId, d);
            Check.True(hDelta is not null, $"Clearing heroic difficulty {d} must push incremental N5");
            Check.Equal((sbyte)(d + 1), hDelta![heroicId]);
        }
        var maxHeroicDelta = await ClearDifficultyAsync(heroicId, 4);
        Check.True(maxHeroicDelta is null, "Clearing already-max heroic slayer (4) must not emit redundant N5");

        // 6) Verify leveling dungeon caps at King (3) and does not unlock any heroic pair.
        var (lvlMaxChar, lvlDelta) = LocalDungeonDifficultyRules.AdvanceOnClear(
            host.Character with
            {
                Gameplay = host.Character.Gameplay with
                {
                    DungeonUnlockedDifficulties = ImmutableDictionary<uint, byte>.Empty.Add(levelingId, 3)
                }
            },
            new LocalDungeonDefinition(levelingId, 1, 3, 0, 0, new LocalDungeonRoom(0, 0, 1, []))
            {
                SelectableDifficulties = [0, 1, 2, 3]
            });
        Check.True(lvlDelta.IsEmpty, "Leveling dungeon caps at difficulty 3 (King)");
        Check.Equal((byte)3, LocalDungeonDifficultyRules.UnlockedDifficulty(lvlMaxChar, levelingId));
    }

    // -------------------------------------------------------------------------
    // Packet Builders (110CN Native Wire Vectors)
    // -------------------------------------------------------------------------

    private static byte[] BuildSelectorBody(uint target)
        => new PacketWriter(4).U32(target).Bytes();

    private static byte[] BuildEnterBody(uint dungeonId, byte difficulty = 0)
        => new PacketWriter(25)
            .U32(dungeonId)
            .U8(difficulty)
            .U16(0).U8(0).U8(0).U16(0).U32(0).U8(0).U32(0).U8(0).U32(0)
            .Bytes();

    private static byte[] BuildMoveRoom118(byte x, byte y, bool layer = false)
    {
        byte[] body = new byte[Client110DungeonPackets.MoveRoomRequestBytes];
        body[0] = x;
        body[1] = y;
        body[10] = layer ? (byte)1 : (byte)0;
        Client110DungeonPackets.DefaultRoomExtension.CopyTo(body.AsSpan(100, Client110DungeonPackets.RoomExtensionBytes));
        return body;
    }

    private static byte[] BuildMonsterDeath110(uint actor, ushort owner, byte entryCount = 0)
    {
        var writer = new PacketWriter(Client110DungeonPackets.MonsterKillBaseBytes + Client110DungeonPackets.MonsterKillEntryBytes * entryCount)
            .U32(actor)
            .U16(owner)
            .U64(0).U32(0).U64(0).U32(0)
            .U8(entryCount);
        for (int i = 0; i < entryCount; i++)
            writer.U16(0x0111).U16(owner).U64(1000UL).U16(1);
        return writer.Raw(new byte[39]).Bytes();
    }

    private static byte[] BuildPickup20(uint objectKey)
    {
        byte[] body = new byte[Client110DungeonPackets.GroundPickupRequestBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(body, objectKey);
        return body;
    }

    private static byte[] BuildBossConfirm39(ushort owner, ushort bossActor)
    {
        byte[] body = new byte[Client110DungeonPackets.BossConfirmationRequestBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(body, owner);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), bossActor);
        return body;
    }

    private static byte[] BuildPlayResult(byte rankPoint, byte memberCount)
    {
        byte[] body = new byte[42 + 7 * memberCount];
        body[3] = memberCount;
        body[10] = rankPoint;
        return body;
    }

    private static byte[] BuildPositionBody(ushort x, ushort y, byte direction)
        => new PacketWriter(7).U16(x).U16(y).U8(direction).U16(100).Bytes();

    // -------------------------------------------------------------------------
    // Isolated End-to-End SQLite + Real Executor Chain + Client110DungeonModule Harness
    // -------------------------------------------------------------------------

    private sealed class TestTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => town == 38 && area == 1;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => town == 38 && area is 0 or 1 or 2 && x < 1000 && y < 1000;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => from.Town == 38 && from.Area == 0 && to.Town == 38 && to.Area == 2;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => IsRoom(town, area) ? new(38, 0, 699, 284, 5) : null;
        public int? DungeonGate(ushort town, ushort area) => town == 38 && area == 2 ? GateId : null;
    }

    private sealed class TestDungeons : ILocalDungeonCatalog
    {
        private readonly LocalDungeonDefinition _definition;

        public TestDungeons(bool includeMiddleRoom = false)
        {
            var start = new LocalDungeonRoom(0, 0, 100, [new LocalDungeonMonster(1001, 5, 0)]);
            if (includeMiddleRoom)
            {
                var middle = new LocalDungeonRoom(1, 0, 101, [new LocalDungeonMonster(1002, 5, 0)]);
                var boss = new LocalDungeonRoom(2, 0, 102, [new LocalDungeonMonster(2001, 5, 3)]);
                _definition = new LocalDungeonDefinition(DungeonId, 1, 0, 2, 0, start)
                {
                    Rooms = [start, middle, boss],
                    ResourceHash = ResourceHash,
                    ExperienceMultiplier = 1m
                };
            }
            else
            {
                var boss = new LocalDungeonRoom(1, 0, 101, [new LocalDungeonMonster(2001, 5, 3)]);
                _definition = new LocalDungeonDefinition(DungeonId, 1, 0, 1, 0, start)
                {
                    Rooms = [start, boss],
                    ResourceHash = ResourceHash,
                    ExperienceMultiplier = 1m
                };
            }
        }

        public byte? MinimumEntryLevel(int gate, uint id, LocalCharacter character)
            => gate == GateId && id == HighLevelDungeonId ? (byte)50 : null;

        public ImmutableArray<uint> Available(int gate, byte level)
            => gate == GateId ? [DungeonId] : [];

        public LocalDungeonDefinition? Get(int gate, uint id, byte level)
            => gate == GateId && id == DungeonId ? _definition : null;
    }

    private sealed class TestTemplates(ushort fatigue, LocalQuestDefinition? activeQuest) : ILocalCharacterTemplates
    {
        private readonly LocalEntryTests.SyntheticTemplates _base = new();

        public LocalCharacterTemplate? Get(byte job)
        {
            if (_base.Get(job) is not { } template)
                return null;
            var quests = activeQuest is null
                ? LocalQuestState.Empty
                : LocalQuestState.Empty with
                {
                    Active = ImmutableDictionary<ushort, LocalActiveQuest>.Empty.Add(
                        activeQuest.Id,
                        new LocalActiveQuest(activeQuest.Hash, [1], ImmutableHashSet<string>.Empty))
                };
            return template with
            {
                Gameplay = new LocalGameplayProfile(
                    [new LocalLearnedSkill(12, 1, 0)],
                    new LocalProgressionState(0, 13, 2, 0, fatigue, 156, LocalProgressionRules.DayKey(DateTimeOffset.UtcNow), 100, 80),
                    quests,
                    Initialized: true)
            };
        }
    }

    private sealed class FixedExperienceCatalog : ILocalDungeonExperienceCatalog
    {
        public string Hash => new('E', 64);
        public uint Reward(uint monsterLevel, uint playerLevel, uint type, decimal multiplier) => 25u * (type + 1u);
    }

    private sealed class FixedDropCatalog(params LocalDungeonDropReward[] rewards) : ILocalDungeonDropCatalog
    {
        private readonly ImmutableArray<LocalDungeonDropReward> _rewards = [.. rewards];
        public string Hash => new('D', 64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run, ushort actor, LocalDungeonMonster monster) => _rewards;
    }

    private sealed class FixedCardCatalog(LocalDungeonCardRewardPlan plan) : ILocalDungeonCardRewardCatalog
    {
        public string Hash => new('B', 64);
        public LocalDungeonCardRewardPlan Plan(LocalDungeonState run, uint weightedKills) => plan;
    }

    private sealed class HostHarness : IAsyncDisposable
    {
        private readonly string _dbPath;
        private readonly LocalEntryModule _entryModule;

        public GameSession Session { get; }
        public RouteRegistry Registry { get; }
        public LocalAccountSnapshot Account => Session.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalCharacter Character => Account.Selected!;
        public LocalDungeonState Run => Session.Snapshot.Get<LocalDungeonState>()!;

        private HostHarness(string dbPath, LocalEntryModule entryModule, GameSession session, RouteRegistry registry)
        {
            _dbPath = dbPath;
            _entryModule = entryModule;
            Session = session;
            Registry = registry;
        }

        public static async Task<HostHarness> CreateAsync(
            ushort initialFatigue = 156,
            ILocalQuestCatalog? quests = null,
            LocalQuestDefinition? activeQuest = null,
            ILocalDungeonDropCatalog? drops = null,
            ILocalDungeonCardRewardCatalog? cardRewards = null,
            bool includeMiddleRoom = false,
            Func<long>? deathClock = null,
            ILocalAssetCarryPolicy? carryPolicy = null,
            ILocalDungeonCatalog? customDungeons = null)
        {
            string workDir = string.IsNullOrEmpty(Program.Work) ? Path.GetTempPath() : Program.Work;
            Directory.CreateDirectory(workDir);
            string dbPath = Path.Combine(workDir, $"client110-m4-host-{Guid.NewGuid():N}.sqlite");

            var store = new SqliteStateStore(dbPath, carryPolicy);
            await store.InitializeLocalEntryAsync(default);

            var towns = new TestTowns();
            var dungeons = customDungeons ?? new TestDungeons(includeMiddleRoom);
            var questCatalog = quests ?? new LocalGameplayRulesTests.QuestCatalog();
            var templates = new TestTemplates(initialFatigue, activeQuest);

            ICommandExecutor executor = new LocalEntryExecutor(store, templates, towns, questCatalog);
            executor = new LocalDungeonExecutor(store, towns, dungeons, executor, store, questCatalog, clientDelegatedCombat: true);
            executor = new LocalDungeonCombatExecutor(store, questCatalog, new LocalGameplayRulesTests.ProgressionCatalog(),
                new FixedExperienceCatalog(), executor, enabled: true, drops: drops);
            executor = new LocalDungeonPickupExecutor(store, executor);
            executor = new LocalAssetsExecutor(store, executor);
            executor = new LocalRevivalExecutor(store, executor, deathClock);
            executor = new LocalDungeonSettlementExecutor(store, store, executor, cardRewards: cardRewards);

            var session = new GameSession(16, executor);
            var entryModule = new LocalEntryModule(store, [1], () => 0);
            var registry = new RouteRegistry(Client110DungeonModule.Routes(entryModule.Routes(), questCatalog));

            foreach (var (command, expectedStatus) in new (SessionCommand, string)[]
            {
                (new LocalLoginCommand(), "LoggedIn"),
                (new LocalListCommand(), "List"),
                (new LocalCreateCommand(0, "M4HERO", 0, CompleteOpening: true), "Created"),
                (new LocalSelectCommand(0), "Selected"),
                (new LocalTownSyncCommand(), "TownLoading"),
                (new LocalTownSyncCommand(), "TownReady"),
                (new LocalAssetsReadCommand(), "Projected"),
                (new LocalRoomReturnCommand(), "RoomReturned"),
                (new LocalTownChangeCommand(38, 2, 84, 249, 5, 38, 0), "TownAreaChanged")
            })
            {
                var step = await session.SubmitAsync(command);
                Check.Equal(expectedStatus, step.Status);
            }

            return new HostHarness(dbPath, entryModule, session, registry);
        }

        public async Task<(RouteResult Result, List<WirePacket> Sent)> SendAsync(ushort opcode, byte[] body, ushort seq)
        {
            var key = new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode);
            if (!Registry.TryGet(key, out var handler))
                throw new InvalidOperationException($"Missing 110CN route for opcode {opcode}");

            byte[] raw = PacketCodec.EncodeGame(PacketDirection.ClientToServer, 1, opcode, seq, body);
            var packet = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ClientToServer);
            var sent = new List<WirePacket>();
            var context = new RouteContext(
                Session,
                (frame, _) =>
                {
                    sent.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient));
                    return ValueTask.CompletedTask;
                },
                (_, _) => ValueTask.CompletedTask)
            {
                Client110Bridge = true
            };

            var result = await handler.HandleAsync(packet, context, default);
            return (result, sent);
        }

        public async Task EnterAndLoadAsync()
        {
            Check.Equal("LocalDungeonSelectorOpened", (await SendAsync(15, BuildSelectorBody(0), seq: 1)).Result.Outcome);
            Check.Equal("LocalDungeonEntryStarted", (await SendAsync(16, BuildEnterBody(DungeonId), seq: 2)).Result.Outcome);
            Check.Equal("LocalDungeonLoaded", (await SendAsync(37, new byte[8], seq: 3)).Result.Outcome);
        }

        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
            _entryModule.Dispose();
            try
            {
                if (File.Exists(_dbPath))
                    File.Delete(_dbPath);
            }
            catch (IOException)
            {
                // Best-effort temp SQLite cleanup.
            }
        }
    }
}

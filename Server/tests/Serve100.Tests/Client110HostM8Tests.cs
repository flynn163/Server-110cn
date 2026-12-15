using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110HostM8Tests
{
    private const uint OrdinaryDungeonId = 3;
    private const int OrdinaryGate = 2;
    private const int WisdomWatcherGate = LocalWisdomRules.Gate;
    private const int OperationHopeGate = LocalOperationHopeLayout.Gate;

    private static readonly string ResourceHash = new('A', 64);

    private static readonly LocalItemTemplate MaterialTemplate =
        new(121, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, ResourceHash);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN M8 P0-1 C16 entry emits 188B N14(list=3) worn sync immediately after N2 Mode1 to prevent naked entry",
            EntryWornSyncAfterMode1PreventsNaked);
        yield return ("110CN M8 P0-3 reconnect with DungeonCheckpoint routes via LocalEntryModule to SendRecoveredEntryAsync (44B N27, 41B N28, 110CN N29, 188B N14, 200B N38)",
            CheckpointRecoveryViaLocalEntryModuleEmitsNative110Frames);
        yield return ("110CN M8 P0-4 in-dungeon C48 (1B & 8B zero-padded) durability loss emits 191B N14(list=3) with no ACK48",
            InDungeonDurabilityLossC48Syncs188ByteWornN14);
        yield return ("110CN M8 P0-5 C23 8B automatic repair (trailing zero) and gold repair emit 10B ACK23 + 188B N13 + 188B N14(list=3)",
            AutomaticRepair8ByteAndGoldRepairC23Sync10ByteAck188N13N14);
        yield return ("110CN M8 P1 C897(76B/80B) free HP/MP, C38(11B) silent observe, serialized C191(N170), Wisdom N488 and Watcher N2101",
            FreeHpMpRecoveryC897SilentC38SceneControlC191AndWatcherGuard);
        yield return ("110CN M8 Tier1 Abaddon C1701/1702/1703 + N1722/1772/1723(84B)/1724(12B) and special reward N1734/N537/N12(+4B)",
            AbaddonTowerAndSpecialRewardCountersFullChain);
        yield return ("110CN M8 P1 TcpServer Client110BridgeEnabled encrypted batch C43 ground pickup decodes and commits multiple items cleanly",
            TcpServerClient110EncryptedBatchC43GroundPickup);
    }

    // -------------------------------------------------------------------------
    // Case 1 (P0-1): Worn Equipment C16 Entry -> N2 Mode1 followed by 188B N14(list=3)
    // -------------------------------------------------------------------------

    private static async Task EntryWornSyncAfterMode1PreventsNaked()
    {
        await using var host = await HostHarness.CreateAsync(seed: async (store, account, assets) =>
        {
            var weapon = EquipmentRepairTests.Template(20);
            var armor = EquipmentRepairTests.Template(30);
            var granted = LocalAssetMutations.PlanChange(
                account,
                assets,
                [],
                [
                    new LocalAssetGrant(weapon, 1, new LocalItemAttributes(123, 45)),
                    new LocalAssetGrant(armor, 1, new LocalItemAttributes(456, 50))
                ],
                new LocalWalletChange());
            using (var w1 = await store.PrepareGameplayChangeAsync(account, assets, account.Selected!, granted, default))
            {
                w1.Commit();
                account = w1.ProposedAccount;
                assets = w1.ProposedAssets;
            }

            var worn = LocalItemRules.WithItems(
                assets,
                LocalItemRules.All(assets).Select(row => row.Template.TemplateId switch
                {
                    20 => row with { Location = 3, Slot = 12 },
                    30 => row with { Location = 3, Slot = 14 },
                    _ => row
                }));
            using (var w2 = await store.PrepareAssetsAsync(account, assets, worn, default))
            {
                w2.Commit();
                account = w2.ProposedAccount;
                assets = w2.ProposedAssets;
            }
            return (account, assets);
        });

        Check.Equal("LocalDungeonSelectorOpened", (await host.SendAsync(15, BuildSelectorBody(0), seq: 1)).Result.Outcome);

        var (enterResult, enterSent) = await host.SendAsync(16, BuildEnterBody(OrdinaryDungeonId), seq: 2);
        Check.Equal("LocalDungeonEntryStarted", enterResult.Outcome);

        int mode0Index = enterSent.FindIndex(p => p.Class == 0 && p.Opcode == 2 && p.Body.Length > 0 && p.Body[0] == 0);
        int mode1Index = enterSent.FindIndex(p => p.Class == 0 && p.Opcode == 2 && p.Body.Length > 0 && p.Body[0] == 1);
        int wornN14Index = enterSent.FindIndex(p => p.Class == 0 && p.Opcode == 14 && p.Body.Length > 0 && p.Body[0] == 3);
        int n28Index = enterSent.FindIndex(p => p.Class == 0 && p.Opcode == 28);
        int n29Index = enterSent.FindIndex(p => p.Class == 0 && p.Opcode == 29);

        Check.True(mode0Index >= 0 && mode1Index > mode0Index, "C16 must send N2 Mode0 then N2 Mode1");
        Check.True(wornN14Index == mode1Index + 1, "P0-1: 188B N14(list=3) must immediately follow N2 Mode1");
        Check.True(n28Index > wornN14Index && n29Index > n28Index, "N14(list=3) must precede N28 and N29");

        byte[] wornN14 = enterSent[wornN14Index].Body;
        Check.Equal(3 + 15 * Client110AssetsPackets.ItemRowBytes, wornN14.Length);
        Check.Equal((byte)3, wornN14[0]);
        Check.Equal((ushort)15, BinaryPrimitives.ReadUInt16LittleEndian(wornN14.AsSpan(1, 2)));

        // Slot 12 (weapon template 20, durability 45) is row 0; slot 14 (armor template 30, durability 50) is row 2.
        ReadOnlySpan<byte> slot12Row = wornN14.AsSpan(3 + 0 * 188, 188);
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(slot12Row.Slice(0, 2)));
        Check.Equal(20u, BinaryPrimitives.ReadUInt32LittleEndian(slot12Row.Slice(2, 4)));
        Check.Equal((ushort)45, BinaryPrimitives.ReadUInt16LittleEndian(slot12Row.Slice(11, 2)));
        Check.True(slot12Row.Slice(153, 35).IndexOfAnyExcept((byte)0) < 0, "Slot 12 188B row must zero-fill trailing 35B");

        ReadOnlySpan<byte> slot14Row = wornN14.AsSpan(3 + 2 * 188, 188);
        Check.Equal((ushort)14, BinaryPrimitives.ReadUInt16LittleEndian(slot14Row.Slice(0, 2)));
        Check.Equal(30u, BinaryPrimitives.ReadUInt32LittleEndian(slot14Row.Slice(2, 4)));
        Check.Equal((ushort)50, BinaryPrimitives.ReadUInt16LittleEndian(slot14Row.Slice(11, 2)));
        Check.True(slot14Row.Slice(153, 35).IndexOfAnyExcept((byte)0) < 0, "Slot 14 188B row must zero-fill trailing 35B");

        // Unoccupied slot 13 (row 1) must be 0xFFFFFFFF delete row.
        ReadOnlySpan<byte> slot13Row = wornN14.AsSpan(3 + 1 * 188, 188);
        Check.Equal((ushort)13, BinaryPrimitives.ReadUInt16LittleEndian(slot13Row.Slice(0, 2)));
        Check.Equal(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(slot13Row.Slice(2, 4)));
    }

    // -------------------------------------------------------------------------
    // Case 2 (P0-3): Reconnect with DungeonCheckpoint via LocalEntryModule -> SendRecoveredEntryAsync
    // -------------------------------------------------------------------------

    private static async Task CheckpointRecoveryViaLocalEntryModuleEmitsNative110Frames()
    {
        var drops = new FixedDropCatalog(new LocalDungeonDropReward(0, MaterialTemplate) { StackCount = 3 });
        string dbPath = CreateTempDbPath("m8-resume");

        Guid originalRunId;
        ushort fatigueBeforeDisconnect;
        uint droppedObjectKey;

        try
        {
            // Session 1: wear weapon, enter dungeon, load, kill room-0 mob to create ground drop + checkpoint, then disconnect.
            await using (var first = await HostHarness.CreateAsync(
                dbPath: dbPath,
                deleteDbOnDispose: false,
                drops: drops,
                seed: async (store, account, assets) =>
                {
                    var weapon = EquipmentRepairTests.Template(20);
                    var granted = LocalAssetMutations.PlanChange(
                        account, assets, [], [new LocalAssetGrant(weapon, 1, new LocalItemAttributes(123, 45))], new LocalWalletChange());
                    using (var w1 = await store.PrepareGameplayChangeAsync(account, assets, account.Selected!, granted, default))
                    {
                        w1.Commit();
                        account = w1.ProposedAccount;
                        assets = w1.ProposedAssets;
                    }
                    var worn = LocalItemRules.WithItems(
                        assets,
                        LocalItemRules.All(assets).Select(r => r.Template.TemplateId == 20 ? r with { Location = 3, Slot = 12 } : r));
                    using (var w2 = await store.PrepareAssetsAsync(account, assets, worn, default))
                    {
                        w2.Commit();
                        account = w2.ProposedAccount;
                        assets = w2.ProposedAssets;
                    }
                    return (account, assets);
                }))
            {
                await first.EnterAndLoadAsync(OrdinaryDungeonId);
                ushort mobActor = LocalDungeonNavigation.ActorBase(first.Run);
                var (killRes, _) = await first.SendAsync(39, BuildMonsterDeath110(mobActor, first.Character.Id), seq: 10);
                Check.Equal("LocalDungeonCombatAccepted", killRes.Outcome);

                Check.True(first.Character.Gameplay.DungeonCheckpoint is not null, "Session 1 must persist DungeonCheckpoint");
                originalRunId = first.Run.RunId;
                fatigueBeforeDisconnect = first.Character.Gameplay.Progression.Fatigue;
                droppedObjectKey = first.Run.GroundDrops.Values.Single().SceneSlot;

                await first.Store.ReleaseOwnerAsync(first.Session.Id, default);
            }

            // Session 2: cold SQLite reopen, login to TownReady, then send C35 through LocalEntryModule with Client110Bridge=true.
            await using var resumed = await HostHarness.ReconnectExistingAsync(dbPath, drops: drops);
            Check.True(resumed.Character.Gameplay.DungeonCheckpoint is not null, "Cold SQLite must retain DungeonCheckpoint");

            var (c35Result, c35Sent) = await resumed.SendAsync(35, BuildPositionBody(84, 249, 5), seq: 20);
            Check.Equal("LocalEntryPositionSaved", c35Result.Outcome);

            // Must emit strictly 110CN recovery sequence (no ACK16, 44B N27, 188B N14(list=3), 41B N28, 110CN N29, 11B N36).
            Check.True(c35Sent.All(p => !(p.Class == 1 && p.Opcode == 16)), "Recovery must not fabricate ACK16");
            var n27 = c35Sent.Single(p => p.Class == 0 && p.Opcode == 27).Body;
            Check.Equal(44, n27.Length);
            Check.True(n27.All(b => b == 0), "Recovered N27 must be 110CN 44 zero bytes (never 100-cap 47B)");

            var n28 = c35Sent.Single(p => p.Class == 0 && p.Opcode == 28).Body;
            Check.Equal(41, n28.Length); // Never 100-cap 36B
            Check.Equal(OrdinaryDungeonId, BinaryPrimitives.ReadUInt32LittleEndian(n28.AsSpan(0, 4)));

            var n29 = c35Sent.Single(p => p.Class == 0 && p.Opcode == 29).Body;
            Check.Equal(41 + 22, n29.Length);
            Check.Bytes(Client110DungeonPackets.DefaultRoomExtension.ToArray(), n29.AsSpan(13, 18).ToArray());
            Check.Equal((byte)0xFF, n29[37 + 16]); // 110CN 22B spawn sentinel

            var wornN14 = c35Sent.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 3).Body;
            Check.Equal(3 + 15 * 188, wornN14.Length);
            Check.Equal(20u, BinaryPrimitives.ReadUInt32LittleEndian(wornN14.AsSpan(3 + 2, 4)));

            var n36 = c35Sent.Single(p => p.Class == 0 && p.Opcode == 36).Body;
            Check.Equal(11, n36.Length);
            Check.Equal(originalRunId, resumed.Run.RunId);
            Check.Equal(fatigueBeforeDisconnect, resumed.Character.Gameplay.Progression.Fatigue);

            // Follow-up C37 must recover the uncollected ground drop using 110CN 200B/item N38 (9 + 200*1 = 209B).
            var (loadRes, loadSent) = await resumed.SendAsync(37, new byte[8], seq: 21);
            Check.Equal("LocalDungeonLoaded", loadRes.Outcome);
            var n38 = loadSent.Single(p => p.Class == 0 && p.Opcode == 38).Body;
            Check.Equal(Client110DungeonPackets.EmptyDropBytes + 200, n38.Length);
            Check.Equal(droppedObjectKey, BinaryPrimitives.ReadUInt32LittleEndian(n38.AsSpan(4, 4)));
        }
        finally
        {
            TryDeleteFile(dbPath);
        }
    }

    // -------------------------------------------------------------------------
    // Case 3 (P0-4): In-Dungeon Equipment Durability Loss (C48 1B & 8B padded -> 191B N14(list=3))
    // -------------------------------------------------------------------------

    private static async Task InDungeonDurabilityLossC48Syncs188ByteWornN14()
    {
        await using var host = await HostHarness.CreateAsync(seed: async (store, account, assets) =>
        {
            var granted = LocalAssetMutations.PlanChange(
                account,
                assets,
                [],
                [
                    new LocalAssetGrant(EquipmentRepairTests.Template(20), 1, new LocalItemAttributes(123, 45)),
                    new LocalAssetGrant(EquipmentRepairTests.Template(30), 1, new LocalItemAttributes(456, 50))
                ],
                new LocalWalletChange());
            using (var w1 = await store.PrepareGameplayChangeAsync(account, assets, account.Selected!, granted, default))
            {
                w1.Commit();
                account = w1.ProposedAccount;
                assets = w1.ProposedAssets;
            }
            var worn = LocalItemRules.WithItems(
                assets,
                LocalItemRules.All(assets).Select(r => r.Template.TemplateId switch
                {
                    20 => r with { Location = 3, Slot = 12 },
                    30 => r with { Location = 3, Slot = 14 },
                    _ => r
                }));
            using (var w2 = await store.PrepareAssetsAsync(account, assets, worn, default))
            {
                w2.Commit();
                account = w2.ProposedAccount;
                assets = w2.ProposedAssets;
            }
            return (account, assets);
        });

        await host.EnterAndLoadAsync(OrdinaryDungeonId);

        // 1) Native 1B C48 for weapon slot 12 -> 191B N14(list=3), durability 45 -> 44, no ACK48.
        var (res1, sent1) = await host.SendAsync(48, [12], seq: 10);
        Check.Equal("LocalEquipmentDurabilityApplied", res1.Outcome);
        Check.Equal(1, sent1.Count);
        Check.Equal((byte)0, sent1[0].Class);
        Check.Equal((ushort)14, sent1[0].Opcode);
        Check.Equal(3 + 188, sent1[0].Body.Length);
        Check.Equal((byte)3, sent1[0].Body[0]);
        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(sent1[0].Body.AsSpan(1, 2)));
        Check.Equal((ushort)12, BinaryPrimitives.ReadUInt16LittleEndian(sent1[0].Body.AsSpan(3, 2)));
        Check.Equal(20u, BinaryPrimitives.ReadUInt32LittleEndian(sent1[0].Body.AsSpan(5, 4)));
        Check.Equal((ushort)44, BinaryPrimitives.ReadUInt16LittleEndian(sent1[0].Body.AsSpan(3 + 11, 2)));
        Check.True(sent1[0].Body.AsSpan(3 + 153, 35).IndexOfAnyExcept((byte)0) < 0, "C48 N14 188B tail must be zero");

        // 2) Un-trimmed 8B zero-padded C48 (slot 48%14=6, BlockSize=8) for armor slot 14 -> durability 50 -> 49.
        byte[] paddedSlot14 = [14, 0, 0, 0, 0, 0, 0, 0];
        var (res2, sent2) = await host.SendAsync(48, paddedSlot14, seq: 11);
        Check.Equal("LocalEquipmentDurabilityApplied", res2.Outcome);
        Check.Equal(1, sent2.Count);
        Check.Equal((byte)0, sent2[0].Class);
        Check.Equal((ushort)14, sent2[0].Opcode);
        Check.Equal(3 + 188, sent2[0].Body.Length);
        Check.Equal((ushort)14, BinaryPrimitives.ReadUInt16LittleEndian(sent2[0].Body.AsSpan(3, 2)));
        Check.Equal((ushort)49, BinaryPrimitives.ReadUInt16LittleEndian(sent2[0].Body.AsSpan(3 + 11, 2)));

        // 3) Empty worn slot 15 -> rejected quietly without disconnecting or emitting frames.
        var (res3, sent3) = await host.SendAsync(48, [15], seq: 12);
        Check.Equal("LocalEquipmentDurabilityRejected", res3.Outcome);
        Check.Equal(0, sent3.Count);
    }

    // -------------------------------------------------------------------------
    // Case 4 (P0-5): C23 8B Gold Repair + 8B Trailing-Zero Automatic Repair (10B ACK23 + 188B N13 + 188B N14)
    // -------------------------------------------------------------------------

    private static async Task AutomaticRepair8ByteAndGoldRepairC23Sync10ByteAck188N13N14()
    {
        var now = DateTimeOffset.UtcNow;
        var repairCatalog = new TestCommerceCatalog(town: 38);

        // Part A: Ordinary 8B gold repair (mode=0) at town (38, 0) deducts gold (1000 -> 845) and emits 10B ACK23 + 188B N13 + 188B N14(list=3).
        await using (var goldHost = await HostHarness.CreateAsync(
            enterGateArea: false,
            commerce: repairCatalog,
            now: () => now,
            seed: async (store, account, assets) =>
            {
                var granted = LocalAssetMutations.PlanChange(
                    account,
                    assets,
                    [],
                    [
                        new LocalAssetGrant(EquipmentRepairTests.Template(20), 1, new LocalItemAttributes(123, 10)),
                        new LocalAssetGrant(EquipmentRepairTests.Template(30), 1, new LocalItemAttributes(456, 10))
                    ],
                    new LocalWalletChange(Gold: 1000));
                using (var w1 = await store.PrepareGameplayChangeAsync(account, assets, account.Selected!, granted, default))
                {
                    w1.Commit();
                    account = w1.ProposedAccount;
                    assets = w1.ProposedAssets;
                }
                var worn = LocalItemRules.WithItems(
                    assets,
                    LocalItemRules.All(assets).Select(r => r.Template.TemplateId == 30 ? r with { Location = 3, Slot = 14 } : r));
                using (var w2 = await store.PrepareAssetsAsync(account, assets, worn, default))
                {
                    w2.Commit();
                    account = w2.ProposedAccount;
                    assets = w2.ProposedAssets;
                }
                return (account, assets);
            }))
        {
            // Repair-all 8B C23: list=0, slot=0xFFFF, npc=0xFFFF, mode=0, quick=0
            byte[] repairAll8 = Convert.FromHexString("00FFFFFFFF000000");
            var (goldRes, goldSent) = await goldHost.SendAsync(23, repairAll8, seq: 10);
            Check.Equal("LocalCommerceEquipmentRepaired", goldRes.Outcome);
            Check.True(goldSent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[]
            {
                (1, 23), (0, 14), (0, 14)
            }), "C23 gold repair must emit ACK23 and changed bag/worn rows");

            Check.Equal(10, goldSent[0].Body.Length);
            Check.Bytes(LocalEquipmentRepairPackets.Repaired(845u, 0, ushort.MaxValue), goldSent[0].Body);

            // Only the gold wallet and repaired bag weapon changed; coin stays intact.
            Check.Equal(3 + 2 * 188, goldSent[1].Body.Length);
            Check.Equal(845u, BinaryPrimitives.ReadUInt32LittleEndian(goldSent[1].Body.AsSpan(3 + 6, 4)));

            // N14(list=3): 15 worn slots * 188B, slot 14 restored to full durability 50
            Check.Equal(3 + 15 * 188, goldSent[2].Body.Length);
            Check.Equal((byte)3, goldSent[2].Body[0]);
            Check.Equal((ushort)50, BinaryPrimitives.ReadUInt16LittleEndian(goldSent[2].Body.AsSpan(3 + 2 * 188 + 11, 2)));

            // Without auto-repair contract, 110CN 8B auto-repair C23 returns 3B failure ACK23 [0,0,0] cleanly without disconnecting.
            byte[] autoRepair8 = Convert.FromHexString("00FFFFFFFF010000");
            var (noContractRes, noContractSent) = await goldHost.SendAsync(23, autoRepair8, seq: 11);
            Check.Equal("LocalAutomaticRepairRejected", noContractRes.Outcome);
            Check.Equal(1, noContractSent.Count);
            Check.Bytes([0, 0, 0], noContractSent[0].Body);
        }

        // Part B: With active Slot-6 automatic repair contract and 0-durability worn armor, 8B trailing-zero C23 repairs free.
        await using (var autoHost = await HostHarness.CreateAsync(
            enterGateArea: false,
            commerce: repairCatalog,
            now: () => now,
            seed: async (store, account, assets) =>
            {
                var seeded = LocalAssetMutations.PlanChange(
                    account,
                    assets,
                    [],
                    [
                        new LocalAssetGrant(EquipmentRepairTests.Template(30), 1, new LocalItemAttributes(123, 0)),
                        new LocalAssetGrant(EquipmentRepairTests.Template(20), 1, new LocalItemAttributes(99, 10))
                    ],
                    new LocalWalletChange(Gold: 500, Cera: 1000));
                using (var w1 = await store.PrepareGameplayChangeAsync(account, assets, account.Selected!, seeded, default))
                {
                    w1.Commit();
                    account = w1.ProposedAccount;
                    assets = w1.ProposedAssets;
                }
                var worn = LocalItemRules.WithItems(
                    assets,
                    LocalItemRules.All(assets).Select(r => r.Template.TemplateId == 30 ? r with { Location = 3, Slot = 14 } : r));
                using (var w2 = await store.PrepareAssetsAsync(account, assets, worn, default))
                {
                    w2.Commit();
                    account = w2.ProposedAccount;
                    assets = w2.ProposedAssets;
                }
                var purchase = new LocalPremiumPurchase([new LocalCashBuySelection(100817, 0, 255, 255)], now);
                var plan = LocalPremiumRules.Plan(account, assets, purchase, repairCatalog);
                using (var w3 = await store.PreparePremiumAsync(account, assets, plan, purchase, repairCatalog, default))
                {
                    w3.Commit();
                    account = w3.ProposedAccount;
                    assets = w3.ProposedAssets;
                }
                return (account, assets);
            }))
        {
            byte[] autoRepair8 = Convert.FromHexString("00FFFFFFFF010000");
            var (autoRes, autoSent) = await autoHost.SendAsync(23, autoRepair8, seq: 10);
            Check.Equal("LocalAutomaticRepairRepaired", autoRes.Outcome);
            Check.True(autoSent.Select(p => (p.Class, p.Opcode)).SequenceEqual(new (byte, ushort)[]
            {
                (1, 23), (0, 14), (0, 14)
            }), "110CN auto-repair must send only the repaired bag weapon and worn state");

            Check.Equal(10, autoSent[0].Body.Length);
            Check.Bytes(LocalEquipmentRepairPackets.Repaired(500u, 0, ushort.MaxValue), autoSent[0].Body);
            Check.Equal((byte)0, autoSent[1].Body[0]);
            Check.Equal(3 + 188, autoSent[1].Body.Length);
            Check.Equal((ushort)45, BinaryPrimitives.ReadUInt16LittleEndian(autoSent[1].Body.AsSpan(3 + 11, 2)));
            Check.Equal((byte)3, autoSent[2].Body[0]);
            Check.Equal(3 + 15 * 188, autoSent[2].Body.Length);
            Check.Equal((ushort)50, BinaryPrimitives.ReadUInt16LittleEndian(autoSent[2].Body.AsSpan(3 + 2 * 188 + 11, 2)));
            Check.Equal((byte)1, autoHost.Character.Gameplay.CharacterServices.Slot6);

            // Legacy 7B auto-repair body remains accepted cleanly (Unchanged since already full durability).
            byte[] autoRepair7 = Convert.FromHexString("00FFFFFFFF0100");
            var (unchangedRes, unchangedSent) = await autoHost.SendAsync(23, autoRepair7, seq: 11);
            Check.Equal("LocalAutomaticRepairUnchanged", unchangedRes.Outcome);
            Check.True(!unchangedSent.Any(p => p.Class == 0 && p.Opcode == 13), "Unchanged auto-repair must never rebuild the bag");
            Check.True(!unchangedSent.Any(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == 0), "Unchanged auto-repair must not resend ordinary rows");
            Check.Equal(10, unchangedSent[0].Body.Length);
            Check.Equal((byte)1, autoHost.Character.Gameplay.CharacterServices.Slot6);
        }
    }

    // -------------------------------------------------------------------------
    // Case 5 (P1): C897 Free HP/MP (76B/80B), C38 Silent (11B), C191 Serialized (N170), Wisdom N488 & Watcher Block
    // -------------------------------------------------------------------------

    private static async Task FreeHpMpRecoveryC897SilentC38SceneControlC191AndWatcherGuard()
    {
        var now = DateTimeOffset.UtcNow;
        var hpCatalog = new TestCommerceCatalog(town: 38);

        // Part A: Gate 182 lists Wisdom and Watcher, syncs the Watcher gauge and reports the Wisdom ticket shortage.
        await using (var gate182Host = await HostHarness.CreateAsync(initialArea: 4, now: () => now))
        {
            var (selRes, selSent) = await gate182Host.SendAsync(15, BuildSelectorBody(0), seq: 1);
            Check.Equal("LocalDungeonSelectorOpened", selRes.Outcome);
            Check.True(selSent.All(p => p.Opcode is not (2086 or 2087 or 2088)), "Watcher N2086/N2087/N2088 must never be sent on 110CN");

            var n5 = selSent.Single(p => p.Class == 0 && p.Opcode == 5).Body;
            Check.Equal(12, n5.Length);
            Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(n5.AsSpan(0, 2)));
            Check.Equal(LocalWisdomRules.Dungeon, BinaryPrimitives.ReadUInt32LittleEndian(n5.AsSpan(2, 4)));
            Check.Equal((byte)1, n5[6]);
            Check.Equal(LocalWatcherRules.Dungeon, BinaryPrimitives.ReadUInt32LittleEndian(n5.AsSpan(7, 4)));
            Check.Equal((byte)1, n5[11]);
            var gauge = selSent.Single(p => p.Class == 0 && p.Opcode == LocalWatcherPackets.GaugeOpcode110);
            Check.Bytes(new byte[4], gauge.Body);

            // Missing Time Guide Stones must emit N488 announcement.
            var n488 = selSent.Single(p => p.Class == 0 && p.Opcode == LocalServerNoticePackets.Opcode).Body;
            Check.Bytes(LocalDungeonFlow.WisdomTicketNotice(18), n488);

            // The fixture supplies no Watcher maze definition, so C16 must reject entry.
            var (watchRes, watchSent) = await gate182Host.SendAsync(16, BuildEnterBody(LocalWatcherRules.Dungeon), seq: 2);
            Check.Equal("LocalDungeonRejected", watchRes.Outcome);
            Check.Equal(1, watchSent.Count);
            Check.Bytes([0, 4, 0, 0], watchSent[0].Body);
        }

        // Part B: C897 without entitlement -> 4B ACK897 [0,0,0,0], C38(11B) silent observe, C191(2B) -> 4B N170.
        await using (var plainHost = await HostHarness.CreateAsync(now: () => now))
        {
            await plainHost.EnterAndLoadAsync(OrdinaryDungeonId);

            byte[] c897Body = BuildHpMpReport76();
            var (noEntitlementRes, noEntitlementSent) = await plainHost.SendAsync(897, c897Body, seq: 10);
            Check.Equal("LocalHpMpRecoveryRejected", noEntitlementRes.Outcome);
            Check.Equal(1, noEntitlementSent.Count);
            Check.Bytes([0, 0, 0, 0], noEntitlementSent[0].Body);

            // C38 (11B): silent observe, zero outbound frames, no disconnect.
            var (c38Res, c38Sent) = await plainHost.SendAsync(38, new byte[11], seq: 11);
            Check.Equal("Client110DungeonC38Observed", c38Res.Outcome);
            Check.Equal(0, c38Sent.Count);

            // C191 (2B scene control): wrapped by LocalSessionProjectionGate -> 4B N170.
            var (c191Res, c191Sent) = await plainHost.SendAsync(191, [1, 0], seq: 12);
            Check.Equal("LocalDungeonSceneControl", c191Res.Outcome);
            var n170 = c191Sent.Single(p => p.Class == 0 && p.Opcode == 170).Body;
            Check.Equal(4, n170.Length);
            Check.Bytes(LocalDungeonPackets.SceneControl(plainHost.Character.Id, 1, 0), n170);
        }

        // Part C: C897 with active Slot-4 HP/MP recovery contract -> 77B ACK897 (used=1) + HP/MP restored + 80B zero-padded replay.
        await using (var hpHost = await HostHarness.CreateAsync(
            commerce: hpCatalog,
            now: () => now,
            seed: async (store, account, assets) =>
            {
                var injured = account.Selected! with
                {
                    Gameplay = account.Selected!.Gameplay with
                    {
                        Progression = account.Selected.Gameplay.Progression with { Hp = 20, Mp = 15 }
                    }
                };
                var funded = LocalAssetMutations.PlanChange(account, assets, [], [], new LocalWalletChange(Cera: 500));
                using (var w1 = await store.PrepareGameplayChangeAsync(account, assets, injured, funded, default))
                {
                    w1.Commit();
                    account = w1.ProposedAccount;
                    assets = w1.ProposedAssets;
                }
                var buy = new LocalPremiumPurchase([new LocalCashBuySelection(100537, 0, 255, 255)], now);
                var plan = LocalPremiumRules.Plan(account, assets, buy, hpCatalog);
                using (var w2 = await store.PreparePremiumAsync(account, assets, plan, buy, hpCatalog, default))
                {
                    w2.Commit();
                    account = w2.ProposedAccount;
                    assets = w2.ProposedAssets;
                }
                return (account, assets);
            }))
        {
            await hpHost.EnterAndLoadAsync(OrdinaryDungeonId);
            Check.Equal(20u, hpHost.Character.Gameplay.Progression.Hp);
            Check.Equal(15u, hpHost.Character.Gameplay.Progression.Mp);

            var (recRes, recSent) = await hpHost.SendAsync(897, BuildHpMpReport76(), seq: 10);
            Check.Equal("LocalHpMpRecoveryRecovered", recRes.Outcome);
            Check.Equal(1, recSent.Count);
            Check.Equal((byte)1, recSent[0].Class);
            Check.Equal((ushort)897, recSent[0].Opcode);
            Check.Equal(77, recSent[0].Body.Length);
            Check.Equal((byte)1, recSent[0].Body[49]); // Slot 4 per-run used flag
            Check.Equal(100u, hpHost.Character.Gameplay.Progression.Hp);
            Check.Equal(80u, hpHost.Character.Gameplay.Progression.Mp);

            // Un-trimmed 80B zero-padded C897 (slot 897%14=1, BlockSize=8) replays cleanly with 77B snapshot.
            byte[] padded80 = new byte[80];
            BuildHpMpReport76().CopyTo(padded80, 0);
            var (replayRes, replaySent) = await hpHost.SendAsync(897, padded80, seq: 11);
            Check.Equal("LocalHpMpRecoveryReplay", replayRes.Outcome);
            Check.Equal(77, replaySent.Single().Body.Length);
        }
    }

    // -------------------------------------------------------------------------
    // Case 6 (Tier 1 & P1-5): Abaddon Tower C1701/1702/1703 + N1722/1772/1723/1724 & Special Rewards N1734/N537/N12(+4B)
    // -------------------------------------------------------------------------

    private static async Task AbaddonTowerAndSpecialRewardCountersFullChain()
    {
        var clock = new FixedTimeProvider(DateTimeOffset.Parse("2026-10-16T13:00:00Z"));

        // Part A: Abaddon Tower (Gate=100, dungeon 100000157) full clear + C1701/1702/1703 + N1722/1772/1723(84B)/1724(12B).
        await using (var abaddonHost = await HostHarness.CreateAsync(
            initialArea: 3, // Gate 100
            seed: async (store, account, assets) =>
            {
                var qualified = account.Selected! with
                {
                    Level = 100,
                    Gameplay = account.Selected!.Gameplay with
                    {
                        Quests = LocalQuestState.Empty with
                        {
                            Cleared = ImmutableDictionary<ushort, byte>.Empty.Add(6071, 1)
                        }
                    }
                };
                using var w = await store.PrepareGameplayChangeAsync(account, assets, qualified, assets, default);
                w.Commit();
                return (w.ProposedAccount, w.ProposedAssets);
            }))
        {
            var (selRes, selSent) = await abaddonHost.SendAsync(15, BuildSelectorBody(0), seq: 1);
            Check.Equal("LocalDungeonSelectorOpened", selRes.Outcome);
            Check.True(selSent.Any(p => p.Class == 0 && p.Opcode == 1722), "Abaddon selector must emit N1722");
            CheckAbaddonRank(selSent, abaddonHost.Character);
            Check.Equal(44, selSent.Single(p => p.Class == 0 && p.Opcode == 27).Body.Length);

            var (enterRes, enterSent) = await abaddonHost.SendAsync(16, BuildEnterBody(100000157), seq: 2);
            Check.Equal("LocalDungeonEntryStarted", enterRes.Outcome);
            Check.True(enterSent.Any(p => p.Class == 0 && p.Opcode == 1722), "Abaddon entry must emit N1722");
            CheckAbaddonRank(enterSent, abaddonHost.Character);
            Check.Equal(41, enterSent.Single(p => p.Class == 0 && p.Opcode == 28).Body.Length);

            Check.Equal("LocalDungeonLoaded", (await abaddonHost.SendAsync(37, new byte[8], seq: 3)).Result.Outcome);

            // C1701 (0B): start room timer.
            var (tRes, tSent) = await abaddonHost.SendAsync(1701, [], seq: 4);
            Check.Equal("LocalAbaddonStarted", tRes.Outcome);
            Check.Equal(0, tSent.Count);

            // C1703 (18B): monster HP report (monster code=1 in AbaddonTests room 0).
            ushort firstActor = LocalDungeonNavigation.ActorBase(abaddonHost.Run);
            byte[] hp18 = BuildAbaddonHp18(kind: 1, actor: firstActor, monsterCode: 1, hp: 500L);
            var (hpRes1, hpSent1) = await abaddonHost.SendAsync(1703, hp18, seq: 5);
            Check.Equal("LocalAbaddonHpObserved", hpRes1.Outcome);
            Check.Equal(0, hpSent1.Count);

            // Un-trimmed 32B zero-padded C1703 (slot 1703%14=9, BlockSize=16) also accepted cleanly.
            byte[] hp32 = new byte[32];
            BuildAbaddonHp18(kind: 1, actor: firstActor, monsterCode: 1, hp: 250L).CopyTo(hp32, 0);
            var (hpRes2, _) = await abaddonHost.SendAsync(1703, hp32, seq: 6);
            Check.Equal("LocalAbaddonHpObserved", hpRes2.Outcome);

            // Clear all 11 rooms of 100000157; track 84B N1723 mail reward notifications + 188B N13 refreshes.
            ushort seq = 10;
            int n1723Count = 0;
            var rooms = abaddonHost.Run.Definition!.Rooms.OrderBy(r => r.X).ToArray();
            for (int idx = 0; idx < rooms.Length; idx++)
            {
                var room = rooms[idx];
                if (idx > 0)
                {
                    Check.Equal("LocalDungeonRoomStarted", (await abaddonHost.SendAsync(45, BuildMoveRoom118(room.X, room.Y), seq++)).Result.Outcome);
                    Check.Equal("LocalDungeonLoaded", (await abaddonHost.SendAsync(37, new byte[8], seq++)).Result.Outcome);
                }
                ushort actor = LocalDungeonNavigation.ActorBase(abaddonHost.Run);
                var (killRes, killSent) = await abaddonHost.SendAsync(39, BuildMonsterDeath110(actor, abaddonHost.Character.Id), seq++);
                Check.Equal("LocalDungeonCombatAccepted", killRes.Outcome);

                foreach (var n1723 in killSent.Where(p => p.Class == 0 && p.Opcode == 1723))
                {
                    Check.Equal(84, n1723.Body.Length);
                    n1723Count++;
                    Check.True(killSent.Any(p => p.Class == 0 && p.Opcode == 13 && (p.Body.Length - 5) % 188 == 0),
                        "Abaddon floor mail must refresh 188B N13");
                }
            }
            Check.True(abaddonHost.Run.DungeonCleared, "All 11 Abaddon rooms must be cleared");
            Check.True(n1723Count >= 1, "Abaddon clear must emit at least one 84B N1723 floor reward notice");

            // Boss confirmation C117 + PlayResult C46 -> 277B N35 (no cards) + 11B N36 + 12B N1724 (clear times).
            ushort bossActor = LocalDungeonNavigation.ActorBase(abaddonHost.Run);
            Check.Equal("LocalDungeonSettlementEntered",
                (await abaddonHost.SendAsync(117, BuildBossConfirm39(abaddonHost.Character.Id, bossActor), seq++)).Result.Outcome);

            var (c46Res, c46Sent) = await abaddonHost.SendAsync(46, BuildPlayResult(rankPoint: 95, memberCount: 1), seq++);
            Check.Equal("LocalDungeonSettlementCompleted", c46Res.Outcome);
            Check.Equal(277, c46Sent.Single(p => p.Class == 0 && p.Opcode == 35).Body.Length);
            Check.Equal(11, c46Sent.Single(p => p.Class == 0 && p.Opcode == 36).Body.Length);
            Check.Equal(12, c46Sent.Single(p => p.Class == 0 && p.Opcode == 1724).Body.Length);

            // Exit to town, re-enter 100000157, start C1701 and submit C1702 (0B timeout) -> LocalAbaddonFailed.
            Check.Equal("LocalDungeonSettlementExited",
                (await abaddonHost.SendAsync(72, [1, 2, 1], seq++)).Result.Outcome);
            Check.Equal("LocalEntryPositionSaved",
                (await abaddonHost.SendAsync(35, BuildPositionBody(84, 249, 5), seq++)).Result.Outcome);
            Check.Equal("LocalDungeonSelectorOpened",
                (await abaddonHost.SendAsync(15, BuildSelectorBody(0), seq++)).Result.Outcome);
            Check.Equal("LocalDungeonEntryStarted",
                (await abaddonHost.SendAsync(16, BuildEnterBody(100000157), seq++)).Result.Outcome);
            Check.Equal("LocalDungeonLoaded",
                (await abaddonHost.SendAsync(37, new byte[8], seq++)).Result.Outcome);
            Check.Equal("LocalAbaddonStarted",
                (await abaddonHost.SendAsync(1701, [], seq++)).Result.Outcome);
            var (timeoutRes, timeoutSent) = await abaddonHost.SendAsync(1702, [], seq++);
            Check.Equal("LocalAbaddonFailed", timeoutRes.Outcome);
            Check.Equal(0, timeoutSent.Count);
        }

        static Dictionary<uint, byte> ReadSpecialRewardCounts(byte[] bytes)
        {
            var body = new PacketReader(bytes);
            byte count = body.U8();
            var counts = new Dictionary<uint, byte>(count);
            for (int index = 0; index < count; index++)
                counts.Add(body.U32(), body.U8());
            body.End();
            return counts;
        }

        static void CheckAbaddonRank(IReadOnlyList<WirePacket> packets, LocalCharacter character)
        {
            var progress = packets.Single(p => p.Class == 0 && p.Opcode == 1722);
            var rank = packets.Single(p => p.Class == 0 && p.Opcode == 1772);
            Check.Equal(progress.Sequence, rank.Sequence);
            var body = new PacketReader(rank.Body);
            Check.Equal((ushort)1, body.U16());
            Check.Equal(character.StorageSlot, body.U8());
            Check.Equal(character.Name, Encoding.ASCII.GetString(body.Block(30)));
            Check.Equal((byte)0, body.U8());
            Check.Equal((byte)0, body.U8());
            body.End();
        }

        // Part B: Ghent special rewards (N1734 + 110CN N12+4B) + Operation Hope N537 (6B).
        var specialCatalog = new TestGhentSpecialCatalog();
        var freeCardCatalog = new FixedCardCatalog(new LocalDungeonCardRewardPlan(
            "SyntheticFreeCard/v1", new string('B', 64), Gold: 100, Items: []));

        await using (var specialHost = await HostHarness.CreateAsync(
            initialArea: 2,
            cardRewards: freeCardCatalog,
            specialRewards: specialCatalog,
            timeProvider: clock))
        {
            // C15 on Gate=2 projects N1734 with Ghent (100000002) remaining = 6.
            var (selRes, selSent) = await specialHost.SendAsync(15, BuildSelectorBody(0), seq: 1);
            Check.Equal("LocalDungeonSelectorOpened", selRes.Outcome);
            var initialN1734 = selSent.Single(p => p.Class == 0 && p.Opcode == LocalDungeonSpecialRewardPackets.CountNotification).Body;
            var initialCounts = ReadSpecialRewardCounts(initialN1734);
            Check.Equal((byte)6, initialCounts[LocalDungeonSpecialRewardRules.Ghent]);
            Check.Equal((byte)1, initialCounts[100003325u]); // Gaebolg F4 remains in the full snapshot.

            // Enter Ghent (100000002), clear 2 rooms, settle to free card C71 -> N1734(5) + 110CN N12(+4B) + 188B N13.
            Check.Equal("LocalDungeonEntryStarted",
                (await specialHost.SendAsync(16, BuildEnterBody(LocalDungeonSpecialRewardRules.Ghent), seq: 2)).Result.Outcome);
            Check.Equal("LocalDungeonLoaded",
                (await specialHost.SendAsync(37, new byte[8], seq: 3)).Result.Outcome);

            ushort mob0 = LocalDungeonNavigation.ActorBase(specialHost.Run);
            Check.Equal("LocalDungeonCombatAccepted",
                (await specialHost.SendAsync(39, BuildMonsterDeath110(mob0, specialHost.Character.Id), seq: 4)).Result.Outcome);
            Check.Equal("LocalDungeonRoomStarted",
                (await specialHost.SendAsync(45, BuildMoveRoom118(1, 0), seq: 5)).Result.Outcome);
            Check.Equal("LocalDungeonLoaded",
                (await specialHost.SendAsync(37, new byte[8], seq: 6)).Result.Outcome);
            ushort boss = LocalDungeonNavigation.ActorBase(specialHost.Run);
            Check.Equal("LocalDungeonCombatAccepted",
                (await specialHost.SendAsync(39, BuildMonsterDeath110(boss, specialHost.Character.Id), seq: 7)).Result.Outcome);
            Check.Equal("LocalDungeonSettlementEntered",
                (await specialHost.SendAsync(117, BuildBossConfirm39(specialHost.Character.Id, boss), seq: 8)).Result.Outcome);
            Check.Equal("LocalDungeonSettlementCompleted",
                (await specialHost.SendAsync(46, BuildPlayResult(rankPoint: 92, memberCount: 1), seq: 9)).Result.Outcome);
            Check.Equal("LocalDungeonSettlementLayout",
                (await specialHost.SendAsync(70, [], seq: 10)).Result.Outcome);

            var (freeRes, freeSent) = await specialHost.SendAsync(71, [0], seq: 11);
            Check.Equal("LocalDungeonSettlementFreeCard", freeRes.Outcome);

            var afterN1734 = freeSent.Single(p => p.Class == 0 && p.Opcode == LocalDungeonSpecialRewardPackets.CountNotification).Body;
            var afterCounts = ReadSpecialRewardCounts(afterN1734);
            initialCounts[LocalDungeonSpecialRewardRules.Ghent] = 5;
            Check.True(initialCounts.OrderBy(row => row.Key).SequenceEqual(afterCounts.OrderBy(row => row.Key)),
                "Ghent settlement must decrement its count without dropping other dungeon rows from N1734");

            var n12 = freeSent.Single(p => p.Class == 0 && p.Opcode == LocalDungeonSpecialRewardPackets.MessageNotification).Body;
            byte[] expected110N12 = Client110DungeonPackets.SpecialRemainingMessageN12(LocalDungeonSpecialRewardRules.Ghent, 5);
            byte[] legacy100N12 = LocalDungeonSpecialRewardPackets.RemainingMessage(LocalDungeonSpecialRewardRules.Ghent, 5);
            Check.Bytes(expected110N12, n12);
            Check.Equal(legacy100N12.Length + 4, n12.Length);
            Check.Bytes([0, 0, 0, 0], n12.AsSpan(n12.Length - 4, 4).ToArray());

            var n13 = freeSent.Single(p => p.Class == 0 && p.Opcode == 13).Body;
            Check.Equal(0, (n13.Length - 5) % 188);
        }

        // Part C: Operation Hope Gate emits 6B N537 counter projection on C15 selector.
        await using (var hopeHost = await HostHarness.CreateAsync(initialArea: 5, timeProvider: clock))
        {
            var (hopeRes, hopeSent) = await hopeHost.SendAsync(15, BuildSelectorBody(0), seq: 1);
            Check.Equal("LocalDungeonSelectorOpened", hopeRes.Outcome);
            var n537 = hopeSent.Where(p => p.Class == 0 && p.Opcode == LocalEvildomWarPackets.CountersOpcode)
                .Select(p => p.Body)
                .Single(body => BinaryPrimitives.ReadUInt32LittleEndian(body) == LocalOperationHopeLayout.Dungeon);
            Check.Equal(6, n537.Length);
            Check.Bytes(LocalEvildomWarPackets.Counters(LocalOperationHopeLayout.Dungeon, 2, 6), n537);
        }
    }

    // -------------------------------------------------------------------------
    // Case 7 (P1 TcpServer): Real 110CN Encrypted TCP Connection Coalesced Batch C43 Ground Pickup
    // -------------------------------------------------------------------------

    private static async Task TcpServerClient110EncryptedBatchC43GroundPickup()
    {
        string dbPath = CreateTempDbPath("m8-tcp-c43");
        try
        {
            var store = new SqliteStateStore(dbPath);
            await store.InitializeLocalEntryAsync(default);

            var drops = new FixedDropCatalog(
                new LocalDungeonDropReward(1234),
                new LocalDungeonDropReward(0, MaterialTemplate) { StackCount = 5 });
            var towns = new TcpPickupTowns();
            var dungeons = new TestDungeons();
            var quests = new LocalGameplayRulesTests.QuestCatalog();
            var templates = new TestTemplates();

            // Pre-create one character cleanly via real LocalEntryExecutor so TCP session directly logs in, selects & enters.
            await using (var seedSession = new GameSession(16, new LocalEntryExecutor(store, templates, towns, quests)))
            {
                foreach (var cmd in new SessionCommand[]
                {
                    new LocalLoginCommand(),
                    new LocalListCommand(),
                    new LocalCreateCommand(0, "M8TCP", 0, CompleteOpening: true)
                })
                {
                    await seedSession.SubmitAsync(cmd);
                }
                await store.ReleaseOwnerAsync(seedSession.Id, default);
            }

            TcpServer? serverRef = null;
            byte[] channelScript = Encoding.ASCII.GetBytes("[server]\n0\n19 `#ch.19` 22 `local` 0 0 0 0 0 0 0 0 0 0 0 ``\n[/server]\n");
            using var entryModule = new LocalEntryModule(store, channelScript, () => serverRef!.GamePort);
            var routes = new RouteRegistry(Client110DungeonModule.Routes(entryModule.Routes(), quests));

            GameSession? activeSession = null;
            var options = new ServerOptions
            {
                Address = "127.0.0.1",
                AdvertisedAddress = "127.0.0.2",
                Client110BridgeEnabled = true,
                ChannelPort = 0,
                GamePort = 0
            };

            await using var tcp = new TcpServer(
                options,
                routes,
                new NoopDiagnosticSink(),
                NullLogger.Instance,
                () =>
                {
                    ICommandExecutor exec = new LocalEntryExecutor(store, templates, towns, quests);
                    exec = new LocalDungeonExecutor(store, towns, dungeons, exec, store, quests, clientDelegatedCombat: true);
                    exec = new LocalDungeonCombatExecutor(store, quests, new LocalGameplayRulesTests.ProgressionCatalog(),
                        new FixedExperienceCatalog(), exec, enabled: true, drops: drops);
                    exec = new LocalDungeonPickupExecutor(store, exec);
                    exec = new LocalAssetsExecutor(store, exec);
                    exec = new LocalRevivalExecutor(store, exec);
                    exec = new LocalDungeonSettlementExecutor(store, store, exec);
                    activeSession = new GameSession(16, exec);
                    return activeSession;
                },
                entryModule,
                nativeChannelInformation: true);

            serverRef = tcp;
            await tcp.StartAsync();

            using (var sock = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                await sock.ConnectAsync(IPAddress.Parse("127.0.0.2"), tcp.GamePort);

                // Extract 334B 110CN key material from encrypted N1.
                var n1 = await Read110GameFrameAsync(sock);
                Check.Equal((byte)0, n1.Class);
                Check.Equal((ushort)1, n1.Opcode);
                Check.True(Client110PacketCodec.TryExtractN1CodecMaterial(
                    Client110PacketCrypto.DecryptN1(n1.EncryptedBody), out byte[] material), "Extract 110CN N1 codec material");
                using var crypto = new Client110PacketCrypto(material);
                ushort seq = 1;

                async Task<(byte Class, ushort Opcode, byte[] Plain)> ReadDecAsync()
                {
                    var f = await Read110GameFrameAsync(sock);
                    Check.Equal(PacketCodec.Checksum(f.EncryptedBody), f.Crc);
                    byte[] dec = f.EncryptedBody.Length == 0 ? [] : crypto.Decrypt(f.Opcode, f.EncryptedBody);
                    if (f.Compressed && dec.Length > 0)
                        dec = Compression.Expand(dec);
                    return (f.Class, f.Opcode, dec);
                }

                async Task<(byte Class, ushort Opcode, byte[] Plain)> ReadUntilAsync(byte expectedClass, ushort expectedOpcode)
                {
                    for (int i = 0; i < 64; i++)
                    {
                        var frame = await ReadDecAsync();
                        if (frame.Class == expectedClass && frame.Opcode == expectedOpcode)
                            return frame;
                    }
                    throw new InvalidDataException($"Timed out waiting for 110CN frame ({expectedClass}, {expectedOpcode})");
                }

                // Login -> Roster -> Select(0) -> TownSync (Seria room mapped directly to Gate 2 in TcpPickupTowns).
                await SendAllAsync(sock, Client110PacketCodec.EncodeGameC2S(1, 1, seq++, [1, 2, 3, 4], crypto));
                await ReadUntilAsync(1, 1);

                await SendAllAsync(sock, Client110PacketCodec.EncodeGameC2S(1, 8, seq++, [255, 255, 2], crypto));
                await ReadUntilAsync(0, 2);

                await SendAllAsync(sock, Client110PacketCodec.EncodeGameC2S(1, 4, seq++, [0, 0], crypto));
                await ReadUntilAsync(0, 1378);

                await SendAllAsync(sock, Client110PacketCodec.EncodeGameC2S(1, 120, seq++, [], crypto));
                await ReadUntilAsync(0, 24);
                await SendAllAsync(sock, Client110PacketCodec.EncodeGameC2S(1, 120, seq++, [], crypto));
                await ReadUntilAsync(0, 2);

                // Selector -> Enter -> Load -> Kill room-0 mob to spawn 2 ground drops (gold + material).
                await SendAllAsync(sock, Client110PacketCodec.EncodeGameC2S(1, 15, seq++, BuildSelectorBody(0), crypto));
                await ReadUntilAsync(0, 27);

                await SendAllAsync(sock, Client110PacketCodec.EncodeGameC2S(1, 16, seq++, BuildEnterBody(OrdinaryDungeonId), crypto));
                await ReadUntilAsync(0, 120);

                await SendAllAsync(sock, Client110PacketCodec.EncodeGameC2S(1, 37, seq++, new byte[8], crypto));
                await ReadUntilAsync(0, 3);

                var run = activeSession!.Snapshot.Get<LocalDungeonState>()!;
                var character = activeSession.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
                ushort mobActor = LocalDungeonNavigation.ActorBase(run);
                await SendAllAsync(sock, Client110PacketCodec.EncodeGameC2S(1, 39, seq++, BuildMonsterDeath110(mobActor, character.Id), crypto));
                await ReadUntilAsync(0, 38);

                var afterKillRun = activeSession.Snapshot.Get<LocalDungeonState>()!;
                var dropKeys = afterKillRun.GroundDrops.Values.OrderBy(d => d.SceneSlot).Select(d => d.ObjectKey).ToArray();
                Check.Equal(2, dropKeys.Length);

                // Send TWO encrypted 110CN C43 frames back-to-back in a single TCP write to hit TcpServer.cs batch pickup decode!
                byte[] frame1 = Client110PacketCodec.EncodeGameC2S(1, 43, seq++, BuildPickup20(dropKeys[0]), crypto);
                byte[] frame2 = Client110PacketCodec.EncodeGameC2S(1, 43, seq++, BuildPickup20(dropKeys[1]), crypto);
                byte[] coalesced = new byte[frame1.Length + frame2.Length];
                frame1.CopyTo(coalesced, 0);
                frame2.CopyTo(coalesced, frame1.Length);
                await SendAllAsync(sock, coalesced);

                int ack43Count = 0;
                int n39Count = 0;
                int n14Count = 0;
                for (int i = 0; i < 16 && (ack43Count < 2 || n39Count < 2 || n14Count < 2); i++)
                {
                    var f = await ReadDecAsync();
                    if (f.Class == 1 && f.Opcode == 43)
                    {
                        Check.Equal((byte)1, f.Plain[0]);
                        ack43Count++;
                    }
                    else if (f.Class == 0 && f.Opcode == 39)
                    {
                        n39Count++;
                    }
                    else if (f.Class == 0 && f.Opcode == 14)
                    {
                        Check.Equal((byte)0, f.Plain[0]);
                        Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(f.Plain.AsSpan(1, 2)));
                        n14Count++;
                    }
                }

                Check.Equal(2, ack43Count);
                Check.Equal(2, n39Count);
                Check.Equal(2, n14Count);

                var finalAssets = activeSession.Snapshot.Get<LocalAssetsSnapshot>()!;
                Check.Equal(1234L, finalAssets.Gold);
                Check.Equal(5u, LocalItemRules.All(finalAssets).Single(i => i.Template.TemplateId == 121).Count);
            }
        }
        finally
        {
            TryDeleteFile(dbPath);
        }
    }

    // -------------------------------------------------------------------------
    // Wire Packet Builders (110CN Native Vectors)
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

    private static byte[] BuildHpMpReport76()
    {
        byte[] body = new byte[76];
        body[0] = 1; // action = 1
        body[2] = 4; // slot = 4 (free HP/MP recovery)
        return body;
    }

    private static byte[] BuildAbaddonHp18(ushort kind, uint actor, uint monsterCode, long hp)
    {
        byte[] body = new byte[18];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(0, 2), kind);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2, 4), actor);
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(6, 4), monsterCode);
        BinaryPrimitives.WriteInt64LittleEndian(body.AsSpan(10, 8), hp);
        return body;
    }

    // -------------------------------------------------------------------------
    // TCP 110CN Socket Helpers
    // -------------------------------------------------------------------------

    private static async Task SendAllAsync(Socket socket, byte[] bytes)
    {
        int sent = 0;
        while (sent < bytes.Length)
        {
            int n = await socket.SendAsync(bytes.AsMemory(sent), SocketFlags.None);
            if (n <= 0)
                throw new IOException("110CN test socket closed during send");
            sent += n;
        }
    }

    private static async Task<byte[]> ReadExactAsync(Socket socket, int length)
    {
        byte[] buf = new byte[length];
        int read = 0;
        while (read < length)
        {
            int n = await socket.ReceiveAsync(buf.AsMemory(read), SocketFlags.None);
            if (n <= 0)
                throw new IOException("110CN test socket closed during receive");
            read += n;
        }
        return buf;
    }

    internal static async Task<(byte Class, ushort Opcode, uint Crc, bool Compressed, byte[] EncryptedBody)> Read110GameFrameAsync(Socket socket)
    {
        byte[] header = await ReadExactAsync(socket, Client110PacketCodec.S2CHeaderSize);
        byte cls = header[0];
        ushort opcode = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(1, 2));
        int totalLen = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(3, 4));
        uint crc = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(11, 4));
        bool compressed = header[15] != 0;
        int bodyLen = totalLen - Client110PacketCodec.S2CHeaderSize;
        byte[] body = bodyLen > 0 ? await ReadExactAsync(socket, bodyLen) : [];
        return (cls, opcode, crc, compressed, body);
    }

    private static string CreateTempDbPath(string prefix)
    {
        string workDir = string.IsNullOrEmpty(Program.Work) ? Path.GetTempPath() : Program.Work;
        Directory.CreateDirectory(workDir);
        return Path.Combine(workDir, $"client110-{prefix}-{Guid.NewGuid():N}.sqlite");
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // Best-effort cleanup.
        }
    }

    // -------------------------------------------------------------------------
    // Isolated Synthetic Catalogs & End-to-End SQLite Harness
    // -------------------------------------------------------------------------

    private sealed class NoopDiagnosticSink : IDiagnosticSink
    {
        public ValueTask RecordAsync(FrameTrace trace, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class TestTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => town == 38 && area == 1;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y)
            => town == 38 && area <= 5 && x < 1000 && y < 1000;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level)
            => from.Town == 38 && to.Town == 38 && to.Area <= 5;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level)
            => IsRoom(town, area) ? new(38, 0, 699, 284, 5) : null;
        public int? DungeonGate(ushort town, ushort area) => (town, area) switch
        {
            (38, 2) => OrdinaryGate,
            (38, 3) => LocalAbaddonRules.Gate,
            (38, 4) => WisdomWatcherGate,
            (38, 5) => OperationHopeGate,
            _ => null
        };
    }

    private sealed class TcpPickupTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town, ushort area) => town == 38 && area == 1;
        public bool AllowsPosition(ushort town, ushort area, byte level, ushort x, ushort y) => town == 38 && x < 1000 && y < 1000;
        public bool AllowsTransition(LocalTownPoint from, LocalTownPoint to, byte level) => from.Town == 38 && to.Town == 38;
        public LocalTownPoint? RoomExit(ushort town, ushort area, byte level) => IsRoom(town, area) ? new(38, 0, 699, 284, 5) : null;
        public int? DungeonGate(ushort town, ushort area) => town == 38 && area is 1 or 2 ? OrdinaryGate : null;
    }

    private sealed class TestDungeons : ILocalDungeonCatalog
    {
        private readonly LocalDungeonDefinition _ordinary;
        private readonly LocalDungeonDefinition _ghent;
        private readonly LocalDungeonDefinition _wisdom;
        private readonly LocalDungeonDefinition _hope;
        private readonly LocalDungeonCatalog _abaddon = AbaddonTests.Catalog();

        public TestDungeons()
        {
            var start = new LocalDungeonRoom(0, 0, 100, [new LocalDungeonMonster(1001, 5, 0)]);
            var boss = new LocalDungeonRoom(1, 0, 101, [new LocalDungeonMonster(2001, 5, 3)]);
            _ordinary = new LocalDungeonDefinition(OrdinaryDungeonId, 1, 0, 1, 0, start)
            {
                Rooms = [start, boss],
                ResourceHash = ResourceHash,
                ExperienceMultiplier = 1m
            };
            _ghent = _ordinary with { Id = LocalDungeonSpecialRewardRules.Ghent };
            _wisdom = _ordinary with
            {
                Id = LocalWisdomRules.Dungeon,
                EntryTicketCount = 18
            };
            _hope = _ordinary with
            {
                Id = LocalOperationHopeLayout.Dungeon,
                OperationHopeQuota = new LocalOperationHopeQuota(Daily: 2, Weekly: 6, ResetDay: DayOfWeek.Monday)
            };
        }

        public ImmutableArray<uint> Available(int gate, byte level) => gate switch
        {
            OrdinaryGate => [OrdinaryDungeonId, LocalDungeonSpecialRewardRules.Ghent],
            LocalAbaddonRules.Gate => LocalAbaddonRules.Ids,
            WisdomWatcherGate => [LocalWisdomRules.Dungeon, LocalWatcherRules.Dungeon],
            OperationHopeGate => [LocalOperationHopeLayout.Dungeon],
            _ => []
        };

        public ImmutableArray<uint> AvailableForCharacter(int gate, LocalCharacter character)
            => gate == LocalAbaddonRules.Gate
                ? _abaddon.AvailableForCharacter(gate, character)
                : Available(gate, character.Level);

        public LocalDungeonDefinition? Get(int gate, uint id, byte level) => (gate, id) switch
        {
            (OrdinaryGate, OrdinaryDungeonId) => _ordinary,
            (OrdinaryGate, LocalDungeonSpecialRewardRules.Ghent) => _ghent,
            (WisdomWatcherGate, LocalWisdomRules.Dungeon) => _wisdom,
            (OperationHopeGate, LocalOperationHopeLayout.Dungeon) => _hope,
            (LocalAbaddonRules.Gate, _) => _abaddon.Get(gate, id, level),
            _ => null
        };

        public LocalDungeonDefinition? GetForCharacter(
            int gate, uint id, LocalCharacter character, uint questHint, ImmutableArray<ushort> eligibleQuests)
            => gate == LocalAbaddonRules.Gate
                ? _abaddon.GetForCharacter(gate, id, character, questHint, eligibleQuests)
                : Get(gate, id, character.Level);
    }

    private sealed class TestTemplates : ILocalCharacterTemplates
    {
        private readonly LocalEntryTests.SyntheticTemplates _base = new();

        public LocalCharacterTemplate? Get(byte job)
        {
            if (_base.Get(job) is not { } template)
                return null;
            return template with
            {
                Gameplay = new LocalGameplayProfile(
                    [new LocalLearnedSkill(12, 1, 0)],
                    new LocalProgressionState(0, 13, 2, 0, 156, 156, LocalProgressionRules.DayKey(DateTimeOffset.UtcNow), 100, 80),
                    LocalQuestState.Empty,
                    Initialized: true)
            };
        }
    }

    private sealed class TestItemTemplates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template) => template switch
        {
            20 or 30 => EquipmentRepairTests.Template(template),
            121 => MaterialTemplate,
            _ => null
        };
    }

    private sealed class TestCommerceCatalog(ushort town) : ILocalCommerceCatalog
    {
        private readonly EquipmentRepairTests.Catalog _repair = new(town);

        public int QuickRepairPercent => _repair.QuickRepairPercent;
        public void RequireNpc(LocalCharacter character, uint npc) => _repair.RequireNpc(character, npc);
        public void RequireRepair(LocalCharacter character, uint sourceContext) => _repair.RequireRepair(character, sourceContext);
        public LocalEquipmentRepairDefinition? FindRepair(uint id) => _repair.FindRepair(id);

        public LocalCashOffer ResolveCash(LocalCharacter character, uint id) => id switch
        {
            100817 => new LocalCashOffer(id, 2682205, 1, 200)
            {
                Premium = new LocalPremiumOffer(106, 604800, LocalCharacterServiceRules.AutoRepairHash)
            },
            100537 => new LocalCashOffer(id, 2681929, 1, 160)
            {
                Premium = new LocalPremiumOffer(104, 604800, LocalHpMpRecoveryService.SourceHash)
            },
            _ => throw new InvalidDataException($"Unsupported synthetic cash offer {id}")
        };

        public LocalNpcOffer ResolveNpc(LocalCharacter c, uint npc, uint shop, uint id) => throw new InvalidDataException();
        public uint SalePrice(uint id) => throw new InvalidDataException();
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint id, Random? random = null) => throw new InvalidDataException();
    }

    private sealed class TestGhentSpecialCatalog : ILocalDungeonSpecialRewardCatalog
    {
        public byte GhentDailyLimit => 6;
        public ImmutableArray<LocalDungeonSpecialRewardLimit> DailyLimits => [new(LocalDungeonSpecialRewardRules.Ghent, GhentDailyLimit)];

        public LocalDungeonSpecialRewardPlan? Plan(
            LocalAccountSnapshot account,
            LocalAssetsSnapshot assets,
            LocalDungeonState run,
            DateTimeOffset now)
        {
            if (run.Definition?.Id != LocalDungeonSpecialRewardRules.Ghent)
                return null;
            long day = LocalProgressionRules.DayKey(now);
            byte used = LocalDungeonSpecialRewardRules.Used(assets, day, LocalDungeonSpecialRewardRules.Ghent);
            byte limit = LocalDungeonSpecialRewardCredits.Limit(assets, day, GhentDailyLimit, LocalDungeonSpecialRewardRules.Ghent);
            if (used >= limit)
                return new LocalDungeonSpecialRewardPlan(
                    LocalDungeonSpecialRewardRules.PolicyFor(LocalDungeonSpecialRewardRules.Ghent),
                    new string('E', 64), day, limit, 0, 0, []);

            var mat1 = new LocalItemTemplate(10313056, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 9999999, 0, 1, ushort.MaxValue, new string('D', 64));
            var mat2 = new LocalItemTemplate(490023243, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 9999999, 0, 1, ushort.MaxValue, new string('D', 64));
            var grant1 = LocalGiftBoxRules.Grant(mat1, 22u, now);
            var grant2 = LocalGiftBoxRules.Grant(mat2, 23u, now);
            return new LocalDungeonSpecialRewardPlan(
                LocalDungeonSpecialRewardRules.PolicyFor(LocalDungeonSpecialRewardRules.Ghent),
                new string('E', 64),
                day,
                limit,
                checked((byte)(used + 1)),
                10313357u,
                [
                    new LocalDungeonSpecialItemReward(grant1.Template, grant1.Count, grant1.Attributes, grant1.Raw119, []),
                    new LocalDungeonSpecialItemReward(grant2.Template, grant2.Count, grant2.Attributes, grant2.Raw119, [])
                ]);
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
        private readonly bool _deleteDbOnDispose;
        private readonly LocalEntryModule _entryModule;

        public SqliteStateStore Store { get; }
        public GameSession Session { get; }
        public RouteRegistry Registry { get; }
        public LocalAccountSnapshot Account => Session.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalCharacter Character => Account.Selected!;
        public LocalDungeonState Run => Session.Snapshot.Get<LocalDungeonState>()!;

        private HostHarness(
            string dbPath,
            bool deleteDbOnDispose,
            SqliteStateStore store,
            LocalEntryModule entryModule,
            GameSession session,
            RouteRegistry registry)
        {
            _dbPath = dbPath;
            _deleteDbOnDispose = deleteDbOnDispose;
            Store = store;
            _entryModule = entryModule;
            Session = session;
            Registry = registry;
        }

        public static async Task<HostHarness> CreateAsync(
            string? dbPath = null,
            bool deleteDbOnDispose = true,
            bool enterGateArea = true,
            ushort initialArea = 2,
            ILocalDungeonDropCatalog? drops = null,
            ILocalDungeonCardRewardCatalog? cardRewards = null,
            ILocalDungeonSpecialRewardCatalog? specialRewards = null,
            ILocalCommerceCatalog? commerce = null,
            Func<DateTimeOffset>? now = null,
            TimeProvider? timeProvider = null,
            Func<SqliteStateStore, LocalAccountSnapshot, LocalAssetsSnapshot, Task<(LocalAccountSnapshot, LocalAssetsSnapshot)>>? seed = null)
        {
            string actualPath = dbPath ?? CreateTempDbPath("m8-host");
            var store = new SqliteStateStore(actualPath);
            await store.InitializeLocalEntryAsync(default);

            var towns = new TestTowns();
            var quests = new LocalGameplayRulesTests.QuestCatalog();
            var templates = new TestTemplates();

            // Bootstrap account + character + optional durable SQLite seeding, then release owner for clean cold session login.
            await using (var bootstrap = new GameSession(16, new LocalEntryExecutor(store, templates, towns, quests)))
            {
                foreach (var (command, expected) in new (SessionCommand, string)[]
                {
                    (new LocalLoginCommand(), "LoggedIn"),
                    (new LocalListCommand(), "List"),
                    (new LocalCreateCommand(0, "M8HERO", 0, CompleteOpening: true), "Created"),
                    (new LocalSelectCommand(0), "Selected"),
                    (new LocalTownSyncCommand(), "TownLoading"),
                    (new LocalTownSyncCommand(), "TownReady")
                })
                {
                    Check.Equal(expected, (await bootstrap.SubmitAsync(command)).Status);
                }

                if (seed is not null)
                {
                    var account = bootstrap.Snapshot.Get<LocalAccountSnapshot>()!;
                    var assets = await store.ReadAssetsAsync(account, default);
                    _ = await seed(store, account, assets);
                }

                await store.ReleaseOwnerAsync(bootstrap.Id, default);
            }

            return await OpenSessionAsync(
                actualPath,
                deleteDbOnDispose,
                enterGateArea,
                initialArea,
                drops,
                cardRewards,
                specialRewards,
                commerce,
                now,
                timeProvider);
        }

        public static Task<HostHarness> ReconnectExistingAsync(
            string dbPath,
            ILocalDungeonDropCatalog? drops = null,
            ILocalDungeonCardRewardCatalog? cardRewards = null,
            ILocalDungeonSpecialRewardCatalog? specialRewards = null,
            ILocalCommerceCatalog? commerce = null,
            Func<DateTimeOffset>? now = null,
            TimeProvider? timeProvider = null)
            => OpenSessionAsync(
                dbPath,
                deleteDbOnDispose: false,
                enterGateArea: false,
                initialArea: 0,
                drops: drops,
                cardRewards: cardRewards,
                specialRewards: specialRewards,
                commerce: commerce,
                now: now,
                timeProvider: timeProvider,
                stayInTownReadyWithoutRoomReturn: true);

        private static async Task<HostHarness> OpenSessionAsync(
            string dbPath,
            bool deleteDbOnDispose,
            bool enterGateArea,
            ushort initialArea,
            ILocalDungeonDropCatalog? drops,
            ILocalDungeonCardRewardCatalog? cardRewards,
            ILocalDungeonSpecialRewardCatalog? specialRewards,
            ILocalCommerceCatalog? commerce,
            Func<DateTimeOffset>? now,
            TimeProvider? timeProvider,
            bool stayInTownReadyWithoutRoomReturn = false)
        {
            var store = new SqliteStateStore(dbPath);
            await store.InitializeLocalEntryAsync(default);

            var towns = new TestTowns();
            var dungeons = new TestDungeons();
            var quests = new LocalGameplayRulesTests.QuestCatalog();
            var templates = new TestTemplates();
            var commerceCatalog = commerce ?? new TestCommerceCatalog(town: 38);

            ICommandExecutor executor = new LocalEntryExecutor(store, templates, towns, quests);
            executor = new LocalDungeonExecutor(store, towns, dungeons, executor, store, quests, clientDelegatedCombat: true);
            executor = new LocalDungeonCombatExecutor(store, quests, new LocalGameplayRulesTests.ProgressionCatalog(),
                new FixedExperienceCatalog(), executor, enabled: true, drops: drops);
            executor = new LocalDungeonPickupExecutor(store, executor);
            executor = new LocalAssetsExecutor(store, executor);
            executor = new LocalRevivalExecutor(store, executor);
            executor = new LocalDungeonSettlementExecutor(store, store, executor,
                cardRewards: cardRewards, specialRewards: specialRewards, timeProvider: timeProvider);
            executor = new LocalEquipmentDurabilityExecutor(store, executor);
            executor = new LocalAutomaticRepairExecutor(store, commerceCatalog, executor, now);
            executor = new LocalCommerceExecutor(store, commerceCatalog, new TestItemTemplates(), executor, clock: now, timeProvider: timeProvider);
            executor = new LocalHpMpRecoveryExecutor(store, executor, now);
            executor = new LocalAbaddonMechanicsExecutor(store, executor, timeProvider);
            if (specialRewards is not null)
                executor = new LocalDungeonSpecialRewardCountExecutor(store, specialRewards, executor, timeProvider);

            var session = new GameSession(16, executor);
            var entryModule = new LocalEntryModule(store, [1], () => 0);
            var registry = new RouteRegistry(Client110DungeonModule.Routes(entryModule.Routes(), quests));

            var loginSteps = new List<(SessionCommand Command, string Expected)>
            {
                (new LocalLoginCommand(), "LoggedIn"),
                (new LocalListCommand(), "List"),
                (new LocalSelectCommand(0), "Selected"),
                (new LocalTownSyncCommand(), "TownLoading"),
                (new LocalTownSyncCommand(), "TownReady"),
                (new LocalAssetsReadCommand(), "Projected")
            };
            if (!stayInTownReadyWithoutRoomReturn)
            {
                loginSteps.Add((new LocalRoomReturnCommand(), "RoomReturned"));
                if (enterGateArea && initialArea != 0)
                    loginSteps.Add((new LocalTownChangeCommand(38, checked((byte)initialArea), 84, 249, 5, 38, 0), "TownAreaChanged"));
            }

            foreach (var (command, expected) in loginSteps)
                Check.Equal(expected, (await session.SubmitAsync(command)).Status);

            return new HostHarness(dbPath, deleteDbOnDispose, store, entryModule, session, registry);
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

        public async Task EnterAndLoadAsync(uint dungeonId)
        {
            Check.Equal("LocalDungeonSelectorOpened", (await SendAsync(15, BuildSelectorBody(0), seq: 1)).Result.Outcome);
            Check.Equal("LocalDungeonEntryStarted", (await SendAsync(16, BuildEnterBody(dungeonId), seq: 2)).Result.Outcome);
            Check.Equal("LocalDungeonLoaded", (await SendAsync(37, new byte[8], seq: 3)).Result.Outcome);
        }

        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
            _entryModule.Dispose();
            if (_deleteDbOnDispose)
                TryDeleteFile(_dbPath);
        }
    }
}

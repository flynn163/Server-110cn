using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110SkinStorageTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN B20 skin old C1591 cannot consume a replacement weapon while a full sequence wrap can", MakeSkinReplay);
        yield return ("110CN skin storage wire codecs N1545/N1546/N1547/C1565/C1591/C1551/C2038/C2139/C254 and N2 Mode0 offsets", PacketsAndWireLayouts);
        yield return ("110CN skin storage rules expiration, multi-subtype frames, cut-in job group and legacy DamageFonts backfill", RulesAndLegacyMigration);
        yield return ("110CN skin storage end-to-end entry sync, C507(200/264), C1565 peer Mode0, C1591, C1551, C2038, C2139 and C254", EndToEndModuleAndBroadcast);
        yield return ("110CN skin storage catalog parses real 110CN Script.pvf when present", RealPvfCatalogProbe);
        yield return ("110CN skin storage restores an owned weapon from a cold equipment cache on real PVF", ColdWeaponSkinCatalog);
        yield return ("110CN skin storage reloads the same character on reselection without reloading every town sync", ReloadOnReselection);
        yield return ("110CN skin storage refreshes expired character and account skins before town projection", RefreshExpiredSkins);
    }

    public static IEnumerable<(string, Func<Task>)> MySqlCases()
    {
        yield return ("110CN B20 skin MySQL skips expired lower molds and commits the eligible stack and skin together", () => MakeSkinMaterials(0));
        yield return ("110CN B20 skin MySQL expired weapon leaves the mold and skin unchanged", () => MakeSkinMaterials(101));
        yield return ("110CN B20 skin MySQL insufficient usable molds roll back the entire conversion", () => MakeSkinMaterials(104));
        yield return ("110CN skin roster MySQL ignores another account and missing characters", () => WeaponRoster(false));
        yield return ("110CN skin roster MySQL matches town ownership expiry job and account unlocks", () => WeaponRoster(true));
    }

    private static readonly LocalItemTemplate SkinWeapon = new(27098,LocalItemKind.Weapon,9,64,12,1,35,1,ushort.MaxValue,new string('A',64));
    private static readonly LocalItemTemplate SkinMold = new(490704427,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,new string('B',64));
    private sealed class SkinClock(DateTimeOffset utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utc;
    }

    private static async Task MakeSkinReplay()
    {
        var (account,initial,_)=LocalDamageFontTests.Seed();
        var raw=new byte[119].ToImmutableArray();
        var weapon=new LocalItemAsset(Guid.NewGuid(),SkinWeapon,1,0,9,new(1,35),raw,[]);
        var mold=new LocalItemAsset(Guid.NewGuid(),SkinMold,1,0,68,new(0,0),raw,[]);
        var assets=LocalItemRules.WithItems(initial,[weapon,mold]);
        var catalog=Client110SkinStorageCatalog.Synthetic([],[],weaponRecipes:[new(1,490012391,SkinMold.TemplateId,1)],
            weaponCandidates:[SkinWeapon.TemplateId]);
        var store=new InMemorySkinStorageStore(catalog);
        await using var session=new GameSession(2,new SeedExecutor(account,assets,
            new Client110SkinStorageExecutor(store,new FoundationExecutor()),bindSessionOwner:true));
        store.SeedAssets(assets with {Owner=session.Id});
        await session.SubmitAsync(new ObserveFrameCommand("Boot"));
        var frames=new List<WirePacket>();
        var route=new RouteContext(session,(rawFrame,_)=>{
            frames.Add(PacketCodec.Decode(rawFrame,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask){Client110Bridge=true,ChannelId=39};
        var handler=Client110SkinStorageModule.BuildCommandRoutes(catalog)[Client110SkinStoragePackets.MakeSkinOpcode];
        var sequence=new NativeRequestSequence();
        sequence.Observe(7);
        async Task Dispatch(uint mode)
        {
            frames.Clear();
            var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,1591,7,false,
                new PacketWriter(8).U8(4).U32(mode).U8(0).U16(9).Bytes(),[]);
            var position=sequence.Observe(packet.Sequence);
            await handler.HandleAsync(packet,route with {NativeRequestPosition=position,NativeRequestIsNew=sequence.IsNew},default);
        }
        foreach(uint mode in new uint[]{1,2})
        {
            await Dispatch(mode);
            Check.Bytes(Client110SkinStoragePackets.MakeSkinRejected(3),frames.Single().Body);
            Check.Equal(0,store.ReadCount);
            Check.Equal(2,LocalItemRules.All(session.Snapshot.Get<LocalAssetsSnapshot>()!).Length);
        }
        for(int i=1;i<=ushort.MaxValue;i++)sequence.Observe(unchecked((ushort)(7+i)));
        await Dispatch(1);
        Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{1545,1547,1591,13}));
        Check.True(LocalItemRules.All(session.Snapshot.Get<LocalAssetsSnapshot>()!).IsEmpty);
    }

    private static async Task MakeSkinMaterials(ushort expectedError)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(70));
        var token=deadline.Token;
        await using var db=await MySqlTestDatabase.CreateAsync(token);
        await using var lease=await MySqlLocalEntryTests.Activate(db);
        var now=DateTimeOffset.FromUnixTimeSeconds(1700000000);
        var clock=new SkinClock(now);
        var store=new MySqlStateStore(lease,clock);
        var catalog=Client110SkinStorageCatalog.Synthetic([],[],weaponRecipes:[new(1,490012391,SkinMold.TemplateId,2)],
            weaponCandidates:[SkinWeapon.TemplateId]);
        store.InitializeClient110SkinStorage(catalog);
        ILocalEntryStore entry=store;
        ILocalAssetsStore inventory=store;
        await entry.InitializeLocalEntryAsync(token);
        var account=await MySqlLocalEntryTests.Roster(entry,Guid.NewGuid());
        var smith=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        account=MySqlLocalEntryTests.Commit(await entry.PrepareCreateAsync(account,"Smith",smith,1,token));
        account=MySqlLocalEntryTests.Commit(await entry.PrepareSaveAsync(account,
            account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,token));
        var assets=await inventory.ReadAssetsAsync(account,token);
        var weapon=expectedError==101?SkinWeapon with {PvfGiftItem=true,RelativeLifetimeSeconds=60}:SkinWeapon;
        var mold=SkinMold with {PvfGiftItem=true,RelativeLifetimeSeconds=60};
        var old=now.AddSeconds(-60);
        var seeded=LocalAssetMutations.PlanChange(account,assets,[],[
            LocalGiftBoxRules.Grant(weapon,1,old,123),
            LocalGiftBoxRules.Grant(mold,2,old),
            LocalGiftBoxRules.Grant(mold,expectedError==104?1u:3u,now)],new());
        using(var write=await inventory.PrepareGameplayChangeAsync(account,assets,account.Selected!,seeded,token))
        {
            write.Commit();
            account=write.ProposedAccount;
            assets=write.ProposedAssets;
        }
        var source=LocalItemRules.All(assets).Single(r=>r.Template.TemplateId==SkinWeapon.TemplateId);
        var molds=assets.Items.Where(r=>r.Template.TemplateId==SkinMold.TemplateId).OrderBy(r=>r.Slot).ToArray();
        Check.Equal(2,molds.Length);
        Check.Equal(now.ToUnixTimeSeconds(),molds[0].Attributes.ExpiresAt!.Value);
        Check.Equal(now.ToUnixTimeSeconds()+60,molds[1].Attributes.ExpiresAt!.Value);
        Check.True(source.Location==0&&!source.Attributes.Locked&&!source.Template.RentalWeapon);
        bool saved=LocalFixedExpirationPolicy.DisableAllItemExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableAllItemExpirations=false;
            using var prepared=await store.PrepareMakeWeaponSkinAsync(account,new(7,4,1,0,source.Slot),token);
            Check.Equal((ushort)0,expectedError);
            Check.True(prepared.Commit() is null);
            account=((Client110SkinStorageOutcome)prepared.Success.Outcome!).Account!;
        }
        catch(Client110SkinStorageRefusal refused) when(expectedError!=0)
        {
            Check.Equal(expectedError,refused.ErrorCode);
        }
        finally {LocalFixedExpirationPolicy.DisableAllItemExpirations=saved;}
        var cold=new MySqlStateStore(lease,clock);
        cold.InitializeClient110SkinStorage(catalog);
        var current=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,token);
        var after=await cold.ReadAssetsAsync(current,token);
        var skins=await cold.ReadSkinStorageAsync(current,token);
        Check.Equal(expectedError==0?1:0,skins.Account.Owned.Length);
        Check.True(skins.Character.Owned.IsEmpty);
        if(expectedError!=0)
        {
            Check.Equal(assets.Revision,after.Revision);
            Check.True(LocalItemRules.SameAssets(assets,after));
            return;
        }
        Check.True(LocalItemRules.All(after).All(r=>r.InstanceId!=source.InstanceId));
        Check.True(LocalItemRules.Same(molds[0],after.Items.Single(r=>r.InstanceId==molds[0].InstanceId)));
        Check.True(LocalItemRules.Same(molds[1] with {Count=1},after.Items.Single(r=>r.InstanceId==molds[1].InstanceId)));
        Check.Equal(SkinWeapon.TemplateId,skins.Account.Owned.Single().SkinId);
    }

    private static async Task WeaponRoster(bool validateSelection)
    {
        await using var fixture = await QuestCinematicTests.Fixture.CreateMySql();
        var store = (MySqlStateStore)fixture.EntryStore;
        var account = fixture.Account;
        ushort id = account.Selected!.Id;
        const uint weapon = 27098;
        var catalog = Client110SkinStorageCatalog.Synthetic([], [], weaponCandidates: [weapon]);
        void AllowJob(byte job) => store.InitializeClient110SkinStorage(new JobRestrictedWeaponSkinCatalog(catalog, job, weapon));
        AllowJob(account.Selected.Job);
        Task Seed(ushort character, Client110OwnedSkinEntry[] owned) =>
            ((IStateStore)store).WriteBatchAsync([new($"client110-skin-storage:v1:char:{character}",
                JsonSerializer.Serialize(new Client110CharacterSkinStorageState { WeaponSkin = weapon, Owned = [.. owned] }))], default);
        async Task CheckBoth(uint expected)
        {
            var town = await store.ReadSkinStorageAsync(account, default);
            Check.Equal(expected, town.Character.WeaponSkin);
            var roster = await store.ReadRosterWeaponSkinsAsync(account.Account, [0, id, id], default);
            Check.Equal(expected, roster.GetValueOrDefault(id));
            Check.Equal(expected == 0 ? 0 : 1, roster.Count);
        }

        await Seed(id, [new(4, weapon, 0)]);
        await CheckBoth(weapon);
        if (!validateSelection)
        {
            Check.Equal(0, (await store.ReadRosterWeaponSkinsAsync("cloud:901", [id], default)).Count);
            await Seed(ushort.MaxValue, [new(4, weapon, 0)]);
            Check.Equal(0, (await store.ReadRosterWeaponSkinsAsync(account.Account, [ushort.MaxValue], default)).Count);
            return;
        }
        AllowJob(1);
        await CheckBoth(0);
        AllowJob(account.Selected.Job);
        await Seed(id, [new(4, weapon, 1)]);
        await CheckBoth(0);
        await Seed(id, []);
        await CheckBoth(0);
        await ((IStateStore)store).WriteBatchAsync([new($"client110-skin-storage:v1:account:{account.Account}",
            JsonSerializer.Serialize(new Client110AccountSkinStorageState { Owned = [new(4, weapon, 0)] }))], default);
        await CheckBoth(weapon);
    }

    private sealed record ReselectCommand : SessionCommand;
    private sealed record CacheSkins(Client110SkinStorageSnapshot Skins) : SessionCommand;

    private static async Task RefreshExpiredSkins()
    {
        var (account, assets, _) = LocalDamageFontTests.Seed();
        var store = new InMemorySkinStorageStore(Client110SkinStorageCatalog.Synthetic([], []));
        var executor = new Client110SkinStorageExecutor(store, new FoundationExecutor());
        await using var session = new GameSession(1, new SeedExecutor(account, assets, executor, bindSessionOwner: true));
        await session.SubmitAsync(new ObserveFrameCommand("Boot"));
        var context = new RouteContext(session, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask)
            { Client110Bridge = true, ChannelId = 19 };
        ushort id = account.Selected!.Id;
        var expired = new Client110OwnedSkinEntry(4, 27098, 1);
        await session.SubmitAsync(new CacheSkins(new(id, new(), new() { WeaponSkin = 27098, Owned = [expired] })));
        await Client110SkinStorageModule.EnsurePreloadedAsync(context, default);
        Check.Equal(1, store.ReadCount);
        Check.Equal(0u, session.Snapshot.Get<Client110SkinStorageSnapshot>()!.Character.WeaponSkin);
        await session.SubmitAsync(new CacheSkins(new(id, new() { Owned = [expired] }, new() { WeaponSkin = 27098 })));
        await Client110SkinStorageModule.ProjectTownEntryAsync(context, 1, default);
        Check.Equal(2, store.ReadCount);
        Check.Equal(0u, session.Snapshot.Get<Client110SkinStorageSnapshot>()!.Character.WeaponSkin);
    }

    private static async Task ReloadOnReselection()
    {
        var (account, assets, _) = LocalDamageFontTests.Seed();
        var store = new InMemorySkinStorageStore(Client110SkinStorageCatalog.Synthetic([], []));
        var executor = new Client110SkinStorageExecutor(store, new FoundationExecutor());
        await using var session = new GameSession(1, new SeedExecutor(account, assets, executor, bindSessionOwner: true));
        await session.SubmitAsync(new ObserveFrameCommand("Boot"));
        var context = new RouteContext(session, (_, _) => ValueTask.CompletedTask, (_, _) => ValueTask.CompletedTask)
            { Client110Bridge = true, ChannelId = 19 };
        await Client110SkinStorageModule.EnsurePreloadedAsync(context, default);
        await Client110SkinStorageModule.EnsurePreloadedAsync(context, default);
        Check.Equal(1, store.ReadCount);
        store.SetWeapon(account.Selected!.Id, 27098);
        await session.SubmitAsync(new ReselectCommand());
        await Client110SkinStorageModule.EnsurePreloadedAsync(context, default);
        Check.Equal(2, store.ReadCount);
        Check.Equal(27098u, session.Snapshot.Get<Client110SkinStorageSnapshot>()!.Character.WeaponSkin);
        await Client110SkinStorageModule.ProjectTownEntryAsync(context, 2, default);
        Check.Equal(2, store.ReadCount);
    }

    private static Task PacketsAndWireLayouts()
    {
        // 1. N1545: >4 damage fonts (no 4-entry cap), type=4 char segment 4B vs account segment 8B, mode=8 skips type 6.
        var fonts = Enumerable.Range(400000001, 10)
            .Select(id => new Client110SkinCargoWireEntry((uint)id, 0))
            .Prepend(new Client110SkinCargoWireEntry(1, 0))
            .ToArray();
        byte[] n1545SingleFont = Client110SkinStoragePackets.SkinCargoSingle(
            new Client110SkinCargoTypeView(Client110SkinStoragePackets.TypeDamageFont, fonts, [new(400000054, 1893456000)]));
        Check.Equal(1 + 2 + 11 * 8 + 2 + 1 * 8, n1545SingleFont.Length);
        Check.Equal(Client110SkinStoragePackets.TypeDamageFont, n1545SingleFont[0]);

        byte[] n1545Weapon = Client110SkinStoragePackets.SkinCargoSingle(
            new Client110SkinCargoTypeView(
                Client110SkinStoragePackets.TypeWeaponSkin,
                [new(27098, 0), new(27564, 0)],
                [new(27718, 0)]));
        // Native 0x32bc354: type 4 char segment = 4B/entry, account segment = 8B/entry.
        Check.Equal(1 + 2 + 2 * 4 + 2 + 1 * 8, n1545Weapon.Length);

        var allCargo = new Dictionary<byte, Client110SkinCargoTypeView>
        {
            [0] = new(0, [new(20000, 0), new(50000, 0), new(60000, 0), new(80000, 0)], []),
            [1] = new(1, [new(30000, 0)], [new(430000161, 0)]),
            [2] = new(2, fonts, []),
            [3] = new(3, [], [new(10000, 0), new(10001, 0)]),
            [4] = new(4, [new(27098, 0)], []),
            [5] = new(5, [], [new(40, 0)]),
            [7] = new(7, [new(70000, 0)], [])
        };
        byte[] n1545All = Client110SkinStoragePackets.SkinCargoAll(allCargo);
        Check.Equal(Client110SkinStoragePackets.ModeAll, n1545All[0]);

        // 2. N1546: case 0 MUST be 17B (U8(0) + 4*U32); mode=8 skips type 5 and totals 51 + 4*cutInCount.
        var selView = new Client110SkinSelectedAllView(
            PartyFrame: 20027,
            PartyRequestFrame: 50008,
            CharacterInfoBg: 60001,
            PartyListFrame: 80001,
            SkillCutIns: [430000157, 430000161],
            DamageFont: 400000054,
            EmoticonSlots: [10000, 0, 10001, 0],
            WeaponSkin: 27098,
            BuffDamageFont: 99999999,
            Spray: 70001);
        byte[] n1546PartyFrame = Client110SkinStoragePackets.SelectedSingle(Client110SkinStoragePackets.TypePartyFrame, selView);
        Check.Equal(17, n1546PartyFrame.Length);
        Check.Equal(20027u, BinaryPrimitives.ReadUInt32LittleEndian(n1546PartyFrame.AsSpan(1, 4)));
        Check.Equal(50008u, BinaryPrimitives.ReadUInt32LittleEndian(n1546PartyFrame.AsSpan(5, 4)));
        Check.Equal(60001u, BinaryPrimitives.ReadUInt32LittleEndian(n1546PartyFrame.AsSpan(9, 4)));
        Check.Equal(80001u, BinaryPrimitives.ReadUInt32LittleEndian(n1546PartyFrame.AsSpan(13, 4)));

        byte[] n1546All = Client110SkinStoragePackets.SelectedAll(selView);
        Check.Equal(51 + 4 * 2, n1546All.Length);
        Check.Equal(Client110SkinStoragePackets.ModeAll, n1546All[0]);

        // 3. N1547 recent added
        byte[] n1547 = Client110SkinStoragePackets.RecentAdded([new(2, 400000054), new(0, 20027)]);
        Check.Equal(1 + 2 * 5, n1547.Length);
        Check.Equal((byte)2, n1547[0]);

        // 4. C1565 / ACK1565 (44B / 45B)
        var c1565Body = new PacketWriter(44).I32(0).U32(20027).U32(50008).U32(60001).U32(80001).Raw(new byte[24]).Bytes();
        var parsed1565 = Client110SkinStoragePackets.ReadSelectSkin(c1565Body);
        Check.Equal(0, parsed1565.Type);
        Check.Equal(20027u, parsed1565.Skins[0]);
        Check.Equal(80001u, parsed1565.Skins[3]);
        byte[] ack1565 = Client110SkinStoragePackets.SelectSkinAccepted(0, parsed1565.Skins);
        Check.Equal(45, ack1565.Length);
        Check.Equal((byte)1, ack1565[0]);

        // 5. C1591 / C1551 / C2038 / C2139 / C254
        var req1591 = Client110SkinStoragePackets.ReadMakeSkin(new PacketWriter(8).U8(4).U32(1).U8(0).U16(9).Bytes());
        Check.Equal((byte)4, req1591.SkinType);
        Check.Equal(1u, req1591.MakeMode);
        Check.Equal((ushort)9, req1591.ItemSlot);

        Check.Equal(10005u, Client110SkinStoragePackets.ReadSendEmoticon(new PacketWriter(4).U32(10005).Bytes()));
        byte[] n1523 = Client110SkinStoragePackets.EmoticonNotice(7, 10005);
        Check.Equal(6, n1523.Length);
        Check.Equal((ushort)7, BinaryPrimitives.ReadUInt16LittleEndian(n1523.AsSpan(0, 2)));
        Check.Equal(10005u, BinaryPrimitives.ReadUInt32LittleEndian(n1523.AsSpan(2, 4)));

        var kw = new byte[21];
        kw[0] = (byte)'h';
        kw[1] = (byte)'i';
        var c2038Body = new PacketWriter(27).U8(1).U32(10005).Raw(kw).U8(1).Bytes();
        Check.Equal(27, Client110SkinStoragePackets.TryEmoticonShortcutLength(c2038Body));
        var parsed2038 = Client110SkinStoragePackets.ReadEmoticonShortcutSave(c2038Body);
        Check.True(parsed2038.IsAccount);
        Check.Equal(1, parsed2038.Entries.Length);
        Check.Equal(10005u, parsed2038.Entries[0].SkinId);
        byte[] n2251 = Client110SkinStoragePackets.EmoticonShortcutNotice(true, parsed2038.Entries);
        Check.Equal(27, n2251.Length);

        var c2139Body = new byte[22];
        BinaryPrimitives.WriteInt32LittleEndian(c2139Body.AsSpan(13, 4), 450);
        BinaryPrimitives.WriteInt32LittleEndian(c2139Body.AsSpan(17, 4), 234);
        c2139Body[21] = 1;
        var parsed2139 = Client110SkinStoragePackets.ReadUseSpray(c2139Body);
        Check.Equal(450, parsed2139.PosX);
        Check.Equal(234, parsed2139.PosY);
        Check.Equal((byte)1, parsed2139.Facing);
        byte[] n2434 = Client110SkinStoragePackets.SprayInAreaNotice(1, [new(7, 70001, 38, 1, 450, 234, 1, 99)]);
        Check.Equal(8 + 27, n2434.Length);

        Check.Equal((ushort)40, Client110SkinStoragePackets.ReadChangeEmotion(new PacketWriter(2).U16(40).Bytes()));
        Check.Bytes([1, 40, 0], Client110SkinStoragePackets.ChangeEmotionAccepted(40));

        // 6. N2 Mode 0 exact offsets +0x3a (PartyFrame), +0x3e (PartyRequestFrame), +0x92 (CharacterInfoBg),
        //    +0xbf (PartyListFrame), and +0x6f (WeaponSkinId) inside 196B profile header.
        var stats = new byte[LocalEntryPackets.StatsBytes];
        var view = new LocalCharacterView(7, "TestHero", 0, 110, 1, 1, stats, true)
        {
            Fame = 52000,
            PartyFrameId = 20027,
            PartyRequestFrameId = 50008,
            CharacterInfoBgId = 60001,
            PartyListFrameId = 80001,
            WeaponSkinId = 27098
        };
        byte[] mode0 = Client110EntryPackets.Mode0(view);
        // Mode0 prefix: U8(0) + U16(1) + U8(group) + U8(ch) = 5 bytes before 196B raw profile block.
        Check.Equal(0x3a, Client110EntryPackets.Mode0PartyFrameOffset);
        Check.Equal(0x3e, Client110EntryPackets.Mode0PartyRequestFrameOffset);
        Check.Equal(0x92, Client110EntryPackets.Mode0CharacterInfoBgOffset);
        Check.Equal(0xbf, Client110EntryPackets.Mode0PartyListFrameOffset);
        Check.Equal(20027u, BinaryPrimitives.ReadUInt32LittleEndian(mode0.AsSpan(5 + Client110EntryPackets.Mode0PartyFrameOffset, 4)));
        Check.Equal(50008u, BinaryPrimitives.ReadUInt32LittleEndian(mode0.AsSpan(5 + Client110EntryPackets.Mode0PartyRequestFrameOffset, 4)));
        Check.Equal(60001u, BinaryPrimitives.ReadUInt32LittleEndian(mode0.AsSpan(5 + Client110EntryPackets.Mode0CharacterInfoBgOffset, 4)));
        Check.Equal(80001u, BinaryPrimitives.ReadUInt32LittleEndian(mode0.AsSpan(5 + Client110EntryPackets.Mode0PartyListFrameOffset, 4)));
        Check.Equal(27098u, BinaryPrimitives.ReadUInt32LittleEndian(mode0.AsSpan(5 + Client110EntryPackets.Mode0WeaponSkinOffset, 4)));
        Check.Equal(52000u, BinaryPrimitives.ReadUInt32LittleEndian(mode0.AsSpan(5 + Client110EntryPackets.Mode0FameOffset, 4)));
        return Task.CompletedTask;
    }

    private static Task RulesAndLegacyMigration()
    {
        const long now = 1_750_000_000L;
        var catalog = Client110SkinStorageCatalog.Synthetic(
            skins:
            [
                new(20000, 0, 0), new(20027, 0, 0),
                new(50000, 0, 2), new(50008, 0, 2),
                new(60000, 0, 1), new(60001, 0, 1),
                new(80000, 0, 3), new(80001, 0, 3),
                new(30000, 1), new(430000157, 1), new(430000161, 1), new(430000162, 1),
                new(1, 2), new(400000054, 2),
                new(10000, 3), new(10001, 3),
                new(70000, 7), new(70001, 7)
            ],
            vouchers: [],
            cutInJobTableText: """
                [cut scene group]
                430000161
                [job]
                0 430000161
                [job]
                1 430000162
                [/cut scene group]
                """);

        // Legacy DamageFonts backfill preserves fonts, Siroco cut-in, Siroco/Ozma frames, and selections.
        var legacy = new LocalDamageFontState([400000054u], Selected: 400000054u)
        {
            OwnsSirocoCutIn = true,
            OwnsOzmaPartyFrame = true,
            SelectedCutIn = LocalDamageFontRules.SirocoCutIn,
            SelectedRequestFrame = LocalDamageFontRules.OzmaPartyFrame,
            SelectedBuffFont = 400000054u
        };
        var backfilled = Client110SkinStorageRules.MergeLegacyDamageFonts(Client110CharacterSkinStorageState.Empty, legacy, now);
        Check.Equal(400000054u, backfilled.DamageFont);
        Check.Equal(400000054u, backfilled.BuffDamageFont);
        Check.Equal(LocalDamageFontRules.OzmaPartyFrame, backfilled.PartyRequestFrame);
        Check.True(backfilled.SkillCutIns.Contains(LocalDamageFontRules.SirocoCutIn));

        // Expiration upgrade: temporary -> permanent succeeds; permanent -> permanent rejects (no voucher burn).
        Check.True(Client110SkinStorageRules.TryMergeOwned([], 2, [400000054u], now + 86400, now, out var tempOwned, out _));
        Check.True(Client110SkinStorageRules.TryMergeOwned(tempOwned, 2, [400000054u], 0, now, out var permOwned, out _));
        Check.Equal(0L, permOwned.Single().ExpiresAt);
        Check.False(Client110SkinStorageRules.TryMergeOwned(permOwned, 2, [400000054u], 0, now, out _, out _));

        // Multi-subtype party frame selection + job-group cut-in selection.
        var accountState = new Client110AccountSkinStorageState
        {
            Owned =
            [
                new(0, 20027, 0),
                new(0, 60001, 0),
                new(0, 80001, 0),
                new(1, 430000161, 0),
                new(3, 10000, 0),
                new(3, 10001, 0),
                new(7, 70001, 0)
            ]
        };
        var snap = new Client110SkinStorageSnapshot(7, accountState, backfilled);

        var (afterFrames, ackFrames, frameVisChanged) = Client110SkinStorageRules.ApplySelect(
            snap, new(1, 0, Client110SkinStorageRules.Pad10([20027u, 50008u, 60001u, 80001u])), 0, now, catalog);
        Check.True(frameVisChanged);
        Check.Equal(20027u, afterFrames.PartyFrame);
        Check.Equal(50008u, afterFrames.PartyRequestFrame);
        Check.Equal(60001u, afterFrames.CharacterInfoBg);
        Check.Equal(80001u, afterFrames.PartyListFrame);
        Check.Equal(4, ackFrames.Count(x => x != 0));

        // Changing any individual non-main frame subtype must also mark appearanceChanged so N2 Mode 0 broadcasts.
        var snapAfterFrames = snap with { Character = afterFrames };
        var (_, _, reqChanged) = Client110SkinStorageRules.ApplySelect(
            snapAfterFrames, new(2, 0, Client110SkinStorageRules.Pad10([20027u, 60001u, 80001u])), 0, now, catalog);
        Check.True(reqChanged);
        var (_, _, bgChanged) = Client110SkinStorageRules.ApplySelect(
            snapAfterFrames, new(3, 0, Client110SkinStorageRules.Pad10([20027u, 50008u, 80001u])), 0, now, catalog);
        Check.True(bgChanged);
        var (_, _, listChanged) = Client110SkinStorageRules.ApplySelect(
            snapAfterFrames, new(4, 0, Client110SkinStorageRules.Pad10([20027u, 50008u, 60001u])), 0, now, catalog);
        Check.True(listChanged);

        // Fighter (job=1) selecting 430000162 resolves to group 430000161 owned on account.
        var (afterCutIn, _, _) = Client110SkinStorageRules.ApplySelect(
            snap with { Character = afterFrames },
            new(2, 1, Client110SkinStorageRules.Pad10([430000162u])),
            characterJob: 1, now, catalog);
        Check.Equal(430000161u, afterCutIn.SkillCutIns.Single());

        // Emoticon 4 slots preserve zero holes.
        var (afterEmo, ackEmo, _) = Client110SkinStorageRules.ApplySelect(
            snap with { Character = afterCutIn },
            new(3, 3, Client110SkinStorageRules.Pad10([10000u, 0u, 10001u, 0u])),
            0, now, catalog);
        Check.True(afterEmo.EmoticonSlots.SequenceEqual([10000u, 0u, 10001u, 0u]));
        Check.Equal(10001u, ackEmo[2]);

        // Unowned skin selection rejects with error 21.
        bool threw = false;
        try
        {
            Client110SkinStorageRules.ApplySelect(snap, new(4, 2, Client110SkinStorageRules.Pad10([400000099u])), 0, now, catalog);
        }
        catch (Client110SkinStorageRefusal ex)
        {
            threw = ex.ErrorCode == 21;
        }
        Check.True(threw);

        // Cross-job weapon skin rejects with error 21 and SanitizeSelections strips incompatible equipped weapon skin.
        var jobCatalog = new JobRestrictedWeaponSkinCatalog(catalog, allowedJob: 0, weaponSkinId: 27098u);
        var wpnOwnedSnap = snap with
        {
            Account = snap.Account with { Owned = snap.Account.Owned.Add(new(4, 27098u, 0)) }
        };
        var (okWpnChar, _, okWpnChanged) = Client110SkinStorageRules.ApplySelect(
            wpnOwnedSnap, new(5, 4, Client110SkinStorageRules.Pad10([27098u])), characterJob: 0, now, jobCatalog);
        Check.Equal(27098u, okWpnChar.WeaponSkin);
        Check.True(okWpnChanged);

        bool crossJobRejected = false;
        try
        {
            Client110SkinStorageRules.ApplySelect(
                wpnOwnedSnap, new(6, 4, Client110SkinStorageRules.Pad10([27098u])), characterJob: 1, now, jobCatalog);
        }
        catch (Client110SkinStorageRefusal ex)
        {
            crossJobRejected = ex.ErrorCode == 21;
        }
        Check.True(crossJobRejected);

        var sanitizedCrossJob = Client110SkinStorageRules.SanitizeSelections(
            wpnOwnedSnap with { Character = okWpnChar }, characterJob: 1, now, jobCatalog);
        Check.Equal(0u, sanitizedCrossJob.WeaponSkin);
        return Task.CompletedTask;
    }

    private sealed class JobRestrictedWeaponSkinCatalog(IClient110SkinStorageCatalog inner, byte allowedJob, uint weaponSkinId) : IClient110SkinStorageCatalog
    {
        public Client110SkinTemplate? GetSkin(uint skinId) => inner.GetSkin(skinId);
        public Client110SkinVoucherDefinition? GetVoucher(uint itemTemplateId) => inner.GetVoucher(itemTemplateId);
        public uint ToCutInGroupId(uint skinId) => inner.ToCutInGroupId(skinId);
        public uint ResolveCutInForJob(byte job, uint skinOrGroupId) => inner.ResolveCutInForJob(job, skinOrGroupId);
        public Client110WeaponSkinRecipe? GetWeaponSkinRecipe(uint makeMode) => inner.GetWeaponSkinRecipe(makeMode);
        public bool IsWeaponSkinCandidate(uint equipmentTemplateId) => inner.IsWeaponSkinCandidate(equipmentTemplateId);
        public bool CanJobUseWeaponSkin(byte characterJob, uint equipmentTemplateId)
            => equipmentTemplateId == weaponSkinId ? characterJob == allowedJob : inner.CanJobUseWeaponSkin(characterJob, equipmentTemplateId);
        public bool IsKnownEmotion(ushort emotionId, out bool requiresUnlock) => inner.IsKnownEmotion(emotionId, out requiresUnlock);
    }

    private static async Task EndToEndModuleAndBroadcast()
    {
        var (account, assets, _) = LocalDamageFontTests.Seed();
        var fullStats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 5000, ["strength"] = 100, ["vitality"] = 100,
            ["intelligence"] = 100, ["spirit"] = 100, ["fire_resistance"] = 0, ["water_resistance"] = 0,
            ["dark_resistance"] = 0, ["light_resistance"] = 0, ["inventory_limit"] = 80000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 100,
            ["jump_power"] = 100, ["weight"] = 0
        }.ToImmutableDictionary());
        var hydratedChar = account.Selected! with { Stats = fullStats };
        account = account with { Characters = [hydratedChar], Selected = hydratedChar };
        const uint frameVoucherId = 490990001;
        const uint villageVoucherId = 490714450;
        const uint emoPackVoucherId = 490990002;
        const uint emotionVoucherId = 490990003;
        const uint moldItemId = 490704427;
        const uint sourceWeaponId = 27098;

        var frameVoucherTpl = new LocalItemTemplate(frameVoucherId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 10, 0, 1, ushort.MaxValue, "hash-fv");
        var emoPackTpl = new LocalItemTemplate(emoPackVoucherId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 10, 0, 1, ushort.MaxValue, "hash-ep");
        var emotionTpl = new LocalItemTemplate(emotionVoucherId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 10, 0, 1, ushort.MaxValue, "hash-em");
        var moldTpl = new LocalItemTemplate(moldItemId, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 10, 0, 1, ushort.MaxValue, "hash-mold");
        var weaponTpl = new LocalItemTemplate(sourceWeaponId, LocalItemKind.Weapon, 9, 64, 12, 1, 35, 50, ushort.MaxValue, "hash-wpn");

        var villageVoucher = frameVoucherTpl with { TemplateId = villageVoucherId };
        var emptyRaw = ImmutableArray<byte>.Empty;
        assets = assets with
        {
            Items =
            [
                new(Guid.NewGuid(), frameVoucherTpl, 1, 0, 65, new(0, 0), emptyRaw, emptyRaw),
                new(Guid.NewGuid(), villageVoucher, 1, 0, 79, new(0, 0), new byte[119].ToImmutableArray(), emptyRaw),
                new(Guid.NewGuid(), emoPackTpl, 1, 0, 66, new(0, 0), emptyRaw, emptyRaw),
                new(Guid.NewGuid(), emotionTpl, 1, 0, 67, new(0, 0), emptyRaw, emptyRaw),
                new(Guid.NewGuid(), moldTpl, 1, 0, 68, new(0, 0), emptyRaw, emptyRaw)
            ],
            Weapons =
            [
                LocalItemRules.ToWeapon(new(Guid.NewGuid(), weaponTpl, 1, 0, 9, new(1, 35), emptyRaw, emptyRaw))
            ]
        };

        var catalog = Client110SkinStorageCatalog.Synthetic(
            skins:
            [
                new(20000, 0, 0), new(20027, 0, 0),
                new(50000, 0, 2), new(60000, 0, 1), new(80000, 0, 3), new(440000005, 0, 2),
                new(30000, 1), new(1, 2), new(70000, 7),
                new(10000, 3), new(10001, 3), new(10002, 3), new(10003, 3)
            ],
            vouchers:
            [
                new(frameVoucherTpl, 0, [20027u], IsAccount: true, Client110SkinExpirationKind.Unlimit, 0, ["village", "seria room"]),
                new(villageVoucher, 0, [440000005u], IsAccount: true, Client110SkinExpirationKind.Unlimit, 0, ["village"]),
                new(emoPackTpl, 3, [10000u, 10001u, 10002u, 10003u], IsAccount: true, Client110SkinExpirationKind.Unlimit, 0, ["village", "seria room"]),
                new(emotionTpl, 5, [40u], IsAccount: true, Client110SkinExpirationKind.Unlimit, 0, ["village", "seria room"], IsEmotionExpression: true)
            ],
            weaponRecipes: [new(1, 490012391, moldItemId, 1)],
            weaponCandidates: [sourceWeaponId]);

        var store = new InMemorySkinStorageStore(catalog);
        var executor = new Client110SkinStorageExecutor(store, new FoundationExecutor());

        await using var session = new GameSession(1, new SeedExecutor(
            account with { OwnerGuid = Guid.Empty }, assets, executor, bindSessionOwner: true));
        account = account with { OwnerGuid = session.Id };
        assets = assets with { Owner = session.Id };
        store.SeedAssets(assets);
        await session.SubmitAsync(new ObserveFrameCommand("Boot"));
        var selfFrames = new List<WirePacket>();
        var peerFrames = new List<WirePacket>();
        var deliveries = new List<Func<bool>>();

        var peerAccount = account with
        {
            Selected = account.Selected! with { Id = 2, Name = "PeerHero" }
        };
        await using var peerSession = new GameSession(2, new SeedExecutor(
            peerAccount, assets with { CharacterId = 2 }, new FoundationExecutor(), bindSessionOwner: true));
        await peerSession.SubmitAsync(new ObserveFrameCommand("PeerBoot"));

        RouteContext? peerContext = null;
        peerContext = new RouteContext(
            peerSession,
            (raw, _) =>
            {
                peerFrames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true,
            ChannelId = 39,
            TrySendBatch = (batch, guard) =>
            {
                if (!guard()) return false;
                deliveries.Add(guard);
                foreach (var raw in batch)
                    peerFrames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return true;
            }
        };

        var context = new RouteContext(
            session,
            (raw, _) =>
            {
                selfFrames.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (_, _) => ValueTask.CompletedTask)
        {
            Client110Bridge = true,
            ChannelId = 39,
            OnlinePeers = () => [peerContext]
        };

        static WirePacket Req(ushort opcode, ushort seq, byte[] body)
            => new(TransportKind.Game, PacketDirection.ClientToServer, 1, opcode, seq, false, body, []);

        // 1. Town entry projection: N1545(mode=8) strictly before N1546(mode=8).
        await Client110SkinStorageModule.ProjectTownEntryAsync(context, 1, default);
        Check.True(selfFrames.Count >= 2);
        Check.Equal(Client110SkinStoragePackets.SkinCargoInfoOpcode, selfFrames[0].Opcode);
        Check.Equal(Client110SkinStoragePackets.ModeAll, selfFrames[0].Body[0]);
        Check.Equal(Client110SkinStoragePackets.SelectedSkinListOpcode, selfFrames[1].Opcode);
        Check.Equal(Client110SkinStoragePackets.ModeAll, selfFrames[1].Body[0]);

        // The native error ACK carries no reason. Only the requesting character needs the place hint.
        selfFrames.Clear();
        store.InSeriaRoom = true;
        var denied = await Client110SkinStorageModule.HandleVoucherAction507Async(
            new LocalQuestTicketDto(79, 0, 0, 200, 0, 0), 101, context, default);
        Check.Equal("Client110SkinVoucherRejected", denied.Outcome);
        Check.True(selfFrames.Select(p => p.Opcode).SequenceEqual(new ushort[] { 507, 488 }), "Missing village-only voucher hint");
        Check.Bytes(Convert.FromHexString("0000004F0000C8000000"), selfFrames[0].Body);
        Check.Equal("请离开赛丽亚房间，到城镇后再使用这张皮肤券。", System.Text.Encoding.GetEncoding(936).GetString(selfFrames[1].Body.AsSpan(5)));
        Check.Equal(0, peerFrames.Count);
        Check.Equal(1u, session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Single(i => i.Slot == 79).Count);
        selfFrames.Clear();
        await Client110SkinStorageModule.HandleVoucherAction507Async(
            new LocalQuestTicketDto(78, 0, 0, 200, 0, 0), 102, context, default);
        Check.True(selfFrames.Select(p => p.Opcode).SequenceEqual(new ushort[] { 507 }));

        store.InSeriaRoom = false;
        selfFrames.Clear();
        var retried = await Client110SkinStorageModule.HandleVoucherAction507Async(
            new LocalQuestTicketDto(79, 0, 0, 200, 0, 0), 103, context, default);
        Check.Equal("Client110SkinVoucherApplied", retried.Outcome);
        Check.True(selfFrames.Select(p => p.Opcode).SequenceEqual(new ushort[] { 1545, 1547, 507, 14 }));
        Check.True(!session.Snapshot.Get<LocalAssetsSnapshot>()!.Items.Any(i => i.Slot == 79));

        // 2. C507 Action=200 (party frame voucher): N1545(0) -> N1547 -> ACK507(200) -> N14.
        selfFrames.Clear();
        var useFrameRes = await Client110SkinStorageModule.HandleVoucherAction507Async(
            new LocalQuestTicketDto(65, 0, 0, 200, 0, 0), 2, context, default);
        Check.Equal("Client110SkinVoucherApplied", useFrameRes.Outcome);
        Check.True(selfFrames.Select(f => f.Opcode).SequenceEqual(new ushort[] { 1545, 1547, 507, 14 }));
        Check.Equal((byte)1, selfFrames[2].Body[0]);

        // 3. C507 Action=200 (multi-ID emoticon pack: 4 IDs at once)
        selfFrames.Clear();
        var useEmoPack = await Client110SkinStorageModule.HandleVoucherAction507Async(
            new LocalQuestTicketDto(66, 0, 0, 200, 0, 0), 3, context, default);
        Check.Equal("Client110SkinVoucherApplied", useEmoPack.Outcome);

        // 4. C507 Action=264 (emotion 40) + C254(40) accepted, C254(41) rejected.
        selfFrames.Clear();
        var useEmotion = await Client110SkinStorageModule.HandleVoucherAction507Async(
            new LocalQuestTicketDto(67, 0, 0, 264, 0, 0), 4, context, default);
        Check.Equal("Client110SkinVoucherApplied", useEmotion.Outcome);

        var routes = Client110SkinStorageModule.BuildCommandRoutes(catalog);
        selfFrames.Clear();
        await routes[Client110SkinStoragePackets.ChangeEmotionOpcode].HandleAsync(
            Req(254, 5, new PacketWriter(2).U16(40).Bytes()),
            context, default);
        Check.Bytes([1, 40, 0], selfFrames.Single().Body);

        selfFrames.Clear();
        await routes[Client110SkinStoragePackets.ChangeEmotionOpcode].HandleAsync(
            Req(254, 6, new PacketWriter(2).U16(41).Bytes()),
            context, default);
        Check.Equal((byte)0, selfFrames.Single().Body[0]);

        // 5. C1591 weapon skin craft (mode=1 account) -> N1545(4) + N1547 + ACK1591(1) + N13.
        selfFrames.Clear();
        await routes[Client110SkinStoragePackets.MakeSkinOpcode].HandleAsync(
            Req(1591, 7, new PacketWriter(8).U8(4).U32(1).U8(0).U16(9).Bytes()),
            context, default);
        Check.True(selfFrames.Select(f => f.Opcode).SequenceEqual(new ushort[] { 1545, 1547, 1591, 13 }));
        Check.Bytes([1], selfFrames[2].Body);

        // 6. C1565 equip main party frame 20027 + weapon skin 27098 -> N2 Mode 0 strictly BEFORE ACK1565
        //    (native 0x1443071e1 writes TownAvatar+0xf48, then ACK1565 0x1432bb122 triggers RefreshWeaponSkin)
        //    and immediate same-area peer N2 Mode 0 broadcast.
        selfFrames.Clear();
        peerFrames.Clear();
        var selFrameReq = new PacketWriter(44).I32(0).U32(20027).Raw(new byte[36]).Bytes();
        await routes[Client110SkinStoragePackets.SelectSkinOpcode].HandleAsync(
            Req(1565, 8, selFrameReq),
            context, default);
        Check.Equal(2, selfFrames.Count);
        Check.Equal((ushort)2, selfFrames[0].Opcode);
        Check.Equal((ushort)1565, selfFrames[1].Opcode);
        Check.Equal(20027u, BinaryPrimitives.ReadUInt32LittleEndian(selfFrames[0].Body.AsSpan(5 + Client110EntryPackets.Mode0PartyFrameOffset, 4)));
        Check.Equal((ushort)2, peerFrames.Single().Opcode);
        Check.Equal(20027u, BinaryPrimitives.ReadUInt32LittleEndian(peerFrames[0].Body.AsSpan(5 + Client110EntryPackets.Mode0PartyFrameOffset, 4)));

        selfFrames.Clear();
        peerFrames.Clear();
        var selWpnReq = new PacketWriter(44).I32(4).U32(sourceWeaponId).Raw(new byte[36]).Bytes();
        await routes[Client110SkinStoragePackets.SelectSkinOpcode].HandleAsync(
            Req(1565, 9, selWpnReq),
            context, default);
        Check.Equal(2, selfFrames.Count);
        Check.Equal((ushort)2, selfFrames[0].Opcode);
        Check.Equal((ushort)1565, selfFrames[1].Opcode);
        Check.Equal(sourceWeaponId, BinaryPrimitives.ReadUInt32LittleEndian(selfFrames[0].Body.AsSpan(5 + Client110EntryPackets.Mode0WeaponSkinOffset, 4)));
        Check.Equal((ushort)2, peerFrames.Single().Opcode);
        Check.Equal(sourceWeaponId, BinaryPrimitives.ReadUInt32LittleEndian(peerFrames[0].Body.AsSpan(5 + Client110EntryPackets.Mode0WeaponSkinOffset, 4)));

        // Verify Roster N2 Mode 2 tail offset +75 carries WeaponSkinId for character-select preview.
        // Roster ends with a 10-byte global trailer: U8(1) + U8(0) + U32(0) + U32(0).
        var rosterBody = Client110EntryPackets.Roster([LocalEntryModule.View(hydratedChar) with { WeaponSkinId = sourceWeaponId }]);
        int rosterTailStart = rosterBody.Length - 10 - Client110EntryPackets.RosterEntryTailBytes;
        Check.Equal(sourceWeaponId, BinaryPrimitives.ReadUInt32LittleEndian(rosterBody.AsSpan(rosterTailStart + Client110EntryPackets.RosterWeaponAppearanceOffset, 4)));

        // Unequip weapon skin (skinId=0) -> N2 Mode 0 with 0 strictly BEFORE ACK1565 + peer broadcast.
        selfFrames.Clear();
        peerFrames.Clear();
        var unequipWpnReq = new PacketWriter(44).I32(4).U32(0).Raw(new byte[36]).Bytes();
        await routes[Client110SkinStoragePackets.SelectSkinOpcode].HandleAsync(
            Req(1565, 90, unequipWpnReq),
            context, default);
        Check.Equal(2, selfFrames.Count);
        Check.Equal((ushort)2, selfFrames[0].Opcode);
        Check.Equal((ushort)1565, selfFrames[1].Opcode);
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(selfFrames[0].Body.AsSpan(5 + Client110EntryPackets.Mode0WeaponSkinOffset, 4)));
        Check.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(peerFrames.Single().Body.AsSpan(5 + Client110EntryPackets.Mode0WeaponSkinOffset, 4)));

        // EnsurePreloadedAsync + ProjectTownEntryAsync skips redundant N2 Mode 0 when already preloaded.
        selfFrames.Clear();
        peerFrames.Clear();
        await Client110SkinStorageModule.EnsurePreloadedAsync(context, default);
        await Client110SkinStorageModule.ProjectTownEntryAsync(context, 91, default);
        Check.True(selfFrames.All(f => f.Opcode != LocalEntryPackets.RosterOpcode));
        Check.Equal(0, peerFrames.Count);

        // 7. C1551 emoticon broadcasts N1523 to self + peer; C2038 saves shortcut; C2139 broadcasts N2434 to self + peer.
        selfFrames.Clear();
        peerFrames.Clear();
        await routes[Client110SkinStoragePackets.SendEmoticonOpcode].HandleAsync(
            Req(1551, 10, new PacketWriter(4).U32(10000).Bytes()),
            context, default);
        Check.Equal((ushort)1523, selfFrames.Single().Opcode);
        Check.Equal((ushort)1523, peerFrames.Single().Opcode);

        selfFrames.Clear();
        var kw = new byte[21];
        kw[0] = (byte)'g';
        kw[1] = (byte)'g';
        await routes[Client110SkinStoragePackets.EmoticonShortcutOpcode].HandleAsync(
            Req(2038, 11, new PacketWriter(27).U8(1).U32(10000).Raw(kw).U8(1).Bytes()),
            context, default);
        Check.True(selfFrames.Select(f => f.Opcode).SequenceEqual(new ushort[] { 2038, 2251 }));

        selfFrames.Clear();
        peerFrames.Clear();
        var sprayBody = new byte[22];
        BinaryPrimitives.WriteInt32LittleEndian(sprayBody.AsSpan(13, 4), 500);
        BinaryPrimitives.WriteInt32LittleEndian(sprayBody.AsSpan(17, 4), 220);
        sprayBody[21] = 1;
        await routes[Client110SkinStoragePackets.UseSprayOpcode].HandleAsync(
            Req(2139, 12, sprayBody),
            context, default);
        Check.True(selfFrames.Select(f => f.Opcode).SequenceEqual(new ushort[] { 2139, 2434 }));
        Check.Equal((ushort)2434, peerFrames.Single().Opcode);
        // Transport may still hold all five notices (frame, equip, unequip, emoticon and spray).
        Check.Equal(5, deliveries.Count);
        Check.True(deliveries.All(current => current()));
        peerSession.Cancel();
        Check.True(deliveries.All(current => !current()), "Disconnected viewers must reject all queued skin notices");
    }

    private static PvfResourceProvider? OpenRealPvf()
    {
        string pvfPath = Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? @"C:\Games\110CN\110CN\Script.pvf";
        if (!File.Exists(pvfPath))
            return null;

        string[] profileCandidates =
        [
            Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") ?? string.Empty,
            Path.Combine(AppContext.BaseDirectory, "Data", "Client110Profile.json"),
            @"E:\PC\DNF100\DNF100\CloudLauncher100\worktrees\bridge-110cn-20261123\Server\Data\Client110Profile.json",
            @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json"
        ];
        string? profilePath = profileCandidates.FirstOrDefault(File.Exists);
        return profilePath is null ? null : new PvfResourceProvider(pvfPath, profilePath, budgetPolicy: ResourceBudgetPolicy.Client110);
    }

    private static Task ColdWeaponSkinCatalog()
    {
        using var provider = OpenRealPvf();
        if (provider is null) return Task.CompletedTask;

        // Use a separate cache to identify a real job-restricted weapon with no stackable alias.
        var resources = new CommerceResourceTexts(provider);
        var candidates = Client110SkinStorageCatalog.ParseWeaponSkinCandidates(resources.Text("etc/weaponskiniteminfo.dat"))
            .Order().Where(id => resources.TryResolve("equipment", id) is not null && resources.TryResolve("stackable", id) is null)
            .Take(64).ToArray();
        var warm = new LocalPvfItemTemplates(provider);
        warm.Prepare(candidates);
        var weapon = candidates.Select(warm.Get).First(t => t is { Kind: LocalItemKind.Weapon, UsableJobs: > 0 and < ushort.MaxValue })!;
        var jobs = Enumerable.Range(0, 16).Select(job => (byte)job);
        byte allowed = jobs.First(job => LocalItemRules.PermitsJob(weapon, job));
        byte denied = jobs.First(job => !LocalItemRules.PermitsJob(weapon, job));
        uint id = weapon.TemplateId;

        // After conversion the last physical copy can be gone. Only the shared skin survives a restart.
        var cold = new LocalPvfItemTemplates(provider);
        var catalog = new Client110SkinStorageCatalog(provider, cold);
        catalog.Prepare();
        var snapshot = new Client110SkinStorageSnapshot(1, new() { Owned = [new(4, id, 0)] }, new() { WeaponSkin = id });
        Check.True(cold.Get(id) is null, $"Weapon {id} must start outside the ordinary item cache");
        Check.Equal(0u, Client110SkinStorageRules.SelectedWeaponSkin(snapshot with { Account = new() }, allowed, 1, catalog));
        Check.True(cold.Get(id) is null);
        Check.Equal(id, Client110SkinStorageRules.SelectedWeaponSkin(snapshot, allowed, 1, catalog));
        Check.Equal(id, Client110SkinStorageRules.SanitizeSelections(snapshot, allowed, 1, catalog).WeaponSkin);
        Check.Equal(0u, Client110SkinStorageRules.SelectedWeaponSkin(snapshot, denied, 1, catalog));
        Check.True(!catalog.CanJobUseWeaponSkin(allowed, 490714450));
        Check.True(!cold.PreparedTemplateIds.Contains(490714450u));
        return Task.CompletedTask;
    }

    private static Task RealPvfCatalogProbe()
    {
        using var provider = OpenRealPvf();
        if (provider is null) return Task.CompletedTask;
        var items = new LocalPvfItemTemplates(provider);
        var catalog = new Client110SkinStorageCatalog(provider, items);
        int count = catalog.Prepare();
        Check.True(count >= 880, $"Expected >=880 skins from 110CN Script.pvf, actual={count}");
        Check.True(catalog.CutInGroupMappingCount >= 16);
        Check.Equal(2, catalog.WeaponRecipeCount);
        Check.True(catalog.WeaponCandidateCount > 1000);
        Check.True(catalog.EmotionCount >= 48);

        // Verify exact subtype classification on real 110CN skins
        Check.Equal((byte)0, catalog.GetSkin(20000)!.SubType); // main party frame
        Check.Equal((byte)1, catalog.GetSkin(60000)!.SubType); // character info BG
        Check.Equal((byte)2, catalog.GetSkin(50000)!.SubType); // party request frame
        Check.Equal((byte)3, catalog.GetSkin(80000)!.SubType); // party list frame
        Check.Equal((byte)2, catalog.GetSkin(400000054)!.SkinType); // 晴空之岚伤害字体
        Check.Equal((byte)7, catalog.GetSkin(70000)!.SkinType); // spray default

        // Verify representative real vouchers across categories:
        var village = catalog.GetVoucher(490714450);
        Check.True(village is { IsAccount: true, SkinType: 0 } && village.SkinIds.SequenceEqual(new uint[] { 440000005 })
            && village.Places.SequenceEqual(new[] { "village" }));
        Client110SkinStorageRules.RequireVoucherPlace(village!, inSeriaRoom: false);
        var fontVoucher = catalog.GetVoucher(490714260);
        Check.True(fontVoucher is { SkinType: 2 } && fontVoucher.SkinIds.Contains(400000054u));

        var multiEmoVoucher = catalog.GetVoucher(10305919);
        Check.True(multiEmoVoucher is { SkinType: 3, IsAccount: true } && multiEmoVoucher.SkinIds.Length == 4);

        var bgFrameVoucher = catalog.GetVoucher(10340783);
        Check.True(bgFrameVoucher is { SkinType: 0, IsAccount: false } && bgFrameVoucher.SkinIds.Contains(60001u));

        var emotionVoucher = catalog.GetVoucher(10348588);
        Check.True(emotionVoucher is { SkinType: 5, IsAccount: true, IsEmotionExpression: true } && emotionVoucher.SkinIds.Contains(40u));

        // Verify 110CN permanent background catalog lazy load on real Script.pvf (including Divine Realm designs)
        var bgCatalog = new LocalBackgroundResources(provider);
        Check.True(bgCatalog.Contains(0, 0));
        Check.True(bgCatalog.GetSource(490714373) is { Group: 1, Id: 16 });
        Check.True(bgCatalog.GetSource(10315506) is null); // expired fixed-date background still rejected
        return Task.CompletedTask;
    }

    private sealed class SeedExecutor(LocalAccountSnapshot account, LocalAssetsSnapshot assets, ICommandExecutor inner, bool bindSessionOwner = false) : ICommandExecutor
    {
        private bool _seeded;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is CacheSkins cache)
                return ValueTask.FromResult(new CommandEffect("Cached", new Client110SkinStorageOutcome(0, cache.Skins)));
            if (command is ReselectCommand)
                return ValueTask.FromResult(new CommandEffect("Select", new LocalEntryOutcome(LocalEntryStatus.Selected,
                    account with { OwnerGuid = context.SessionId, Phase = LocalEntryPhase.Selected }, ApplyState: true)
                    { Channel = new LocalChannelState(LocalChannelKind.Town) { SelectionGeneration = 2 } }));
            if (!_seeded && command is ObserveFrameCommand)
            {
                _seeded = true;
                var boundAccount = bindSessionOwner ? account with { OwnerGuid = context.SessionId } : account;
                var boundAssets = bindSessionOwner ? assets with { Owner = context.SessionId } : assets;
                return ValueTask.FromResult(new CommandEffect("Seed", new SeedOutcome(boundAccount, boundAssets)));
            }
            return inner.ExecuteAsync(command, context, token);
        }
    }

    private sealed record SeedOutcome(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status => "Seeded";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets];
    }

    private sealed class InMemorySkinStorageStore(IClient110SkinStorageCatalog catalog) : IClient110SkinStorageStore
    {
        private readonly Dictionary<string, Client110AccountSkinStorageState> _accounts = new(StringComparer.Ordinal);
        private readonly Dictionary<ushort, Client110CharacterSkinStorageState> _chars = new();
        private LocalAssetsSnapshot? _lastAssets;
        public bool InSeriaRoom { get; set; }
        public int ReadCount { get; private set; }
        public void SetWeapon(ushort character, uint weapon)
            => _chars[character] = new() { WeaponSkin = weapon, Owned = [new(4, weapon, 0)] };

        public Task<Client110SkinStorageSnapshot> ReadSkinStorageAsync(LocalAccountSnapshot expected, CancellationToken token)
        {
            ReadCount++;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            ushort charId = expected.Selected!.Id;
            var acc = _accounts.GetValueOrDefault(expected.Account) ?? Client110AccountSkinStorageState.Empty;
            var ch = _chars.GetValueOrDefault(charId) ?? Client110CharacterSkinStorageState.Empty;
            var snap = new Client110SkinStorageSnapshot(charId,
                Client110SkinStorageRules.NormalizeAccount(acc, now),
                Client110SkinStorageRules.MergeLegacyDamageFonts(ch, expected.Selected.Gameplay.DamageFonts, now));
            return Task.FromResult(snap);
        }

        public ValueTask<IPreparedCommandEffect> PrepareVoucherUseAsync(
            LocalAccountSnapshot expected, Client110SkinVoucherUseCommand command, LocalChannelTownScene? townScene, CancellationToken token)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var snap = ReadSkinStorageAsync(expected, token).Result;
            var assets = _lastAssets ?? throw new InvalidOperationException("Seed assets missing");
            var source = LocalItemRules.All(assets).SingleOrDefault(r => r.Location == 0 && r.Slot == command.Slot && r.Count > 0)
                ?? throw new Client110SkinStorageRefusal(3, "Empty slot");
            var def = catalog.GetVoucher(source.Template.TemplateId) ?? throw new Client110SkinStorageRefusal(3, "Unknown voucher");
            Client110SkinStorageRules.RequireVoucherPlace(def, townScene?.IsSeriaRoom ?? InSeriaRoom);
            if ((command.Action == 264) != def.IsEmotionExpression)
                throw new Client110SkinStorageRefusal(3, "Action mismatch");

            var acc = snap.Account;
            var ch = snap.Character;
            ImmutableArray<uint> granted;
            if (def.IsAccount)
            {
                if (!Client110SkinStorageRules.TryMergeOwned(acc.Owned, def.SkinType, def.SkinIds, 0, now, out var m, out granted))
                    throw new Client110SkinStorageRefusal(20, "Already owned");
                acc = acc with { Owned = m };
            }
            else
            {
                if (!Client110SkinStorageRules.TryMergeOwned(ch.Owned, def.SkinType, def.SkinIds, 0, now, out var m, out granted))
                    throw new Client110SkinStorageRefusal(20, "Already owned");
                ch = ch with { Owned = m };
            }
            ch = ch with { RecentAdded = Client110SkinStorageRules.AppendRecentAdded(ch.RecentAdded, def.SkinType, granted) };
            var nextAssets = LocalAssetMutations.PlanChange(expected, assets, [new(source.InstanceId, 1, source)], [], new());
            var nextSnap = new Client110SkinStorageSnapshot(expected.Selected!.Id, acc, ch);

            return ValueTask.FromResult<IPreparedCommandEffect>(new MemPrepared(() =>
            {
                _accounts[expected.Account] = acc;
                _chars[expected.Selected.Id] = ch;
                _lastAssets = nextAssets;
            }, new Client110SkinStorageOutcome(0, nextSnap, Account: expected, Assets: nextAssets, AffectedSkinType: def.SkinType, GrantedSkins: granted, TouchedOrdinaryBag: true)));
        }

        public ValueTask<IPreparedCommandEffect> PrepareSelectAsync(
            LocalAccountSnapshot expected, Client110SkinSelectCommand command, CancellationToken token)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var snap = ReadSkinStorageAsync(expected, token).Result;
            var (nextChar, ackSkins, visChanged) = Client110SkinStorageRules.ApplySelect(snap, command, expected.Selected!.Job, now, catalog);
            var nextSnap = snap with { Character = nextChar };
            return ValueTask.FromResult<IPreparedCommandEffect>(new MemPrepared(() =>
            {
                _chars[expected.Selected.Id] = nextChar;
            }, new Client110SkinStorageOutcome(0, nextSnap, AffectedSkinType: (byte)command.Type, AppliedSkins: ackSkins, AppearanceChanged: visChanged)));
        }

        public ValueTask<IPreparedCommandEffect> PrepareMakeWeaponSkinAsync(
            LocalAccountSnapshot expected, Client110MakeWeaponSkinCommand command, CancellationToken token)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var snap = ReadSkinStorageAsync(expected, token).Result;
            var assets = _lastAssets!;
            var weapon = LocalItemRules.All(assets).Single(r => r.Location == 0 && r.Slot == command.ItemSlot);
            var recipe = catalog.GetWeaponSkinRecipe(command.MakeMode)!;
            var mat = LocalItemRules.All(assets).Single(r => r.Location == 0 && r.Template.TemplateId == recipe.MaterialItemId);
            Check.True(Client110SkinStorageRules.TryMergeOwned(snap.Account.Owned, 4, [weapon.Template.TemplateId], 0, now, out var merged, out var granted));
            var acc = snap.Account with { Owned = merged };
            var ch = snap.Character with { RecentAdded = Client110SkinStorageRules.AppendRecentAdded(snap.Character.RecentAdded, 4, granted) };
            var nextAssets = LocalAssetMutations.PlanChange(expected, assets, [new(weapon.InstanceId, 1, weapon), new(mat.InstanceId, 1, mat)], [], new());
            var nextSnap = new Client110SkinStorageSnapshot(expected.Selected!.Id, acc, ch);
            return ValueTask.FromResult<IPreparedCommandEffect>(new MemPrepared(() =>
            {
                _accounts[expected.Account] = acc;
                _chars[expected.Selected.Id] = ch;
                _lastAssets = nextAssets;
            }, new Client110SkinStorageOutcome(0, nextSnap, Account: expected, Assets: nextAssets, AffectedSkinType: 4, GrantedSkins: granted, TouchedOrdinaryBag: true)));
        }

        public ValueTask<IPreparedCommandEffect> PrepareEmoticonShortcutSaveAsync(
            LocalAccountSnapshot expected, Client110EmoticonShortcutSaveCommand command, CancellationToken token)
        {
            var snap = ReadSkinStorageAsync(expected, token).Result;
            var acc = command.IsAccount ? snap.Account with { EmoticonShortcuts = command.Entries } : snap.Account;
            var ch = command.IsAccount ? snap.Character : snap.Character with { EmoticonShortcuts = command.Entries };
            var nextSnap = new Client110SkinStorageSnapshot(expected.Selected!.Id, acc, ch);
            return ValueTask.FromResult<IPreparedCommandEffect>(new MemPrepared(() =>
            {
                _accounts[expected.Account] = acc;
                _chars[expected.Selected.Id] = ch;
            }, new Client110SkinStorageOutcome(0, nextSnap)));
        }

        public ValueTask<IPreparedCommandEffect> PrepareChangeEmotionAsync(
            LocalAccountSnapshot expected, Client110ChangeEmotionCommand command, CancellationToken token)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var snap = ReadSkinStorageAsync(expected, token).Result;
            if (command.EmotionId != 0 && catalog.IsKnownEmotion(command.EmotionId, out bool reqUnlock) && reqUnlock
                && !Client110SkinStorageRules.OwnsSkin(snap, 5, command.EmotionId, now))
                throw new Client110SkinStorageRefusal(1, "Not unlocked");
            var ch = snap.Character with { EmotionId = command.EmotionId };
            var nextSnap = snap with { Character = ch };
            return ValueTask.FromResult<IPreparedCommandEffect>(new MemPrepared(() =>
            {
                _chars[expected.Selected!.Id] = ch;
            }, new Client110SkinStorageOutcome(0, nextSnap, AppliedEmotionId: command.EmotionId)));
        }

        public void SeedAssets(LocalAssetsSnapshot assets) => _lastAssets = assets;

        private sealed class MemPrepared(Action commit, Client110SkinStorageOutcome outcome) : IPreparedCommandEffect
        {
            public CommandEffect Success { get; } = new("Client110SkinStorage", outcome);
            public CommandEffect? Commit() { commit(); return null; }
            public void Dispose() { }
        }
    }
}

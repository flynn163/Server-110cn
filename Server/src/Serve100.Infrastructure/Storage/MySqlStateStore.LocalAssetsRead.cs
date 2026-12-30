using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    // The existing table stores positive counts. Native NPC limits are capped at Int32.MaxValue,
    // leaving this value for a refunded-to-zero period without erasing older purchase records.
    private const uint EmptyNpcQuota=uint.MaxValue;
    private ILocalAssetCarryPolicy? _assetCarryPolicy;

    public void BindAssetCarryPolicy(ILocalAssetCarryPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var previous = Interlocked.CompareExchange(ref _assetCarryPolicy, policy, null);
        if (previous is not null && !ReferenceEquals(previous, policy))
            throw new InvalidOperationException("Asset carry policy is already bound.");
    }

    public async Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected, CancellationToken token)
        =>await ReadAssetsAsync(expected,null,token);

    public async Task<bool> AreDungeonCountReceiptsCurrentAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot previous,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!previous.Current(expected)||previous.AccountRevision!=expected.AssetRevision
            ||previous.ReceiptStoreSnapshot is not ReceiptJson memo||memo.CharacterId!=previous.CharacterId
            ||!ReferenceEquals(memo.Values,previous.Receipts)||memo.Generation.Length!=System.Security.Cryptography.SHA256.HashSizeInBytes)
            return false;
        try
        {
            await using var db=await _factory.OpenAsync(token);
            using var command=db.CreateCommand();
            command.CommandText="""
                SELECT 1 FROM local_entry_accounts a
                JOIN local_entry_characters c ON c.account=a.account AND c.id=a.selected_id
                JOIN local_character_receipt_generations r ON r.character_id=c.id
                WHERE a.account=@account AND a.owner=@owner AND a.epoch=@epoch AND a.phase=@phase
                    AND a.selected_id=@id AND c.revision=@revision AND a.asset_revision=@assetRevision
                    AND r.receipt_generation=@generation
                """;
            command.Parameters.AddWithValue("@account",expected.Account);
            command.Parameters.AddWithValue("@owner",OwnerBytes(expected.OwnerGuid));
            command.Parameters.AddWithValue("@epoch",expected.Epoch);
            command.Parameters.AddWithValue("@phase",(int)expected.Phase);
            command.Parameters.AddWithValue("@id",previous.CharacterId);
            command.Parameters.AddWithValue("@revision",previous.Revision);
            command.Parameters.AddWithValue("@assetRevision",previous.AccountRevision);
            command.Parameters.AddWithValue("@generation",memo.Generation.ToArray());
            return await command.ExecuteScalarAsync(token) is not null;
        }
        catch(MySqlException error)
        {
            token.ThrowIfCancellationRequested();
            throw new LocalEntryPersistenceException("DungeonCountReceiptsQuery",error);
        }
    }

    public async Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot? previous,CancellationToken token)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            if (await TryReadFastAssetsAsync(db, expected, token) is { } fastAssets)
                return fastAssets;
            await using var transaction = await db.BeginTransactionAsync(
                IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var (current,assets,_)=await ReadGameplaySnapshot(db,transaction,expected,false,token,
                fenceBeforeAssets:true,selectedCharacterOnly:true,pickupAssets:previous,loginRead:true);
            LocalAssetsRules.Validate(assets, current);
            token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(token);
            RememberCommittedSnapshot(current, assets);
            return assets;
        }
        catch (MySqlException error)
        {
            token.ThrowIfCancellationRequested();
            throw new LocalEntryPersistenceException("AssetsQuery", error);
        }
    }

    private static void FenceAssets(LocalAccountSnapshot current, LocalAccountSnapshot expected)
    {
        FenceAssetVersions(current, expected);
        if (current.Selected!.Weapon != expected.Selected!.Weapon)
            throw new LocalEntryLeaseException();
    }

    private static void FenceAssetVersions(LocalAccountSnapshot current, LocalAccountSnapshot expected)
    {
        // Fence includes the shared wallets and account asset revision.
        Fence(current, expected);
        if (current.Selected is not { } selected || expected.Selected is not { } previous ||
            selected.Revision != previous.Revision)
            throw new LocalEntryLeaseException();
    }

    private async Task<LocalAssetsSnapshot> ReadAssets(MySqlConnection db, MySqlTransaction transaction,
        LocalAccountSnapshot account, CancellationToken token, ReceiptJson? expectedReceipts = null) =>
        (await ReadAssetsAndReceipts(db, transaction, account, token, expectedReceipts)).Assets;

    // The character and account foreign keys are independent. Read worn rows by wearer
    // even when their account differs, so the reader can report the offending instance.
    // Separate item and shared-material projections avoid MySQL's BLOB
    // temporary table + filesort on UNION ALL ... ORDER BY.
    private const string AssetProjectionSql = """
                SELECT instance_id,template_id,quality_seed,durability,maximum_durability,minimum_level,usable_jobs,
                    resource_hash,location,slot,raw119,attributes_json,detail,weapon_qualification_json,account=@account AS account_matches
                FROM local_weapon_assets
                WHERE (character_id=@id AND (account=@account OR location=3))
                    OR (account=@account AND location=12);

                SELECT instance_id,template_json,`count`,location,slot,attributes_json,raw119,detail,account=@account AS account_matches
                FROM local_item_assets
                WHERE (character_id=@id AND (account=@account OR location=3))
                    OR (account=@account AND location IN (12,44,45,48));

                SELECT instance_id,template_json,`count`,0,slot,attributes_json,raw119,detail
                FROM local_shared_material_assets WHERE account=@account;

                SELECT restriction_id,period_start,`count` FROM local_cash_purchases
                WHERE account=@account ORDER BY period_start;

                SELECT c.gold,c.coin,c.personal_capacity_100,a.cargo_capacity,c.bag_expansion,
                    a.oculus_guide_bindings_json,a.treasure_gauge,a.unique_avatar_gauge,
                    COALESCE((SELECT points FROM local_rental_balance WHERE account=a.account),0),
                    (SELECT `value` FROM foundation_state WHERE key_hash=UNHEX(SHA2(CONCAT(_binary'epic-book:v1:',a.account),256))
                        AND `key`=CONCAT(_binary'epic-book:v1:',a.account)),
                    c.extended_cargo_capacity
                FROM local_entry_characters c JOIN local_entry_accounts a ON a.account=c.account
                WHERE c.id=@id AND c.account=@account
                """;

    private async Task<(LocalAssetsSnapshot Assets, ReceiptJson? Receipts)> ReadAssetsAndReceipts(
        MySqlConnection db, MySqlTransaction transaction, LocalAccountSnapshot account, CancellationToken token,
        ReceiptJson? expectedReceipts = null, bool fingerprintCache = true)
    {
        var selected = account.Selected ?? throw new LocalEntryLeaseException();
        LocalAssetsSnapshot snapshot;
        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction;
            command.Parameters.AddWithValue("@account", account.Account);
            command.Parameters.AddWithValue("@id", (long)selected.Id);
            command.CommandText = AssetProjectionSql;
            await using var reader = await command.ExecuteReaderAsync(token);
            (snapshot, _) = await ReadAssetProjectionResults(reader, account, token);
            if (await reader.NextResultAsync(token))
                throw new InvalidDataException("Asset projection contains an unexpected result.");
        }
        var receipts = await ReadReceiptJsonAsync(db, transaction, selected.Id, token, expectedReceipts, fingerprintCache);
        return (BindCarrySnapshot(account, snapshot with { Receipts = receipts.Values,ReceiptStoreSnapshot=receipts.Memo }), receipts.Memo);
    }

    private static void RequireMatchingAssetAccount(MySqlDataReader reader, int ordinal)
    {
        if (!reader.GetBoolean(ordinal))
        {
            string instanceId = ReadLocalUtf8(reader, reader.GetOrdinal("instance_id"));
            throw new InvalidDataException($"Worn equipment {instanceId} belongs to a different account than its character.");
        }
    }

    private async Task<(LocalAssetsSnapshot Assets, LocalCharacter Selected)> ReadAssetProjectionResults(
        MySqlDataReader reader, LocalAccountSnapshot account, CancellationToken token, bool populateWorn = false)
    {
        var selected = account.Selected ?? throw new LocalEntryLeaseException();
        var weapons = ImmutableArray.CreateBuilder<LocalWeaponAsset>();
        var items = ImmutableArray.CreateBuilder<LocalItemAsset>();
        var cashPurchases = ImmutableDictionary.CreateBuilder<uint, LocalCashPurchaseCount>();
        LocalAssetsSnapshot snapshot;
        while (await reader.ReadAsync(token))
        {
            RequireMatchingAssetAccount(reader, 14);
            var weapon = ReadLocalWeaponAsset(reader, 0);
            weapons.Add(weapon);
            if (populateWorn && weapon.Location == 3)
                selected = WithWornWeapon(selected, weapon);
        }
        weapons.Sort(static (left, right) =>
        {
            int cmp = left.Location.CompareTo(right.Location);
            return cmp != 0 ? cmp : left.Slot.CompareTo(right.Slot);
        });

        if (!await reader.NextResultAsync(token))
            throw new InvalidDataException("Asset item result set is absent.");
        while (await reader.ReadAsync(token))
        {
            RequireMatchingAssetAccount(reader, 8);
            var item = ReadLocalItemAsset(reader, 0);
            items.Add(item);
            if (populateWorn && item.Location == 3)
                selected = WithWornItem(selected, item);
        }

        if (!await reader.NextResultAsync(token))
            throw new InvalidDataException("Shared material asset result set is absent.");
        while (await reader.ReadAsync(token))
        {
            items.Add(ReadLocalItemAsset(reader, 0));
        }
        items.Sort(static (left, right) =>
        {
            int cmp = left.Location.CompareTo(right.Location);
            return cmp != 0 ? cmp : left.Slot.CompareTo(right.Slot);
        });

        if (!await reader.NextResultAsync(token))
            throw new InvalidDataException("Asset cash purchase result set is absent.");
        while (await reader.ReadAsync(token))
        {
            uint key=checked((uint)reader.GetInt64(0)),stored=checked((uint)reader.GetInt64(2));
            cashPurchases[key]=new(reader.GetInt64(1),LocalNpcPurchaseRules.IsCounter(key)&&stored==EmptyNpcQuota?0u:stored);
        }

        if (!await reader.NextResultAsync(token) || !await reader.ReadAsync(token))
            throw new LocalEntryLeaseException();
        snapshot = new(account.OwnerGuid, account.Epoch, selected.Id, selected.Revision, weapons.ToImmutable())
        {
            Items = items.ToImmutable(),
            Gold = reader.GetInt64(0),
            Coin = reader.GetInt64(1),
            PersonalCargoCapacity = checked((ushort)reader.GetInt64(2)),
            ExtendedPersonalCargoCapacity = ReadExtendedCargoCapacity(reader, 10),
            AccountCargoCapacity = checked((ushort)reader.GetInt64(3)),
            BagExpansion = checked((ushort)reader.GetInt64(4)),
            OculusGuideBindings = JsonSerializer.Deserialize<ImmutableArray<LocalOculusGuideBinding>>(ReadLocalUtf8(reader, 5)),
            RentalPoints = checked((uint)reader.GetInt64(8)),
            EpicPieces=reader.IsDBNull(9)?ImmutableDictionary<uint,int>.Empty:
                JsonSerializer.Deserialize<ImmutableDictionary<uint,int>>(ReadLocalUtf8(reader,9))
                    ??throw new InvalidDataException("Stored epic book is invalid"),
            TreasureGauge = checked((uint)reader.GetInt64(6)),
            UniqueAvatarGauge = checked((int)reader.GetInt64(7)),
            Cera = account.Cera,
            Mileage=account.Mileage,
            Summer2021=account.Summer2021,
            Backgrounds=account.Backgrounds,
            AccountCargoGold = account.AccountCargoGold,
            AccountRevision = account.AssetRevision,
            CashPurchases = cashPurchases.ToImmutable(),
            Exchange = account.Exchange,
            Premium = account.Premium
        };
        return (snapshot, selected);
    }

    private ushort ReadExtendedCargoCapacity(MySqlDataReader reader, int ordinal)
        => LocalCashCargoRules.ExtendedCapacityFromStorage(checked((ushort)reader.GetInt64(ordinal)), _client110ExtendedCargo);

    private LocalAssetsSnapshot BindCarrySnapshot(LocalAccountSnapshot account, LocalAssetsSnapshot snapshot)
    {
        var policy = Volatile.Read(ref _assetCarryPolicy);
        var odd = Volatile.Read(ref _weiyangAttributeCatalog);
        return policy is null ? snapshot : snapshot with
        {
            CarryLimits = new(policy, LocalAssetCarryingRules.MaximumWeight(
                account.Selected ?? throw new LocalEntryLeaseException(), snapshot with {CarryLimits=null}, odd), odd)
        };
    }

    private LocalWeaponAsset ReadLocalWeaponAsset(MySqlDataReader reader, int start)
    {
        uint template = checked((uint)reader.GetInt64(start + 1));
        ushort maximum = checked((ushort)reader.GetInt64(start + 4));
        byte minimum = checked((byte)reader.GetInt64(start + 5));
        ushort jobs = checked((ushort)reader.GetInt64(start + 6));
        string hash = ReadLocalUtf8(reader, start + 7);
        string attributesJson = ReadLocalUtf8(reader, start + 11);
        var weapon = new LocalEquippedWeapon(Guid.ParseExact(ReadLocalUtf8(reader, start), "N"), template,
            checked((uint)reader.GetInt64(start + 2)), checked((ushort)reader.GetInt64(start + 3)), maximum, minimum, jobs, hash)
        {
            Qualification = WeaponQualification(template, hash, ReadLocalUtf8(reader, start + 13), maximum, minimum, jobs, attributesJson)
        };
        var attributes = attributesJson == "null" ? null : JsonSerializer.Deserialize<LocalItemAttributes>(attributesJson);
        return new(weapon, checked((byte)reader.GetInt64(start + 8)), checked((ushort)reader.GetInt64(start + 9)),
            ReadLocalBlob(reader, start + 10), attributes, ReadLocalBlob(reader, start + 12))
        {
            FrozenTemplate = ReadFrozenWeaponTemplate(attributesJson)
        };
    }

    private LocalItemAsset ReadLocalItemAsset(MySqlDataReader reader, int start)
    {
        var row=new LocalItemAsset(Guid.ParseExact(ReadLocalUtf8(reader, start), "N"),
            ReadAssetJson<LocalItemTemplate>(ReadLocalUtf8(reader, start + 1), "Saved item template is absent."),
            checked((uint)reader.GetInt64(start + 2)), checked((byte)reader.GetInt64(start + 3)),
            checked((ushort)reader.GetInt64(start + 4)),
            ReadAssetJson<LocalItemAttributes>(ReadLocalUtf8(reader, start + 5), "Saved item attributes are absent."),
            ReadLocalBlob(reader, start + 6), ReadLocalBlob(reader, start + 7));
        // Worn login rows and locked writer re-reads share both proven legacy
        // restorations: fusion ability and reviewed quest-box acquisition.
        // These immutable read views never update SQL.
        row=LocalAmalgamationCore.RestoreOzmaFilm(row,Volatile.Read(ref _amalgamationCatalog));
        return Volatile.Read(ref _condensedChaosLegacy)?.Restore(row)??row;
    }
}

using System.Collections.Immutable;
using System.Data;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private ILocalItemTemplates? _weaponTemplates;
    private LocalMarriageBonuses? _marriageBonuses;

    public void BindMarriageBonuses(LocalMarriageBonuses bonuses)
    {
        var prior=Interlocked.CompareExchange(ref _marriageBonuses,bonuses,null);
        if(prior!=null&&!ReferenceEquals(prior,bonuses))throw new InvalidOperationException("Marriage bonuses are already bound");
    }

    public void BindWeaponTemplates(ILocalItemTemplates templates)
    {
        ArgumentNullException.ThrowIfNull(templates);
        var prior = Interlocked.CompareExchange(ref _weaponTemplates, templates, null);
        if (prior is not null && !ReferenceEquals(prior, templates))
            throw new InvalidOperationException("Weapon resource catalog is already bound.");
    }

    public async Task<LocalAccountSnapshot> ReadLocalEntryAsync(Guid owner, long epoch, CancellationToken token)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            await using var transaction = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, cancellationToken: token);
            var accountName = await ResolveOwnerAccountAsync(db, transaction, owner, token);
            var snapshot = await ReadLocalSnapshot(db, transaction, token, accountName);
            Fence(snapshot, owner, epoch);
            token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(token);
            return snapshot;
        }
        catch (MySqlException error)
        {
            token.ThrowIfCancellationRequested();
            throw new LocalEntryPersistenceException("Query", error);
        }
    }

    // Account and selected-character revisions are the durable fence for the
    // published session snapshot. The complete roster is read only when this
    // lightweight check rejects; the eventual write still re-reads and fences
    // its own transaction before committing.
    public async Task<bool> IsLocalEntryCurrentAsync(LocalAccountSnapshot expected, CancellationToken token)
    {
        if (expected.OwnerGuid == Guid.Empty)
            return false;
        try
        {
            await using var db = await _factory.OpenAsync(token);
            using var command = db.CreateCommand();
            command.CommandText = """
                SELECT a.phase,a.selected_id,a.asset_revision,c.revision
                FROM local_entry_accounts a
                LEFT JOIN local_entry_characters c ON c.account=a.account AND c.id=a.selected_id
                WHERE a.account=@account AND a.owner=@owner AND a.epoch=@epoch
                """;
            command.Parameters.AddWithValue("@account", expected.Account);
            command.Parameters.AddWithValue("@owner", OwnerBytes(expected.OwnerGuid));
            command.Parameters.AddWithValue("@epoch", expected.Epoch);
            await using var reader = await command.ExecuteReaderAsync(token);
            if (!await reader.ReadAsync(token) || reader.GetInt64(0) != (long)expected.Phase)
                return false;
            bool selected = !reader.IsDBNull(1);
            if (selected != (expected.Selected is not null))
                return false;
            if (selected && (checked((ushort)reader.GetInt64(1)) != expected.Selected!.Id
                || reader.IsDBNull(3) || reader.GetInt64(3) != expected.Selected.Revision))
                return false;
            if (reader.GetInt64(2) != expected.AssetRevision)
                return false;
            token.ThrowIfCancellationRequested();
            return true;
        }
        catch (MySqlException error)
        {
            token.ThrowIfCancellationRequested();
            throw new LocalEntryPersistenceException("Query", error);
        }
    }

    public async Task ValidateLocalOwnerAsync(LocalAccountSnapshot expected, CancellationToken token)
    {
        try
        {
            await using var db = await _factory.OpenAsync(token);
            using var command = db.CreateCommand();
            command.CommandText = """
                SELECT 1 FROM local_entry_accounts WHERE account=@account AND owner=@owner AND epoch=@epoch
                """;
            command.Parameters.AddWithValue("@account", expected.Account);
            command.Parameters.AddWithValue("@owner", OwnerBytes(expected.OwnerGuid));
            command.Parameters.AddWithValue("@epoch", expected.Epoch);
            if (expected.OwnerGuid == Guid.Empty || await command.ExecuteScalarAsync(token) is null)
                throw new LocalEntryLeaseException();
            token.ThrowIfCancellationRequested();
        }
        catch (MySqlException error)
        {
            token.ThrowIfCancellationRequested();
            throw new LocalEntryPersistenceException("Query", error);
        }
    }

    public async Task ValidateLocalCharacterAsync(LocalAccountSnapshot expected, CancellationToken token)
    {
        if (expected.OwnerGuid == Guid.Empty || expected.Selected is not { } selected)
            throw new LocalEntryLeaseException();
        try
        {
            await using var db = await _factory.OpenAsync(token);
            using var command = db.CreateCommand();
            // One consistent SELECT fences the published character identity. It
            // neither reads nor publishes gameplay/assets; mutations still use
            // their complete snapshot validation inside the original transaction.
            command.CommandText = """
                SELECT 1 FROM local_entry_accounts a
                JOIN local_entry_characters c ON c.account=a.account AND c.id=a.selected_id
                WHERE a.account=@account AND a.owner=@owner AND a.epoch=@epoch AND a.phase=@phase
                    AND a.selected_id=@id AND c.revision=@revision
                """;
            command.Parameters.AddWithValue("@account", expected.Account);
            command.Parameters.AddWithValue("@owner", OwnerBytes(expected.OwnerGuid));
            command.Parameters.AddWithValue("@epoch", expected.Epoch);
            command.Parameters.AddWithValue("@phase", (int)expected.Phase);
            command.Parameters.AddWithValue("@id", selected.Id);
            command.Parameters.AddWithValue("@revision", selected.Revision);
            if (await command.ExecuteScalarAsync(token) is null)
                throw new LocalEntryLeaseException();
            token.ThrowIfCancellationRequested();
        }
        catch (MySqlException error)
        {
            token.ThrowIfCancellationRequested();
            throw new LocalEntryPersistenceException("Query", error);
        }
    }
    public async Task<int> ReadUniqueAvatarGaugeAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        if(expected.OwnerGuid==Guid.Empty||expected.Selected is not {} selected)throw new LocalEntryLeaseException();
        try
        {
            await using var db=await _factory.OpenAsync(token);
            using var command=db.CreateCommand();
            command.CommandText="""
                SELECT a.unique_avatar_gauge FROM local_entry_accounts a
                JOIN local_entry_characters c ON c.account=a.account AND c.id=a.selected_id
                WHERE a.account=@account AND a.owner=@owner AND a.epoch=@epoch AND a.phase=@phase
                    AND a.selected_id=@id AND c.revision=@revision AND a.asset_revision=@assetRevision
                """;
            command.Parameters.AddWithValue("@account",expected.Account);
            command.Parameters.AddWithValue("@owner",OwnerBytes(expected.OwnerGuid));
            command.Parameters.AddWithValue("@epoch",expected.Epoch);
            command.Parameters.AddWithValue("@phase",(int)expected.Phase);
            command.Parameters.AddWithValue("@id",selected.Id);
            command.Parameters.AddWithValue("@revision",selected.Revision);
            command.Parameters.AddWithValue("@assetRevision",expected.AssetRevision);
            if(await command.ExecuteScalarAsync(token) is not long gauge)throw new LocalEntryLeaseException();
            return checked((int)gauge);
        }
        catch(MySqlException error)
        {
            token.ThrowIfCancellationRequested();
            throw new LocalEntryPersistenceException("UniqueAvatarGaugeQuery",error);
        }
    }

    private static readonly string SnapshotProjectionSql = BuildSnapshotProjectionSql(false);
    private static readonly string SelectedSnapshotProjectionSql = BuildSnapshotProjectionSql(true);

    private static string BuildSnapshotProjectionSql(bool selectedOnly)
    {
        string characterFilter = selectedOnly ? " AND c.id=@id" : "";
        string accountAndCharacters = $"""
                SELECT owner,epoch,phase,selected_id,cera,asset_revision,game_options,cargo_gold,hotkeys,mileage,mileage_by_cashshop,today_mileage,summer2021_mask,summer2021_chance,summer2021_claimed,backgrounds_json,background_group,background_id,
                    character_slot_expansion,
                    COALESCE((SELECT block0 FROM local_account_quick_chat q WHERE q.account=local_entry_accounts.account),X''),
                    COALESCE((SELECT block1 FROM local_account_quick_chat q WHERE q.account=local_entry_accounts.account),X''),
                    (SELECT state_json FROM local_account_adventure v WHERE v.account=local_entry_accounts.account),
                    COALESCE((SELECT game_options FROM local_account_client110_options o WHERE o.account=local_entry_accounts.account),X''),
                    (SELECT profiles FROM local_account_client110_keys k WHERE k.account=local_entry_accounts.account)
                FROM local_entry_accounts WHERE account=@account;
                SELECT id,storage_slot,name,job,level,created,revision,stats_json,resource_hash,town,area,x,y,direction,state,wire_tail,
                    return_town,return_area,return_x,return_y,return_direction,c.gameplay_json,
                    EXISTS(SELECT 1 FROM local_character_receipts r WHERE r.character_id=c.id),mh.payload,COALESCE(({MailOffer}),FALSE),
                    {MailboxRowPayloadSql(offer:MailOffer)}
                FROM local_entry_characters c {MailHeaderJoin} WHERE account=@account{characterFilter} ORDER BY storage_slot,id
                """;
        const string rosterWorn = """
                SELECT w.character_id,w.instance_id,w.template_id,w.quality_seed,w.durability,w.maximum_durability,
                    w.minimum_level,w.usable_jobs,w.resource_hash,w.location,w.slot,w.raw119,w.attributes_json,w.detail,w.weapon_qualification_json,
                    w.account=c.account
                FROM local_weapon_assets w JOIN local_entry_characters c ON c.id=w.character_id
                WHERE c.account=@account AND w.location=3 ORDER BY w.character_id,w.slot;
                SELECT i.character_id,i.instance_id,i.template_json,i.count,i.location,i.slot,i.attributes_json,i.raw119,i.detail,
                    i.account=c.account
                FROM local_item_assets i JOIN local_entry_characters c ON c.id=i.character_id
                WHERE c.account=@account AND i.location=3 ORDER BY i.character_id,i.slot
                """;
        return accountAndCharacters + (selectedOnly ? "" : ";\n" + rosterWorn) + ";\n" + SnapshotAccountFactsSql;
    }

    private async Task<LocalAccountSnapshot> ReadLocalSnapshot(
        MySqlConnection db, MySqlTransaction transaction, CancellationToken token, string accountName,
        bool validateGlobalAssets = true, ImmutableArray<LocalCharacter> mailboxCandidates = default)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@account", accountName);
        IReadOnlyDictionary<string, LocalGameplayProfile> profiles = ImmutableDictionary<string, LocalGameplayProfile>.Empty;
        string projection=OfferRosterMailboxes(command,SnapshotProjectionSql,mailboxCandidates,out var offeredRoster);
        command.CommandText = projection + (validateGlobalAssets ? ";\n" + GlobalIdentityQuery(command,out profiles,ScopedAssetIdentitySql) : "");
        await using var reader = await command.ExecuteReaderAsync(token);
        var snapshot = await ReadLocalSnapshotResults(reader, accountName, validateGlobalAssets, profiles, token,
            offeredRoster:offeredRoster);
        if (await reader.NextResultAsync(token))
            throw new InvalidDataException("The local snapshot contains an unexpected result.");
        return snapshot;
    }

    private async Task<LocalAccountSnapshot> ReadLocalSnapshotResults(MySqlDataReader reader, string accountName,
        bool validateGlobalAssets, IReadOnlyDictionary<string, LocalGameplayProfile> profiles, CancellationToken token,
        ushort? scopedCharacter = null,LocalMailboxState? offeredMailbox=null,
        IReadOnlyDictionary<ushort,LocalMailboxState>? offeredRoster=null)
    {
        Guid owner;
        long epoch, cera, assetRevision, cargoGold;
        LocalMileageWallet mileage;
        LocalMidsummer2021State summer2021;
        LocalBackgroundState backgrounds;
        LocalEntryPhase phase;
        ushort? selectedId;
        ImmutableArray<byte> options, hotkeys;
        LocalAccountSnapshot snapshot;
        if (!await reader.ReadAsync(token))
            throw new LocalEntryLeaseException();
        owner = reader.IsDBNull(0) ? Guid.Empty : Guid.ParseExact(ReadLocalUtf8(reader, 0), "N");
        epoch = reader.GetInt64(1);
        phase = (LocalEntryPhase)checked((int)reader.GetInt64(2));
        selectedId = reader.IsDBNull(3) ? null : checked((ushort)reader.GetInt64(3));
        if (scopedCharacter is { } required && selectedId != required)
            throw new LocalEntryLeaseException();
        cera = reader.GetInt64(4);
        assetRevision = reader.GetInt64(5);
        options = ReadLocalBlob(reader, 6);
        cargoGold = reader.GetInt64(7);
        hotkeys = ReadLocalBlob(reader, 8);
        mileage=new(reader.GetInt32(9),reader.GetInt32(10),reader.GetInt32(11));LocalMileageRules.Validate(mileage);
        summer2021=new(checked((uint)reader.GetInt32(12)),reader.GetByte(13),reader.GetBoolean(14));LocalMidsummer2021Rules.ValidateState(summer2021);
        backgrounds=ReadBackgroundState(ReadLocalBlob(reader,15),reader.GetByte(16),reader.GetUInt16(17));
        byte characterSlotExpansion = checked((byte)reader.GetInt64(18));
        var adventure=reader.IsDBNull(21)?LocalAdventureState.Empty:ReadAdventureState(reader.GetFieldValue<byte[]>(21));
        var client110Options = ReadLocalBlob(reader, 22);
        var keyProfiles=reader.IsDBNull(23) ? Client110KeyProfiles.Empty
            : JsonSerializer.Deserialize<Client110KeyProfiles>(reader.GetFieldValue<byte[]>(23))
                ??throw new InvalidDataException("Missing 110 character hotkey profiles");
        keyProfiles.Validate();
        var quickChat=new LocalQuickChatState(ReadLocalBlob(reader,19),ReadLocalBlob(reader,20));
        LocalQuickChatRules.Validate(quickChat);
        // Keep the same transaction and ordered result sets, but send the
        // fixed snapshot reads in one connector command.
        if (!await reader.NextResultAsync(token))
            throw new InvalidDataException("The local character result is absent.");
        var characters = await ReadLocalCharactersAsync(reader, token,offeredMailbox,offeredRoster);
        if (scopedCharacter is null)
        {
            var indexes = characters.Select((character, index) => (character.Id, Index: index))
                .ToDictionary(entry => entry.Id, entry => entry.Index);
            if (!await reader.NextResultAsync(token))
                throw new InvalidDataException("The local worn weapon result is absent.");
            await ReadLocalWornWeaponsAsync(reader, characters, indexes, token);
            if (!await reader.NextResultAsync(token))
                throw new InvalidDataException("The local worn item result is absent.");
            await ReadLocalWornItemsAsync(reader, characters, indexes, token);
        }

        var entries = LocalRosterLayoutRules.Ordered(characters.ToImmutable());
        foreach (var character in entries)
        {
            _ = LocalCharacterRenameRules.State(character);
            _ = LocalDamageFontRules.State(character.Gameplay);
        }
        var selected = selectedId is { } id
            ? entries.SingleOrDefault(character => character.Id == id)
                ?? throw new InvalidDataException("The selected local character is absent.")
            : null;
        if (!await reader.NextResultAsync(token))
            throw new InvalidDataException("The account exchange count result is absent.");
        var exchange = await ReadFateExchange(reader, assetRevision, token);
        if (!await reader.NextResultAsync(token))
            throw new InvalidDataException("The account premium result is absent.");
        var premium = await ReadPremium(reader, characterSlotExpansion, token);
        snapshot = new LocalAccountSnapshot(accountName, owner, epoch, phase,
            entries, selected, cera, AssetRevision: assetRevision)
        {
            Exchange = exchange,
            GameOptions = options,
            Client110GameOptions = client110Options,
            QuickChat = quickChat,
            Adventure = adventure,
            AdventureEconomy = _adventureEconomy,
            MarriageBonuses = _marriageBonuses,
            Hotkeys = hotkeys,
            KeyProfiles110 = keyProfiles,
            Premium = premium,
            AccountCargoGold = cargoGold,
            Mileage=mileage,
            Summer2021=summer2021,
            Backgrounds=backgrounds
        };
        if (validateGlobalAssets)
        {
            if (!await reader.NextResultAsync(token))
                throw new InvalidDataException("The global asset identity result is absent.");
            _ = await ReadGlobalAssetIdentityResults(reader, snapshot, token, profiles);
        }
        return snapshot;
    }

    private async Task<ImmutableArray<LocalCharacter>.Builder> ReadLocalCharactersAsync(
        MySqlDataReader reader, CancellationToken token,LocalMailboxState? offeredMailbox,IReadOnlyDictionary<ushort,LocalMailboxState>? offeredRoster)
    {
        var characters = ImmutableArray.CreateBuilder<LocalCharacter>();
        while (await reader.ReadAsync(token))
        {
            if (!reader.GetBoolean(22))
                throw new InvalidDataException("The local character receipt row is absent.");
            string statsJson = ReadLocalUtf8(reader, 7);
            var stats = JsonSerializer.Deserialize<LocalCharacterStats>(statsJson)
                ?? throw new InvalidDataException("Local character stats are absent.");
            RememberStatsBlobDigest(stats, StrictUtf8.GetBytes(statsJson));
            int absent = Enumerable.Range(16, 5).Count(reader.IsDBNull);
            if (absent is not (0 or 5))
                throw new InvalidDataException("Local room return point is incomplete.");
            LocalTownPoint? returnPoint = absent == 5 ? null : new(
                checked((ushort)reader.GetInt64(16)), checked((ushort)reader.GetInt64(17)),
                checked((ushort)reader.GetInt64(18)), checked((ushort)reader.GetInt64(19)),
                checked((byte)reader.GetInt64(20)));
            bool rowMailbox = !reader.IsDBNull(23);
            var blob = reader.GetFieldValue<byte[]>(21);
            var gameplay = ReadCharacterGameplay(reader,blob,25,23,24,reader.GetUInt16(0),
                offeredRoster?.GetValueOrDefault(reader.GetUInt16(0))??offeredMailbox);
            RememberGameplayBlobDigest(gameplay, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(blob)), rowMailbox);
            characters.Add(new(checked((ushort)reader.GetInt64(0)), checked((byte)reader.GetInt64(1)), reader.GetString(2),
                checked((byte)reader.GetInt64(3)), checked((byte)reader.GetInt64(4)), checked((uint)reader.GetInt64(5)),
                reader.GetInt64(6), stats, checked((ushort)reader.GetInt64(9)), checked((ushort)reader.GetInt64(10)),
                checked((ushort)reader.GetInt64(11)), checked((ushort)reader.GetInt64(12)), checked((byte)reader.GetInt64(13)),
                checked((byte)reader.GetInt64(14)), ReadLocalUtf8(reader, 8), checked((ushort)reader.GetInt64(15)), returnPoint)
            {
                Gameplay = gameplay
            });
            LocalAuctionRules.Validate(characters[^1].Gameplay.Auction,characters[^1].Id);
        }
        return characters;
    }

    private async Task ReadLocalWornWeaponsAsync(
        MySqlDataReader reader, ImmutableArray<LocalCharacter>.Builder characters,
        IReadOnlyDictionary<ushort, int> indexes, CancellationToken token)
    {
        while (await reader.ReadAsync(token))
        {
            ushort characterId = checked((ushort)reader.GetInt64(0));
            if (!indexes.TryGetValue(characterId, out int index))
                throw new InvalidDataException("Weapon owner is absent.");
            RequireMatchingAssetAccount(reader, 15);
            characters[index] = WithWornWeapon(characters[index], ReadLocalWeaponAsset(reader, 1));
        }
    }

    private static LocalCharacter WithWornWeapon(LocalCharacter character, LocalWeaponAsset row)
    {
        var weapon = row.Weapon;
        if (!weapon.IsValidFor(character.Job, byte.MaxValue))
            throw new InvalidDataException("Saved weapon is incompatible with its character.");
        var worn = LocalItemRules.FromWeapon(row);
        if (!LocalItemRules.WearSlot(worn) ||
            row.Slot == LocalOffhandWeaponRules.Slot && !LocalOffhandWeaponRules.Allows(character, worn.Template))
            throw new InvalidDataException("Saved weapon worn slot or wearer is invalid.");
        return character with { Weapon = row.Slot == 12 ? weapon : character.Weapon, Worn = character.Worn.Add(worn) };
    }

    private async Task ReadLocalWornItemsAsync(
        MySqlDataReader reader, ImmutableArray<LocalCharacter>.Builder characters,
        IReadOnlyDictionary<ushort, int> indexes, CancellationToken token)
    {
        while (await reader.ReadAsync(token))
        {
            ushort characterId = checked((ushort)reader.GetInt64(0));
            if (!indexes.TryGetValue(characterId, out int index))
                throw new InvalidDataException("Ordinary equipment owner is absent.");
            RequireMatchingAssetAccount(reader, 9);
            characters[index] = WithWornItem(characters[index], ReadLocalItemAsset(reader, 1));
        }
    }

    private static LocalCharacter WithWornItem(LocalCharacter character, LocalItemAsset row)
    {
        if (!LocalItemRules.ValidTemplate(row.Template) || !LocalItemRules.WearSlot(row) || row.Count != 1
            || row.Attributes.Durability > row.Template.MaximumDurability || row.Attributes.QualitySeed is 0 or >= 999999999
            || (character.Job <= 15 ? (row.Template.UsableJobs & (1 << character.Job)) == 0 : row.Template.UsableJobs == 0)
            || character.Worn.Any(other => other.Slot == row.Slot || other.InstanceId == row.InstanceId))
            throw new InvalidDataException("Saved ordinary equipment does not match its native slot or wearer.");
        return character with { Worn = character.Worn.Add(row).OrderBy(other => other.Slot).ToImmutableArray() };
    }

    private LocalItemAsset RestoreReservedWeapon(LocalItemAsset asset) =>
        asset with { Template = RestoreWeaponTemplate(asset.Template) };

    private LocalItemTemplate RestoreWeaponTemplate(LocalItemTemplate template)
    {
        if (template.Kind != LocalItemKind.Weapon)
            return template;
        if (!LocalItemRules.ValidTemplate(template))
            throw new InvalidDataException("Saved reserved weapon template is invalid.");
        if (template.WeaponQualification.Verified)
            return template;
        var candidate = Volatile.Read(ref _weaponTemplates)?.Get(template.TemplateId);
        return candidate is { Kind: LocalItemKind.Weapon } && LocalItemRules.ValidTemplate(candidate)
            && candidate == template with { WeaponQualification = candidate.WeaponQualification }
            ? template with { WeaponQualification = candidate.WeaponQualification }
            : template;
    }

    private LocalWeaponQualification WeaponQualification(
        uint id, string hash, string saved, ushort maximum, byte minimum, ushort jobs, string? attributesJson = null)
    {
        var qualification = saved == "null" ? LocalWeaponQualification.Unknown :
            JsonSerializer.Deserialize<LocalWeaponQualification>(saved)
                ?? throw new InvalidDataException("Saved weapon qualification is absent.");
        if (!qualification.Valid)
            throw new InvalidDataException("Saved weapon qualification is invalid.");
        if (qualification.Verified)
            return qualification;
        if (attributesJson is not null && ReadFrozenWeaponTemplate(attributesJson) is { } frozen)
            return frozen.WeaponQualification;
        return RestoreWeaponTemplate(new(id, LocalItemKind.Weapon, 9, 64, 12, 1, maximum, minimum, jobs, hash)
        {
            WeaponQualification = qualification
        }).WeaponQualification;
    }

    private LocalItemTemplate? ReadFrozenWeaponTemplate(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind == JsonValueKind.Null)
            return null;
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Saved weapon attributes are not an object.");
        if (!document.RootElement.TryGetProperty("FrozenWeaponTemplate", out var template))
            return null;
        return RestoreWeaponTemplate(template.Deserialize<LocalItemTemplate>()
            ?? throw new InvalidDataException("Saved frozen weapon template is absent."));
    }

    private static string ReadLocalUtf8(MySqlDataReader reader, int ordinal) =>
        StrictUtf8.GetString(reader.GetFieldValue<byte[]>(ordinal));

    private static ImmutableArray<byte> ReadLocalBlob(MySqlDataReader reader, int ordinal) =>
        ImmutableArray.CreateRange(reader.GetFieldValue<byte[]>(ordinal));
}

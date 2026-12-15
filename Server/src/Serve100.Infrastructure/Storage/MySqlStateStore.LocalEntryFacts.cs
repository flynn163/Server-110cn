using System.Collections.Immutable;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    // Store-owned LRU bounded by entry count and retained JSON length.
    // Every lookup starts from the current SQL bytes or fingerprint;
    // owner/revision, global UID and native serial checks are never cached.
    private const int GameplayJsonCharacterLimit = 2 * 1024 * 1024;
    private const int GameplayJsonTotalCharacterLimit = 32 * 1024 * 1024;
    private const int GameplayJsonEntryLimit = 256;
    private sealed record GameplayJsonMemo(string Json, ILocalItemTemplates? Templates,
        LocalGameplayProfile Profile, LocalGameplayProfile? Restored, string? Fingerprint, bool RowMailbox, bool Partial, bool ValidatedBase);
    private readonly object _gameplayJsonGate = new();
    private readonly Dictionary<string,LinkedListNode<GameplayJsonMemo>> _gameplayJson = new(StringComparer.Ordinal);
    private readonly LinkedList<GameplayJsonMemo> _gameplayJsonLru = new();
    private int _gameplayJsonCharacters;

    internal LocalGameplayProfile ReadGameplayJson(string json, bool restoreWeapons = true,string? databaseFingerprint=null, bool rowMailbox=false, bool partial=false)
        => ReadGameplayJsonCore(json,restoreWeapons,databaseFingerprint,rowMailbox,partial,null);

    private LocalGameplayProfile ReadGameplayJsonCore(string json, bool restoreWeapons, string? databaseFingerprint,
        bool rowMailbox, bool partial, byte[]? baseBlob)
    {
        var templates = Volatile.Read(ref _weaponTemplates);
        LocalGameplayProfile? parsed = null;
        LocalGameplayProfile? retainedRestored = null;
        string? fingerprint = null;
        // A foreign/partial read may omit Mailbox. Only reuse marker validation
        // for identical bytes and the same current header presence (partial).
        bool validatedBase = false;
        lock (_gameplayJsonGate)
        {
            if (_gameplayJson.TryGetValue(json, out var node) && node.Value.RowMailbox == rowMailbox
                && node.Value.Partial == partial
                && ReferenceEquals(node.Value.Templates, templates))
            {
                _gameplayJsonLru.Remove(node);
                _gameplayJsonLru.AddLast(node);
                validatedBase = node.Value.ValidatedBase;
                fingerprint = node.Value.Fingerprint;
                if (!restoreWeapons && fingerprint is not null && (databaseFingerprint is null||fingerprint==databaseFingerprint)) return node.Value.Profile;
                if (restoreWeapons && (baseBlob is null || validatedBase) && node.Value.Restored is { } ready) return ready;
                parsed = node.Value.Profile;
                retainedRestored = node.Value.Restored;
            }
        }
        if (baseBlob is not null && !validatedBase)
        {
            ValidateMailboxMarker(baseBlob, partial);
            validatedBase = true;
        }
        var options = partial ? MySqlMailboxReadJson.GameplayWithoutMailbox : rowMailbox ? MySqlMailboxReadJson.Options : null;
        var profile = parsed ?? (json == "{}" ? LocalGameplayProfile.Empty : JsonSerializer.Deserialize<LocalGameplayProfile>(json, options)
            ?? throw new InvalidDataException("Gameplay aggregate is absent"));
        var restored = !restoreWeapons || retainedRestored is not null ? retainedRestored
            : profile.ReservedAssets().IsEmpty ? profile : profile.MapReservedAssets(RestoreReservedWeapon);
        if (json.Length <= GameplayJsonCharacterLimit)
        {
            // Only foreign profiles are eligible for the global-query offer.
            // An active character may produce many revisions; hashing/sending
            // those unrelated cache keys would add work to every local event.
            if(!restoreWeapons && databaseFingerprint is not null)fingerprint=databaseFingerprint;
            else if (!restoreWeapons && fingerprint is null)
            {
                var bytes = StrictUtf8.GetBytes(json);
                fingerprint = bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" +
                    Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            }
            lock (_gameplayJsonGate)
            {
                if (_gameplayJson.Remove(json, out var previous))
                {
                    _gameplayJsonLru.Remove(previous);
                    _gameplayJsonCharacters -= previous.Value.Json.Length;
                }
                while (_gameplayJsonLru.First is { } oldest &&
                    (_gameplayJson.Count >= GameplayJsonEntryLimit || _gameplayJsonCharacters + json.Length > GameplayJsonTotalCharacterLimit))
                {
                    _gameplayJson.Remove(oldest.Value.Json);
                    _gameplayJsonLru.RemoveFirst();
                    _gameplayJsonCharacters -= oldest.Value.Json.Length;
                }
                _gameplayJson.Add(json, _gameplayJsonLru.AddLast(new GameplayJsonMemo(json, templates, profile, restored, fingerprint, rowMailbox, partial, validatedBase)));
                _gameplayJsonCharacters += json.Length;
            }
        }
        return restoreWeapons ? restored ?? profile : profile;
    }

    private const string PartialIdentityProfile = "scope-no-mail:";

    private LocalGameplayProfile ReadForeignGameplayJson(MySqlDataReader reader)
    {
        // SQL appends the row mailbox generation after the gameplay byte count and hash.
        string fingerprint = reader.GetString(3);
        if (fingerprint.StartsWith(PartialIdentityProfile, StringComparison.Ordinal))
        {
            int hashStart = fingerprint.IndexOf(':', PartialIdentityProfile.Length) + 1;
            int generationStart = fingerprint.IndexOf(':', hashStart) + 1;
            if (hashStart == 0 || generationStart == 0 ||
                !Guid.TryParseExact(fingerprint.AsSpan(generationStart), "N", out _))
                throw new InvalidDataException("Invalid mailbox row generation");
            return ReadGameplayJson(ReadLocalUtf8(reader, 0), restoreWeapons: false,
                databaseFingerprint: fingerprint, partial: true);
        }
        bool rowMailbox = fingerprint.AsSpan(fingerprint.IndexOf(':') + 1).Contains(':');
        return ReadGameplayJson(ReadLocalUtf8(reader, 0), restoreWeapons: false,
            databaseFingerprint: fingerprint, rowMailbox: rowMailbox);
    }

    internal void CacheWrittenGameplayJson(byte[] utf8, LocalGameplayProfile profile, bool partial = false)
    {
        if (utf8.Length > GameplayJsonCharacterLimit) return;
        string json = StrictUtf8.GetString(utf8);
        if (json.Length > GameplayJsonCharacterLimit) return;
        var templates = Volatile.Read(ref _weaponTemplates);
        var restored = profile.ReservedAssets().IsEmpty ? profile : profile.MapReservedAssets(RestoreReservedWeapon);
        lock (_gameplayJsonGate)
        {
            if (_gameplayJson.Remove(json, out var previous))
            {
                _gameplayJsonLru.Remove(previous);
                _gameplayJsonCharacters -= previous.Value.Json.Length;
            }
            while (_gameplayJsonLru.First is { } oldest &&
                (_gameplayJson.Count >= GameplayJsonEntryLimit || _gameplayJsonCharacters + json.Length > GameplayJsonTotalCharacterLimit))
            {
                _gameplayJson.Remove(oldest.Value.Json);
                _gameplayJsonLru.RemoveFirst();
                _gameplayJsonCharacters -= oldest.Value.Json.Length;
            }
            _gameplayJson.Add(json, _gameplayJsonLru.AddLast(new GameplayJsonMemo(json, templates, profile, restored, null, false, partial, false)));
            _gameplayJsonCharacters += json.Length;
        }
    }

    private const string SnapshotAccountFactsSql = """
        SELECT COUNT(*) FROM local_fate_exchange_purchases WHERE account=@account;
        SELECT p.product_id,p.period,p.period_key,p.buyer_character_id,p.account_revision,p.character_revision,
            p.receipt_key,p.receipt_input_json,p.receipt_result_json,p.receipt_grants_json
        FROM local_fate_exchange_purchases p
        WHERE p.account=@account AND p.account_revision=(SELECT MAX(h.account_revision)
            FROM local_fate_exchange_purchases h WHERE h.account=p.account AND h.product_id=p.product_id)
        ORDER BY p.product_id;
        SELECT premium_type,expires_at FROM local_account_premium WHERE account=@account;
        SELECT slot,expires_at FROM local_account_character_services WHERE account=@account ORDER BY slot;
        SELECT state_json FROM local_account_battle_pass WHERE account=@account
        """;

    private const string GlobalAssetIdentitySql = """
        SELECT instance_id,location FROM local_weapon_assets
        UNION ALL SELECT instance_id,location FROM local_item_assets
        UNION ALL SELECT instance_id,0 FROM local_shared_material_assets
        UNION ALL SELECT CAST(LOWER(HEX(uid)) AS BINARY),0 FROM local_guild_cargo_items;
        SELECT receipt_grants_json FROM local_fate_exchange_purchases;
        SELECT gameplay_json,level,job FROM local_entry_characters c WHERE account<>@account
        """;

    // Snapshot only the existing bounded parse cache for this one SQL command.
    // SQL still identifies current base bytes, including unknown fields, and the mailbox generation.
    // Profiles with omitted mail have a separate fingerprint namespace and are offered only for account scope.
    // Eviction or another read cannot change what a NULL payload means here.
    private string GlobalIdentityQuery(MySqlCommand command,
        out IReadOnlyDictionary<string, LocalGameplayProfile> profiles, string? scopedSql = null,
        LocalCharacter? currentCharacter = null)
    {
        string sourceSql=scopedSql??GlobalAssetIdentitySql;
        bool accountScope=ReferenceEquals(scopedSql,ScopedAssetIdentitySql);
        var captured = new Dictionary<string, LocalGameplayProfile>(StringComparer.Ordinal);
        lock (_gameplayJsonGate)
            foreach (var entry in _gameplayJsonLru)
                if ((!entry.Partial || accountScope) && entry.Fingerprint is { } fingerprintKey)
                    captured.TryAdd(fingerprintKey, entry.Profile);
        profiles = captured;
        // The durable mailbox generation is part of the key after externalization. This
        // retains the existing foreign-profile read budget without dropping retired UIDs.
        string query=sourceSql.Replace("local_entry_characters c WHERE","local_entry_characters c "+MailHeaderJoin+" WHERE",StringComparison.Ordinal)
            .Replace("c ON c.id=r.reference","c ON c.id=r.reference "+MailHeaderJoin,StringComparison.Ordinal);
        const string omitUnrelatedMail = "mh.payload IS NOT NULL AND r.has_mail_match=0";
        string gameplay=MailboxGameplaySql(omit: accountScope ? omitUnrelatedMail : null);
        const string completeFingerprint = "CONCAT(OCTET_LENGTH(gameplay_json),':',SHA2(gameplay_json,256),IF(mh.payload IS NULL,'',CONCAT(':',CONVERT(mh.payload USING ascii))))";
        string fingerprint=accountScope
            ? $"CASE WHEN {omitUnrelatedMail} THEN CONCAT('{PartialIdentityProfile}',{completeFingerprint}) ELSE {completeFingerprint} END"
            : completeFingerprint;
        // The writer already loaded this role's base profile and row mailbox. Offer that
        // exact pair and let SQL verify both current facts before reusing it.
        if (currentCharacter is not null
            && _gameplayBlobDigests.TryGetValue(currentCharacter.Gameplay, out var digest) && digest.RowMailbox
            && _mailVersions.TryGetValue(currentCharacter.Gameplay.Mailbox, out var mail)
            && mail.Character == currentCharacter.Id)
        {
            const string currentKey = "current-write-profile";
            captured.Add(currentKey, currentCharacter.Gameplay);
            command.Parameters.AddWithValue("@currentProfileId", currentCharacter.Id);
            command.Parameters.AddWithValue("@currentProfileSha", digest.Sha256Hex);
            command.Parameters.AddWithValue("@currentMailboxGeneration", System.Text.Encoding.ASCII.GetBytes(mail.Value));
            fingerprint = $"CASE WHEN c.id=@currentProfileId AND SHA2(c.gameplay_json,256)=@currentProfileSha "
                + $"AND mh.payload=@currentMailboxGeneration THEN '{currentKey}' ELSE {fingerprint} END";
        }
        string profileProjection = accountScope
            ? "SELECT gameplay_json,level,job,NULL" : "SELECT gameplay_json,level,job";
        if (captured.Count == 0)
            return query.Replace(profileProjection, "SELECT "+gameplay+",level,job," + fingerprint,
                StringComparison.Ordinal);
        var names = new List<string>(captured.Count);
        foreach (string key in captured.Keys)
        {
            string parameter = "@profileMemo" + names.Count;
            command.Parameters.AddWithValue(parameter, key);
            names.Add(parameter);
        }
        return query.Replace(profileProjection,
            "SELECT IF(" + fingerprint + " IN (" + string.Join(',', names) + "),NULL,"+gameplay+"),level,job," + fingerprint,
            StringComparison.Ordinal);
    }

    private static async Task<LocalFateExchangeState> ReadFateExchange(MySqlDataReader reader,
        long accountRevision, CancellationToken token)
    {
        if (!await reader.ReadAsync(token))
            throw new InvalidDataException("Account exchange history count is absent");
        long total = Convert.ToInt64(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture);
        if (!await reader.NextResultAsync(token))
            throw new InvalidDataException("Account exchange history result is absent");

        var latest = ImmutableArray.CreateBuilder<LocalFateExchangePurchase>();
        while (await reader.ReadAsync(token))
        {
            var grants = JsonSerializer.Deserialize<ImmutableArray<LocalAssetGrantResult>>(ReadLocalUtf8(reader, 9));
            var receipt = new LocalRewardReceipt(ReadLocalUtf8(reader, 6), ReadLocalUtf8(reader, 7),
                ReadLocalUtf8(reader, 8), reader.GetInt64(5)) { Grants = grants };
            latest.Add(new(checked((uint)reader.GetInt64(0)), checked((byte)reader.GetInt64(1)),
                ReadLocalUtf8(reader, 2), checked((ushort)reader.GetInt64(3)), reader.GetInt64(4), receipt));
        }

        var state = new LocalFateExchangeState(total, latest.ToImmutable());
        LocalFateExchangeRules.ValidateState(state, accountRevision);
        return state;
    }

    private static async Task<LocalAccountPremium> ReadPremium(MySqlDataReader rows, byte characterSlotExpansion, CancellationToken token)
    {
        var state = LocalAccountPremium.Empty with { CharacterSlotExpansion = characterSlotExpansion };
        while (await rows.ReadAsync(token))
            state = rows.GetInt64(0) switch
            {
                LocalPremiumRules.Conqueror => state with { ConquerorExpiresAt = rows.GetInt64(1) },
                LocalPremiumRules.SkillMaster => state with { SkillMasterExpiresAt = rows.GetInt64(1) },
                LocalPremiumRules.BlackDiamond => state with { BlackDiamondExpiresAt = rows.GetInt64(1) },
                LocalPremiumRules.Crystal => state with { CrystalExpiresAt = rows.GetInt64(1) },
                LocalPremiumRules.Growth => state with { GrowthExpiresAt = rows.GetInt64(1) },
                _ => throw new InvalidDataException("Unimplemented saved account premium type")
            };
        if (!await rows.NextResultAsync(token))
            throw new InvalidDataException("Account character service result is absent");
        state = state with { Services = await ReadCharacterServices(rows, token) };
        if (!await rows.NextResultAsync(token))
            throw new InvalidDataException("Account Battle Pass result is absent");
        if (await rows.ReadAsync(token))
        {
            state = state with
            {
                BattlePass = JsonSerializer.Deserialize<LocalBattlePassState>(ReadLocalUtf8(rows, 0))
                    ?? throw new InvalidDataException("Saved Battle Pass state is absent")
            };
        }

        LocalPremiumRules.Validate(state);
        return state;
    }

    private static async Task<LocalServiceDeadlines> ReadCharacterServices(MySqlDataReader rows, CancellationToken token)
    {
        var deadlines = LocalServiceDeadlines.Empty;
        while (await rows.ReadAsync(token))
            deadlines = deadlines.With(checked((byte)rows.GetInt64(0)), rows.GetInt64(1));
        LocalCharacterServiceRules.Validate(deadlines, LocalServiceUsage.Empty);
        return deadlines;
    }

    private static bool NeedsNewPetSerial(LocalCharacter character)
        => character.Gameplay.SpecialAssets.Items.Any(row => row.InstanceId == Guid.Empty && row.Pet is not null);

    // Reconstruct the owned and retired identities from durable business rows.
    // The separate binary UID registry is the write-side allocation constraint.
    private async Task<(HashSet<Guid> Identities, HashSet<uint> Serials)> ReadGlobalAssetIdentityIndex(
        MySqlConnection db, MySqlTransaction transaction, LocalAccountSnapshot account, CancellationToken token)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("@account", account.Account);
        command.CommandText = GlobalIdentityQuery(command, out var profiles);
        await using var reader = await command.ExecuteReaderAsync(token);
        var index = await ReadGlobalAssetIdentityResults(reader, account, token, profiles);
        if (await reader.NextResultAsync(token))
            throw new InvalidDataException("The global asset index contains an unexpected result.");
        return index;
    }

    private async Task<(HashSet<Guid> Identities, HashSet<uint> Serials)> ReadGlobalAssetIdentityResults(
        MySqlDataReader reader, LocalAccountSnapshot account, CancellationToken token,
        IReadOnlyDictionary<string, LocalGameplayProfile> profiles, bool queryContainsAccountProfiles = false,
        HashSet<Guid>? relevantIdentities = null, HashSet<uint>? relevantSerials = null)
    {
        var identities = new HashSet<Guid>();
        var owned = new HashSet<Guid>();
        var serials = new HashSet<uint>();
        bool grouped = reader.FieldCount == 5;
        bool pending = false;
        bool exhausted = false;
        async ValueTask<bool> ReadSource(int source)
        {
            if (!grouped) return await reader.ReadAsync(token);
            if (exhausted) return false;
            if (!pending && !await reader.ReadAsync(token))
            {
                exhausted = true;
                return false;
            }
            pending = reader.GetInt32(4) != source;
            return !pending;
        }

        bool accountScope=relevantIdentities is null&&(reader.FieldCount==3||grouped);
        if(accountScope)
        {
            relevantIdentities=ProfileOwnedIdentities(account);
            relevantSerials=account.Characters.SelectMany(c=>c.Gameplay.SpecialAssets.Items)
                .Where(r=>r.Pet is not null).Select(r=>r.Pet!.NativeSerial).ToHashSet();
        }
        List<(Guid Id,long Location)>? storedRows=accountScope?[]:null;
        while (await ReadSource(0))
        {
            var id = Guid.ParseExact(ReadLocalUtf8(reader, 0), "N");
            if(accountScope&&reader.GetBoolean(2))relevantIdentities!.Add(id);
            if(storedRows is not null)storedRows.Add((id,reader.GetInt64(1)));
            else Stored(id,reader.GetInt64(1));
        }
        if (!grouped && !await reader.NextResultAsync(token))
            throw new InvalidDataException("The global Fate exchange grant result is absent.");
        List<LocalAssetGrantResult>? historyGrants=accountScope?[]:null;
        while (await ReadSource(1))
        {
            var grants = JsonSerializer.Deserialize<LocalAssetGrantResult[]>(ReadLocalUtf8(reader, 0))
                ?? throw new InvalidDataException("Fate exchange grant history is absent");
            foreach (var grant in grants)
            {
                if (grant is null)
                    throw new InvalidDataException("Fate exchange grant history contains an absent grant");
                if(accountScope&&reader.GetBoolean(grouped ? 2 : 1))relevantIdentities!.Add(grant.InstanceId);
                if(historyGrants is not null)historyGrants.Add(grant);
                else if (!owned.Contains(grant.InstanceId))
                    Identity(grant.InstanceId);
            }
        }
        // Source order is not owner order. Collect the owner's physical AND
        // historical grant candidates before testing any matching foreign row.
        if(storedRows is not null)foreach(var row in storedRows)Stored(row.Id,row.Location);
        if(historyGrants is not null)foreach(var grant in historyGrants)
            if(!owned.Contains(grant.InstanceId))Identity(grant.InstanceId);

        var characters = (queryContainsAccountProfiles ? [] : account.Characters).Select(character =>
            (character.Gameplay, character.Level, character.Job)).ToList();
        if (!grouped && !await reader.NextResultAsync(token))
            throw new InvalidDataException("The global character profile result is absent.");
        while (await ReadSource(2))
        {
            var profile = reader.IsDBNull(0)
                ? profiles.TryGetValue(reader.GetString(3), out var cached) ? cached
                    : throw new InvalidDataException("Global profile fingerprint was not offered by this query.")
                : ReadForeignGameplayJson(reader);
            characters.Add((profile, checked((byte)reader.GetInt64(1)), checked((byte)reader.GetInt64(2))));
        }
        if (pending) throw new InvalidDataException("Scoped identity result has an unknown source.");
        foreach (var character in characters)
        {
            foreach (var reserved in character.Gameplay.ReservedAssets())
                Identity(reserved.InstanceId);
            LocalSpecialAssetsRules.Validate(character.Gameplay.SpecialAssets);
            foreach (var row in character.Gameplay.SpecialAssets.Items)
            {
                Identity(row.InstanceId);
                Identity(LocalSpecialAssetsRules.DetailIdentity(row));
                if (row.Pet is { } pet && (relevantSerials is null||relevantSerials.Contains(pet.NativeSerial)) && !serials.Add(pet.NativeSerial))
                    throw new InvalidDataException("Native pet serial is duplicated across characters");
                if (row.Location == 3 && (row.Template.MinimumLevel > (row.Template.Kind == LocalSpecialItemKind.Avatar ? character.Level + 10 : character.Level) ||
                    (character.Job <= 15 ? (row.Template.UsableJobs & (1 << character.Job)) == 0 : row.Template.UsableJobs == 0)))
                    throw new InvalidDataException("Saved special wearer does not meet frozen template requirements");
            }
        }
        foreach (var receipt in characters.SelectMany(c => c.Gameplay.Mailbox.ClaimTransfers.Values)
            .Where(r => r.Targets.All(t => t.InstanceId != r.Source.InstanceId)))
            Identity(receipt.Source.InstanceId);
        foreach (var receipt in characters.SelectMany(c => c.Gameplay.Mailbox.ExpiredDiscards.Values))
            Identity(receipt.Source.InstanceId);
        foreach (var import in characters.SelectMany(c => c.Gameplay.SharedMaterialImports.Values)
            .Where(r => r.Source.InstanceId != r.Target))
            Identity(import.Source.InstanceId);
        return (identities, serials);

        void Stored(Guid id,long location)
        {
            if(location==255&&(relevantIdentities is null||relevantIdentities.Contains(id)))
                throw new InvalidDataException("A stored asset remains in a temporary location.");
            Identity(id);owned.Add(id);
        }

        void Identity(Guid id)
        {
            if(relevantIdentities is not null&&!relevantIdentities.Contains(id))return;
            if (id == Guid.Empty || !identities.Add(id))
                throw new InvalidDataException("Asset or detail identity is empty or duplicated across owners");
        }
    }
}

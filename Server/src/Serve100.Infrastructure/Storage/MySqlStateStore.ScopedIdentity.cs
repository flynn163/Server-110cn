using MySqlConnector;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private async Task ValidateRelatedAssetIdentitiesAsync(MySqlConnection db,MySqlTransaction transaction,
        LocalAccountSnapshot account,RelatedAssetIdentities scope,CancellationToken token)
    {
        if(scope.Identities.Count==0&&scope.Serials.Count==0)return;
        using var query=db.CreateCommand();query.Transaction=transaction;
        query.Parameters.AddWithValue("@account",account.Account);
        // One JSON_TABLE parameter also handles the largest supported batch;
        // query text and parameter counts do not grow with individual assets.
        var wanted=scope.Identities.Order().Select(id=>(Kind:0,Token:id.ToString("N")))
            .Concat(scope.Serials.Order().Select(serial=>(Kind:1,Token:serial.ToString("X32",System.Globalization.CultureInfo.InvariantCulture))))
            .Select(value=>new{value.Kind,value.Token});
        query.Parameters.AddWithValue("@identityScope",JsonSerializer.Serialize(wanted));
        string related="WITH wanted AS (SELECT j.kind,UNHEX(j.value) AS token FROM JSON_TABLE(@identityScope,'$[*]' "+
            "COLUMNS(kind int PATH '$.Kind',value char(32) PATH '$.Token')) j), related AS ("+
            "SELECT DISTINCT hit.source,hit.row_key,hit.account,hit.reference FROM wanted "+
            "STRAIGHT_JOIN local_asset_identity_lookup hit FORCE INDEX(next_asset_identity_token) ON hit.kind=wanted.kind AND hit.token=wanted.token)\n";
        // Selected-only writes intentionally retain other roster entries from
        // the published snapshot. Validate identities from current business
        // profiles for ALL matched owners rather than trusting that old roster.
        query.CommandText=GlobalIdentityQuery(query,out var profiles,
            ChangedAssetIdentitySql(related)
                .Replace("AND c.account<>@account","",StringComparison.Ordinal),
            account.Selected);
        await using var rows=await query.ExecuteReaderAsync(token);
        _=await ReadGlobalAssetIdentityResults(rows,account,token,profiles,
            queryContainsAccountProfiles:true,relevantIdentities:scope.Identities,relevantSerials:scope.Serials);
        if(await rows.NextResultAsync(token))throw new InvalidDataException("Related identity results contain an unexpected source");
    }

    private sealed record RelatedAssetIdentities(HashSet<Guid> Identities,HashSet<uint> Serials)
    {
        public void Include(RelatedAssetIdentities other){Identities.UnionWith(other.Identities);Serials.UnionWith(other.Serials);}
    }

    private static RelatedAssetIdentities ChangedAssetIdentities(LocalAssetsSnapshot? before,LocalAssetsSnapshot? after,
        LocalGameplayProfile previous,LocalGameplayProfile next,bool fastRuntimePath=false)
    {
        var scope=new RelatedAssetIdentities([],[]);
        void ItemChanges(IEnumerable<LocalItemAsset> oldRows,IEnumerable<LocalItemAsset> newRows)
        {
            var oldItems=oldRows.ToDictionary(r=>r.InstanceId);var newItems=newRows.ToDictionary(r=>r.InstanceId);
            foreach(var id in oldItems.Keys.Union(newItems.Keys))
                if(!oldItems.TryGetValue(id,out var old)||!newItems.TryGetValue(id,out var current)||!LocalItemRules.Same(old,current))
                    scope.Identities.Add(id);
        }
        if(before is null||after is null||before.Items!=after.Items||before.Weapons!=after.Weapons)
            ItemChanges(before is null?[]:LocalItemRules.All(before),after is null?[]:LocalItemRules.All(after));
        if(ReferenceEquals(previous,next))return scope;
        if(!ReferenceEquals(previous.Mailbox,next.Mailbox)||!ReferenceEquals(previous.Auction,next.Auction)||!ReferenceEquals(previous.CollectBox,next.CollectBox))
            ItemChanges(previous.ReservedAssets(),next.ReservedAssets());
        var oldSpecial=(ReferenceEquals(previous.SpecialAssets,next.SpecialAssets)?[]:previous.SpecialAssets.Items).ToDictionary(r=>r.InstanceId);
        var newSpecial=(ReferenceEquals(previous.SpecialAssets,next.SpecialAssets)?[]:next.SpecialAssets.Items).ToDictionary(r=>r.InstanceId);
        foreach(var id in oldSpecial.Keys.Union(newSpecial.Keys))
        {
            oldSpecial.TryGetValue(id,out var old);newSpecial.TryGetValue(id,out var current);
            if(old is not null&&current is not null&&LocalSpecialAssetsRules.Same(old,current))continue;
            // Under fastRuntimePath, updating mutable pet/avatar fields (e.g. satiety clock,
            // exp, name) without changing InstanceId, DetailId or NativeSerial cannot create
            // a new global identity conflict and avoids re-downloading the full profile JSON.
            if(fastRuntimePath&&old is not null&&current is not null
                &&old.InstanceId==current.InstanceId
                &&old.Template.Kind==current.Template.Kind
                &&LocalSpecialAssetsRules.DetailIdentity(old)==LocalSpecialAssetsRules.DetailIdentity(current)
                &&old.Pet?.NativeSerial==current.Pet?.NativeSerial)
                continue;
            foreach(var row in new[]{old,current}.OfType<LocalSpecialAsset>())
            {
                scope.Identities.Add(row.InstanceId);scope.Identities.Add(LocalSpecialAssetsRules.DetailIdentity(row));
                if(row.Pet is {} pet)scope.Serials.Add(pet.NativeSerial);
            }
        }
        if(!ReferenceEquals(previous.Mailbox.ClaimTransfers,next.Mailbox.ClaimTransfers)
            ||!ReferenceEquals(previous.Mailbox.ExpiredDiscards,next.Mailbox.ExpiredDiscards)
            ||!ReferenceEquals(previous.SharedMaterialImports,next.SharedMaterialImports))
        {
            scope.Identities.UnionWith(ProfileRetiredIdentities(previous).Except(ProfileRetiredIdentities(next)));
            scope.Identities.UnionWith(ProfileRetiredIdentities(next).Except(ProfileRetiredIdentities(previous)));
        }
        return scope;
    }

    private static IEnumerable<Guid> ProfileRetiredIdentities(LocalGameplayProfile profile)
        =>profile.Mailbox.ClaimTransfers.Values.Where(r=>r.Targets.All(t=>t.InstanceId!=r.Source.InstanceId)).Select(r=>r.Source.InstanceId)
            .Concat(profile.Mailbox.ExpiredDiscards.Values.Select(r=>r.Source.InstanceId))
            .Concat(profile.SharedMaterialImports.Values.Where(r=>r.Source.InstanceId!=r.Target).Select(r=>r.Source.InstanceId));

    private static HashSet<Guid> ProfileOwnedIdentities(LocalAccountSnapshot account)
        =>account.Characters.SelectMany(c=>c.Gameplay.ReservedAssets().Select(r=>r.InstanceId)
            .Concat(c.Gameplay.SpecialAssets.Items.SelectMany(r=>new[]{r.InstanceId,LocalSpecialAssetsRules.DetailIdentity(r)}))
            .Concat(ProfileRetiredIdentities(c.Gameplay))).ToHashSet();
    // Both sides use binary normalized tokens. Driving from the account index
    // and then the token index avoids touching unrelated inventory and profiles.
    // A matching profile is still parsed and validated from current SQL bytes.
    private const string RelatedIdentityRowsSql = """
        WITH related AS (
            SELECT DISTINCT hit.source,hit.row_key,hit.account,hit.reference
            FROM local_asset_identity_lookup own FORCE INDEX(next_asset_identity_account)
            STRAIGHT_JOIN local_asset_identity_lookup hit FORCE INDEX(next_asset_identity_token)
                ON hit.kind=own.kind AND hit.token=own.token
            WHERE own.account=@account
        )
        """;
    private const string ScopedPhysicalRowsSql = """
        SELECT w.instance_id,w.location,w.account=@account FROM related r STRAIGHT_JOIN local_weapon_assets w ON w.instance_id=r.row_key WHERE r.source=0
        UNION ALL SELECT i.instance_id,i.location,i.account=@account FROM related r STRAIGHT_JOIN local_item_assets i ON i.instance_id=r.row_key WHERE r.source=1
        UNION ALL SELECT m.instance_id,0,m.account=@account FROM related r STRAIGHT_JOIN local_shared_material_assets m ON m.instance_id=r.row_key WHERE r.source=2
        UNION ALL SELECT CAST(LOWER(HEX(g.uid)) AS BINARY),0,0 FROM related r STRAIGHT_JOIN local_guild_cargo_items g ON g.uid=r.row_key WHERE r.source=3
        """;
    private const string ScopedFateRowsSql = """
        FROM related r STRAIGHT_JOIN local_fate_exchange_purchases p
            ON p.account=r.account AND p.account_revision=r.reference WHERE r.source=4
        """;
    private const string ScopedProfileJoinSql = """
        STRAIGHT_JOIN local_entry_characters c ON c.id=r.reference
        WHERE TRUE AND c.account<>@account
        """;
    private const string ScopedProfileRowsSql =
        "FROM (SELECT DISTINCT reference FROM related WHERE source IN (5,6)) r " + ScopedProfileJoinSql;
    private const string ScopedProfileMailMatchesSql =
        "FROM (SELECT reference,MAX(source=6) AS has_mail_match FROM related WHERE source IN (5,6) GROUP BY reference) r "
        + ScopedProfileJoinSql;

    // MySQL materializes a DISTINCT CTE once per statement, even when all
    // three projections reference it. The kind column preserves source order
    // so physical owners still take precedence over historical grants.
    private static readonly string ScopedAssetIdentitySql = RelatedIdentityRowsSql +
        "\nSELECT physical.*,NULL AS fingerprint,0 AS result_kind FROM (" + ScopedPhysicalRowsSql + ") physical\n" +
        "UNION ALL SELECT p.receipt_grants_json,0,p.account=@account,NULL,1 " + ScopedFateRowsSql + "\n" +
        "UNION ALL SELECT gameplay_json,level,job,NULL,2 " + ScopedProfileMailMatchesSql + "\nORDER BY result_kind";

    private static string ChangedAssetIdentitySql(string related) =>
        related + ScopedPhysicalRowsSql + ";\n" +
        related + "SELECT p.receipt_grants_json,p.account=@account " + ScopedFateRowsSql + ";\n" +
        related + "SELECT gameplay_json,level,job " + ScopedProfileRowsSql;
}

using MySqlConnector;

namespace Serve100.Infrastructure.Storage;

internal static partial class MySqlSchemaMigrations
{
    // Mail rows are independently written, but ownership is validated once per character.
    // The locator never reserves an ID: historical mail may point to a still-live item.
    private static string MailIdentityKey(string row) =>
        $"CONCAT(UNHEX(LPAD(HEX({row}.character_id),16,'0')),UNHEX(LPAD(HEX({row}.kind),2,'0')),UNHEX(SHA2({row}.entry_key,256)))";

    private static string MailIdentityDocument(string row) =>
        $"IF({row}.kind IN (1,3,4),CONVERT({row}.payload USING utf8mb4),'{{}}')";

    private static string MailIdentityInsert(string row,bool backfill=false)
    {
        string key=MailIdentityKey(row), document=MailIdentityDocument(row);
        string from=backfill
            ? $"local_character_mail_rows {row} JOIN local_entry_characters c ON c.id={row}.character_id JOIN "
            : "";
        string account=backfill?"c.account":$"(SELECT account FROM local_entry_characters WHERE id={row}.character_id)";
        string items=$"COALESCE(JSON_EXTRACT({document},'$**.InstanceId','$**.DetailId'),JSON_ARRAY())";
        string serials=$"COALESCE(JSON_EXTRACT({document},'$**.NativeSerial'),JSON_ARRAY())";
        const string hexIdPattern="^[0-9A-Fa-f]{32}$";
        return $"""
            INSERT INTO local_asset_identity_lookup(source,row_key,kind,token,account,reference)
            SELECT DISTINCT 6,{key},0,UNHEX(REPLACE(j.value,'-','')),{account},{row}.character_id
            FROM {from}JSON_TABLE({items},'$[*]' COLUMNS(value varchar(64) PATH '$' NULL ON ERROR)) j
            WHERE REGEXP_LIKE(REPLACE(j.value,'-',''),'{hexIdPattern}','c')
            UNION ALL SELECT DISTINCT 6,{key},1,UNHEX(LPAD(HEX(j.value),32,'0')),{account},{row}.character_id
            FROM {from}JSON_TABLE({serials},'$[*]' COLUMNS(value bigint PATH '$' NULL ON ERROR)) j
            WHERE j.value BETWEEN 0 AND 4294967295
            """;
    }

    private static readonly AssetIdentityGuard[] MailIdentityGuards=CreateMailIdentityGuards();

    private static AssetIdentityGuard[] CreateMailIdentityGuards()
    {
        const string mail="local_character_mail_rows", character="local_entry_characters";
        string remove=$"DELETE FROM local_asset_identity_lookup WHERE source=6 AND row_key={MailIdentityKey("OLD")}";
        string add=MailIdentityInsert("NEW");
        string Signature(string row)=>$"JSON_EXTRACT({MailIdentityDocument(row)},'$**.InstanceId','$**.DetailId','$**.NativeSerial')";
        // Foreign-key cascades in MySQL do not fire child triggers. Remove locators on the parent as well.
        const string owner="source=6 AND account=OLD.account AND reference=OLD.id";
        return [
            new("next_mail_identity_insert",mail,"INSERT",$"BEGIN IF NEW.kind IN (1,3,4) THEN {add}; END IF; END"),
            new("next_mail_identity_delete",mail,"DELETE",$"BEGIN IF OLD.kind IN (1,3,4) THEN {remove}; END IF; END"),
            new("next_mail_identity_update",mail,"UPDATE",
                $"BEGIN IF OLD.character_id<>NEW.character_id OR OLD.kind<>NEW.kind OR OLD.entry_key<>NEW.entry_key OR NOT ({Signature("OLD")} <=> {Signature("NEW")}) THEN {remove}; IF NEW.kind IN (1,3,4) THEN {add}; END IF; END IF; END"),
            new("next_mail_identity_owner_delete",character,"DELETE",$"DELETE FROM local_asset_identity_lookup WHERE {owner}"),
            new("next_mail_identity_owner_update",character,"UPDATE",
                $"BEGIN IF OLD.account<>NEW.account THEN UPDATE local_asset_identity_lookup SET account=NEW.account WHERE {owner}; END IF; END")
        ];
    }

    // MailIdentityInsert uses a raw string. Older Windows builds persisted CRLF at its six SQL line breaks.
    // Accept only a complete LF or CRLF rendering of our own definition, never normalize the stored SQL.
    private static bool MatchesMailStatement(string expected, string actual)
    {
        if (expected == actual) return true;
        string lf = expected.Replace("\r\n", "\n", StringComparison.Ordinal);
        return actual == lf || actual == lf.Replace("\n", "\r\n", StringComparison.Ordinal);
    }

    private static async Task EnsureMailIdentityGuardsAsync(MySqlConnection db,bool createMissing,CancellationToken token)
    {
        var present=new HashSet<string>(StringComparer.Ordinal);
        using(var command=db.CreateCommand())
        {
            command.CommandText="SELECT TRIGGER_NAME,EVENT_OBJECT_TABLE,EVENT_MANIPULATION,ACTION_TIMING,ACTION_STATEMENT FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA=DATABASE() AND LEFT(TRIGGER_NAME,19)='next_mail_identity_'";
            await using var rows=await command.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))
            {
                var expected=MailIdentityGuards.SingleOrDefault(guard=>guard.Name==rows.GetString(0));
                if(expected is null||expected.Table!=rows.GetString(1)||expected.Event!=rows.GetString(2)||
                    rows.GetString(3)!="AFTER"||!MatchesMailStatement(expected.Statement, rows.GetString(4))||!present.Add(expected.Name))
                    throw new InvalidDataException("Mailbox asset identity trigger definition differs");
            }
        }
        if(!createMissing&&present.Count!=MailIdentityGuards.Length)
            throw new InvalidDataException("Mailbox asset identity triggers are missing");
        foreach(var guard in MailIdentityGuards.Where(guard=>!present.Contains(guard.Name)))
            await ExecuteAsync(db,$"CREATE TRIGGER `{guard.Name}` AFTER {guard.Event} ON `{guard.Table}` FOR EACH ROW {guard.Statement}",token);
    }

    private static async Task RebuildMailIdentityLookupAsync(MySqlConnection db,CancellationToken token)
    {
        await ExecuteAsync(db,"DELETE FROM local_asset_identity_lookup WHERE source=6",token);
        await ExecuteAsync(db,MailIdentityInsert("m",backfill:true),token);
    }
}

using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private const string MailOffer="/* unchanged mailbox */ FALSE";
    internal const string MailHeaderJoin=" LEFT JOIN local_character_mail_rows mh ON mh.character_id=c.id AND mh.kind=0 AND mh.entry_key=X'' ";
    private sealed record MailVersion(ushort Character, string Value);
    private sealed record MailRowProof(int Kind,string Key,int Position,string Hash);
    private readonly ConditionalWeakTable<LocalMailboxState,MailVersion> _mailVersions=new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<ushort,string> _characterMailVersions=new();

    // Input aliases are fixed source-code SQL identifiers. Legacy characters have no header.
    // Carry each position through the unordered aggregate and order once when decoding.
    private static string MailboxObjectSql(string character)
    {
        string Dictionary(int kind)
        {
            string key=kind==2?"JSON_UNQUOTE(JSON_EXTRACT(CONVERT(r.payload USING utf8mb4),'$.Key'))":"CONVERT(r.entry_key USING utf8mb4)";
            string value=kind==2?"JSON_EXTRACT(CONVERT(r.payload USING utf8mb4),'$.Value')":"CAST(CONVERT(r.payload USING utf8mb4) AS JSON)";
            return $"""
                COALESCE((SELECT JSON_OBJECTAGG({key},{value})
                          FROM local_character_mail_rows r WHERE r.character_id={character}.id AND r.kind={kind}),JSON_OBJECT())
                """;
        }
        return $"""
            JSON_OBJECT(
                'Mails',JSON_OBJECT('Rows',CAST(COALESCE((SELECT JSON_ARRAYAGG(
                    JSON_ARRAY(r.position,HEX(r.entry_key),CAST(CONVERT(r.payload USING utf8mb4) AS JSON)))
                    FROM local_character_mail_rows r WHERE r.character_id={character}.id AND r.kind=1),JSON_ARRAY()) AS JSON)),
                'DeliveryReceipts',CAST({Dictionary(2)} AS JSON),'ClaimTransfers',CAST({Dictionary(3)} AS JSON),
                'ExpiredDiscards',CAST({Dictionary(4)} AS JSON))
            """;
    }

    internal static string MailboxGameplaySql(string character="c",string header="mh",string offer="FALSE",
        string? omit=null)
    {
        string omittedMailbox = omit is null ? "" :
            $"WHEN {omit} THEN CAST(JSON_REMOVE(CONVERT({character}.gameplay_json USING utf8mb4),'$.Mailbox') AS BINARY)";
        return $"""
            CASE WHEN {header}.payload IS NULL THEN
                IF(JSON_CONTAINS_PATH(CONVERT({character}.gameplay_json USING utf8mb4),'one','$.Mailbox.RowsVersion'),NULL,{character}.gameplay_json)
            WHEN NOT(COALESCE(JSON_EXTRACT(CONVERT({character}.gameplay_json USING utf8mb4),'$.Mailbox.RowsVersion')=1,FALSE)) THEN NULL
            WHEN {offer} THEN {character}.gameplay_json
            {omittedMailbox}
            ELSE CAST(JSON_SET(CONVERT({character}.gameplay_json USING utf8mb4),'$.Mailbox',{MailboxObjectSql(character)}) AS BINARY) END
            """;
    }

    // Read the unmodified UTF-8 blob. Reformatting through SQL JSON functions can
    // round 17-digit pet clocks. Only the root Mailbox.RowsVersion is a marker.
    private static void ValidateMailboxMarker(ReadOnlySpan<byte> blob, bool rowMailbox)
    {
        var reader = new Utf8JsonReader(blob);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            throw new InvalidDataException("Gameplay aggregate is absent");
        bool mailboxSeen = false, marker = false;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            bool mailbox = reader.ValueTextEquals("Mailbox"u8);
            reader.Read();
            if (!mailbox)
            {
                reader.Skip();
                continue;
            }
            if (mailboxSeen)
                throw new InvalidDataException("Ambiguous gameplay mailbox");
            mailboxSeen = true;
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                reader.Skip();
                continue;
            }
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                bool version = reader.ValueTextEquals("RowsVersion"u8);
                reader.Read();
                if (version)
                {
                    if (marker || !rowMailbox || reader.TokenType != JsonTokenType.Number
                        || !reader.TryGetInt32(out int value) || value != 1)
                        throw new InvalidDataException("Invalid gameplay mailbox row marker");
                    marker = true;
                }
                reader.Skip();
            }
        }
        if (marker != rowMailbox)
            throw new InvalidDataException("Mailbox header and gameplay marker disagree");
    }

    // 仅在存在行级邮箱且未命中版本缓存时，单独聚合返回 local_character_mail_rows 对应的 JSON 对象。
    internal static string MailboxRowPayloadSql(string character="c",string header="mh",string offer="FALSE") => $"""
        CASE WHEN {header}.payload IS NULL OR ({offer}) THEN NULL
        ELSE CAST({MailboxObjectSql(character)} AS BINARY) END
        """;

    private void RememberMailbox(LocalMailboxState mailbox,ushort character,string token)
    {
        _characterMailVersions[character]=token;
        if(ReferenceEquals(mailbox,LocalMailboxState.Empty))return;
        _mailVersions.GetValue(mailbox,_=>new(character,token));
    }

    // Only a stamp actually read or written by this store can suppress a subsequent cold read.
    private string OfferMailbox(MySqlCommand command,string sql,LocalCharacter? character)
    {
        if(character is null||!_mailVersions.TryGetValue(character.Gameplay.Mailbox,out var known)||known.Character!=character.Id)
            return sql;
        command.Parameters.AddWithValue("@knownMailVersion",Encoding.ASCII.GetBytes(known.Value));
        return sql.Replace(MailOffer,"mh.payload=@knownMailVersion",StringComparison.Ordinal);
    }

    private string OfferRosterMailboxes(MySqlCommand command,string sql,ImmutableArray<LocalCharacter> characters,
        out IReadOnlyDictionary<ushort,LocalMailboxState>? offered)
    {
        offered=null;
        if(characters.IsDefaultOrEmpty)return sql;
        var mailboxes=new Dictionary<ushort,LocalMailboxState>();
        var cases=new List<string>();
        foreach(var character in characters)
        {
            var mailbox=character.Gameplay.Mailbox;
            if(!_mailVersions.TryGetValue(mailbox,out var version)||version.Character!=character.Id)continue;
            string parameter="@knownRosterMailbox"+cases.Count.ToString(CultureInfo.InvariantCulture);
            command.Parameters.AddWithValue(parameter,Encoding.ASCII.GetBytes(version.Value));
            cases.Add(FormattableString.Invariant($"WHEN {character.Id} THEN {parameter}"));
            mailboxes.Add(character.Id,mailbox);
        }
        if(cases.Count==0)return sql;
        offered=mailboxes;
        string matchingVersion="mh.payload=(CASE c.id "+string.Join(" ",cases)+" ELSE NULL END)";
        return sql.Replace(MailOffer,matchingVersion,StringComparison.Ordinal);
    }

    internal LocalMailboxState ReadRowMailbox(string json)
    {
        var mailbox=JsonSerializer.Deserialize<LocalMailboxState>(json,MySqlMailboxReadJson.Options)
            ??throw new InvalidDataException("Mailbox rows aggregate is absent");
        if(mailbox.Mails.IsEmpty)return mailbox;
        return mailbox with
        {
            Mails=mailbox.Mails.Select(m=>m with
            {
                Attachments=m.Attachments.Select(a=>a.Claimed?a:a with {Asset=RestoreReservedWeapon(a.Asset)}).ToImmutableArray()
            }).ToImmutableArray()
        };
    }

    private LocalGameplayProfile ReadCharacterGameplay(MySqlDataReader reader,byte[] blob,int mailboxColumn,int versionColumn,int reusedColumn,
        ushort character,LocalMailboxState? offered)
    {
        bool rowMailbox=!reader.IsDBNull(versionColumn);
        bool reused=rowMailbox&&reader.GetBoolean(reusedColumn);
        // With a validated row header the raw profile may only contain a mailbox version marker.
        var profile=ReadGameplayJsonCore(StrictUtf8.GetString(blob),true,null,false,rowMailbox,blob);
        if(!rowMailbox)
        {
            _characterMailVersions.TryRemove(character,out _);
            return profile;
        }
        string token=ReadLocalUtf8(reader,versionColumn);
        if(!Guid.TryParseExact(token,"N",out _))throw new InvalidDataException("Invalid mailbox row generation");
        _characterMailVersions[character]=token;
        if(reused)
        {
            if(offered is null||!_mailVersions.TryGetValue(offered,out var known)||known.Character!=character||known.Value!=token)
                throw new InvalidDataException("Mailbox generation differs from the offered snapshot");
            return profile with {Mailbox=offered};
        }
        if(reader.IsDBNull(mailboxColumn))throw new InvalidDataException("Mailbox rows aggregate is absent");
        var mailbox=ReadRowMailbox(ReadLocalUtf8(reader,mailboxColumn));
        RememberMailbox(mailbox,character,token);
        return profile with {Mailbox=mailbox};
    }

    // Null means the base gameplay blob does not need to be updated by this operation.
    private async Task<byte[]?> PrepareProfileDocuments(MySqlConnection db,MySqlTransaction tx,ushort character,
        LocalGameplayProfile prior,LocalGameplayProfile next,CancellationToken token)
    {
        if(ReferenceEquals(prior,next))return null;
        var previousMailbox=prior.Mailbox;
        var nextMailbox=next.Mailbox;
        bool sameOther=LocalItemRules.SameProfile(prior with {Mailbox=LocalMailboxState.Empty},next with {Mailbox=LocalMailboxState.Empty});
        bool sameMailbox=ReferenceEquals(previousMailbox,nextMailbox)
            || previousMailbox.Mails.Length==nextMailbox.Mails.Length
                && previousMailbox.DeliveryReceipts.Count==nextMailbox.DeliveryReceipts.Count
                && previousMailbox.ClaimTransfers.Count==nextMailbox.ClaimTransfers.Count
                && previousMailbox.ExpiredDiscards.Count==nextMailbox.ExpiredDiscards.Count
                && LocalItemRules.SameProfile(LocalGameplayProfile.Empty with {Mailbox=previousMailbox},
                    LocalGameplayProfile.Empty with {Mailbox=nextMailbox});
        if(sameOther&&sameMailbox)return null;
        if(!MySqlAuctionIndex.SameState(prior.Auction,next.Auction))
            await MySqlAuctionIndex.WriteDeltaAsync(db,tx,character,prior.Auction,next.Auction,token);
        if(sameMailbox)return await SerializeGameplayAsync(db,tx,character,prior,next,token);
        bool promoted=await WriteMailboxRows(db,tx,character,previousMailbox,nextMailbox,token);
        if(sameOther&&!promoted)
        {
            CarryGameplayBlobDigest(prior,next,rowMailbox:true);
            return null;
        }
        return await SerializeGameplayAsync(db,tx,character,prior,next,token,forceRowMailbox:promoted);
    }

    private async Task<bool> WriteMailboxRows(MySqlConnection db,MySqlTransaction tx,ushort character,LocalMailboxState prior,
        LocalMailboxState next,CancellationToken token)
    {
        using var header=db.CreateCommand();
        header.Transaction=tx;
        header.CommandText="SELECT payload FROM local_character_mail_rows WHERE character_id=@character AND kind=0 AND entry_key=X'' FOR UPDATE";
        header.Parameters.AddWithValue("@character",character);
        bool first=await header.ExecuteScalarAsync(token) is null;
        if(first)prior=LocalMailboxState.Empty;
        var oldLetters=prior.Mails.Select((mail,i)=>(mail,i)).ToDictionary(row=>row.mail.MailId);
        var proofs=new List<MailRowProof>();
        using var batch=new LocalWriteBatch(db,tx);
        for(int index=0;index<next.Mails.Length;index++)
        {
            var letter=next.Mails[index];
            bool exists=oldLetters.Remove(letter.MailId,out var old);
            if(exists&&index==old.i&&SameLetter(old.mail,letter))continue;
            await Put(1,letter.MailId.ToString(CultureInfo.InvariantCulture),index,JsonSerializer.SerializeToUtf8Bytes(letter),exists);
        }
        if(oldLetters.Count!=0)throw new InvalidDataException("Committed letters cannot disappear from mailbox storage");
        await StoreDictionary(2,prior.DeliveryReceipts,next.DeliveryReceipts);
        await StoreDictionary(3,prior.ClaimTransfers,next.ClaimTransfers);
        await StoreDictionary(4,prior.ExpiredDiscards,next.ExpiredDiscards);
        string generation=Guid.NewGuid().ToString("N");
        await Put(0,"",0,Encoding.ASCII.GetBytes(generation),!first);
        await batch.FlushAsync(token);
        // Affected-row counts alone cannot detect a trigger substituting other payload bytes.
        // Bind the reusable generation only after the exact changed rows are read back.
        using var verify=db.CreateCommand();
        verify.Transaction=tx;
        verify.CommandText="""
            SELECT COUNT(*) FROM JSON_TABLE(@proofs,'$[*]' COLUMNS(
                k INT PATH '$.Kind',n VARCHAR(128) PATH '$.Key',p INT PATH '$.Position',h CHAR(64) PATH '$.Hash')) proof
            JOIN local_character_mail_rows r ON r.character_id=@character AND r.kind=proof.k AND r.entry_key=UNHEX(proof.n)
            WHERE r.position=proof.p AND UNHEX(SHA2(r.payload,256))=UNHEX(proof.h)
            """;
        verify.Parameters.AddWithValue("@character",character);
        var proofParameter=verify.Parameters.Add("@proofs",MySqlDbType.LongText);
        foreach(var chunk in proofs.Chunk(128))
        {
            proofParameter.Value=JsonSerializer.Serialize(chunk);
            if(Convert.ToInt32(await verify.ExecuteScalarAsync(token))!=chunk.Length)
                throw new InvalidDataException("Stored mailbox rows differ from their prepared changes");
        }
        RememberMailbox(next,character,generation);
        return first;

        async Task StoreDictionary<K,V>(int kind,ImmutableDictionary<K,V> before,ImmutableDictionary<K,V> after) where K:notnull
        {
            if(ReferenceEquals(before,after))return;
            foreach(var (key,old) in before)
            {
                if(!after.TryGetValue(key,out var retained) || !EqualityComparer<V>.Default.Equals(old,retained)
                    && !JsonSerializer.SerializeToUtf8Bytes(old).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(retained)))
                    throw new InvalidDataException("Committed mailbox receipts cannot be removed or replaced");
            }
            foreach(var (key,value) in after)
            {
                if(before.ContainsKey(key))continue;
                string text=Convert.ToString(key,CultureInfo.InvariantCulture)!;
                // Historic delivery keys keep their complete text. The bounded binary primary key
                // also admits old dictionaries with keys longer than the current delivery policy.
                byte[] bytes=kind==2?JsonSerializer.SerializeToUtf8Bytes(new {Key=text,Value=value}):JsonSerializer.SerializeToUtf8Bytes(value);
                await Put(kind,text,0,bytes,false);
            }
        }
        async Task Put(int kind,string key,int position,byte[] value,bool update)
        {
            using var cmd=db.CreateCommand();
            cmd.CommandText=update?"UPDATE local_character_mail_rows SET position=@pos,payload=@value WHERE character_id=@char AND kind=@kind AND entry_key=@key"
                :"INSERT INTO local_character_mail_rows(character_id,kind,entry_key,position,payload) VALUES(@char,@kind,@key,@pos,@value)";
            cmd.Parameters.AddWithValue("@char",character);cmd.Parameters.AddWithValue("@kind",kind);
            byte[] keyBytes=Encoding.UTF8.GetBytes(key);
            if(kind==2)keyBytes=SHA256.HashData(keyBytes);
            cmd.Parameters.AddWithValue("@key",keyBytes);cmd.Parameters.AddWithValue("@pos",position);
            cmd.Parameters.AddWithValue("@value",value);
            await batch.AddAsync(cmd,token);
            proofs.Add(new(kind,Convert.ToHexString(keyBytes),position,Convert.ToHexString(SHA256.HashData(value))));
        }
    }

    private static bool SameLetter(LocalMail a,LocalMail b)
    {
        if(a==b)return true;
        if((a with {Attachments=b.Attachments})!=b||a.Attachments.Length!=b.Attachments.Length)return false;
        return a.Attachments.Zip(b.Attachments).All(pair=>pair.First.ClaimId==pair.Second.ClaimId
            &&pair.First.Claimed==pair.Second.Claimed&&LocalItemRules.Same(pair.First.Asset,pair.Second.Asset));
    }
}

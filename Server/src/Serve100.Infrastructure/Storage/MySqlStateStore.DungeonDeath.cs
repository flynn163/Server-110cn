using System.Collections.Immutable;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private enum DeathReadScope { Full,Profile }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonDeathAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        =>PrepareGameplayChangeCore(expected,before,character,next,null,token,
            deathScope:DeathScope(expected,before,character,next));

    // A ground entitlement alone allocates no inventory identity. Coupled level,
    // equipment, item, wallet, pet and other profile changes retain the full path.
    private static DeathReadScope DeathScope(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next)
    {
        if(account.Selected is not {} previous||(character with {Gameplay=previous.Gameplay})!=previous
            ||before.Weapons!=next.Weapons||before.Items!=next.Items
            ||!LocalItemRules.SameAssets(before with {Receipts=next.Receipts},next)
            ||!LocalItemRules.SameProfile(previous.Gameplay with
                {Progression=character.Gameplay.Progression,Quests=character.Gameplay.Quests,
                    DungeonCheckpoint=character.Gameplay.DungeonCheckpoint},character.Gameplay))
            return DeathReadScope.Full;
        var additions=LocalReceiptChanges.NewReceipts(before,next);
        int deathCount=0;
        foreach(var receipt in additions)
        {
            bool isDeath=receipt.Key.StartsWith("dungeon-death:",StringComparison.Ordinal);
            if(isDeath)deathCount++;
            else if(!receipt.Key.StartsWith("dungeon-first-hunt:",StringComparison.Ordinal))return DeathReadScope.Full;
            if(!receipt.Grants.IsEmpty||!receipt.SpecialGrants.IsDefaultOrEmpty)return DeathReadScope.Full;
            if(isDeath)
            {
                try
                {
                    // A failed collection roll still froze HeldBefore/cap and therefore
                    // depends on the bag even though it grants no item this time.
                    if(JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result) is not {QuestDrop:null})
                        return DeathReadScope.Full;
                }
                catch(JsonException){return DeathReadScope.Full;}
            }
        }
        if(deathCount==0)return DeathReadScope.Full;
        return DeathReadScope.Profile;
    }

    private static readonly string DeathProjectionSql=$"""
        SELECT a.owner,a.epoch,a.phase,a.selected_id,a.asset_revision,c.revision,c.level,c.state,c.job,c.gameplay_json,mh.payload,COALESCE(({MailOffer}),FALSE),{MailboxRowPayloadSql(offer:MailOffer)}
        FROM local_entry_accounts a JOIN local_entry_characters c ON c.account=a.account {MailHeaderJoin}
        WHERE a.account=@account AND c.id=@id
        """;

    private async Task<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> ReadDeathProjectionResults(
        MySqlDataReader reader,LocalAccountSnapshot account,LocalAssetsSnapshot assets,CancellationToken token)
    {
        var character=account.Selected??throw new LocalEntryLeaseException();
        if(!await reader.ReadAsync(token)||reader.IsDBNull(0)||reader.IsDBNull(3)
            ||Guid.ParseExact(ReadLocalUtf8(reader,0),"N")!=account.OwnerGuid
            ||reader.GetInt64(1)!=account.Epoch||reader.GetInt32(2)!=(int)account.Phase
            ||reader.GetInt64(3)!=character.Id||reader.GetInt64(4)!=account.AssetRevision
            ||reader.GetInt64(5)!=character.Revision||reader.GetInt64(6)!=character.Level||reader.GetInt64(7)!=character.State
            ||reader.GetInt64(8)!=character.Job
            ||!LocalItemRules.SameProfile(ReadCharacterGameplay(reader,reader.GetFieldValue<byte[]>(9),12,10,11,character.Id,character.Gameplay.Mailbox),character.Gameplay))
            throw new LocalEntryLeaseException();
        if(await reader.ReadAsync(token))throw new InvalidDataException("Dungeon death owner projection is not unique");
        // Every field written by this scope was read above. All other fields
        // retain their owner-published values and are neither rewritten nor rebound.
        return (account,assets);
    }
}

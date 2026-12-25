using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore:ILocalGuildPartyDungeonStore
{
    public async ValueTask<IPreparedLocalPartyDungeonWrite> PrepareGuildPartyDungeonAsync(LocalGuildPartyDungeonWritePlan plan,CancellationToken token)
    {
        RequireGuildDungeonResources(plan.Resources);
        if(plan.Members.IsDefaultOrEmpty)throw new InvalidDataException("Guild party write has no current members");
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);
            foreach(string account in plan.Members.Select(m=>m.Expected.Account).Order(StringComparer.Ordinal))await LockLocalAccountAsync(write,account,token);
            foreach(ushort character in plan.Members.Select(m=>m.Character.Id).Order())await LockAssetCharactersAsync(write,character,null,token);
            await LockGuildOwnerAsync(write,token);
            var snapshots=new Dictionary<ushort,LocalSocialParticipant>();
            foreach(var member in plan.Members)snapshots.Add(member.Character.Id,await ReadSocialLocked(write,new(member.Expected,member.Before),token));
            var first=snapshots[plan.Members[0].Character.Id];
            var guild=await ReadGuildCoreAsync(write.Connection,write.Transaction,first.Account.Selected!,token)
                ??throw new InvalidDataException("Guild party lost its current durable guild");
            var snapshot=new LocalGuildDungeonSnapshot(guild,guild.Progress);
            if(plan.Members.Any(member=>member.Clear is {} clear&&
                (!LocalGuildGrowthRules.Same(clear.Before,guild.Progress)||!LocalGuildLifecycleRules.SameGuild(clear.Guild,guild))))
                throw new LocalGuildProgressChangedException();
            var progress=LocalGuildPartyDungeonWriteRules.Validate(plan,snapshot);
            foreach(var member in plan.Members)
            {
                if(member.Clear is {} clear)RequireGuildDungeonResources(clear.Resources,clear.Clear.GuildPoints);
                if(member.Admission is {} admission)RequireGuildDungeonResources(admission.Resources);
                var currentGuild=await ReadGuildCoreAsync(write.Connection,write.Transaction,snapshots[member.Character.Id].Account.Selected!,token);
                if(currentGuild is null||!LocalGuildLifecycleRules.SameGuild(currentGuild,guild))
                    throw new InvalidDataException("Guild party members do not share one complete durable guild");
            }
            var clearTime = _clock.GetUtcNow();
            var proposed=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberResult>(plan.Members.Length);
            foreach(var member in plan.Members)
            {
                LocalRewardReceipt? qualification=member.Admission is {} admission?LocalGuildDungeonProgressRules.EntryReceipt(admission)
                    :member.Clear is {} clear?LocalGuildDungeonProgressRules.ClearReceipt(clear):null;
                if(qualification is not null)
                {
                    string source=GuildDungeonSource(qualification.Key,member.Character.Id);
                    if(await ReadGuildProgressReceiptAsync(write,guild.Id,source,token) is not null)
                        throw new InvalidDataException("Guild party event has already consumed this character qualification");
                }
                var prepared=await PrepareGameplayChangeCore(member.Expected,member.Before,member.Character,member.Assets,null,token,
                    sharedWrite:write,battlePassCombat:member.BattlePassCombat,petGrowth:member.PetGrowth);
                proposed.Add(new(prepared.ProposedAccount,prepared.ProposedAssets)
                {
                    BattlePassProgress=prepared.BattlePassProgress,
                    ClearProgress=await PreparePartyClearAsync(write, member, prepared, clearTime, token)
                });
                if(qualification is not null)
                {
                    var receipt=prepared.ProposedAssets.Receipts[qualification.Key];
                    if(!receipt.Grants.IsDefaultOrEmpty||!receipt.SpecialGrants.IsDefaultOrEmpty)
                        throw new InvalidDataException("Guild party qualification duplicated a member's settled rewards");
                    object input=member.Admission is {} admitted?admitted.Entry:member.Clear!.Clear;
                    await SaveGuildProgressReceiptAsync(write,guild.Id,GuildDungeonSource(qualification.Key,member.Character.Id),member.Character.Id,
                        input,new GuildDungeonSaved(member.Admission is not null?"admitted":"cleared",prepared.ProposedAccount.Selected!.Revision,progress.Revision,receipt),token);
                }
            }
            if(!LocalGuildGrowthRules.Same(guild.Progress,progress))await SaveGuildProgressCoreAsync(write,guild.Progress,progress,token);
            token.ThrowIfCancellationRequested();return new GuildPartyDungeonWrite(write,proposed.MoveToImmutable());
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("GuildPartyDungeonPrepare",error);throw;
        }
    }
    private sealed class GuildPartyDungeonWrite(MySqlWriteTransaction write,ImmutableArray<LocalPartyDungeonMemberResult> proposed):IPreparedLocalPartyDungeonWrite
    {
        public ImmutableArray<LocalPartyDungeonMemberResult> ProposedMembers=>proposed;
        public void Commit()=>write.Commit();
        public void Dispose()=>write.Dispose();
    }
}

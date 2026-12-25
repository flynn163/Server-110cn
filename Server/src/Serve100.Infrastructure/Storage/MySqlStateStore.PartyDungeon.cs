using System.Collections.Immutable;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore : ILocalPartyDungeonStore
{
    public ValueTask<IPreparedLocalPartyDungeonWrite> PreparePartyDungeonEntryAsync(LocalPartyRoster roster,LocalDungeonEnterCommand command,
        ImmutableArray<LocalGuildPartyDungeonMemberCommit> members,CancellationToken token)
    {
        LocalPartyDungeonEntryRules.Validate(roster,command,members);
        return PreparePartyMembersAsync(members.Select(member=>new LocalPartyDungeonMemberCommit(
            member.Expected,member.Before,member.Character,member.Assets)).ToImmutableArray(),token,[],ordinaryEntry:true,
            maximumMembers:roster.Settings.Client110UnknownForest?6:4);
    }

    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareWeiyangPartyEntryAsync(LocalPartyRoster roster,LocalWeiyangDungeonCommand command,
        ImmutableArray<LocalWeiyangPartyMemberEntry> members,LocalWeiyangPartyResources resources,CancellationToken token)
    {
        LocalWeiyangPartyEntryRules.Validate(roster,command,members,resources);
        var party=LocalWeiyangPartyProof.From(roster);
        var commits=members.Select(m=>new LocalPartyDungeonMemberCommit(m.Expected,m.Before,m.Plan.Character,m.Plan.Assets)).ToImmutableArray();
        return PreparePartyMembersAsync(commits,token,[],index=>(account,actual)=>
            LocalWeiyangPartyEntryRules.VerifyMember(account,actual,members[index].Plan,resources,party));
    }

    public ValueTask<IPreparedLocalPartyDungeonWrite> PrepareSharedPartyGameplayAsync(LocalPartyRoster roster,SessionCommand command,
        ImmutableArray<LocalGuildPartyDungeonMemberCommit> members,CancellationToken token)
    {
        LocalOperationHopePartyWrites.Validate(roster,command,members);
        return PreparePartyMembersAsync(members.Select(m=>new LocalPartyDungeonMemberCommit(m.Expected,m.Before,m.Character,m.Assets)).ToImmutableArray(),
            token,members,maximumMembers:roster.Settings.Client110UnknownForest?6:4);
    }

    public ValueTask<IPreparedLocalPartyDungeonWrite> PreparePartyDungeonAsync(
        ImmutableArray<LocalPartyDungeonMemberCommit> members,CancellationToken token)
        =>PreparePartyMembersAsync(members,token,[]);

    public ValueTask<IPreparedLocalPartyDungeonWrite> PreparePartyEndgameEntryAsync(Client110PartyEndgameAdmission admission,
        ImmutableArray<LocalPartyDungeonMemberCommit> members,CancellationToken token)
    {
        admission.Validate(members);
        return PreparePartyMembersAsync(members,token,[],advanced:admission);
    }

    private async ValueTask<IPreparedLocalPartyDungeonWrite> PreparePartyMembersAsync(
        ImmutableArray<LocalPartyDungeonMemberCommit> members,CancellationToken token,ImmutableArray<LocalGuildPartyDungeonMemberCommit> hope,
        Func<int,Action<LocalAccountSnapshot,LocalAssetsSnapshot>>? weiyangAdmission=null,bool ordinaryEntry=false,int maximumMembers=4,
        Client110PartyEndgameAdmission? advanced=null)
    {
        token.ThrowIfCancellationRequested();
        if(members.IsDefault||members.Length<(hope.IsEmpty?2:1)||members.Length>maximumMembers||members.Any(member=>member is null)
            ||members.Select(member=>member.Expected.Account).Distinct(StringComparer.Ordinal).Count()!=members.Length
            ||members.Select(member=>member.Expected.OwnerGuid).Distinct().Count()!=members.Length
            ||members.Select(member=>member.Character.Id).Distinct().Count()!=members.Length)
            throw new InvalidDataException("A shared dungeon cost requires two to four distinct account owners and characters");
        bool client110Lobby=maximumMembers==6||advanced is not null;
        if(hope.IsEmpty&&weiyangAdmission is null)foreach(var member in members)ValidatePartyDungeonCost(member,ordinaryEntry,client110Lobby);
        MySqlWriteTransaction? write=null;
        try
        {
            write=await _lease.BeginWriteAsync(token);
            // Follow the same cross-account order as social transfers: acquire
            // every account first, then every character, before any mutation.
            foreach(var name in members.Select(member=>member.Expected.Account).Order(StringComparer.Ordinal))
                await LockLocalAccountAsync(write,name,token);
            foreach(var character in members.Select(member=>member.Character.Id).Order())
                await LockAssetCharactersAsync(write,character,null,token);
            if(advanced?.WeeklyDungeonId is { } dungeonId)
            {
                // Weekly usage and every ticket/fatigue debit share the same rollback boundary.
                long week=Client110AdvancedDungeonWeeklyRules.CurrentWeek(advanced.At);
                foreach(var member in members)
                {
                    var key=AdvWeeklyKey(member.Expected.Account);
                    var previous=await ReadReturnValueAsync<Client110AdvancedDungeonWeeklyState>(
                        write.Connection,write.Transaction,key,token)??Client110AdvancedDungeonWeeklyState.Empty;
                    if(!Client110AdvancedDungeonWeeklyRules.HasEntryRemaining(previous,week,member.Character.Id,dungeonId))
                        throw new InvalidDataException("Advanced dungeon weekly quota exhausted");
                    var next=Client110AdvancedDungeonWeeklyRules.RecordEntry(previous,week,member.Character.Id,dungeonId);
                    if(!ReferenceEquals(previous,next))await SaveReturnValueAsync(write,key,next,token);
                }
            }
            var clearTime = _clock.GetUtcNow();
            var proposed=ImmutableArray.CreateBuilder<LocalPartyDungeonMemberResult>(members.Length);
            for(int index=0;index<members.Length;index++)
            {
                var member=members[index];
                var shared=hope.IsEmpty?null:hope[index];
                if(shared is null&&weiyangAdmission is null)ValidatePartyDungeonCost(member,ordinaryEntry,client110Lobby);
                // This is the existing complete gameplay writer, including its
                // owner/epoch/revision and exact asset fences, receipt bytes,
                // fatigue Battle Pass events and stored-fact verification. The
                // outer prepared handle exclusively owns this transaction.
                var prepared=await PrepareGameplayChangeCore(member.Expected,member.Before,member.Character,
                    member.Assets,null,token,sharedWrite:write,battlePassCombat:shared?.BattlePassCombat,petGrowth:shared?.PetGrowth,
                    weiyangProof:weiyangAdmission?.Invoke(index));
                proposed.Add(new(prepared.ProposedAccount,prepared.ProposedAssets)
                {
                    BattlePassProgress=prepared.BattlePassProgress,
                    ClearProgress=await PreparePartyClearAsync(write, shared, prepared, clearTime, token)
                });
            }
            token.ThrowIfCancellationRequested();
            return new PartyDungeonWrite(write,proposed.MoveToImmutable());
        }
        catch(Exception error)
        {
            DisposeFailedLocalWrite(write,error);token.ThrowIfCancellationRequested();
            if(error is MySqlException)throw new LocalEntryPersistenceException("PartyDungeonPrepare",error);
            throw;
        }
    }

    private static void ValidatePartyDungeonCost(LocalPartyDungeonMemberCommit member,bool ordinaryEntry,bool client110Lobby)
    {
        var account=member.Expected;var before=member.Before;var character=member.Character;var next=member.Assets;
        if(!LocalEntryRules.Owns(account,account.OwnerGuid)||!(account.Phase==LocalEntryPhase.TownReady
                ||client110Lobby&&account.Phase==LocalEntryPhase.Selected)
            ||account.Selected is not {} previous||character.Id!=previous.Id)
            throw new InvalidDataException("Shared dungeon cost requires each current selected town owner");
        LocalAssetsRules.Validate(before,account);
        var restored=character with {Gameplay=previous.Gameplay};
        var unchanged=account with {Selected=restored,Characters=account.Characters.Select(row=>row.Id==restored.Id?restored:row).ToImmutableArray()};
        bool retired=ordinaryEntry&&character.Gameplay.DungeonCheckpoint is null;
        if(!LocalAssetsRules.SameAccountFacts(account,unchanged)
            ||!LocalItemRules.SameProfile(previous.Gameplay,character.Gameplay with {Progression=previous.Gameplay.Progression,
                DungeonCheckpoint=retired?previous.Gameplay.DungeonCheckpoint:character.Gameplay.DungeonCheckpoint}))
            throw new InvalidDataException("Shared dungeon costs cannot change unrelated character or quest facts");
        var oldProgress=previous.Gameplay.Progression;var progress=character.Gameplay.Progression;
        if((progress with {Fatigue=oldProgress.Fatigue,FatigueDay=oldProgress.FatigueDay,LuckPoints=oldProgress.LuckPoints})!=oldProgress
            ||progress.FatigueDay<oldProgress.FatigueDay||progress.Fatigue>progress.FatigueLimit)
            throw new InvalidDataException("Shared dungeon progression can only carry frozen fatigue refresh debit and luck");
        LocalDungeonLuckRules.Validate(progress);
        // Only existing ordinary bag stacks may be debited. The unchanged
        // complete asset comparison also protects wallets, shared containers,
        // capacities, permanent histories and all identity/version fields.
        if(!LocalItemRules.SameAssets(before,next with {Items=before.Items,Weapons=before.Weapons,Receipts=before.Receipts}))
            throw new InvalidDataException("Shared dungeon cost cannot change wallets or unrelated asset facts");
        var originals=LocalItemRules.All(before).ToDictionary(row=>row.InstanceId);
        var future=LocalItemRules.All(next).ToDictionary(row=>row.InstanceId);
        foreach(var row in future.Values)
            if(!originals.TryGetValue(row.InstanceId,out var old)||row.Count>old.Count
                ||!LocalItemRules.Same(row,old with {Count=row.Count}))
                throw new InvalidDataException("Shared dungeon cost cannot grant move or replace an asset");
        foreach(var old in originals.Values)
        {
            var current=future.GetValueOrDefault(old.InstanceId);
            if(current is not null&&LocalItemRules.Same(old,current))continue;
            if(old.Location!=0||old.Template.Kind!=LocalItemKind.Stackable||LocalSharedMaterialRules.IsShared(old)
                ||old.Attributes.Locked||LocalFixedExpirationPolicy.IsExpired(old,DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                throw new InvalidDataException("Shared dungeon tickets require an unlocked unexpired ordinary bag stack");
        }
        LocalAssetsRules.ValidateGameplayPlan(account,before,character,next);
        foreach(var receipt in next.Receipts.Where(pair=>!before.Receipts.ContainsKey(pair.Key)).Select(pair=>pair.Value))
            if(!receipt.SpecialGrants.IsDefaultOrEmpty)
                throw new InvalidDataException("Shared dungeon cost cannot grant special assets");
    }

    private sealed class PartyDungeonWrite(MySqlWriteTransaction write,ImmutableArray<LocalPartyDungeonMemberResult> proposed)
        : IPreparedLocalPartyDungeonWrite
    {
        public ImmutableArray<LocalPartyDungeonMemberResult> ProposedMembers=>proposed;
        public void Commit()=>write.Commit();
        public void Dispose()=>write.Dispose();
    }
}

using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalAradReplay(Guid Owner,long Epoch,ushort Character,long Position,LocalAradRuntimeRequest Request,
    LocalAradBattleEnd? End):IModuleState;
public sealed record LocalAradRuntimeOutcome(ushort Error,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets=null,
    LocalAradRoster? Roster=null,LocalAradBattleEnd? End=null,LocalAradReplay? Replay=null,bool Publish=false):IModuleOutcome
{
    public string Status=>Error==0?"Accepted":"Rejected";
    public bool SettledBattle {get;init;}
    public ImmutableArray<IModuleState> StateChanges=>Publish&&Assets!=null&&Replay!=null?[Account,Assets,Replay]:[];
}
public sealed class LocalAradRuntimeExecutor(ILocalAradStore store,ILocalAssetsStore assets,ILocalAradRosterProvider roster,
    LocalAradRuntimeCatalog catalog,LocalAradEconomyCatalog economy,LocalAradConquestCatalog conquest,ICommandExecutor inner,
    TimeProvider? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalAradRuntimeCommand action)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Fail(ushort error)=>new("LocalAradRuntime",new LocalAradRuntimeOutcome(error,account));
        var run=context.Snapshot.Get<LocalDungeonState>();
        bool backgroundRuntime=action.Request.Opcode is 1793 or 1794;
        bool sceneAllowed=backgroundRuntime
            ?LocalAradDailyRules.CanUseAradInDungeonBackground(account,context.Snapshot)
            :LocalAradDailyRules.CanUseAradInLobby(account,context.Snapshot)
                &&!(run?.Current(account)==true&&run.Phase!=LocalDungeonPhase.Idle);
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected is not {} character
            ||account.Adventure.Name==null||account.AdventureEconomy is not {} shop
            ||!sceneAllowed)return Fail(3);
        if(catalog.Regions.Count==0||economy.GradeWeights.IsEmpty||conquest.Zones.Count==0)return Fail(3);
        var before=await assets.ReadAssetsAsync(account,token);
        try
        {
            var source=roster.Freeze(account);
            if(!action.IsNew)
            {
                var last=context.Snapshot.Get<LocalAradReplay>();
                if(last==null||last.Owner!=account.OwnerGuid||last.Epoch!=account.Epoch||last.Character!=character.Id||last.Position!=action.Position
                    ||!SameRequest(last.Request,action.Request))return Fail(3);
                return new("LocalAradRuntime",new LocalAradRuntimeOutcome(0,account,before,source.Build(account,account.Adventure.Arad),last.End));
            }
            var now=(clock??TimeProvider.System).GetUtcNow();
            int regionSeed=RandomNumberGenerator.GetInt32(int.MaxValue);
            int conquestSeed=RandomNumberGenerator.GetInt32(int.MaxValue);
            LocalAradResult Plan(LocalAccountSnapshot actual)
            {
                var shared=shop.ForMonth(actual.Adventure,now);
                var refreshed=catalog.Refresh(LocalAradRecruitment.RefreshWeek(shared.Arad,now),now,regionSeed);
                refreshed=LocalAradConquestRules.Refresh(refreshed,conquest,now,conquestSeed,action.OnlineSince);
                return LocalAradCombat.Apply(actual,shared with {Arad=refreshed},action.Request,source.Build(actual,refreshed),catalog,economy,now);
            }
            var result=Plan(account);
            var replay=new LocalAradReplay(account.OwnerGuid,account.Epoch,character.Id,action.Position,action.Request,result.End);
            var updatedRoster=source.Build(account,result.Adventure.Arad);
            if(account.Adventure.Same(result.Adventure))
                return new("LocalAradRuntime",new LocalAradRuntimeOutcome(0,account,before,updatedRoster,result.End,replay,true));
            void Validate(LocalAccountSnapshot current,LocalAssetsSnapshot currentAssets)
            {
                if(!Plan(current).Adventure.Same(result.Adventure)||!LocalItemRules.SameAssets(currentAssets,before))
                    throw new InvalidDataException("Arad operation changed after preparation");
            }
            var mutation=new LocalAradMutation(result.Adventure,character,before,Validate);
            var write=await store.PrepareAradAsync(account,before,mutation,token);
            try
            {
                if(!result.Adventure.Same(write.ProposedAccount.Adventure))
                    throw new InvalidDataException("Prepared Arad account differs from the settled battle");
                LocalPreparedGameplayProof.Validate(write,account with {Adventure=result.Adventure},before,character,before);
                // A saved finish may be returned while only the daily/weekly state is refreshed.
                var success=new CommandEffect("LocalAradRuntime",new LocalAradRuntimeOutcome(0,write.ProposedAccount,
                    write.ProposedAssets,updatedRoster,result.End,replay,true)
                {
                    SettledBattle=action.Request.Opcode==1794 && account.Adventure.Arad.Battle is not null
                });
                return new("LocalAradRuntime",Prepared:new LocalDungeonPreparedEffect(write,success,Fail(3)));
            }
            catch {write.Dispose();throw;}
        }
        catch(LocalAradEconomyRejected refusal){return Fail(refusal.Error);}
        catch(LocalAradRefusal refusal){return Fail(refusal.Code);}
        catch(InvalidDataException){return Fail(3);}
        catch(OverflowException){return Fail(3);}
        catch(LocalEntryPersistenceException){return Fail(3);}
    }

    private static bool SameRequest(LocalAradRuntimeRequest left,LocalAradRuntimeRequest right)=>
        (left with {Members=default})==(right with {Members=default})
        &&left.Members.AsSpan().SequenceEqual(right.Members.AsSpan());
}

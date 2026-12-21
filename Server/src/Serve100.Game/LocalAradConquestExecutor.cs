using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalAradConquestCommand(ushort Opcode,int Zone,int Dungeon,ImmutableArray<LocalAradMember> Members,
    long Position,bool IsNew,DateTimeOffset? OnlineFrom):SessionCommand;
public sealed record LocalAradConquestTick(DateTimeOffset From,DateTimeOffset Through):SessionCommand;
public sealed record LocalAradConquestReplay(Guid Owner,long Epoch,ushort Character,LocalAradConquestCommand Request):IModuleState;
public sealed record LocalAradConquestOutcome(LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,DateTimeOffset At,
    LocalAradRoster? Roster=null,ushort? Error=null,bool Changed=false,LocalAradConquestReplay? Replay=null):IModuleOutcome
{
    public string Status=>Error.HasValue?"Rejected":"Accepted";
    public ImmutableArray<IModuleState> StateChanges=>Changed&&Assets!=null
        ?Replay==null?[Account,Assets]:[Account,Assets,Replay]:Replay==null?[]:[Replay];
}

public sealed class LocalAradConquestService(LocalAradConquestCatalog catalog,ILocalItemTemplates items,
    ILocalAradRosterProvider rosters,ILocalAssetsStore assets,ILocalAradStore store)
{
    public LocalAradConquestCatalog Catalog=>catalog;
    public static bool Active(LocalAccountSnapshot? account)=>account?.Selected!=null&&account.Adventure.Arad.Conquest?.Runs.Values.Any(r=>r.Status==1)==true;

    public async ValueTask<CommandEffect> PrepareAsync(LocalAccountSnapshot account,LocalAradConquestCommand? request,
        DateTimeOffset? onlineFrom,DateTimeOffset now,LocalAradConquestReplay? replay,CancellationToken token)
    {
        const string name="LocalAradConquest";
        var character=account.Selected??throw new InvalidDataException("A conquest requires a selected character");
        bool tick=request==null;
        if(tick&&!Active(account))return new(name,new LocalAradConquestOutcome(account,null,now));
        var before=await assets.ReadAssetsAsync(account,token);
        LocalAssetsRules.Validate(before,account);
        var source=tick?null:rosters.Freeze(account);
        bool duplicate=request is {IsNew:false};
        if(duplicate&&(replay==null||replay.Owner!=account.OwnerGuid||replay.Epoch!=account.Epoch||replay.Character!=character.Id
            ||replay.Request.Position!=request!.Position||replay.Request.Opcode!=request.Opcode||replay.Request.Dungeon!=request.Dungeon
            ||replay.Request.Zone!=request.Zone||!replay.Request.Members.SequenceEqual(request.Members)))
            throw new LocalAradConquestRejection(3,"Old dispatch request is no longer current");
        int seed=RandomNumberGenerator.GetInt32(int.MaxValue),hidden=RandomNumberGenerator.GetInt32(1000);
        Guid id=Guid.NewGuid();
        (LocalAdventureState Adventure,LocalCharacter Character) Plan(LocalAccountSnapshot actual)
        {
            var next=LocalAradConquestRules.Refresh(actual.Adventure.Arad,catalog,now,seed,onlineFrom);
            var recipient=actual.Selected??throw new InvalidDataException("Conquest recipient is no longer selected");
            LocalAradConquestRun? payout=null;
            if(!duplicate&&request!=null)
            {
                next=request.Opcode switch
                {
                    1833=>LocalAradConquestRules.Start(next,source!.Build(actual,next),catalog,request.Zone,request.Dungeon,request.Members,now,id,hidden),
                    1834 or 1835=>LocalAradConquestRules.Finish(next,catalog,request.Zone,request.Dungeon,request.Opcode==1835,now,out payout),
                    _=>throw new LocalAradConquestRejection(3,"Unknown dispatch command")
                };
            }
            if(payout!=null)(next,recipient)=Deliver(actual.AdventureEconomy,next,recipient,payout,now,seed);
            return(actual.Adventure with {Arad=next},recipient);
        }
        var plan=Plan(account);
        var receipt=request==null||duplicate?null:new LocalAradConquestReplay(account.OwnerGuid,account.Epoch,character.Id,request);
        if(account.Adventure.Same(plan.Adventure)&&ReferenceEquals(character,plan.Character))
            return new(name,new LocalAradConquestOutcome(account,before,now,source?.Build(account,account.Adventure.Arad),Replay:receipt));
        void Validate(LocalAccountSnapshot locked,LocalAssetsSnapshot inventory)
        {
            if(!LocalItemRules.SameAssets(before,inventory))throw new InvalidDataException("Conquest inventory changed");
            var rebuilt=Plan(locked);
            if(!plan.Adventure.Same(rebuilt.Adventure)||!LocalItemRules.SameProfile(plan.Character.Gameplay,rebuilt.Character.Gameplay))
                throw new InvalidDataException("Conquest roster, dispatch or reward changed during preparation");
        }
        var write=await store.PrepareAradAsync(account,before,new(plan.Adventure,plan.Character,before,Validate),token);
        try
        {
            var materialized=write.ProposedAccount.Selected??throw new InvalidDataException("Conquest result lost its recipient");
            var committed=materialized.Gameplay.Mailbox.Mails.SelectMany(m=>m.Attachments).ToDictionary(a=>a.ClaimId);
            var mailbox=plan.Character.Gameplay.Mailbox;
            mailbox=mailbox with {Mails=mailbox.Mails.Select(m=>m with
            {
                Attachments=m.Attachments.Select(a=>a.Asset.InstanceId==Guid.Empty&&committed.TryGetValue(a.ClaimId,out var given)
                    &&given.Asset.InstanceId!=Guid.Empty?a with {Asset=a.Asset with {InstanceId=given.Asset.InstanceId}}:a).ToImmutableArray()
            }).ToImmutableArray()};
            var expected=LocalAssetsRules.ProposedGameplayAccount(account,before,
                plan.Character with {Gameplay=plan.Character.Gameplay with {Mailbox=mailbox}},write.ProposedAssets) with {Adventure=plan.Adventure};
            if(!LocalAssetsRules.SameAccountFacts(expected,write.ProposedAccount)||!LocalAssetsRules.MatchesMaterialization(before,before,write.ProposedAssets))
                throw new InvalidDataException("Prepared conquest changed unrelated account, mail or inventory facts");
            var success=new LocalAradConquestOutcome(write.ProposedAccount,write.ProposedAssets,now,
                source?.Build(write.ProposedAccount,plan.Adventure.Arad),Changed:true,Replay:receipt);
            return new(name,Prepared:new LocalDungeonPreparedEffect(write,new(name,success),new(name,new LocalAradConquestOutcome(account,null,now,Error:3))));
        }catch{write.Dispose();throw;}
    }

    private (LocalAradAccountState Arad,LocalCharacter Character) Deliver(LocalAdventureEconomyCatalog? economy,LocalAradAccountState arad,
        LocalCharacter character,LocalAradConquestRun run,DateTimeOffset at,int seed)
    {
        var attachments=new List<LocalAssetGrant>();
        var qualities=new Random(seed);
        int directRewards=0;
        foreach(var (id,quantity) in run.Rewards)
        {
            uint itemId=checked((uint)id);
            if(quantity<=0)throw new InvalidDataException("Invalid conquest reward quantity or stack limit");
            if(economy?.AccountRubies.Contains(itemId)==true)
            {
                ulong updated=(ulong)arad.Items.GetValueOrDefault(itemId)+checked((uint)quantity);
                if(updated>int.MaxValue)throw new InvalidDataException("Conquest account reward overflow");
                arad=arad with {Items=arad.Items.SetItem(itemId,(uint)updated)};
                directRewards++;
                continue;
            }
            var template=items.Get(itemId)??throw new InvalidDataException("Conquest reward template is missing");
            if(template.StackLimit==0)throw new InvalidDataException("Invalid conquest reward quantity or stack limit");
            for(uint remaining=checked((uint)quantity);remaining>0;)
            {
                uint count=Math.Min(remaining,template.StackLimit);
                attachments.Add(LocalGiftBoxRules.Grant(template,count,at,checked((uint)qualities.Next(1,999999999))));
                remaining-=count;
            }
        }
        if(attachments.Count==0&&directRewards==0)throw new InvalidDataException("Completed conquest has no reward");
        var mailbox=character.Gameplay.Mailbox;int batch=0;
        foreach(var page in attachments.Chunk(10))
        {
            string key=$"arad-conquest:{run.Id:N}:{batch++}";
            mailbox=LocalMailboxRules.Deliver(character.Id,mailbox,key,new("冒险团","讨伐战奖励","冒险团讨伐完成，请查收奖励。",0,[..page]),
                checked((uint)at.ToUnixTimeSeconds())).Next;
        }
        return (arad,attachments.Count==0?character:character with {Gameplay=character.Gameplay with {Mailbox=mailbox}});
    }

    // The serial owner has retired. Its database lease is still held until the lifecycle releases it.
    public async Task CloseAsync(LocalAccountSnapshot account,DateTimeOffset from,DateTimeOffset through)
    {
        if(!Active(account)||through<=from)return;
        try
        {
            var effect=await PrepareAsync(account,null,from,through,null,CancellationToken.None);
            using var write=effect.Prepared;
            if(write?.Commit()!=null)throw new InvalidDataException("Conquest close checkpoint failed");
        }
        catch(LocalEntryLeaseException)
        {
            // A newer login owns the account. It alone may write the next online interval.
        }
    }
}

public sealed class LocalAradConquestExecutor(LocalAradConquestService service,ICommandExecutor inner,TimeProvider? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalAradConquestCommand or LocalAradConquestTick))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var now=(clock??TimeProvider.System).GetUtcNow();
        CommandEffect Reject(ushort code)=>new("LocalAradConquest",new LocalAradConquestOutcome(account,null,now,Error:code));
        if(!LocalEntryRules.Owns(account,context.SessionId)||account.Selected==null)return Reject(3);
        try
        {
            if(command is LocalAradConquestTick tick)
                return await service.PrepareAsync(account,null,tick.From,tick.Through,null,token);
            var request=(LocalAradConquestCommand)command;
            var run=context.Snapshot.Get<LocalDungeonState>();
            if(!LocalAradDailyRules.CanUseAradInLobby(account,context.Snapshot)
                ||run?.Current(account)==true&&run.Phase!=LocalDungeonPhase.Idle)return Reject(3);
            return await service.PrepareAsync(account,request,request.OnlineFrom,now,context.Snapshot.Get<LocalAradConquestReplay>(),token);
        }
        catch(LocalAradConquestRejection rejection){return Reject(rejection.Code);}
        catch(InvalidDataException){return Reject(3);}
        catch(LocalEntryPersistenceException){return Reject(3);}
    }
}

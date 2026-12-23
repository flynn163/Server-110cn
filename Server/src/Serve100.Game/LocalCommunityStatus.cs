using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalCommunityStatusCommand(byte Value,long Position,bool IsNew) : SessionCommand
{
    public LocalChatSpeakerIdentity? Speaker {get;init;}
}

public sealed record LocalCommunityStatus(Guid Owner,long Epoch,ushort Character,long Selection,byte Value,long Position) : IModuleState
{
    public const byte Online=1;
    public static bool Valid(byte value)=>value is 1 or 2 or 4 or 5;

    public bool Matches(LocalAccountSnapshot account,LocalChannelState channel)
        =>Owner==account.OwnerGuid&&Epoch==account.Epoch&&Character==account.Selected?.Id&&Selection==channel.SelectionGeneration;

    public static LocalCommunityStatus? Current(SessionSnapshot snapshot)
        =>snapshot is {Active:true}&&snapshot.Get<LocalAccountSnapshot>() is {} account
            &&snapshot.Get<LocalChannelState>() is {} channel
            &&snapshot.Get<LocalCommunityStatus>() is {} status&&status.Matches(account,channel)?status:null;

    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalEntryStore store,LocalCommunityStatusCommand request,
        CommandContext context,CancellationToken token)
    {
        CommandEffect Result(LocalCommunityStatus? status,bool changed=false,bool publish=false)
            =>new("LocalCommunityStatus",new LocalCommunityStatusOutcome(status,changed,publish));
        if(!Valid(request.Value)||request.Position<0||!context.Snapshot.Active
            ||context.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{Id:>0} character} account
            ||context.Snapshot.Get<LocalChannelState>() is not {SelectionGeneration:>0} channel
            ||!LocalEntryRules.Owns(account,context.SessionId)||account.Phase==LocalEntryPhase.Exited
            ||request.Speaker is {} speaker&&!speaker.Matches(account,context.Snapshot))
            return Result(null);

        var prior=Current(context.Snapshot);
        if(!request.IsNew)
            return Result(prior is not null&&prior.Position==request.Position&&prior.Value==request.Value?prior:null);

        try {await store.ValidateLocalCharacterAsync(account,token);}
        catch(LocalEntryLeaseException) {return Result(null);}
        catch(LocalEntryPersistenceException) {return Result(null);}
        token.ThrowIfCancellationRequested();
        var next=new LocalCommunityStatus(account.OwnerGuid,account.Epoch,character.Id,channel.SelectionGeneration,request.Value,request.Position);
        return Result(next,request.Value!=(prior?.Value??Online),publish:true);
    }
}

public sealed record LocalCommunityStatusOutcome(LocalCommunityStatus? Applied,bool Changed,bool Publish) : IModuleOutcome
{
    public string Status=>Applied is null?"Rejected":Changed?"Changed":"Unchanged";
    public ImmutableArray<IModuleState> StateChanges=>Publish&&Applied is not null?[Applied]:[];
}

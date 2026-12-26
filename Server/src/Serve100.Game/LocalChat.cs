using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace Serve100.Game;

public sealed record LocalChatAuthorizeCommand : SessionCommand;
public readonly record struct LocalChatSpeakerIdentity(string Account,long Epoch,ushort Character,uint Created,long? Selection)
{
    public bool Matches(LocalAccountSnapshot account,SessionSnapshot snapshot)=>
        account.Account==Account&&account.Epoch==Epoch&&account.Selected is {} actor
        &&actor.Id==Character&&actor.Created==Created&&snapshot.Get<LocalChannelState>()?.SelectionGeneration==Selection;
}
public sealed record LocalChatMegaphoneCommand(ushort Sequence,byte Kind,uint Slot,string Text,string LinkProof="",byte LinkCount=0) : SessionCommand
{
    public LocalChatSpeakerIdentity? Speaker {get;init;}
}
public sealed record LocalChatReplay(Guid Owner,long Epoch,ushort Character,long Selection,LocalChatMegaphoneCommand Request) : IModuleState;
public sealed record LocalChatOutcome(string Status,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets=null,
    bool Apply=false,string? Reason=null,LocalChatReplay? Replay=null) : IModuleOutcome
{
    public bool Accepted=>Status is "Authorized" or "Consumed" or "Replay";
    public ImmutableArray<IModuleState> StateChanges=>!Apply?[]:Replay is {} replay?[Account,Assets!,replay]:[Account,Assets!];
}
public static class LocalChatRules
{
    // 110CN client (0x1441d2e80) skips one leading DEL at index 0 and wraps each item label
    // in DEL [label] DEL (so message-start links appear as DEL DEL [label] DEL, followed by
    // DEL [label2] DEL for adjacent/subsequent links). Legacy tests may also use DEL DEL [label] DEL.
    private static readonly Regex ItemLabel=new(@"\x7f{1,2}\[([^\p{Cc}]+)\]\x7f",RegexOptions.CultureInvariant);

    public static bool ValidMessage(string text,byte linkCount)
    {
        if(string.IsNullOrWhiteSpace(text)||text.Length>255)return false;
        if(linkCount==0||!text.Contains('\u007f'))return !text.Any(char.IsControl);
        int labels=0;
        var visible=ItemLabel.Replace(text,match=>{labels++;return match.Groups[1].Value;});
        return labels==linkCount&&!visible.Any(char.IsControl);
    }
    public static bool Ready(SessionSnapshot snapshot)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();var channel=snapshot.Get<LocalChannelState>();
        return snapshot.Active&&account?.Selected is not null&&channel is not null
            &&(account.Phase==LocalEntryPhase.TownReady&&(channel.Kind==LocalChannelKind.Town||channel.Ready)
                ||!channel.PendingPlacement&&LocalSpecialChannelRules.CanProjectAssets(account,channel))
            &&snapshot.Get<LocalTownRecovery>()?.Current(account)!=true
            &&snapshot.Get<LocalDungeonState>() is not {Phase:LocalDungeonPhase.Loading};
    }
    public static uint MegaphoneItem(byte kind)=>kind switch {11=>36,12=>898,13=>37,61=>490709218,_=>0};
    public static bool ServerWide(byte kind)=>kind is 11 or 12 or 61;
    public static LocalAssetsSnapshot Consume(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalChatMegaphoneCommand request,ILocalItemTemplates templates)
    {
        uint id=MegaphoneItem(request.Kind);
        if(id==0||request.Slot>ushort.MaxValue)throw new InvalidDataException("Unsupported megaphone source");
        var source=LocalItemRules.All(before).SingleOrDefault(item=>item.Location==0&&item.Slot==request.Slot);
        var current=templates.Get(id);
        if(source is null||source.Template.TemplateId!=id||source.Template.Kind!=LocalItemKind.Stackable
            ||current is null||!LocalItemRules.SameBoxSourceTemplate(source.Template,current)||account.Selected!.Level<current.MinimumLevel
            ||!LocalItemQuickSlots.OpenInventory(source,before)||!source.Detail.IsEmpty)
            throw new InvalidDataException("Megaphone slot, template, level or current resource is invalid");
        return LocalAssetsRules.Consume(account,before,new LocalAssetDebit(source.InstanceId,1,source));
    }
}

/// <summary>Authorization and the optional inventory debit run on the player's existing owner.</summary>
public sealed class LocalChatExecutor(ILocalEntryStore entry,ILocalAssetsStore store,ILocalItemTemplates templates,ICommandExecutor inner) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not (LocalChatAuthorizeCommand or LocalChatMegaphoneCommand))return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Result(string status,string? reason=null)=>new("LocalChat",new LocalChatOutcome(status,account,Reason:reason));
        // The 110CN host prepares resources before submitting the debit. The player
        // may have selected again while that work or an earlier command was pending.
        if(command is LocalChatMegaphoneCommand { Speaker: { } speaker } && !speaker.Matches(account,context.Snapshot))
            return Result("Rejected","发言角色已变化，请重新发送。");
        if(!LocalEntryRules.Owns(account,context.SessionId))throw new LocalEntryLeaseException();
        if(account.Selected is null)await entry.ValidateLocalOwnerAsync(account,token);
        else await entry.ValidateLocalCharacterAsync(account,token);
        token.ThrowIfCancellationRequested();
        if(!LocalChatRules.Ready(context.Snapshot))return Result("Rejected","当前角色尚未就绪，暂时无法聊天。");
        if(command is LocalChatAuthorizeCommand)return Result("Authorized");
        var request=(LocalChatMegaphoneCommand)command;
        if(!LocalChatRules.ValidMessage(request.Text,request.LinkCount))
            return Result("Rejected","聊天内容为空或过长。");
        var selection=context.Snapshot.Get<LocalChannelState>()!.SelectionGeneration;
        if(context.Snapshot.Get<LocalChatReplay>() is {} replay&&replay.Owner==account.OwnerGuid&&replay.Epoch==account.Epoch
            &&replay.Character==account.Selected!.Id&&replay.Selection==selection&&replay.Request==request)return Result("Replay");
        try
        {
            var channel=context.Snapshot.Get<LocalChannelState>();
            bool allowLobbyMegaphone=channel is {RelaxedClient110Admission:true}&&channel.Kind!=LocalChannelKind.FreeDuel&&channel.Kind!=LocalChannelKind.RankedDuel;
            if((channel?.Kind!=LocalChannelKind.Town&&!allowLobbyMegaphone)
                ||context.Snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle})
                return Result("Rejected","请在城镇使用喇叭。");
            var before=await store.ReadAssetsAsync(account,token);LocalAssetsRules.Validate(before,account);
            var next=LocalChatRules.Consume(account,before,request,templates);
            var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,token);
            try{return new("LocalChat",Prepared:new Prepared(write,account,before,next,
                new(account.OwnerGuid,account.Epoch,account.Selected!.Id,selection,request)));}
            catch{write.Dispose();throw;}
        }
        catch(InvalidDataException){return Result("Rejected","喇叭不足、已锁定、等级不足或所在场景不允许使用。");}
        catch(LocalEntryPersistenceException){return Result("Rejected","喇叭扣除失败，请稍后重试。");}
    }
    private sealed class Prepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;private readonly CommandEffect _failure;
        public CommandEffect Success {get;}
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalAssetsSnapshot next,LocalChatReplay replay)
        {
            _write=write;LocalPreparedGameplayProof.Validate(write,account,before,account.Selected!,next);
            Success=new("LocalChat",new LocalChatOutcome("Consumed",write.ProposedAccount,write.ProposedAssets,true,Replay:replay));
            _failure=new("LocalChat",new LocalChatOutcome("Rejected",account,Reason:"喇叭扣除失败，请稍后重试。"));
        }
        public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){return _failure;}}
        public void Dispose()=>_write.Dispose();
    }
}

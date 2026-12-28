using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalGuildMembership(uint Id,string Name,byte Grade,uint Mark);
public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalGuildMembership? Guild {get;init;}
}
public sealed record LocalGuildDefinition(uint CreationGold,string ResourceHash);
public interface ILocalGuildCatalog { LocalGuildDefinition Definition {get;} }
public sealed record LocalGuildMember(ushort Id,string Name,byte Job,byte GrowType,byte Level,byte Grade);
public sealed record LocalGuildSnapshot(uint Id,string Name,uint Mark,ImmutableArray<LocalGuildMember> Members)
{
    public LocalGuildProgressState Progress {get;init;}=LocalGuildProgressState.Empty(Id);
    [JsonIgnore] public LocalGuildHallView? Hall {get;init;}
    public long ServicesRevision {get;init;}
    public string Notice {get;init;}="";
    public uint Created {get;init;}
    public ImmutableDictionary<ushort,string> MemberMemos {get;init;}=ImmutableDictionary<ushort,string>.Empty;
}
public interface IPreparedLocalGuildWrite:IPreparedLocalAssetsWrite {LocalGuildSnapshot Guild {get;}}
public interface ILocalGuildStore
{
    ValueTask<LocalGuildSnapshot?> ReadGuildAsync(LocalAccountSnapshot expected,CancellationToken token);
    // Compatibility stores retain their full validation; MySQL projects only
    // durable membership columns and Guild identity for the chat audience.
    async ValueTask<ImmutableArray<ushort>> ReadGuildChatMembersAsync(LocalAccountSnapshot expected,CancellationToken token)
    {
        var guild=await ReadGuildAsync(expected,token);
        return guild is not null&&guild.Id==expected.Selected?.Gameplay.Guild?.Id
            ?guild.Members.Select(member=>member.Id).ToImmutableArray():[];
    }
    ValueTask<bool> GuildNameAvailableAsync(LocalAccountSnapshot expected,string name,CancellationToken token);
    ValueTask<IPreparedLocalGuildWrite> PrepareGuildCreateAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        string name,LocalGuildDefinition definition,CancellationToken token);
}
public sealed record LocalGuildCommand(ushort Opcode,string? Name=null,uint Argument=0,LocalGuildSearch? Search=null):SessionCommand;
public sealed record LocalGuildPending(Guid Owner,long Epoch,ushort Character,string? Name):IModuleState;
public enum LocalGuildStatus {Opened,NameAvailable,NameTaken,Created,Info,Members,Rejected,LeaseLost,PersistenceFailure,Directory,Detail,EmptyMembers}
public sealed record LocalGuildOutcome(LocalGuildStatus Result,LocalAccountSnapshot Account,LocalGuildSnapshot? Guild=null,
    LocalAssetsSnapshot? Assets=null,LocalGuildPending? Pending=null,bool Apply=false,string? Reason=null):IModuleOutcome
{
    public LocalGuildDirectoryPage? Directory {get;init;}
    public LocalGuildDirectoryDetail? Detail {get;init;}
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>Apply
        ?Assets is null?(Pending is null?[Account]:[Account,Pending]):Pending is null?[Account,Assets]:[Account,Assets,Pending]:[];
}
public sealed record LocalGuildCreatePlan(string Name,LocalGuildDefinition Definition,LocalCharacter Character,LocalAssetsSnapshot Assets);
public static class LocalGuildRules
{
    private static readonly Encoding Encoding=CreateEncoding();
    private static Encoding CreateEncoding()
    {System.Text.Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return System.Text.Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);}
    public static bool ValidName(string? name)
    {
        if(string.IsNullOrWhiteSpace(name)||name!=name.Trim()||name.Any(c=>char.IsControl(c)||c=='\uFFFD'))return false;
        try{return Encoding.GetByteCount(name) is >0 and <=14;}catch(EncoderFallbackException){return false;}
    }
    public static void RequireUnchanged(LocalGameplayProfile before,LocalGameplayProfile next)
    {if(before.Guild!=next.Guild)throw new InvalidDataException("Guild membership requires its global owner transaction");}
    public static LocalGuildCreatePlan Create(LocalAccountSnapshot account,LocalAssetsSnapshot before,string name,
        LocalGuildDefinition definition,uint guildId)
    {
        LocalAssetsRules.Validate(before,account);LocalEquipmentCraftRules.RequireTown(account);
        var character=account.Selected!;
        if(!character.Gameplay.Initialized||character.Gameplay.Guild is not null||!ValidName(name)||guildId is 0 or uint.MaxValue
            ||definition.CreationGold==0||definition.ResourceHash is not {Length:64}||!definition.ResourceHash.All(Uri.IsHexDigit))
            throw new InvalidDataException("Guild creation qualification or resource changed");
        var next=LocalAssetMutations.PlanChange(account,before,[],[],new(Gold:-checked((long)definition.CreationGold)));
        var changed=character with {Gameplay=character.Gameplay with {Guild=new(guildId,name,1,1)}};
        return new(name,definition,changed,next);
    }
    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalGuildCreatePlan plan)
    {
        var expected=Create(account,before,plan.Name,plan.Definition,plan.Character.Gameplay.Guild?.Id??0);
        if(!LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            ||!LocalAssetsRules.SameAccountFacts(account with{Selected=expected.Character},account with{Selected=plan.Character}))
            throw new InvalidDataException("Guild creation differs from its exact gold and membership plan");
    }
}

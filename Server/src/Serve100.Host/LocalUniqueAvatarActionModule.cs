using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalUniqueAvatarActionModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action<IEnumerable<uint>>? prepare=null)
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1786),LocalSessionProjectionGate.Serialize(new Handler(prepare)));}
    public static LocalCharacterView Decorate(RouteContext context,LocalCharacterView view)
        =>Decorate(context,context.Session.Snapshot,view);
    internal static LocalCharacterView Decorate(RouteContext context,SessionSnapshot subject,LocalCharacterView view)
    {
        if(!context.Client110Bridge)return Decorate(subject,context.NativeTownProfile140,view);
        var account=subject.Get<LocalAccountSnapshot>();
        if(account?.Selected is not {} c||c.Id!=view.Id||context.Client110AvatarActions is not {Client110:true} catalog)
            return view;
        var state=subject.Get<LocalUniqueAvatarActionState>();
        var channel=subject.Get<LocalChannelState>();
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if(state is {Action:>1}&&state.Client110Selection==(channel?.SelectionGeneration??0)
            &&state.Current(account,now)&&(state.TownScene is null||channel?.Position is {} pos&&pos.Town==state.Town&&pos.Area==state.Area)
            &&subject.Get<LocalDungeonState>() is null or {Phase:LocalDungeonPhase.Idle})
            return view with {UniqueAvatarAction=new(state.Action,state.Kind)};

        // The first N2 (including character selection) must already identify the set for the hotkeys.
        var ids=WornIds(c);
        if(ids.Length!=8)return view;
        try {catalog.Prepare(ids);}
        catch(Exception ex) when(ex is InvalidDataException or IOException){return view;}
        return LocalUniqueAvatarActionRules.Match(c,catalog,now,out _) is {} set
            ?view with {UniqueAvatarAction=new(1,set.Kind)}:view;
    }
    private static uint[] WornIds(LocalCharacter c)=>c.Gameplay.SpecialAssets.Items
        .Where(x=>x.Location==3&&x.Slot<8).Select(x=>x.Template.TemplateId).ToArray();
    public static LocalCharacterView Decorate(SessionSnapshot subject,bool nativeTownProfile140,LocalCharacterView view)
    {
        var account=subject.Get<LocalAccountSnapshot>();var state=subject.Get<LocalUniqueAvatarActionState>();
        var run=subject.Get<LocalDungeonState>();
        return nativeTownProfile140&&account is not null&&state is {Action:>1}&&state.Character==view.Id
            &&state.Current(account,DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            &&(run is null||!run.Current(account)||run.Phase is LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting)
            ?view with {UniqueAvatarAction=new(state.Action,state.Kind)}:view;
    }
    private sealed class Handler(Action<IEnumerable<uint>>? prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            byte action=LocalUniqueAvatarActionPackets.Read(packet.Body,context.Client110Bridge);LocalUniqueAvatarActionOutcome result;
            try
            {
                if(context.Client110Bridge?context.Client110AvatarActions is not {Client110:true}:!context.NativeTownProfile140||prepare is null)
                    throw new InvalidDataException("Unique avatar action requires matching avatar resources and town profile");
                var character=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected??throw new InvalidDataException("No selected avatar owner");
                if(action is 2 or 3)
                {
                    var ids=WornIds(character);
                    Action<IEnumerable<uint>> load=context.Client110Bridge?context.Client110AvatarActions!.Prepare:prepare!;
                    try {await Task.Run(()=>load(ids),token);}
                    catch(IOException ex) when(context.Client110Bridge)
                    {throw new InvalidDataException("Unique avatar resources are not available",ex);}
                }
                var effect=await context.Session.SubmitAsync(new LocalUniqueAvatarActionCommand(action),token);
                result=effect.Outcome as LocalUniqueAvatarActionOutcome??throw new ProtocolException("Unique avatar action omitted its owner outcome");
            }
            catch(InvalidDataException ex){result=new(null,ex.Message);}
            if(result.LeaseLost)throw new ProtocolException("Unique avatar action owner is retired");
            if(result.State is not null)
            {
                var account=context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                    LocalActorProjection.Mode0(context,LocalEntryModule.View(account.Selected!))),token);
            }
            else await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1786,packet.Sequence,LocalUniqueAvatarActionPackets.Rejected()),token);
            await context.RecordResultAsync("LocalUniqueAvatarAction"+result.Status,result.Reason??"Native cosmetic state projected; ClientUI NOT_OBSERVED");
            return new("LocalUniqueAvatarAction"+result.Status,result.Reason);
        }
    }
}

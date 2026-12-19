using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalAradRuntimeModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(LocalAdventureDirectory directory,
        LocalAradRuntimeCatalog catalog,LocalAradConquestCatalog conquest,bool client110=false,
        Client110AccountFlagCatalog? flagCatalog=null,bool gabrielEnabled=false)
    {
        var handler=new Handler(directory,catalog,conquest,flagCatalog,gabrielEnabled);
        foreach(ushort opcode in new ushort[]{1793,1794,1800,1876})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),handler);
    }
    private sealed class Handler(LocalAdventureDirectory directory,LocalAradRuntimeCatalog catalog,LocalAradConquestCatalog conquest,Client110AccountFlagCatalog? flagCatalog,bool gabrielEnabled):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            ushort opcode=packet.Opcode;
            LocalAradRuntimeRequest request;
            try
            {
                if(opcode==1793)
                {
                    var dto=LocalAradRuntimePackets.Start(packet.Body);
                    request=new(opcode,Region:dto.Region,Dungeon:dto.Dungeon,Mode:dto.Mode,Difficulty:dto.Difficulty,LimitedGrade:dto.LimitedGrade,
                        Members:dto.Members.Select(row=>new LocalAradMember(row.Server,row.Character,row.Mercenary)).ToImmutableArray());
                }
                else request=new(opcode,LocalAradRuntimePackets.Value(opcode,packet.Body));
            }
            catch(ProtocolException)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,LocalAdventurePackets.Rejected(3)),token);
                return new("LocalAradRuntimeRejected","3");
            }
            var effect=await context.Session.SubmitAsync(new LocalAradRuntimeCommand(request,
                context.NativeRequestPosition??packet.Sequence,context.NativeRequestIsNew??true,context.AradOnlineSince),token);
            var outcome=effect.Outcome as LocalAradRuntimeOutcome??throw new ProtocolException("Missing Arad runtime result");
            ValueTask Send(byte kind,ushort op,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,
                kind,op,packet.Sequence,body),token);
            if(outcome.Error!=0)await Send(1,opcode,LocalAdventurePackets.Rejected(outcome.Error));
            else
            {
                bool opening=opcode==1800;
                if(opening||opcode==1794)
                {
                    var adventure=outcome.Account.Adventure;var state=adventure.Arad;
                    var regions=state.Regions;
                    var definitions=catalog.Regions.Values.OrderBy(row=>row.Id).ToArray();
                    int Highest(int difficulty)=>definitions.Where(row=>catalog.Unlocked(state,row,difficulty))
                        .Select(row=>row.Id).DefaultIfEmpty().Max();
                    int normal=Highest(0);
                    int hard=Highest(1);
                    int? king=context.Client110Bridge?Highest(3):null;
                    var rows=definitions.Select(row=>
                    {
                        var progress=regions.Progress.GetValueOrDefault(row.Id);
                        return new LocalAradRegionView(row.Id,progress?.Normal??0,progress?.Hard??0,regions.Attributes[row.Id].ToArray(),progress?.King??0);
                    }).ToArray();
                    await Send(0,1881,LocalAradRuntimePackets.Regions(regions.LimitedRegion,regions.LimitedClears,normal,hard,rows,king));
                    await SendRosterAsync(context,outcome.Roster!,opening?0u:1u,packet.Sequence,token);
                    var now=DateTimeOffset.UtcNow;
                    if(opening)
                    {
                        foreach(var frame in LocalAradConquestModule.Frames(state,conquest,now,context.Client110Bridge))await Send(0,frame.Opcode,frame.Body);
                        await Send(0,1879,LocalAradPresetPackets.Presets(state));
                    }
                    await Send(0,1878,LocalAradPresetPackets.Abilities(state,adventure.Level));
                    await Send(0,13,LocalFateModule.CollectionPacket(outcome.Assets!,state,context.Client110Bridge));
                    await Send(0,1883,LocalAradDailyModule.AccountBody(state,now));
                    await Send(0,LocalAdventurePackets.ProfileNotice,context.Client110Bridge
                        ?Client110AccountFlagModule.BuildProfile110(outcome.Account,false,flagCatalog,now,mode:1)
                        :LocalAdventureModule.Profile(outcome.Account,directory,false));
                }
                var end=outcome.End;
                byte[] ack=end==null?[1]:LocalAradRuntimePackets.End(end.NewRecord,end.Seconds,end.Battle.TourTokens,end.Balance,end.Battle.TourBonus);
                if(gabrielEnabled&&context.Client110Bridge)
                {
                    if(opening)await LocalAradGabrielModule.SyncAfterOpenAsync(context,packet.Sequence,token);
                    else if(outcome.SettledBattle&&end is {Reason:1})await LocalAradGabrielModule.TryTriggerAfterClearAsync(context,packet.Sequence,token);
                }
                await Send(1,opcode,ack);
                if(opening)LocalAradConquestModule.MarkInitialized(context);
            }
            return new("LocalAradRuntime"+outcome.Status,outcome.Error.ToString());
        }
    }
    public static async ValueTask SendRosterAsync(RouteContext context,LocalAradRoster roster,uint mode,ushort sequence,CancellationToken token)
    {
        static LocalAradUnitView View(LocalAradUnit unit)=>new(checked((byte)unit.Member.Server),unit.Member.Character,unit.Member.Mercenary,
            unit.Name,unit.Grade,unit.Job,unit.Grow,unit.Level,unit.Experience,unit.Power,unit.RewardLevel,unit.ReadyAt);
        foreach(var (op,rows) in new (ushort,ImmutableArray<LocalAradUnit>)[]{(1880,roster.Characters),(1882,roster.Mercenaries)})
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,op,sequence,
                LocalAradRuntimePackets.Units(rows.Select(View),mode,context.Client110Bridge)),token);
    }
}

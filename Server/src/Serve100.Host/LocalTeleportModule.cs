using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalTeleportModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes()
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalTeleportPackets.Opcode),new Handler());}
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var use=LocalTeleportPackets.Read(packet.Body);
            var effect=await context.Session.SubmitAsync(new LocalTeleportCommand(packet.Sequence,use.Slot,use.TemplateId,use.List,use.Town,use.Area,use.X,use.Y,use.NativeMode),token);
            var outcome=effect.Outcome as LocalTeleportOutcome??throw new ProtocolException("Teleport owner omitted its result");
            if(outcome.Result==LocalTeleportStatus.LeaseLost)throw new ProtocolException("Teleport account lease lost");
            bool success=outcome.Result is LocalTeleportStatus.Used or LocalTeleportStatus.Replay;
            var packets=new List<(byte Class,ushort Opcode,byte[] Body)>
                {(1,237,success?LocalTeleportPackets.Accepted():LocalTeleportPackets.Rejected())};
            if(success)
            {
                var actor=LocalEntryModule.View(outcome.Account.Selected!);
                packets.Add((0,23,LocalEntryPackets.Area(actor)));packets.Add((0,24,LocalEntryPackets.Town(actor)));
            }
            else packets.Add((0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(Failure(outcome.Result,outcome.Reason))));
            var frames=packets.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalTeleport"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {use.TemplateId,use.Slot,use.Town,use.Area,use.NativeMode,outcome.Reason,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalTeleport"+outcome.Result,outcome.Reason);
        }
    }

    internal static string Failure(LocalTeleportStatus status,string? reason)=>status==LocalTeleportStatus.PersistenceFailure
        ?"瞬间移动保存失败，请稍后再试。"
        :!string.IsNullOrWhiteSpace(reason)&&reason.StartsWith("当前服务器处于",StringComparison.Ordinal)?reason
        :reason switch
    {
        "Teleport potion is cooling down"=>"瞬间移动药剂仍在冷却中，请稍后再试。",
        "Aura teleport is cooling down"=>"光环瞬间移动仍在冷却中，请稍后再试。",
        "Teleport destination has no resource default arrival"=>"该目的地没有可用的默认落点。",
        "Teleport destination level or quest conditions are not met"
            =>"暂时无法前往该目的地，请检查地区等级和前置任务。",
        "Teleport requires a ready ordinary town"=>"当前状态无法瞬间移动，请返回城镇并等待加载完成。",
        "Aura teleport effect is not prepared"=>"当前光环没有可用的瞬间移动效果。",
        "Teleport item effect is not prepared"=>"该道具的瞬间移动效果暂不可用。",
        "Aura teleport requires its equipped unexpired source"
            =>"请穿戴具有对应瞬间移动能力且未过期的光环。",
        "Teleport source is missing, locked, expired or changed"=>"瞬间移动药剂来源无效，请检查背包、锁定和有效期。",
        _=>"当前无法瞬间移动。"
    };
}

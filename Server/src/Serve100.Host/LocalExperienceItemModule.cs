using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed class LocalExperienceItemModule(ILocalExperienceItemCatalog catalog,ILocalQuestCatalog quests)
{
    internal static string BookFailure(LocalExperienceItemStatus status,string? reason)=>status==LocalExperienceItemStatus.PersistenceFailure
        ?"经验书保存失败，请稍后重试。":reason switch
        {
            "Experience book source slot is empty" or "Experience item source slot is empty"=>"该栏位中没有经验书。",
            "Experience book requires a character below the level cap"=>"角色已满级，无法使用经验书。",
            "Skill point book requires a character meeting its minimum level"=>"角色等级不足，无法使用该技能书。",
            "Experience item cooldown has not elapsed"=>"经验书仍在冷却中，请稍后再使用。",
            "Experience item cannot be used in this scene"=>"当前场景无法使用该经验书。",
            "Experience item resource is unavailable or requires another action owner"=>"该经验书的效果暂不可用。",
            "Experience item source, resource identity, lifetime, lock or core is not qualified"=>"该栏位中的经验书当前无法使用，请检查道具状态。",
            "Experience item requires a living character in a ready town or loaded dungeon"=>"请在角色存活且场景加载完成后使用经验书。",
            "Experience item values exceed supported bounds"=>"技能点或经验值已达到上限，无法继续使用。",
            _=>"当前无法使用该经验书。"
        };

    public IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:44}
                ?new(route.Key,new Handler(catalog,quests,route.Value)):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,30),new Handler(catalog,quests,null,true));
    }
    private sealed class Handler(ILocalExperienceItemCatalog catalog,ILocalQuestCatalog quests,IFrameHandler? inner,bool book=false):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var use=book?null:LocalPotionPackets.Read(packet.Body);
            ushort slot=book?LocalExperienceBookPackets.Read(packet.Body):use!.Slot;
            if(!book&&catalog.GetExperienceItem(use!.TemplateId) is null)return await inner!.HandleAsync(packet,context,token);
            SessionCommand command=book?new LocalExperienceBookCommand(packet.Sequence,slot):new LocalExperienceItemCommand(packet.Sequence,use!.Slot,use.List,
                use.NativeReference,use.TemplateId,use.Reserved);
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalExperienceItemOutcome??throw new ProtocolException("Experience item owner omitted its result");
            if(outcome.Result==LocalExperienceItemStatus.LeaseLost)throw new ProtocolException("Experience item account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body,bool Compressed)>
                {(1,book?(ushort)30:(ushort)44,book
                    ?outcome.Result==LocalExperienceItemStatus.Used?LocalExperienceBookPackets.Accepted(slot,outcome.ExperienceAward):LocalExperienceBookPackets.Rejected()
                    :outcome.Result==LocalExperienceItemStatus.Used?LocalPotionPackets.Accepted(use!):LocalPotionPackets.Rejected(use!),false)};
            if(book&&outcome.Result is LocalExperienceItemStatus.Rejected or LocalExperienceItemStatus.PersistenceFailure)
                bodies.Add((0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(
                    BookFailure(outcome.Result,outcome.Reason)),false));
            if(outcome.Result is LocalExperienceItemStatus.Used or LocalExperienceItemStatus.Replay)
            {
                if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                    throw new ProtocolException("Experience item omitted its committed character or inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                if(outcome.InDungeon)
                {
                    bodies.Add((0,37,LocalEntryModule.CharacterState(character),false));
                    foreach(var combo in LocalSkillsModule.ComboProjection(character,context.SkillCatalog))
                        bodies.Add((0,combo.Opcode,combo.Body,false));
                }
                else
                {
                    var actor=LocalEntryModule.View(character);
                    // Let N37 see the previous level before Mode0 installs the new one.
                    if(outcome.Result==LocalExperienceItemStatus.Used&&LocalEntryModule.CrossedMasteryLevel(actor,outcome.ExperienceAward))
                        bodies.Add((0,37,LocalEntryModule.CharacterState(character),false));
                    bodies.Add((0,2,LocalActorProjection.Mode0(context,actor),false));
                    bodies.Add((0,2,LocalActorProjection.Mode1(context,actor,true,assets),false));
                    foreach(var row in LocalSpecialAssetsModule.RuneRefresh(character))bodies.Add((0,row.Opcode,row.Body,false));
                    bodies.Add((0,19,LocalSkillsModule.SkillsBody(character),false));
                    // NOTI19 rebuilds the skill objects the combination chains hang on.
                    foreach(var combo in LocalSkillsModule.ComboProjection(character,context.SkillCatalog))
                        bodies.Add((0,combo.Opcode,combo.Body,false));
                    foreach(var projection in LocalQuestsModule.ProjectionPackets(character,assets,quests).OrderBy(p=>p.Opcode==356?0:1))
                        bodies.Add((0,projection.Opcode,projection.Body,projection.Opcode==356));
                }
                bodies.Add((0,14,LocalAssetsModule.ConsumableSlotPacket(assets,slot),false));
            }
            // ACK44 consumes the old native source once; it does not grant EXP for kind0B.
            // Freeze committed views before writing. Replays release pending through failure, then resync.
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,
                packet.Sequence,p.Body,compressed:p.Compressed)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            await context.RecordResultAsync("LocalExperienceItem"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {TemplateId=use?.TemplateId,Slot=slot,NativeBook=book,outcome.ExperienceAward,outcome.InDungeon,outcome.Reason,
                    Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalExperienceItem"+outcome.Result,outcome.Reason);
        }
    }
}

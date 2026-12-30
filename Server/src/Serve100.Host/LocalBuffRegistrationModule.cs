using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalBuffRegistrationModule
{
    private sealed record Stamp(Guid Owner,long Epoch,ushort Character,long Revision);
    private sealed class Projection
    {
        public Stamp? Last {get;set;}
        public Guid? EntryRestoredRun {get;set;}
        public ImmutableArray<LocalBuffRegistrationSlot> LastSlots {get;set;}=[];
    }
    private static bool SameSlots(ImmutableArray<LocalBuffRegistrationSlot> a,ImmutableArray<LocalBuffRegistrationSlot> b)
    {
        if(a.IsDefault)a=[];
        if(b.IsDefault)b=[];
        if(a.Length!=b.Length)return false;
        for(int i=0;i<a.Length;i++)
            if(a[i]!=b[i])return false;
        return true;
    }
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        Func<DateTimeOffset>? clock=null,ILocalQuestCatalog? quests=null,bool unlockSpecialChannelQuests=false)
    {
        var sent=new ConditionalWeakTable<GameSession,Projection>();var time=clock??(()=>DateTimeOffset.UtcNow);
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1}
                ?new(route.Key,LocalItemActionModule.Wrap(route.Value,handler=>new ProjectionHandler(handler,sent,time))):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1421),new RegistrationHandler(sent,time,quests,unlockSpecialChannelQuests));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalBuffRegistrationPackets.OtherUserSwitchInvenListOpcode),
            new OtherUserSwitchInvenHandler(time));
    }
    private static byte NoList(bool client110)=>client110?LocalBuffRegistrationPackets.Client110NoList:LocalBuffRegistrationPackets.DefaultNoList;
    private static byte[] Equipment(ImmutableArray<LocalBuffRegistrationSlot> slots,bool client110)=>LocalBuffRegistrationPackets.Equipment(
        slots.Select(s=>new LocalBuffRegistrationWireSlot(s.Part,s.List,s.Slot)).ToArray(),NoList(client110));
    internal static byte[]? EntryEquipment(LocalAccountSnapshot account,GameSession session,LocalAssetsSnapshot? assets=null,bool client110=false)
    {
        if(account.Selected is not {Gameplay.BuffRegistration.Items.Count:>0} selected||!LocalEntryRules.Owns(account,session.Id))return null;
        assets??=session.Snapshot.Get<LocalAssetsSnapshot>();
        return assets?.BelongsTo(account)==true?Equipment(LocalBuffRegistrationRules.Slots(selected,assets,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),client110),client110):null;
    }
    // The party host queues each recipient's frames directly, outside ProjectionHandler.
    // Mode1 has rebuilt the actor and N14 has replaced the worn objects. Rebind the
    // saved skill to this recipient's current UIDs before the first room starts.
    internal static async ValueTask RestoreEntry110Async(RouteContext context,ushort sequence,
        LocalAccountSnapshot account,LocalAssetsSnapshot? assets,CancellationToken token)
    {
        if(!context.Client110Bridge||account.Selected is not {Gameplay.BuffRegistration.Items.Count:>0} selected
            ||!LocalEntryRules.Owns(account,context.Session.Id)||assets?.BelongsTo(account)!=true)return;
        var slots=LocalBuffRegistrationRules.Slots(selected,assets,DateTimeOffset.UtcNow.ToUnixTimeSeconds(),client110:true);
        if(selected.Gameplay.BuffRegistration.Skill!=0)
            await Restore(context,sequence,selected,slots,token);
        else
            await Send(context,1360,sequence,Equipment(slots,true),token);
    }

    private static async ValueTask Restore(RouteContext context,ushort sequence,LocalCharacter character,ImmutableArray<LocalBuffRegistrationSlot> slots,CancellationToken token)
    {
        // Reset only the selection first: N1361 is a toggle, not an absolute setter.
        var equipment=Equipment(slots,context.Client110Bridge);
        await Send(context,1361,sequence,LocalBuffRegistrationPackets.Selection(0,equipment),token);
        ushort skill=character.Gameplay.BuffRegistration?.Skill??0;
        if(skill!=0&&character.Gameplay.Skills.Any(s=>s.Id==skill&&s.Level>0))
            await Send(context,1361,sequence,LocalBuffRegistrationPackets.Selection(skill,equipment),token);
    }
    private static ValueTask Send(RouteContext context,ushort opcode,ushort sequence,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
    private sealed class RegistrationHandler(
        ConditionalWeakTable<GameSession,Projection> sent,
        Func<DateTimeOffset> clock,
        ILocalQuestCatalog? quests=null,
        bool unlockSpecialChannelQuests=false):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalBuffRegistrationPackets.Read(packet.Body);
            var command=new LocalBuffRegistrationCommand(dto.Skill,dto.Part,dto.List,dto.Slot){Client110=context.Client110Bridge};
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Buff registration omitted its owner outcome");
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Buff registration owner is retired");
            bool accepted=outcome.Result is LocalGameplayStatus.Accepted or LocalGameplayStatus.Unchanged;
            await context.RecordResultAsync("LocalBuffRegistration"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {dto.Skill,dto.Part,dto.List,dto.Slot,outcome.Reason,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1421,packet.Sequence,
                accepted?LocalBuffRegistrationPackets.Accepted():LocalBuffRegistrationPackets.Rejected()),token);
            if(outcome.Account.Selected is {} character&&outcome.Assets is {} assets&&assets.Current(outcome.Account))
            {
                var slots=LocalBuffRegistrationRules.Slots(character,assets,clock().ToUnixTimeSeconds(),context.Client110Bridge);
                await Restore(context,packet.Sequence,character,slots,token);
                var proj=sent.GetOrCreateValue(context.Session);
                proj.Last=new(outcome.Account.OwnerGuid,outcome.Account.Epoch,character.Id,assets.Revision);
                proj.LastSlots=slots;
                if(accepted&&character.Gameplay.BuffRegistration is {Items.Count:>0})
                    await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                        context,packet.Sequence,quests,LocalQuestsRules.IsClient110EquippedSwitchItemQuest,token,unlockSpecialChannelQuests);
            }
            if(!accepted)await Send(context,488,packet.Sequence,LocalServerNoticePackets.Announcement(Failure(outcome.Result,outcome.Reason)),token);
            return new("LocalBuffRegistration"+outcome.Result,outcome.Reason);
        }
    }
    internal static string Failure(LocalGameplayStatus status,string? reason)=>status==LocalGameplayStatus.PersistenceFailure
        ?"BUFF强化登记保存失败，请稍后再试。":reason switch
        {
            "Buff registration requires a ready town"=>"请在城镇加载完成后进行BUFF强化登记。",
            "Buff selection must reference a learned active skill"=>"请选择已经学习的主动技能。",
            "Unsupported buff registration part"=>"该部位无法进行BUFF强化登记。",
            "Buff selection changed; refresh the registered equipment"=>"已选技能发生变化，请刷新登记装备。",
            "Registered equipment source is unavailable or has another part"=>"请选择当前角色背包、个人金库或穿戴栏内与该部位匹配的装备。",
            _=>"当前无法完成BUFF强化登记。"
        };
    private sealed class ProjectionHandler(IFrameHandler inner,ConditionalWeakTable<GameSession,Projection> sent,Func<DateTimeOffset> clock):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool actorRebuilt=false,sourceRefreshed=false,entryRestored=false;
            var result=await inner.HandleAsync(packet,context with {SendAsync=ObserveProjection},token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            if(account?.Selected is not {} character||!LocalEntryRules.Owns(account,context.Session.Id))
            {sent.Remove(context.Session);return result;}
            var dungeon=context.Session.Snapshot.Get<LocalDungeonState>();
            bool inDungeon=dungeon is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready}&&dungeon.Current(account);
            bool inTown=(account.Phase==LocalEntryPhase.TownReady
                ||LocalSpecialChannelRules.CanProjectAssets(account,context.Session.Snapshot.Get<LocalChannelState>()))
                &&dungeon is null or {Phase:LocalDungeonPhase.Idle};
            if(!inDungeon&&!inTown)return result;
            var assets=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            // Progress-only saves can advance character revision while retaining the
            // same published inventory. Its owner/epoch/character must still match.
            if(assets?.BelongsTo(account)!=true||!character.Gameplay.Initialized)return result;
            var projection=sent.GetOrCreateValue(context.Session);var last=projection.Last;
            var stamp=new Stamp(account.OwnerGuid,account.Epoch,character.Id,assets.Revision);
            bool sameOwner=last is not null&&last.Owner==stamp.Owner&&last.Epoch==stamp.Epoch&&last.Character==stamp.Character;
            if(!sameOwner||!inDungeon)projection.EntryRestoredRun=null;
            if(entryRestored&&inDungeon)
            {
                // The entry sender already rebound this actor after all worn updates.
                // Do not toggle it again at handler exit or on each room's C37.
                projection.EntryRestoredRun=dungeon!.RunId;
                projection.LastSlots=LocalBuffRegistrationRules.Slots(character,assets,clock().ToUnixTimeSeconds(),context.Client110Bridge);
            }
            else if(!sameOwner)
            {
                var slots=LocalBuffRegistrationRules.Slots(character,assets,clock().ToUnixTimeSeconds(),context.Client110Bridge);
                await Restore(context,packet.Sequence,character,slots,token);
                projection.LastSlots=slots;
            }
            else if(character.Gameplay.BuffRegistration is {Items.Count:>0} registration
                &&(sourceRefreshed||actorRebuilt||last!.Revision!=stamp.Revision||packet.Opcode is 19 or 20 or 37))
            {
                long now=clock().ToUnixTimeSeconds();
                var currentSlots=LocalBuffRegistrationRules.Slots(character,assets,now,context.Client110Bridge);
                // N13 全量重建或 N14 原地更新后，即使位置相同也需要重新关联技能。
                // 等最后一帧物品发完再恢复一次，N1361 自带完整部位，无需再发 N1360。
                if(sourceRefreshed&&registration.Skill!=0)
                    await Restore(context,packet.Sequence,character,currentSlots,token);
                else if(!context.Client110Bridge||actorRebuilt||packet.Opcode==20
                    ||packet.Opcode==37&&(!inDungeon||projection.EntryRestoredRun!=dungeon!.RunId)
                    ||!SameSlots(projection.LastSlots,currentSlots))
                    await Send(context,1360,packet.Sequence,Equipment(currentSlots,context.Client110Bridge),token);
                projection.LastSlots=currentSlots;
            }
            projection.Last=stamp;
            return result;
            async ValueTask ObserveProjection(byte[] frame,CancellationToken cancellation)
            {
                await context.SendAsync(frame,cancellation);
                if(frame.Length<3||frame[0]!=0)return;
                if(context.Client110Bridge&&actorRebuilt&&BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)) is 1360 or 1361)
                {
                    entryRestored=true;
                    sourceRefreshed=false;
                    return;
                }
                if(frame[2]!=0)return;
                if(context.Client110Bridge&&frame[1] is 13 or 14)
                {
                    if(sourceRefreshed||!sent.TryGetValue(context.Session,out var prior)||prior.LastSlots.IsDefaultOrEmpty)return;
                    int header=WireRules.HeaderSize(TransportKind.Game,PacketDirection.ServerToClient);
                    if(frame.Length<=header||frame[header-1]==1)return;
                    foreach(var slot in prior.LastSlots)
                        if(Client110AssetsPackets.RefreshesSlot(frame[1],frame.AsSpan(header),slot.List,slot.Slot))
                        {
                            entryRestored=false;
                            sourceRefreshed=true;
                            break;
                        }
                    return;
                }
                if(frame[1]!=2)return;
                var wire=PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ServerToClient);
                int idOffset=context.Client110Bridge?5+Client110EntryPackets.Mode1HeaderBytes:21;
                if(!wire.Compressed&&wire.Body.Length>=idOffset+2&&wire.Body[0]==1
                    &&BinaryPrimitives.ReadUInt16LittleEndian(wire.Body.AsSpan(idOffset))==context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id)
                    // Native0374CEE0 clears the actor's registered equipment even
                    // when Mode1 retains its skill. Restore once after the final
                    // actor/inventory projection, in town and during dungeon entry.
                {
                    actorRebuilt=true;
                    entryRestored=false;
                }
            }
        }
    }

    private sealed class OtherUserSwitchInvenHandler(Func<DateTimeOffset> clock) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(!context.Client110Bridge)
                return new("OtherUserSwitchInvenUnsupported");
            ushort targetPeerId;
            try
            {
                targetPeerId=LocalBuffRegistrationPackets.ReadOtherUserSwitchInvenRequest(packet.Body);
            }
            catch(ProtocolException ex)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                    LocalBuffRegistrationPackets.OtherUserSwitchInvenListOpcode,packet.Sequence,
                    LocalBuffRegistrationPackets.OtherUserSwitchInvenRejected(3)),token);
                return new("Client110OtherSwitchInvenInvalid",ex.Message);
            }

            var targetPeer=(context.OnlinePeers?.Invoke()??[])
                .Append(context)
                .DistinctBy(p=>p.Session)
                .FirstOrDefault(p=>p.ChannelId==context.ChannelId
                    &&p.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id==targetPeerId);

            if(targetPeer is null
                ||targetPeer.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} targetChar} targetAccount
                ||targetPeer.Session.Snapshot.Get<LocalAssetsSnapshot>() is not {} targetAssets
                ||!targetAssets.BelongsTo(targetAccount))
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                    LocalBuffRegistrationPackets.OtherUserSwitchInvenListOpcode,packet.Sequence,
                    LocalBuffRegistrationPackets.OtherUserSwitchInvenRejected(0)),token);
                return new("Client110OtherSwitchInvenMissing",$"peer={targetPeerId}");
            }

            long now=clock().ToUnixTimeSeconds();
            ushort skillId=targetChar.Gameplay.BuffRegistration?.Skill??0;
            if(skillId!=0&&!targetChar.Gameplay.Skills.Any(s=>s.Id==skillId&&s.Level>0))
                skillId=0;
            var slots=LocalBuffRegistrationRules.Slots(targetChar,targetAssets,now,client110:true);
            var entries=new List<Client110OtherBuffSwapEntry>(slots.Length);
            var specialItems=targetChar.Gameplay.SpecialAssets.Items;
            var ordinaryItems=LocalItemRules.All(targetAssets);
            foreach(var s in slots)
            {
                if(s.List is 1 or 7)
                {
                    var special=specialItems.FirstOrDefault(r=>r.Location==s.List&&r.Slot==s.Slot);
                    if(special is null)continue;
                    var view=LocalSpecialAssetsModule.ItemView(special);
                    bool isAvatar=special.Template.Kind==LocalSpecialItemKind.Avatar;
                    entries.Add(new(s.Part,s.List,s.Slot,Client110MallGiftPackets.SpecialItemRow188(view),isAvatar,view.Avatar));
                }
                else
                {
                    var ordinary=ordinaryItems.FirstOrDefault(r=>r.Location==s.List&&r.Slot==s.Slot);
                    if(ordinary is not null)
                    {
                        var view=LocalAssetsModule.ItemView(ordinary);
                        entries.Add(new(s.Part,s.List,s.Slot,Client110AssetsPackets.ItemRow(view)));
                        continue;
                    }
                    if(s.List==3)
                    {
                        var wornSpecial=specialItems.FirstOrDefault(r=>r.Location==3&&r.Slot==s.Slot);
                        if(wornSpecial is not null)
                        {
                            var view=LocalSpecialAssetsModule.ItemView(wornSpecial);
                            bool isAvatar=wornSpecial.Template.Kind==LocalSpecialItemKind.Avatar;
                            entries.Add(new(s.Part,s.List,s.Slot,Client110MallGiftPackets.SpecialItemRow188(view),isAvatar,view.Avatar));
                        }
                    }
                }
            }

            byte[] ack=LocalBuffRegistrationPackets.OtherUserSwitchInvenAccepted(targetPeerId,skillId,entries);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                LocalBuffRegistrationPackets.OtherUserSwitchInvenListOpcode,packet.Sequence,ack),token);
            string detail=$"peer={targetPeerId}; skill={skillId}; count={entries.Count}";
            await context.RecordResultAsync("Client110OtherSwitchInvenProjected",detail);
            return new("Client110OtherSwitchInvenProjected",detail);
        }
    }
}

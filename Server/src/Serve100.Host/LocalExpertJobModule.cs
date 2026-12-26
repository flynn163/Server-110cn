using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalExpertJobModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        ILocalExpertJobCatalog catalog,Action<IEnumerable<uint>>? prepareEquipment=null,Action<IEnumerable<uint>>? prepareDisassembly=null,
        ILocalQuestCatalog? quests=null)
    {
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:44 or 120}
                ?new(route.Key,new Wrapper(route.Value,catalog)):route;
        foreach(var route in CommandRoutes(catalog,prepareEquipment,prepareDisassembly,quests))
            yield return route;
    }
    internal static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> CommandRoutes(
        ILocalExpertJobCatalog catalog,Action<IEnumerable<uint>>? prepareEquipment=null,Action<IEnumerable<uint>>? prepareDisassembly=null,
        ILocalQuestCatalog? quests=null,bool unlockSpecialChannelQuests=false)
    {
        foreach(ushort opcode in new ushort[]{235,238,236,239,240,603,593,408})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),
                new Handler(opcode,catalog,prepareEquipment,prepareDisassembly,quests,unlockSpecialChannelQuests));
    }
    public static async ValueTask ProjectAsync(RouteContext context,ushort sequence,LocalCharacter character,CancellationToken token,ILocalExpertJobCatalog? catalog=null)
    {
        var profile=character.Gameplay;byte count=GiveUpCount(profile);
        var state=profile.ExpertJob;
        if(state is null&&count==0)return;
        byte[] body=state is null?LocalExpertJobPackets.Info(count,0,[],0,0)
            :LocalExpertJobPackets.Info(count,state.Job,state.Recipes.Order().ToArray(),ServiceLevel(state),state.Durability,
                catalog?.FindJob(state.Job)?.RarityRecipes.Where(row=>state.Recipes.Contains(row.RecipeId)).Select(row=>row.Rarity).Distinct().Order().ToArray());
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalExpertJobPackets.InfoOpcode,sequence,body),token);
    }
    private static byte GiveUpCount(LocalGameplayProfile profile)=>(byte)Math.Min(profile.ExpertJobGiveUpCount,byte.MaxValue);
    // N205 and stall levels share the native slot; only disassemblers have a separately upgraded machine.
    internal static byte ServiceLevel(LocalExpertJobState state)=>state.Job==1?state.Level:state.MachineLevel;

    private sealed class Wrapper(IFrameHandler inner,ILocalExpertJobCatalog catalog):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(packet.Opcode==44)
            {
                var use=LocalPotionPackets.Read(packet.Body);
                var source=context.Session.Snapshot.Get<LocalAssetsSnapshot>()?.Items.FirstOrDefault(item=>item.Location==use.List&&item.Slot==use.Slot);
                if(use.List==0&&source is not null&&catalog.FindRecipe(source.Template.TemplateId) is not null)
                {
                    if(context.NativeRequestIsNew==false||use.TemplateId!=source.Template.TemplateId)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,44,packet.Sequence,LocalPotionPackets.Rejected(use)),token);
                        return new("LocalExpertJobRejected",context.NativeRequestIsNew==false?"Old native recipe request":"Recipe source identity changed");
                    }
                    var effect=await context.Session.SubmitAsync(new LocalExpertJobCommand(packet.Sequence,LocalExpertJobOperation.Learn,
                        use.TemplateId,SourceSlot:checked((short)use.Slot)),token);
                    var result=effect.Outcome as LocalExpertJobOutcome??throw new ProtocolException("Recipe owner omitted its result");
                    if(result.LeaseLost)throw new ProtocolException("Recipe owner is retired");
                    // The native item callback needs its old source slot before the inventory delta.
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,44,packet.Sequence,
                        result.Result is null||result.Replayed?LocalPotionPackets.Rejected(use):LocalPotionPackets.Accepted(use)),token);
                    if(result.Result is not null)await Publish(context,packet.Sequence,result,token,catalog);
                    await context.RecordResultAsync("LocalExpertJob"+result.Status,result.Reason);
                    return new("LocalExpertJob"+result.Status,result.Reason);
                }
            }
            var outcome=await inner.HandleAsync(packet,context,token);
            if(packet.Opcode==120&&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownReady,Selected:{} character})
                await ProjectAsync(context,packet.Sequence,character,token,catalog);
            return outcome;
        }
    }
    private sealed class Handler(ushort opcode,ILocalExpertJobCatalog catalog,Action<IEnumerable<uint>>? prepare,
        Action<IEnumerable<uint>>? prepareDisassembly,ILocalQuestCatalog? quests,bool unlockSpecialChannelQuests=false):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            if(context.NativeRequestIsNew==false)
            {
                await Send(LocalExpertJobPackets.Rejected());
                return new("LocalExpertJobRejected","Old native profession request");
            }
            LocalExpertJobCommand request;
            try
            {
                if(opcode==408)
                {
                    var dto=LocalExpertJobPackets.ReadExtraction(packet.Body);
                    if(dto.SourceList!=0)throw new ProtocolException("Extraction requires ordinary inventory equipment");
                    request=new(packet.Sequence,LocalExpertJobOperation.Extract,SourceSlot:checked((short)dto.SourceSlot))
                        {RequestJob=dto.Job,ToolSlot=dto.ToolSlot};
                    if(context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
                        prepareDisassembly?.Invoke(LocalItemRules.All(assets).Where(row=>row.Location==0&&row.Slot==dto.SourceSlot).Select(row=>row.Template.TemplateId));
                }
                else if(opcode==235)
                {
                    var dto=LocalExpertJobPackets.ReadDisassembly(packet.Body);
                    if(dto.List!=0||dto.Owner!=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id)throw new ProtocolException("Personal disassembly requires this character and inventory");
                    request=new(packet.Sequence,LocalExpertJobOperation.Disassemble,Owner:dto.Owner){SourceSlots=dto.Slots.ToImmutableArray()};
                    if(context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)prepareDisassembly?.Invoke(LocalItemRules.All(assets).Where(row=>row.Location==0&&dto.Slots.Contains(row.Slot)).Select(row=>row.Template.TemplateId));
                }
                else if(opcode==238)
                {
                    var dto=LocalExpertJobPackets.ReadCraft(packet.Body);
                    request=new(packet.Sequence,LocalExpertJobOperation.Craft,dto.RecipeItemId,dto.Count,dto.TargetSlot);
                }
                else if(opcode==593)
                {
                    var dto=LocalEquipmentCraftPackets.ReadExpertEnchant(packet.Body);
                    request=new(packet.Sequence,LocalExpertJobOperation.Enchant,dto.RecipeItemId,1,checked((short)dto.CardSlot),dto.EquipmentList,dto.EquipmentSlot,dto.OwnerUserId);
                    if(dto.OwnerUserId!=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id)throw new ProtocolException("Expert enchant owner is not the current character");
                    if(dto.Count!=2)throw new ProtocolException("Expert enchant requires two input items");
                    if(dto.CardList!=0)throw new ProtocolException("Expert card must be in ordinary inventory");
                    if(prepare is not null&&context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} assets)
                    {
                        var ids=LocalItemRules.All(assets).Where(item=>item.Location==dto.EquipmentList&&item.Slot==dto.EquipmentSlot
                            ||item.Location==dto.CardList&&item.Slot==dto.CardSlot).Select(item=>item.Template.TemplateId).ToArray();
                        prepare(ids.Concat(ids.Select(id=>catalog.FindCard(id)?.BeadId??0).Where(id=>id!=0)));
                    }
                }
                else
                {
                    LocalExpertJobPackets.ReadEmpty(packet.Body);
                    request=new(packet.Sequence,opcode switch
                    {
                        239=>LocalExpertJobOperation.GiveUp,
                        240=>LocalExpertJobOperation.Upgrade,
                        _=>LocalExpertJobOperation.Repair
                    });
                }
            }
            catch(Exception ex) when(ex is ProtocolException or InvalidDataException or OverflowException)
            {await Send(LocalExpertJobPackets.Rejected());return new("LocalExpertJobRejected",ex.Message);}
            var original=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var originalGameplay=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Gameplay;
            var originalExpert=originalGameplay?.ExpertJob;
            var recipe=catalog.FindRecipe(request.Recipe);
            var card=original is null?null:catalog.FindCard(LocalItemRules.All(original).FirstOrDefault(row=>row.Location==0&&row.Slot==request.SourceSlot)?.Template.TemplateId??0);
            var craftOutputs=recipe is null?Array.Empty<LocalExpertCraftOutput>():new[]{new LocalExpertCraftOutput(recipe.IsEnchant?card?.BeadId??0:recipe.OutputItemId,recipe.IsEnchant?1:recipe.OutputCount)};
            var effect=await context.Session.SubmitAsync(request,token);
            var outcome=effect.Outcome as LocalExpertJobOutcome??throw new ProtocolException("Expert owner omitted its result");
            if(outcome.LeaseLost)throw new ProtocolException("Expert owner is retired");
            await context.RecordResultAsync("LocalExpertJob"+outcome.Status,System.Text.Json.JsonSerializer.Serialize(new
                {opcode,request.Operation,request.Recipe,request.Count,outcome.Reason,Character=outcome.Account.Selected?.Id,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result is not {} result||outcome.Assets is not {} next)
            {await Send(LocalExpertJobPackets.Rejected());return new("LocalExpertJobRejected",outcome.Reason);}
            if(opcode==239)
            {
                var character=outcome.Account.Selected!;
                await Send(outcome.Replayed?LocalExpertJobPackets.Rejected():LocalExpertJobPackets.GivenUp(checked((uint)next.Gold),
                    GiveUpCount(character.Gameplay)));
                await Publish(context,packet.Sequence,outcome,token,catalog,original);
                if(context.Client110Bridge)
                {
                    await Client110AssetsSkillsModule.ProjectSkillsAsync(context,packet.Sequence,character,token);
                    if(quests is not null)
                        await Client110QuestsCommerceModule.ProjectQuestsInternalAsync(context,packet.Sequence,character,quests,next,token,unlockSpecialChannelQuests);
                }
                else
                {
                    await LocalSkillsModule.ProjectAsync(context,packet.Sequence,character,token);
                    if(quests is not null)
                        foreach(var projection in LocalQuestsModule.ProjectionPackets(character,next,quests).OrderBy(row=>row.Opcode==356?0:1))
                            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,packet.Sequence,
                                projection.Body,compressed:projection.Opcode==356),token);
                }
                return new("LocalExpertJobCompleted");
            }
            if(opcode==408)
            {
                await Send(outcome.Replayed?LocalExpertJobPackets.Rejected():LocalExpertJobPackets.Extracted(0,checked((ushort)request.SourceSlot),
                    outcome.Grants.Select(row=>(row.Slot,row.TemplateId,row.Granted)).ToArray()));
                await Publish(context,packet.Sequence,outcome,token,catalog,original);return new("LocalExpertJobCompleted");
            }
            if(opcode==593)
            {
                var expert=outcome.Account.Selected!.Gameplay.ExpertJob!;
                await Send(outcome.Replayed?LocalExpertJobPackets.Rejected():LocalEquipmentCraftPackets.ExpertEnchanted(result.Successes!=0,
                    expert.Experience,0,expert.Durability,expert.Level,
                    expert.Level==originalExpert?.Level?-1:catalog.FindJob(expert.Job)!.RarityRecipes.Where(row=>expert.Recipes.Contains(row.RecipeId)
                        &&originalExpert?.Recipes.Contains(row.RecipeId)!=true).Select(row=>(int)row.Rarity)
                        .DefaultIfEmpty(catalog.FindJob(expert.Job)!.RarityRecipes.Where(row=>expert.Recipes.Contains(row.RecipeId)).Select(row=>(int)row.Rarity).DefaultIfEmpty(0).First()).First()));
                if(!outcome.Replayed)
                {
                    if(original is not null)
                    {
                        var character=outcome.Account.Selected!;
                        foreach(var projection in EnchantAssetPackets(context,original,next,outcome.Account,request.TargetList,request.TargetSlot))
                            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,packet.Sequence,projection.Body),token);
                        await ProjectAsync(context,packet.Sequence,character,token,catalog);
                    }
                    else await Publish(context,packet.Sequence,outcome,token,catalog,original);
                    await Tutorial();
                    if(context.Client110Bridge&&result.Successes!=0)
                        await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                            context,packet.Sequence,quests,LocalQuestsRules.IsClient110EnchantQuest,token,unlockSpecialChannelQuests);
                }
                return new("LocalExpertJobCompleted");
            }
            if(opcode==235)
            {
                await Send(outcome.Replayed?LocalExpertJobPackets.Rejected():LocalExpertJobPackets.Disassembled(0,request.Owner,request.SourceSlots,
                    outcome.Grants.Select(row=>(row.Slot,row.TemplateId,row.Granted)).ToArray(),checked((uint)next.Gold),outcome.Account.Selected!.Gameplay.ExpertJob!.Durability));
                await Publish(context,packet.Sequence,outcome,token,catalog,original);
                if(context.Client110Bridge&&!outcome.Replayed
                    &&LocalCustomOptionCollectionRules.HasChanged(originalGameplay,outcome.Account.Selected?.Gameplay))
                {
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                        Client110GrowthPackets.CustomOptionCollectionNoticeOpcode,packet.Sequence,
                        Client110GrowthPackets.CustomOptionCollectionNotice(
                            LocalCustomOptionCollectionRules.ToNoticeGroups(outcome.Account.Selected?.Gameplay))),token);
                }
                await Tutorial();return new("LocalExpertJobCompleted");
            }
            await Publish(context,packet.Sequence,outcome,token,catalog,original);
            var state=outcome.Account.Selected!.Gameplay.ExpertJob!;
            byte[] body=opcode switch
            {
                238=>LocalExpertJobPackets.Crafted(result.Successes==0?craftOutputs:result.Products.Select(row=>new LocalExpertCraftOutput(row.ItemId,row.Count/result.Successes)).ToArray(),result.Successes,result.Failures,0),
                236=>LocalExpertJobPackets.MachineRepaired(checked((uint)next.Gold),state.Durability),
                240=>LocalExpertJobPackets.MachineUpgraded(checked((uint)next.Gold),state.MachineLevel,state.Durability),
                603=>LocalExpertJobPackets.StoreRepaired(),
                _=>throw new ProtocolException("Unknown expert operation route")
            };
            await Send(body);await Tutorial();return new("LocalExpertJobCompleted");
            ValueTask Send(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,packet.Sequence,body),token);
            async ValueTask Tutorial()
            {
                if(result.Tutorial is null||outcome.Replayed||quests is null)return;
                if(context.Client110Bridge)
                {
                    await Client110QuestsCommerceModule.ProjectQuestsInternalAsync(context,packet.Sequence,outcome.Account.Selected!,quests,next,token,unlockSpecialChannelQuests);
                    return;
                }
                bool inDungeon=context.Session.Snapshot.Get<LocalDungeonState>() is {Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready};
                foreach(var projection in LocalQuestsModule.ProjectionPackets(outcome.Account.Selected!,next,quests,inDungeon))
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,packet.Sequence,
                        projection.Body,compressed:projection.Opcode==356),token);
            }
        }
    }
    internal static IEnumerable<(ushort Opcode,byte[] Body)> EnchantAssetPackets(RouteContext context,
        LocalAssetsSnapshot before,LocalAssetsSnapshot after,LocalAccountSnapshot account,byte targetList,ushort targetSlot)
    {
        // ACK593 looks up the old inputs. Apply only committed slot changes
        // after the callback, keeping the active inventory and shop windows intact.
        if(context.Client110Bridge)
        {
            foreach(var packet in Client110AssetsSkillsModule.BuildOrdinaryBagChangePackets110(before,after))
                yield return packet;
            foreach(var packet in CargoChanges110(before,after))
                yield return packet;
            if(targetList!=3)yield break;
            var old110=before.Worn.Single(row=>row.Slot==targetSlot);
            var current110=after.Worn.Single(row=>row.Slot==targetSlot);
            if(LocalItemRules.Same(old110,current110))yield break;
            yield return (14,Client110AssetsPackets.OrdinaryWornDelta([LocalAssetsModule.ItemView(current110)]));
            if(context.Session.Snapshot.Get<LocalDungeonState>()?.Current(account)!=true&&account.Selected is {} selected)
            {
                yield return (2,LocalActorProjection.Mode1(context,LocalEntryModule.View(selected),full:true,after));
                uint fame=LocalActorProjection.ResolveClient110Fame(account,selected,after);
                yield return (Client110EntryPackets.FameUpdateNoticeOpcode,Client110EntryPackets.FameUpdate(selected.Id,fame));
            }
            yield break;
        }
        foreach(var delta in LocalInventoryAcquisitionModule.Delta(before,after,refreshWallets:false))
            yield return (14,delta);
        if(targetList!=3)yield break;
        var old=before.Worn.Single(row=>row.Slot==targetSlot);
        var current=after.Worn.Single(row=>row.Slot==targetSlot);
        if(LocalItemRules.Same(old,current))yield break;
        yield return (14,LocalAssetsPackets.OrdinaryWornUpdate(targetSlot,LocalAssetsModule.ItemView(current)));
        if(context.Session.Snapshot.Get<LocalDungeonState>()?.Current(account)!=true)
            yield return (2,LocalActorProjection.Mode1(context,LocalEntryModule.View(account.Selected!),true));
    }

    private static IEnumerable<(ushort Opcode,byte[] Body)> CargoChanges110(LocalAssetsSnapshot? before,LocalAssetsSnapshot after)
    {
        foreach(byte list in new byte[]{2,LocalItemRules.ExtendedPersonalCargoLocation,12})
            if(Client110AssetsSkillsModule.BuildCargoChangePacket110(before,after,list) is {} body)
                yield return (Client110EntryPackets.CargoNoticeOpcode,body);
    }

    internal static async ValueTask Publish(RouteContext context,ushort sequence,LocalExpertJobOutcome outcome,CancellationToken token,ILocalExpertJobCatalog catalog,LocalAssetsSnapshot? before=null)
    {
        var character=outcome.Account.Selected!;var assets=outcome.Assets!;
        if(context.Client110Bridge)
        {
            await Client110AssetsSkillsModule.ProjectOrdinaryBagChange110Async(context,sequence,before,assets,token);
            foreach(var packet in CargoChanges110(before,assets))
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,packet.Opcode,sequence,packet.Body),token);
        }
        else
            await LocalAssetsModule.ProjectGameplayAsync(context,sequence,outcome.Account,assets,token);
        if(context.Session.Snapshot.Get<LocalDungeonState>()?.Current(outcome.Account)!=true)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,sequence,LocalActorProjection.Mode0(context,LocalEntryModule.View(character))),token);
        await ProjectAsync(context,sequence,character,token,catalog);
    }
}

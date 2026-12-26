using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalExpertJobShopModule
{
    private async ValueTask<RouteResult> ServiceAsync(WirePacket packet,RouteContext context,ushort owner,CancellationToken token)
    {
        Require(context.NativeRequestIsNew!=false,"Profession service request has already been received");
        var peer=Peer(context,owner);LocalExpertJobCommand request;
        if(packet.Opcode==235)
        {
            var dto=LocalExpertJobPackets.ReadDisassembly(packet.Body);
            Require(dto.List==0,"Profession disassembly requires ordinary inventory");
            request=new(packet.Sequence,LocalExpertJobOperation.Disassemble,Owner:owner){SourceSlots=dto.Slots.ToImmutableArray()};
            if(context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} sources)
                PrepareDisassembly?.Invoke(LocalItemRules.All(sources).Where(row=>row.Location==0&&dto.Slots.Contains(row.Slot)).Select(row=>row.Template.TemplateId));
        }
        else
        {
            var dto=LocalEquipmentCraftPackets.ReadExpertEnchant(packet.Body);
            Require(dto.Count==2&&dto.CardList==0,"Profession enchant requires two input positions and an inventory card");
            request=new(packet.Sequence,LocalExpertJobOperation.Enchant,dto.RecipeItemId,1,checked((short)dto.CardSlot),dto.EquipmentList,dto.EquipmentSlot,owner);
            if(context.Session.Snapshot.Get<LocalAssetsSnapshot>() is {} sources)
            {
                var ids=LocalItemRules.All(sources).Where(row=>row.Location==dto.EquipmentList&&row.Slot==dto.EquipmentSlot
                    ||row.Location==0&&row.Slot==dto.CardSlot).Select(row=>row.Template.TemplateId).ToArray();
                PrepareEquipment?.Invoke(ids.Concat(ids.Select(id=>catalog.FindCard(id)?.BeadId??0).Where(id=>id!=0)));
            }
        }
        await using var owners=await LocalSocialOwners.AcquireAsync([context,peer],token);
        var customer=await ReadAsync(context,owners,token);var keeper=await ReadAsync(peer,owners,token);
        var shop=owners.Snapshot(peer).Get<LocalExpertJobShopState>();
        var visit=owners.Snapshot(context).Get<LocalExpertJobShopVisit>();
        Require(shop is not null&&Live(peer,shop)&&SamePlace(context,peer),"Profession service stall is unavailable");
        Require(visit is not null&&visit.Owner==context.Session.Id&&visit.Epoch==customer.Account.Epoch
            &&visit.Character==customer.Account.Selected!.Id&&visit.Keeper==peer.Session.Id&&visit.ShopId==shop!.ShopId&&visit.Fee==shop.Fee,
            "Profession service requires the current quoted stall");
        Require(!LocalExpertJobShopRules.IsReplay(customer,request,context.NativeRequestPosition),"Profession service has already committed");
        var planned=LocalExpertJobShopRules.Plan(customer,keeper,request,shop!,catalog,templates,equipment,commerce,
            Random.Shared.Next(),Now,context.NativeRequestPosition,Growth110);
        LocalSocialParticipant buyer,seller;byte[][] buyerFrames,sellerFrames;
        using(var prepared=await store.PrepareSocialTransferAsync(planned.Transfer,token))
        {
            planned.Transfer.Proof.ValidateMaterialized(planned.Transfer,prepared);
            buyer=prepared.ProposedSender;seller=prepared.ProposedRecipient;
            var expert=seller.Account.Selected!.Gameplay.ExpertJob!;
            var grants=LocalAssetMutations.Granted(customer.Assets!,buyer.Assets!);
            var oldExpert=keeper.Account.Selected!.Gameplay.ExpertJob!;
            int rarity=expert.Level==oldExpert.Level?-1:Rarities(expert).Except(Rarities(oldExpert)).Select(n=>(int)n)
                .DefaultIfEmpty(Rarities(expert).Select(n=>(int)n).DefaultIfEmpty(0).First()).First();
            byte[] ack=packet.Opcode==235?LocalExpertJobPackets.Disassembled(0,owner,request.SourceSlots,
                grants.Select(row=>(row.Slot,row.TemplateId,row.Granted)).ToArray(),checked((uint)buyer.Assets!.Gold),expert.Durability)
                :LocalEquipmentCraftPackets.ExpertEnchanted(planned.Result.Successes!=0,expert.Experience,0,expert.Durability,expert.Level,rarity);
            // Native callbacks retain old source-slot objects. Success must precede authoritative replacement.
            var buyerProjection=packet.Opcode==235?Projection(context,buyer,customer.Assets,packet.Sequence)
                :LocalExpertJobModule.EnchantAssetPackets(context,customer.Assets!,buyer.Assets!,buyer.Account,request.TargetList,request.TargetSlot)
                    .Select(row=>Frame(row.Opcode,row.Body,packet.Sequence));
            buyerFrames=[Frame(packet.Opcode,ack,packet.Sequence,1),..buyerProjection];
            if(packet.Opcode==235&&context.Client110Bridge
                &&LocalCustomOptionCollectionRules.HasChanged(customer.Account.Selected?.Gameplay,buyer.Account.Selected?.Gameplay))
            {
                buyerFrames=[..buyerFrames,Frame(Client110GrowthPackets.CustomOptionCollectionNoticeOpcode,
                    Client110GrowthPackets.CustomOptionCollectionNotice(
                        LocalCustomOptionCollectionRules.ToNoticeGroups(buyer.Account.Selected?.Gameplay)),packet.Sequence)];
            }
            byte[] sellerNotice=packet.Opcode==235?Frame(203,LocalExpertJobShopPackets.DisassemblyServed(checked((uint)seller.Assets!.Gold),expert.Durability,checked((int)planned.Fee)),0)
                :Frame(519,LocalExpertJobShopPackets.EnchantServed(checked((uint)seller.Assets!.Gold),0),0);
            var nextShop=shop! with {Active=expert.Durability!=0};
            var sellerProjection=packet.Opcode==235?Projection(peer,seller,keeper.Assets,0):[ProfessionInfo(seller.Account.Selected!,expert,0)];
            sellerFrames=[sellerNotice,..sellerProjection,
                expert.Durability==0?Frame(526,LocalExpertJobShopPackets.Closed(owner),0)
                    :Frame(531,LocalExpertJobShopPackets.Updated(shop!.Job==3?(byte)0:(byte)3,owner,LocalExpertJobModule.ServiceLevel(expert),Rarities(expert)),0)];
            if(planned.Result.Tutorial is not null&&Quests is not null&&!peer.Client110Bridge)
                sellerFrames=[..sellerFrames,..LocalQuestsModule.ProjectionPackets(seller.Account.Selected!,seller.Assets!,Quests)
                    .Select(row=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,row.Opcode,0,row.Body,compressed:row.Opcode==356))];
            var effects=new Dictionary<GameSession,CommandEffect>
            {
                [context.Session]=Effect("Served",buyer.Account,buyer.Assets!),
                [peer.Session]=Effect("Income",seller.Account,seller.Assets!,nextShop)
            };
            Require(Live(peer,shop!)&&SamePlace(context,peer),"Profession service location changed before commit");
            var committed=owners.TryCommit(effects,()=>
            {
                try {prepared.Commit();return true;}
                catch(LocalEntryPersistenceException){return false;}
            },token);
            Require(committed is not null,"Profession service transaction rolled back");
        }
        await owners.ReleaseReservationsAsync();
        await Task.WhenAll(LocalSocialDelivery.SendFramesAsync(context,buyerFrames,CancellationToken.None).AsTask(),
            LocalSocialDelivery.SendFramesAsync(peer,sellerFrames,CancellationToken.None).AsTask());
        if(planned.Result.Tutorial is not null&&Quests is not null&&peer.Client110Bridge)
            await Client110QuestsCommerceModule.ProjectQuestsInternalAsync(peer,0,seller.Account.Selected!,Quests,seller.Assets!,CancellationToken.None);
        if(packet.Opcode==519&&planned.Result.Successes!=0&&Quests is not null&&context.Client110Bridge)
            await Client110QuestsCommerceModule.AdvanceClientActionQuestsAsync(
                context,packet.Sequence,Quests,LocalQuestsRules.IsClient110EnchantQuest,CancellationToken.None);
        await context.RecordResultAsync("LocalExpertJobShopServed",$"opcode={packet.Opcode}; owner={owner}; fee={planned.Fee}; UI=NOT_OBSERVED");
        return new("LocalExpertJobShopServed");
    }
    private IEnumerable<byte[]> Projection(RouteContext context,LocalSocialParticipant participant,LocalAssetsSnapshot? before,ushort sequence)
    {
        var character=participant.Account.Selected!;
        if(context.Client110Bridge)
        {
            foreach(var packet in Client110AssetsSkillsModule.BuildOrdinaryBagChangePackets110(before,participant.Assets!))
                yield return Frame(packet.Opcode,packet.Body,sequence);
        }
        else
        {
            foreach(var packet in LocalAssetsModule.GameplayPackets(participant.Assets!,context.CashPurchaseLimits,character,
                context.CharacterCashPurchaseLimits,context.CashPurchasePolicies,context.CharacterCashPurchasePolicies,context))
                yield return Frame(packet.Opcode,packet.Body,sequence);
        }
        yield return Frame(2,LocalActorProjection.Mode0(context,LocalEntryModule.View(character)),sequence);
        if(character.Gameplay.ExpertJob is {} expert)
            yield return ProfessionInfo(character,expert,sequence);
    }

    private byte[] ProfessionInfo(LocalCharacter character,LocalExpertJobState expert,ushort sequence)
        =>Frame(205,LocalExpertJobPackets.Info((byte)Math.Min(character.Gameplay.ExpertJobGiveUpCount,byte.MaxValue),expert.Job,
            expert.Recipes.Order().ToArray(),LocalExpertJobModule.ServiceLevel(expert),expert.Durability,Rarities(expert)),sequence);
}

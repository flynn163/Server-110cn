using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalPlayerTradeOffer(ushort TradeSlot,LocalItemAsset Source,uint Count);
public sealed class LocalPlayerTradeItemExpiredException() : Exception("交易中的道具已到期，本次交易已取消。");
public sealed record LocalPlayerTradeDestination(ushort TradeSlot,ushort Slot,Guid InstanceId,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] byte Location=0);
public sealed record LocalPlayerTradeReceipt(Guid TradeId,ushort Peer,long GivenGold,long ReceivedGold,long Fee,
    ImmutableArray<LocalPlayerTradeOffer> Given,ImmutableArray<LocalPlayerTradeOffer> Received,long Created)
{
    public ImmutableArray<LocalPlayerTradeDestination> Destinations {get;init;}=[];
}
public sealed partial record LocalGameplayProfile
{
    public ImmutableDictionary<Guid,LocalPlayerTradeReceipt> PlayerTradeReceipts {get;init;}=ImmutableDictionary<Guid,LocalPlayerTradeReceipt>.Empty;
}
public sealed record LocalPlayerTradeState(Guid TradeId,Guid Owner,long Epoch,ushort Character,Guid PeerSession,ushort PeerCharacter,
    long ExpiresAt,bool Initiator,bool Accepted,ImmutableArray<LocalPlayerTradeOffer> Offers,long Gold=0,byte Stage=0,bool Active=true) : IModuleState
{
    public bool Current(LocalAccountSnapshot account)=>Active&&Owner==account.OwnerGuid&&Epoch==account.Epoch&&Character==account.Selected?.Id;
}
public sealed record LocalSocialOutcome(string Status,ImmutableArray<IModuleState> StateChanges) : IModuleOutcome;
public sealed record LocalPlayerTradeProof(Guid TradeId,ImmutableArray<LocalPlayerTradeOffer> SenderOffers,
    ImmutableArray<LocalPlayerTradeOffer> RecipientOffers,long SenderGold,long RecipientGold,long PlannedAt,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool AllowSpecialLobby=false) : LocalSocialTransferProof
{
    public static void RequireUnexpired(ImmutableArray<LocalPlayerTradeOffer> first,ImmutableArray<LocalPlayerTradeOffer> second,long now)
    {
        if(first.Any(o=>LocalFixedExpirationPolicy.IsExpired(o.Source,now))
            ||second.Any(o=>LocalFixedExpirationPolicy.IsExpired(o.Source,now)))
            throw new LocalPlayerTradeItemExpiredException();
    }
    public override void Validate(LocalSocialTransferPlan plan,ILocalPlayerMailPolicy policy)
    {
        var verified=LocalPlayerTradeRules.Plan(plan.Sender,plan.Recipient,this,policy);
        if(!LocalPlayerTradeRules.SameChange(verified.SenderNext,plan.SenderNext)
            ||!LocalPlayerTradeRules.SameChange(verified.RecipientNext,plan.RecipientNext))
            throw new InvalidDataException("Player trade differs from the exact bilateral offer, debit and receipt");
    }
    public override void ValidateMaterialized(LocalSocialTransferPlan plan,IPreparedLocalSocialTransferWrite prepared)
    {
        Check(plan.Sender,plan.SenderNext,prepared.ProposedSender,prepared.ProposedSenderCharacter);
        Check(plan.Recipient,plan.RecipientNext,prepared.ProposedRecipient,prepared.ProposedRecipientCharacter);
        var ids=LocalItemRules.All(prepared.ProposedSender.Assets!).Concat(LocalItemRules.All(prepared.ProposedRecipient.Assets!)).Select(r=>r.InstanceId).ToArray();
        if(ids.Any(id=>id==Guid.Empty)||ids.Distinct().Count()!=ids.Length)throw new InvalidDataException("Player trade materialization duplicates an asset identity");
        void Check(LocalSocialParticipant before,LocalSocialCharacterChange planned,LocalSocialParticipant actual,LocalCharacter character)
        {
            var old=before.Assets!;var proposed=planned.Assets!;var assets=actual.Assets??throw new InvalidDataException("Player trade omitted committed inventory");
            if(character.Revision!=checked(planned.Character.Revision+1)||assets.Revision!=character.Revision
                ||assets.Owner!=old.Owner||assets.Epoch!=old.Epoch||assets.CharacterId!=old.CharacterId)
                throw new InvalidDataException("Player trade materialization changed its owner or revision");
            var rows=LocalItemRules.All(assets);
            long accountRevision=checked(before.Account.AssetRevision+(LocalPlayerTradeRules.SharedInventoryChanged(old,proposed)?1:0));
            var normalized=LocalItemRules.WithItems(proposed,LocalItemRules.All(proposed).Select(row=>row.InstanceId!=Guid.Empty?row:
                row with {InstanceId=rows.Single(r=>r.Location==row.Location&&r.Slot==row.Slot).InstanceId})) with {AccountRevision=accountRevision};
            if(!LocalItemRules.SameAssets(normalized,assets))throw new InvalidDataException("Player trade did not preserve complete planned asset instances");
            var expectedCharacter=LocalPlayerTradeRules.MaterializeReceipts(before.Account.Selected!,planned.Character,assets) with {Revision=character.Revision};
            var expectedAccount=before.Account with {AssetRevision=accountRevision,Selected=expectedCharacter,Characters=before.Account.Characters.Select(c=>c.Id==character.Id?expectedCharacter:c).ToImmutableArray()};
            if(!LocalAssetsRules.SameAccountFacts(expectedAccount,actual.Account))throw new InvalidDataException("Player trade changed unrelated account or character facts");
            var originals=LocalItemRules.All(plan.Sender.Assets!).Concat(LocalItemRules.All(plan.Recipient.Assets!)).Select(r=>r.InstanceId).ToHashSet();
            foreach(var row in LocalItemRules.All(proposed).Where(r=>r.InstanceId==Guid.Empty))
                if(originals.Contains(rows.Single(r=>r.Location==row.Location&&r.Slot==row.Slot).InstanceId))
                    throw new InvalidDataException("Player trade split reused an existing UID");
        }
    }
}
public static class LocalPlayerTradeRules
{
    /// <summary>国服 110 级面对面玩家交易 0% 免税（仍校验原版 0..int.MaxValue 金币范围）。</summary>
    public static long ReceivedGoldFee(long gross)
    {if(gross<0||gross>int.MaxValue)throw new InvalidDataException("Player trade gold is outside native range");return 0;}
    public static LocalSocialTransferPlan Plan(LocalSocialParticipant sender,LocalSocialParticipant recipient,LocalPlayerTradeProof proof,ILocalPlayerMailPolicy policy)
    {
        if(sender.Account.Account==recipient.Account.Account||proof.TradeId==Guid.Empty||proof.PlannedAt<0)
            throw new InvalidDataException("Player trade requires two distinct accounts and one stable operation");
        var first=sender.Assets??throw new InvalidDataException("Player trade sender inventory is missing");
        var second=recipient.Assets??throw new InvalidDataException("Player trade recipient inventory is missing");
        LocalAssetsRules.Validate(first,sender.Account);LocalAssetsRules.Validate(second,recipient.Account);
        bool validPhase=proof.AllowSpecialLobby
            ?sender.Account.Phase is LocalEntryPhase.TownReady or LocalEntryPhase.Selected
                &&recipient.Account.Phase is LocalEntryPhase.TownReady or LocalEntryPhase.Selected
            :sender.Account.Phase==LocalEntryPhase.TownReady&&recipient.Account.Phase==LocalEntryPhase.TownReady
                &&sender.Account.Selected!.Town==recipient.Account.Selected!.Town
                &&sender.Account.Selected.Area==recipient.Account.Selected.Area;
        if(!LocalEntryRules.Owns(sender.Account,sender.Account.OwnerGuid)||!LocalEntryRules.Owns(recipient.Account,recipient.Account.OwnerGuid)
            ||!validPhase||sender.Account.Selected!.Id==recipient.Account.Selected!.Id)
            throw new InvalidDataException("Player trade requires two current owners in the same ready town area");
        if(sender.Account.Selected!.Gameplay.PlayerTradeReceipts.ContainsKey(proof.TradeId)
            ||recipient.Account.Selected!.Gameplay.PlayerTradeReceipts.ContainsKey(proof.TradeId))
            throw new InvalidDataException("Player trade has already committed");
        var firstRows=Debit(first,proof.SenderOffers,proof.SenderGold,policy,proof.PlannedAt);
        var secondRows=Debit(second,proof.RecipientOffers,proof.RecipientGold,policy,proof.PlannedAt);
        var firstDestinations=Receive(first,firstRows,proof.RecipientOffers,policy);
        var secondDestinations=Receive(second,secondRows,proof.SenderOffers,policy);
        long firstFee=ReceivedGoldFee(proof.RecipientGold),secondFee=ReceivedGoldFee(proof.SenderGold);
        var nextFirst=LocalItemRules.WithItems(first,firstRows) with {Gold=checked(first.Gold-proof.SenderGold+proof.RecipientGold-firstFee)};
        var nextSecond=LocalItemRules.WithItems(second,secondRows) with {Gold=checked(second.Gold-proof.RecipientGold+proof.SenderGold-secondFee)};
        Carry(sender,nextFirst);Carry(recipient,nextSecond);
        var firstReceipt=new LocalPlayerTradeReceipt(proof.TradeId,recipient.Account.Selected.Id,proof.SenderGold,proof.RecipientGold,firstFee,proof.SenderOffers,proof.RecipientOffers,proof.PlannedAt){Destinations=firstDestinations};
        var secondReceipt=new LocalPlayerTradeReceipt(proof.TradeId,sender.Account.Selected.Id,proof.RecipientGold,proof.SenderGold,secondFee,proof.RecipientOffers,proof.SenderOffers,proof.PlannedAt){Destinations=secondDestinations};
        var firstCharacter=sender.Account.Selected with {Gameplay=sender.Account.Selected.Gameplay with {PlayerTradeReceipts=sender.Account.Selected.Gameplay.PlayerTradeReceipts.Add(proof.TradeId,firstReceipt)}};
        var secondCharacter=recipient.Account.Selected with {Gameplay=recipient.Account.Selected.Gameplay with {PlayerTradeReceipts=recipient.Account.Selected.Gameplay.PlayerTradeReceipts.Add(proof.TradeId,secondReceipt)}};
        return new(sender,recipient,new(firstCharacter,nextFirst),new(secondCharacter,nextSecond),proof);
        void Carry(LocalSocialParticipant participant,LocalAssetsSnapshot next)
        {
            var before=participant.Assets!;
            if(next.Gold>uint.MaxValue||next.Gold<0)throw new InvalidDataException("Player trade gold exceeds native range");
            var limits=new LocalAssetCarryLimits(policy,LocalAssetCarryingRules.MaximumWeight(participant.Account.Selected!,before));
            LocalAssetCarryingRules.ValidateTransition(participant.Account,before with {CarryLimits=limits},next);
        }
    }
    public static void RequireOffer(LocalItemAsset row,uint count,ILocalPlayerMailPolicy policy,long now)
    {
        if(OfferRejection(row,count,policy,now) is {} reason)throw new InvalidDataException(reason);
    }
    // A saved position can be structurally valid even when its expansion is closed.
    // Both the temporary quote and the bilateral debit must use the owner's capacity.
    public static string? OfferRejection(LocalAssetsSnapshot inventory,LocalItemAsset row,uint count,ILocalPlayerMailPolicy policy,long now)
        =>row.Location==0&&!LocalItemQuickSlots.OpenInventory(row,inventory)
            ?"该背包格尚未开放，无法放入交易栏。":OfferRejection(row,count,policy,now);

    public static string? OfferRejection(LocalItemAsset row,uint count,ILocalPlayerMailPolicy policy,long now)
    {
        if(LocalWeiyangAssetRules.IsWeiyang(row.Template))return WeiyangOfferRejection(row,count,policy);
        if(row.InstanceId==Guid.Empty||row.Location!=0||row.Template.Kind is not (LocalItemKind.Stackable or LocalItemKind.Equipment or LocalItemKind.Weapon)
            ||count==0||count>row.Count||row.Template.Kind!=LocalItemKind.Stackable&&count!=1)
            return "请从角色背包选择可交易的道具和数量。";
        if(LocalSharedMaterialRules.TrySlot(row.Template.TemplateId,out _)
            &&(!LocalSharedMaterialRules.IsShared(row)||!LocalSharedMaterialRules.Plain(row)))
            return "此共享材料的实例状态无效，无法放入交易栏。";
        if(row.Attributes.Locked)return "道具已锁定，无法放入交易栏。";
        if(row.Raw119.Length!=119||row.Raw119[89]!=0||row.Attributes.Amalgamation is not null||!row.Detail.IsEmpty)
            return "玩家交易暂不支持此道具的实例属性。";
        if(LocalFixedExpirationPolicy.IsExpired(row,now))return "道具已到期，无法放入交易栏。";
        var rule=policy.Attachment(row.Template.TemplateId);
        if(rule?.TradeOnlyAuction==true)return "此道具仅限拍卖行交易，无法放入交易栏。";
        if(rule?.OneTradeMaterial==true)row=LocalItemTradeRules.PrepareOneTradeMaterial(row,policy);
        var verified=policy.TradeTemplate(row.Template.TemplateId);
        bool sealedOffer=(rule?.Rule==LocalMailAttachmentRule.Sealed
            ||rule?.Rule==LocalMailAttachmentRule.TradeLimit&&row.Template.InitialSealed)&&IsSealedTradableEquipment(row);
        if(!sealedOffer&&(row.Attributes.Binding!=0||row.Raw119[13]!=0))return "此道具当前的绑定或封装状态不支持玩家交易。";
        bool limited=row.Template.AccountAfterFirstTrade||row.Template.TradePolicy is not null||row.Attributes.TradeState is not null
            ||rule?.Rule==LocalMailAttachmentRule.TradeLimit||verified?.TradePolicy is not null;
        bool timed=row.Attributes.ExpiresAt is not null||rule?.LifetimeRestricted==true||row.Template.ResourceExpiration is not null
            ||row.Template.RelativeLifetimeSeconds!=0||row.Template.DailyDeletion||row.Template.WeeklyDeletionDay is not null
            ||row.Template.FatigueTimeMonthlyDeletion||BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4))!=0;
        if(limited)
        {
            if(row.Attributes.TradeState is {} state)
            {
                try {LocalItemTradeRules.ValidateState(row);}
                catch(InvalidDataException){return "此道具的交易次数记录与物品资料不符，无法放入交易栏。";}
                if(state.Completed==state.Limit)return "此道具的交易次数已用完。";
            }
            else if(!UsesDisplayedTradeCount(row,verified))
                return "无法核对该道具显示的剩余交易次数。";
            if(verified?.TradePolicy is null||row.Template.TradePolicy is {} savedPolicy&&verified.TradePolicy!=savedPolicy)
                return timed?"此道具有交易次数和使用期限限制，暂不支持玩家交易。":"此道具有交易次数限制，暂不支持玩家交易。";
        }
        if(rule is null||rule.ResourceHash!=row.Template.ResourceHash||rule.TemplateId!=row.Template.TemplateId)
            return "无法核对该道具的交易资料，无法放入交易栏。";
        if(!sealedOffer&&(limited||timed||verified is not null))
        {
            if(verified is null||!LocalItemRules.SameBoxSourceTemplate(row.Template,verified))
                return "无法核对该道具的期限或交易属性，无法放入交易栏。";
            var baseCore=row;
            byte level=row.Attributes.EnchantUpgradeCount;
            if(level!=0&&row.Raw119[18]==level&&rule.TradeEnchantLevels is {IsDefaultOrEmpty:false} levels&&levels.Contains(level))
                baseCore=row with {Attributes=row.Attributes with {EnchantUpgradeCount=0},Raw119=row.Raw119.SetItem(18,0)};
            if(row.Template.Kind==LocalItemKind.Stackable&&!LocalItemRules.OrdinaryCore(baseCore))
                return "无法核对该道具的期限或交易属性，无法放入交易栏。";
            if(timed&&!SupportedTradeDeadline(baseCore,policy,now))
                return "此道具缺少与期限规则一致的有效截止时间，无法放入交易栏。";
        }
        return rule.Rule==LocalMailAttachmentRule.Free||sealedOffer||limited&&rule.Rule==LocalMailAttachmentRule.TradeLimit
            ?null:"此道具的交易类型不允许放入玩家交易栏。";
    }
    private static bool SupportedTradeDeadline(LocalItemAsset row,ILocalPlayerMailPolicy policy,long now)
    {
        if(LocalItemTradeRules.SupportedDeadline(row,now))return true;
        // Only an otherwise verified historical stack may carry a suppressed timestamp.
        // OrdinaryCore above has already checked the typed deadline against the native bytes.
        var t=row.Template;
        if(!policy.AllowClient110ExtendedMail||t.Kind!=LocalItemKind.Stackable
            ||!(t.PvfGiftItem||t.CashPackage||t.CashPackageReward)||!LocalItemRules.ValidTemplate(t)
            ||!LocalFixedExpirationPolicy.IsLegacyFixedExpiry(row)||row.Attributes.ExpiresAt is not {} end
            ||end is <=0 or >int.MaxValue||now is <=0 or >int.MaxValue)return false;
        if(t.ResourceExpiration==end&&(end<=now||t.RelativeLifetimeSeconds==0&&!t.DailyDeletion
            &&t.WeeklyDeletionDay is null&&!t.FatigueTimeMonthlyDeletion))return true;
        if(t.FatigueTimeMonthlyDeletion&&LocalFixedExpirationPolicy.DisableFixedExpirations)
        {
            var local=DateTimeOffset.FromUnixTimeSeconds(end).ToOffset(TimeSpan.FromHours(8));
            return local.Day==1&&local.TimeOfDay==TimeSpan.FromHours(6);
        }
        // Validate the original relative/calendar window, without changing the saved deadline.
        return end<=now&&LocalItemTradeRules.SupportedDeadline(row,end-1);
    }
    private static bool IsSealedTradableEquipment(LocalItemAsset row)
        =>row.Template.Kind is LocalItemKind.Weapon or LocalItemKind.Equipment
            &&row.Attributes.Binding==1&&row.Raw119.Length==119&&row.Raw119[13]==1
            &&row.Attributes.Amalgamation is null&&row.Detail.IsEmpty
            &&(row.Attributes.Epic110Options is null||(row.Attributes.Epic110Options.TransferredMask & ~0x3F)==0);
    private static bool UsesDisplayedTradeCount(LocalItemAsset row,LocalItemTemplate? verified)
        // Missing state is displayed as zero completed trades in the native core.
        // Match the frozen policy before honoring that count.
        =>row.Attributes.TradeState is null
            &&row.Template.Kind is LocalItemKind.Stackable or LocalItemKind.Equipment or LocalItemKind.Weapon
            &&verified?.TradePolicy is not null&&LocalItemRules.SameBoxSourceTemplate(row.Template,verified);

    private static List<LocalItemAsset> Debit(LocalAssetsSnapshot before,ImmutableArray<LocalPlayerTradeOffer> offers,long gold,ILocalPlayerMailPolicy policy,long now)
    {
        if(offers.IsDefault||offers.Length>9||offers.Any(o=>o is null||o.Source is null||o.TradeSlot is <3 or >11)
            ||offers.Select(o=>o.TradeSlot).Distinct().Count()!=offers.Length||offers.Select(o=>o.Source.InstanceId).Distinct().Count()!=offers.Length
            ||gold<0||gold>int.MaxValue||gold>before.Gold)throw new InvalidDataException("Player trade offer or funds are invalid");
        var rows=LocalItemRules.All(before).ToList();
        foreach(var offer in offers)
        {
            var row=rows.SingleOrDefault(r=>r.InstanceId==offer.Source.InstanceId);
            if(row is null||!LocalItemRules.Same(row,offer.Source))throw new InvalidDataException("Player trade source changed after quotation");
            if(OfferRejection(before,row,offer.Count,policy,now) is {} reason)throw new InvalidDataException(reason);
            rows.Remove(row);
            if(offer.Count<row.Count)rows.Add(row with {Count=row.Count-offer.Count});
        }
        return rows;
    }
    private static ImmutableArray<LocalPlayerTradeDestination> Receive(LocalAssetsSnapshot before,List<LocalItemAsset> rows,ImmutableArray<LocalPlayerTradeOffer> offers,ILocalPlayerMailPolicy policy)
    {
        var destinations=ImmutableArray.CreateBuilder<LocalPlayerTradeDestination>();
        foreach(var offer in offers.OrderBy(o=>o.TradeSlot))
        {
            var row=offer.Source;ushort first=LocalItemRules.BagFirstSlot(row.Template),last=LocalItemRules.BagLastSlot(row.Template,before);
            byte location=LocalItemRules.BagLocation(row.Template);
            var verified=policy.TradeTemplate(row.Template.TemplateId);
            var transferable=LocalItemTradeRules.PrepareOneTradeMaterial(row,policy);
            if(UsesDisplayedTradeCount(transferable,verified))
            {
                var template=row.Template with {TradePolicy=verified!.TradePolicy};
                transferable=row with {Template=template,Attributes=row.Attributes with {TradeState=LocalItemTradeRules.NewState(template)}};
            }
            var advanced=LocalItemTradeRules.AdvanceTransfer(transferable);
            // 小晶块（固定共享材料槽 363..374）必须直接落位或合并到对应的固定共享槽，严禁落入普通材料格。
            if(LocalSharedMaterialRules.TrySlot(advanced.Template.TemplateId,out ushort sharedSlot))
            {
                if(!LocalSharedMaterialRules.Plain(advanced))
                    throw new InvalidDataException("Shared player trade material requires an ordinary frozen core");
                var existingShared=rows.SingleOrDefault(r=>r.Location==0&&r.Slot==sharedSlot);
                if(existingShared is not null)
                {
                    if(!LocalSharedMaterialRules.Stack(existingShared,advanced)||existingShared.Count>existingShared.Template.StackLimit
                        ||offer.Count>existingShared.Template.StackLimit-existingShared.Count)
                        throw new InvalidDataException("Player trade destination inventory is full");
                    var mergedShared=existingShared with {Count=checked(existingShared.Count+offer.Count)};
                    rows[rows.IndexOf(existingShared)]=mergedShared;
                    destinations.Add(new(offer.TradeSlot,mergedShared.Slot,mergedShared.InstanceId,mergedShared.Location));
                    continue;
                }
                var receivedShared=advanced with {Location=0,Slot=sharedSlot,Count=offer.Count,InstanceId=offer.Count==row.Count?row.InstanceId:Guid.Empty};
                rows.Add(receivedShared);destinations.Add(new(offer.TradeSlot,receivedShared.Slot,receivedShared.InstanceId,receivedShared.Location));
                continue;
            }
            // 同类可堆叠物品优先合并进接收方背包已有的未满同类格子（保持单格 N18 映射）
            if(advanced.Template.Kind==LocalItemKind.Stackable)
            {
                var mergeTarget=rows
                    .Where(r=>r.Location==location&&r.Slot>=first&&r.Slot<=last&&LocalItemRules.Stack(r,advanced)
                        &&r.Count<=r.Template.StackLimit&&offer.Count<=r.Template.StackLimit-r.Count)
                    .OrderBy(r=>r.Slot)
                    .FirstOrDefault();
                if(mergeTarget is not null)
                {
                    var merged=mergeTarget with {Count=checked(mergeTarget.Count+offer.Count)};
                    rows[rows.IndexOf(mergeTarget)]=merged;
                    destinations.Add(new(offer.TradeSlot,merged.Slot,merged.InstanceId,merged.Location));
                    continue;
                }
            }
            int slot=Enumerable.Range(first,last-first+1).FirstOrDefault(n=>rows.All(r=>r.Location!=location||r.Slot!=n),-1);
            if(slot<0)throw new InvalidDataException("Player trade destination inventory is full");
            var received=advanced with {Slot=checked((ushort)slot),Count=offer.Count,InstanceId=offer.Count==row.Count?row.InstanceId:Guid.Empty};
            rows.Add(received);destinations.Add(new(offer.TradeSlot,received.Slot,received.InstanceId,received.Location));
        }
        return destinations.ToImmutable();
    }
    public static LocalCharacter MaterializeReceipts(LocalCharacter before,LocalCharacter planned,LocalAssetsSnapshot assets)
    {
        var receipts=planned.Gameplay.PlayerTradeReceipts;
        foreach(var pair in receipts.Where(p=>!before.Gameplay.PlayerTradeReceipts.ContainsKey(p.Key)).ToArray())
        {
            var updated=pair.Value with {Destinations=pair.Value.Destinations.Select(destination=>destination with
                {InstanceId=LocalItemRules.All(assets).Single(r=>r.Location==destination.Location&&r.Slot==destination.Slot).InstanceId}).ToImmutableArray()};
            receipts=receipts.SetItem(pair.Key,updated);
        }
        return planned with {Gameplay=planned.Gameplay with {PlayerTradeReceipts=receipts}};
    }
    public static void RequireReceiptsUnchanged(LocalGameplayProfile before,LocalGameplayProfile after)
    {
        if(ReferenceEquals(before.PlayerTradeReceipts,after.PlayerTradeReceipts))return;
        if(!LocalItemRules.SameProfile(LocalGameplayProfile.Empty with {PlayerTradeReceipts=before.PlayerTradeReceipts},
            LocalGameplayProfile.Empty with {PlayerTradeReceipts=after.PlayerTradeReceipts}))
            throw new InvalidDataException("Permanent player trade receipts require their bilateral transfer proof");
    }
    public static bool SharedInventoryChanged(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        static bool Tracked(LocalItemAsset row)=>row.Location==LocalWeiyangAssetRules.CompassInventory||LocalSharedMaterialRules.IsShared(row);
        var old=before.Items.Where(Tracked).ToArray();
        var next=after.Items.Where(Tracked).ToArray();
        return old.Length!=next.Length||old.Any(r=>!next.Any(n=>LocalItemRules.Same(r,n)));
    }
    private static string? WeiyangOfferRejection(LocalItemAsset row,uint count,ILocalPlayerMailPolicy policy)
    {
        if(row.InstanceId==Guid.Empty||count!=1||row.Count!=1||!LocalWeiyangAssetRules.Position(row)||LocalWeiyangAssetRules.Worn(row))
            return "请选择未央背包中可交易的一件道具。";
        if(row.Attributes.Locked)return "道具已锁定，无法放入交易栏。";
        var verified=policy.WeiyangTradeTemplate(row.Template.TemplateId);
        if(verified is null||!LocalItemRules.SameBoxSourceTemplate(row.Template,verified)||!LocalWeiyangAssetRules.SupportedNew(row))
            return "无法核对该未央道具的完整属性和交易资料。";
        try {LocalItemTradeRules.ValidateState(row);}catch(InvalidDataException){return "该未央道具的交易次数记录无效。";}
        if(row.Template.Kind==LocalItemKind.WeiyangOdd)
            return row.Template.Weiyang!.AttachType=="[trade]"&&row.Attributes.Binding==0
                ||row.Template.Weiyang.AttachType=="[sealing]"&&row.Attributes.Binding==1?null:"未封装的玉无法交易。";
        if(row.Template.Weiyang!.AttachType=="[account]"||row.Attributes.Binding!=0)
            return "账号绑定司南无法交易。";
        return row.Attributes.TradeState is {Completed:>0}?"此司南已经交易并绑定账号，无法再次交易。":null;
    }
    internal static bool SameChange(LocalSocialCharacterChange first,LocalSocialCharacterChange second)
        =>first.Assets is not null&&second.Assets is not null&&LocalItemRules.SameAssets(first.Assets,second.Assets)
            &&LocalAssetsRules.SameAccountFacts(new("local",Guid.Empty,0,LocalEntryPhase.Exited,[first.Character],null),new("local",Guid.Empty,0,LocalEntryPhase.Exited,[second.Character],null));
}

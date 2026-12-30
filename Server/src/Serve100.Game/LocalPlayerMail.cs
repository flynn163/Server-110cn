using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public enum LocalPlayerMailError
{
    None,Invalid,RecipientMissing,SelfSend,Empty,InsufficientGold,ReceiverGoldLimit,DailyGoldLimit,
    SenderLevel,InvalidAttachment,NotTradable,AccountBound,LimitedPeriod,ExpiredItem,ItemLocked,
    MailboxFull,InvalidPhase,PersistenceFailure
}
public enum LocalPlayerMailStatus { RecipientFound,Sent,Replayed,Rejected,LeaseLost,PersistenceFailure }
public enum LocalMailAttachmentRule { Unsupported,Free,Account,Sealed,TradeLimit }
public sealed record LocalPlayerMailAttachmentPolicy(uint TemplateId,string ResourceHash,LocalMailAttachmentRule Rule,bool LifetimeRestricted=false)
{
    public ImmutableArray<byte> TradeEnchantLevels {get;init;}=[];
    public bool TradeOnlyAuction {get;init;}
    public bool OneTradeMaterial {get;init;}
}
public interface ILocalPlayerMailPolicy : ILocalAssetCarryPolicy
{
    LocalPlayerMailAttachmentPolicy? Attachment(uint templateId);
    LocalItemTemplate? TradeTemplate(uint templateId)=>null;
    LocalItemTemplate? WeiyangTradeTemplate(uint templateId)=>null;
    bool AllowClient110ExtendedMail=>false;
}
public sealed record LocalMailSendQuota(int DayId,long SentGold)
{
    public static LocalMailSendQuota Empty { get; }=new(0,0);
}
public sealed partial record LocalGameplayProfile
{
    public LocalMailSendQuota MailSendQuota { get; init; }=LocalMailSendQuota.Empty;
}
public sealed record LocalPlayerMailAttachmentInput(byte Space,ushort Slot,uint TemplateId,uint Count)
{
    // 110CN reports Space 36 for the twelve fixed shared crystal slots in list 0.
    public byte SourceLocation(bool allowClient110ExtendedMail)
        =>allowClient110ExtendedMail && Space==36 && LocalSharedMaterialRules.TrySlot(TemplateId,out ushort sharedSlot)
            && Slot==sharedSlot ? (byte)0 : Space;
}
public abstract record LocalPlayerMailCommand(ushort Sequence) : SessionCommand;
public sealed record LocalPlayerMailRecipientCommand(ushort Seq,string Name,byte Mode=0) : LocalPlayerMailCommand(Seq);
public sealed record LocalPlayerMailSendCommand(ushort Seq,string Recipient,uint Gold,ImmutableArray<LocalPlayerMailAttachmentInput> Attachments,
    string Body,uint SpecialRecipient=0,byte Mode=0) : LocalPlayerMailCommand(Seq);
public sealed record LocalPlayerMailContext(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets);
public sealed record LocalPlayerMailPlan(LocalAssetsSnapshot Assets,LocalCharacter Sender,LocalCharacter Recipient,long MailId,uint Fee,
    LocalPlayerMailSendCommand Request,long PlannedAt,Guid Operation);
public interface ILocalPlayerMailStore
{
    Task<LocalPlayerMailContext> ReadPlayerMailContextAsync(LocalAccountSnapshot expected,CancellationToken token);
    ValueTask<IPreparedLocalAssetsWrite> PreparePlayerMailAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,
        LocalPlayerMailPlan plan,CancellationToken token);
}
public sealed record LocalPlayerMailReplay(string Request,long SenderRevision,long RecipientRevision,long AccountRevision,
    LocalPlayerMailOutcome Result) : IModuleState;
public sealed record LocalPlayerMailOutcome(LocalPlayerMailStatus Result,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,
    LocalCharacter? Recipient=null,long MailId=0,uint Fee=0,string? Reason=null,LocalPlayerMailError Error=LocalPlayerMailError.None,
    bool Apply=false,LocalPlayerMailReplay? Replay=null) : IModuleOutcome
{
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>!Apply || Assets is null?[]:Replay is null?[Account,Assets]:[Account,Assets,Replay];
}
public sealed class LocalPlayerMailRejectedException(LocalPlayerMailError error,string reason) : Exception(reason)
{
    public LocalPlayerMailError Error { get; }=error;
}

public static class LocalPlayerMailRules
{
    public static bool CanUseMailbox(CommandContext context,LocalAccountSnapshot account,out LocalChannelTownScene? scene)
    {
        scene=LocalChannelTownScene.CaptureTown(context,account);
        return LocalEntryRules.Owns(account,context.SessionId)
            &&(!LocalChannelTownScene.RequiresScene(context)||scene is not null)
            &&LocalAssetsRules.CanMove(account,context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),scene);
    }

    public static uint Fee(uint gold,int attachments)
    {
        if(gold>int.MaxValue || attachments is <0 or >10)throw Reject(LocalPlayerMailError.Invalid,"Mail fee inputs are outside native bounds");
        return checked((uint)(attachments==0?100:1000*attachments)+(uint)Math.Min(10000L,(long)gold*5/100));
    }
    public static int DayId(long now)
    {
        var day=DateTimeOffset.FromUnixTimeSeconds(now).UtcDateTime.AddHours(2);
        return checked(day.Year*10000+day.Month*100+day.Day);
    }
    public static long DailyGoldLimit(byte level)=>10000L*level*level;
    // A request timestamp can predate the most recent committed business day.
    // Postage-only letters must not roll back the gold counter either.
    internal static LocalMailSendQuota? NextQuota(LocalCharacter sender, long now, uint gold)
    {
        var previous=sender.Gameplay.MailSendQuota;
        int day=DayId(now);
        if(previous.DayId<0 || previous.SentGold<0)return null;
        if(day<previous.DayId)return gold==0?previous:null;
        long alreadySent=day==previous.DayId?previous.SentGold:0;
        if(alreadySent>DailyGoldLimit(sender.Level)-gold)return null;
        return new(day,alreadySent+gold);
    }

    public static LocalCharacter Recipient(LocalAccountSnapshot account,string name,byte mode)
    {
        if(mode!=0 || !TextFits(name,19,19) || string.IsNullOrWhiteSpace(name))
            throw Reject(LocalPlayerMailError.Invalid,"Recipient query fields are unsupported");
        var recipient=account.Characters.SingleOrDefault(c=>LocalEntryRules.NameKey(c.Name)==LocalEntryRules.NameKey(name));
        if(recipient is null)throw Reject(LocalPlayerMailError.RecipientMissing,"Recipient is absent from this account");
        if(recipient.Id==account.Selected!.Id)throw Reject(LocalPlayerMailError.SelfSend,"A player cannot send mail to the selected character");
        return recipient;
    }
    public static LocalPlayerMailPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPlayerMailSendCommand send,
        ILocalPlayerMailPolicy policy,long now,Guid operation)
        =>PlanCore(account,before,null,send,policy,now,operation,false);
    public static LocalPlayerMailPlan PlanToRecipient(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAccountSnapshot recipientAccount,ushort recipientId,LocalPlayerMailSendCommand send,
        ILocalPlayerMailPolicy policy,long now,Guid operation)
    {
        var recipient=recipientAccount.Characters.SingleOrDefault(c=>c.Id==recipientId);
        if(recipient is null || send.Mode!=0 || !TextFits(send.Recipient,19,19)
            || LocalEntryRules.NameKey(recipient.Name)!=LocalEntryRules.NameKey(send.Recipient))
            throw Reject(LocalPlayerMailError.RecipientMissing,"Recipient identity and name do not match the frozen destination account");
        if(account.Selected?.Id==recipient.Id)throw Reject(LocalPlayerMailError.SelfSend,"A player cannot mail the selected character");
        return PlanCore(account,before,recipient,send,policy,now,operation,account.Account!=recipientAccount.Account);
    }
    private static LocalPlayerMailPlan PlanCore(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter? recipient,
        LocalPlayerMailSendCommand send,ILocalPlayerMailPolicy policy,long now,Guid operation,bool crossAccount)
    {
        LocalAssetsRules.Validate(before,account);
        bool bodyFits=policy.AllowClient110ExtendedMail
            ?TextFits(send.Body,510,510,allowGb18030:true)
            :TextFits(send.Body,510,255);
        if(send.Attachments.IsDefault || send.Attachments.Length>10 || send.Attachments.Any(a=>a is null)
            || send.SpecialRecipient!=0 || send.Gold>int.MaxValue || !bodyFits || operation==Guid.Empty)
            throw Reject(LocalPlayerMailError.Invalid,"Player mail fields are invalid or unsupported");
        var sender=account.Selected!;recipient??=Recipient(account,send.Recipient,send.Mode);
        if(sender.Level<5)throw Reject(LocalPlayerMailError.SenderLevel,"Player mail requires level five");
        if(send.Gold==0 && send.Attachments.IsEmpty && send.Body.Length==0)throw Reject(LocalPlayerMailError.Empty,"Mail has no body or assets");
        uint fee=Fee(send.Gold,send.Attachments.Length);long debit=checked((long)fee+send.Gold);
        if(debit>before.Gold)throw Reject(LocalPlayerMailError.InsufficientGold,"Mail gold and postage exceed the sender balance");
        if(send.Gold>LocalGoldExpansionRules.CarryLimit(recipient,policy))throw Reject(LocalPlayerMailError.ReceiverGoldLimit,"Attached gold exceeds the recipient carry limit");
        var quota=sender.Gameplay.MailSendQuota;
        if(quota.DayId<0 || quota.SentGold<0)throw Reject(LocalPlayerMailError.Invalid,"Saved player mail quota is invalid");
        var nextQuota=NextQuota(sender,now,send.Gold)
            ??throw Reject(LocalPlayerMailError.DailyGoldLimit,"Mail gold exceeds the daily limit or predates its committed day");
        var original=LocalItemRules.All(before);var rows=original.ToList();var sources=new HashSet<(byte,ushort)>();
        var attachments=ImmutableArray.CreateBuilder<LocalMailAttachment>();
        string key="player:"+operation.ToString("N");long mailId=LocalMailboxRules.StableId($"mail:{recipient.Id}:{key}");
        foreach(var input in send.Attachments)
        {
            byte sourceLocation=input.SourceLocation(policy.AllowClient110ExtendedMail);
            bool allowedSpace=sourceLocation==0
                || policy.AllowClient110ExtendedMail && sourceLocation is LocalWeiyangAssetRules.OddInventory or LocalWeiyangAssetRules.CompassInventory;
            if(!allowedSpace || !sources.Add((sourceLocation,input.Slot)) || input.Count==0 || input.Count>int.MaxValue || input.TemplateId>int.MaxValue)
                throw Reject(LocalPlayerMailError.InvalidAttachment,"Player mail source space, slot or amount is invalid");
            var row=rows.SingleOrDefault(a=>a.Location==sourceLocation && a.Slot==input.Slot);
            if(row is null || row.Template.TemplateId!=input.TemplateId || input.Count>row.Count
                || sourceLocation==0 && !LocalItemQuickSlots.OpenInventory(row,before)
                || row.Template.Kind!=LocalItemKind.Stackable && input.Count!=1)
                throw Reject(LocalPlayerMailError.InvalidAttachment,"Player mail source differs from the complete held instance");
            if(row.Attributes.Locked)throw Reject(LocalPlayerMailError.ItemLocked,"Player mail source is locked");
            if(LocalFixedExpirationPolicy.IsExpired(row,now))
                throw Reject(LocalPlayerMailError.ExpiredItem,"Expired assets cannot be mailed");
            var escrowSource=row;
            if(policy.AllowClient110ExtendedMail && LocalWeiyangAssetRules.IsWeiyang(row.Template))
            {
                if(input.Count!=1 || row.Count!=1 || !LocalWeiyangAssetRules.Position(row) || LocalWeiyangAssetRules.Worn(row))
                    throw Reject(LocalPlayerMailError.InvalidAttachment,"Player mail source space, slot or amount is invalid");
                var verifiedWeiyang=policy.WeiyangTradeTemplate(input.TemplateId);
                if(verifiedWeiyang is null || !LocalItemRules.SameBoxSourceTemplate(row.Template,verifiedWeiyang) || !LocalWeiyangAssetRules.SupportedNew(row))
                    throw Reject(LocalPlayerMailError.NotTradable,"Player mail cannot prove this instance's attachment permission");
                try {LocalItemTradeRules.ValidateState(row);}
                catch(InvalidDataException){throw Reject(LocalPlayerMailError.NotTradable,"Player mail cannot prove this instance's attachment permission");}
                if(row.Template.Kind==LocalItemKind.WeiyangOdd)
                {
                    bool oddTradable=row.Template.Weiyang!.AttachType=="[trade]" && row.Attributes.Binding==0
                        || row.Template.Weiyang.AttachType=="[sealing]" && row.Attributes.Binding==1;
                    if(!oddTradable)throw Reject(LocalPlayerMailError.NotTradable,"Player mail cannot prove this instance's attachment permission");
                }
                else
                {
                    bool compassAccountBound=row.Template.Weiyang!.AttachType=="[account]" || row.Attributes.Binding!=0
                        || row.Attributes.TradeState is {Completed:>0};
                    if(compassAccountBound)
                    {
                        if(crossAccount)throw Reject(LocalPlayerMailError.AccountBound,"Account-bound attachments cannot cross account ownership");
                    }
                    else if(crossAccount)
                    {
                        escrowSource=LocalItemTradeRules.AdvanceTransfer(row);
                    }
                }
            }
            else
            {
                if(sourceLocation!=0)
                    throw Reject(LocalPlayerMailError.InvalidAttachment,"Player mail source space, slot or amount is invalid");
                var definition=policy.Attachment(input.TemplateId);
                if(definition is null || definition.TemplateId!=row.Template.TemplateId || definition.ResourceHash!=row.Template.ResourceHash)
                    throw Reject(LocalPlayerMailError.InvalidAttachment,"Player mail template policy is unavailable or changed");
                if(!LocalFixedExpirationPolicy.DisableAllItemExpirations && definition.LifetimeRestricted && row.Attributes.ExpiresAt is null)
                    throw Reject(LocalPlayerMailError.LimitedPeriod,"Timed attachment has no complete frozen expiration");
                if(definition.TradeOnlyAuction && crossAccount)
                    throw Reject(LocalPlayerMailError.NotTradable,"Auction-only trade items cannot be mailed across accounts");
                long? effectiveExpiry=LocalFixedExpirationPolicy.EffectiveExpiry(row);
                bool effectiveLifetimeRestricted=!LocalFixedExpirationPolicy.DisableAllItemExpirations && definition.LifetimeRestricted;
                // Only the eligibility check uses this view. Escrow always preserves the
                // exact upgrade level and raw byte, including after the last trade.
                var baseCore=row;
                byte level=row.Attributes.EnchantUpgradeCount;
                if(policy.AllowClient110ExtendedMail && definition.Rule==LocalMailAttachmentRule.TradeLimit
                    && row.Template.Kind==LocalItemKind.Stackable && level!=0 && row.Raw119.Length==119 && row.Raw119[18]==level
                    && definition.TradeEnchantLevels is {IsDefaultOrEmpty:false} levels && levels.Contains(level))
                    baseCore=row with {Attributes=row.Attributes with {EnchantUpgradeCount=0},Raw119=row.Raw119.SetItem(18,0)};
                // A completed one-time trade now belongs to this account. Moving its
                // exact escrow to a sibling character neither grants nor spends a trade.
                bool accountAfterTrade=!crossAccount && definition.Rule==LocalMailAttachmentRule.TradeLimit
                    && row.Template.TradePolicy is {Limit:1,AccountAfterTrade:true}
                    && row.Attributes.TradeState is {Completed:1,Limit:1,AccountAfterTrade:true}
                    && policy.TradeTemplate(input.TemplateId) is {} verified && verified.TradePolicy==row.Template.TradePolicy
                    && LocalItemRules.SameBoxSourceTemplate(row.Template,verified) && LocalItemRules.OrdinaryCore(baseCore)
                    && (effectiveExpiry is null && !effectiveLifetimeRestricted && !LocalFixedExpirationPolicy.HasActiveLifetimeRestriction(verified)
                        || LocalItemTradeRules.SupportedDeadline(baseCore,now));
                bool client110FiniteTrade=false;
                if(policy.AllowClient110ExtendedMail && definition.Rule==LocalMailAttachmentRule.TradeLimit && !accountAfterTrade
                    && row.Detail.IsEmpty && row.Attributes.Binding==0 && row.Attributes.Amalgamation is null
                    && policy.TradeTemplate(input.TemplateId) is {TradePolicy: {} verifiedPolicy} verifiedFinite
                    && (row.Template.TradePolicy is null || row.Template.TradePolicy==verifiedPolicy)
                    && LocalItemRules.SameBoxSourceTemplate(row.Template.TradePolicy is null ? row.Template with {TradePolicy=verifiedPolicy} : row.Template, verifiedFinite))
                {
                    try {LocalItemTradeRules.ValidateState(row);}
                    catch(InvalidDataException){throw Reject(LocalPlayerMailError.NotTradable,"Player mail cannot prove this instance's attachment permission");}
                    bool deadlineOk=effectiveExpiry is null && !effectiveLifetimeRestricted && !LocalFixedExpirationPolicy.HasActiveLifetimeRestriction(verifiedFinite)
                        || LocalItemTradeRules.SupportedDeadline(baseCore,now);
                    int completed=row.Attributes.TradeState?.Completed ?? 0;
                    if(LocalItemRules.OrdinaryCore(baseCore) && deadlineOk && completed<verifiedPolicy.Limit)
                    {
                        client110FiniteTrade=true;
                        if(crossAccount)
                        {
                            var transferable=row.Attributes.TradeState is null
                                ?row with {Template=row.Template with {TradePolicy=verifiedPolicy},Attributes=row.Attributes with {TradeState=LocalItemTradeRules.NewState(row.Template with {TradePolicy=verifiedPolicy})}}
                                :row;
                            escrowSource=LocalItemTradeRules.AdvanceTransfer(transferable);
                        }
                    }
                }
                bool sealedEquipment=(definition.Rule==LocalMailAttachmentRule.Sealed
                        ||policy.AllowClient110ExtendedMail&&definition.Rule==LocalMailAttachmentRule.TradeLimit&&row.Template.InitialSealed)
                    &&SealedEquipment(row,allowFiniteTrade:policy.AllowClient110ExtendedMail);
                bool sealedFiniteAdvanced=false;
                if(sealedEquipment&&(row.Template.AccountAfterFirstTrade||row.Template.TradePolicy is not null||row.Attributes.TradeState is not null))
                {
                    var sealedPolicy=policy.TradeTemplate(input.TemplateId)?.TradePolicy??row.Template.TradePolicy;
                    if(sealedPolicy is null)
                        sealedEquipment=false;
                    else
                    {
                        try {LocalItemTradeRules.ValidateState(row);}
                        catch(InvalidDataException){throw Reject(LocalPlayerMailError.NotTradable,"Player mail cannot prove this instance's attachment permission");}
                        int completed=row.Attributes.TradeState?.Completed ?? 0;
                        if(completed<sealedPolicy.Limit)
                        {
                            sealedFiniteAdvanced=true;
                            if(crossAccount)
                            {
                                var transferable=row.Attributes.TradeState is null
                                    ?row with {Template=row.Template with {TradePolicy=sealedPolicy},Attributes=row.Attributes with {TradeState=LocalItemTradeRules.NewState(row.Template with {TradePolicy=sealedPolicy})}}
                                    :row;
                                escrowSource=LocalItemTradeRules.AdvanceTransfer(transferable);
                            }
                        }
                        else if(crossAccount||!sealedPolicy.AccountAfterTrade)
                        {
                            sealedEquipment=false;
                        }
                    }
                }
                if(!row.Detail.IsEmpty || row.Attributes.Binding!=0&&!sealedEquipment || row.Attributes.Amalgamation is not null
                    || definition.Rule is not (LocalMailAttachmentRule.Free or LocalMailAttachmentRule.Account) && !accountAfterTrade && !client110FiniteTrade && !sealedEquipment)
                    throw Reject(LocalPlayerMailError.NotTradable,"Player mail cannot prove this instance's attachment permission");
                if(crossAccount && !client110FiniteTrade && !sealedFiniteAdvanced && (row.Template.AccountAfterFirstTrade||row.Template.TradePolicy is not null||row.Attributes.TradeState is not null))
                    throw Reject(LocalPlayerMailError.NotTradable,"Player mail cannot advance a finite cross-account trade state");
                if(crossAccount && definition.Rule==LocalMailAttachmentRule.Account)
                    throw Reject(LocalPlayerMailError.AccountBound,"Account-bound attachments cannot cross account ownership");
            }
            // Splits keep the full frozen core and allocate their new identity only inside the shared transaction.
            var escrow=LocalInventorySortRules.WithoutBagSortLock(escrowSource) with {InstanceId=input.Count==row.Count?row.InstanceId:Guid.Empty,Count=input.Count};
            attachments.Add(new(LocalMailboxRules.StableId($"mail:{recipient.Id}:{key}:attachment:{attachments.Count}"),escrow));
            rows.Remove(row);if(input.Count<row.Count)rows.Add(row with {Count=row.Count-input.Count});
        }
        if(recipient.Gameplay.Mailbox.Mails.Count(m=>!m.Deleted)>=100
            || recipient.Gameplay.Mailbox.Mails.Sum(m=>!m.Deleted?Math.Max(1,m.Attachments.Count(a=>!a.Claimed)):0)+Math.Max(1,attachments.Count)>255)
            throw Reject(LocalPlayerMailError.MailboxFull,"Recipient mailbox is full");
        string fingerprint=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {Sender=sender.Id,Recipient=recipient.Id,send.Gold,send.Body,Attachments=attachments.ToImmutable()})));
        var letter=new LocalMail(mailId,key,fingerprint,sender.Name,string.Empty,send.Body,send.Gold,checked((uint)now),attachments.ToImmutable());
        var mailbox=recipient.Gameplay.Mailbox with {Mails=recipient.Gameplay.Mailbox.Mails.Add(letter)};
        LocalMailboxRules.Validate(mailbox);
        return new(LocalItemRules.WithItems(before,rows) with {Gold=before.Gold-debit},
            sender with {Gameplay=sender.Gameplay with {MailSendQuota=nextQuota}},
            recipient with {Gameplay=recipient.Gameplay with {Mailbox=mailbox}},mailId,fee,send,now,operation);
    }
    // A transferable seal is a resource permission plus a complete saved state;
    // account binding, unidentified affixes and finite trades are independent policies.
    private static bool SealedEquipment(LocalItemAsset row,bool allowFiniteTrade=false)
    {
        if(row.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)||!row.Template.InitialSealed
            ||row.Attributes.Binding!=1||row.Raw119.Length!=119||row.Raw119[13]!=1
            ||!allowFiniteTrade&&(row.Template.AccountAfterFirstTrade||row.Template.TradePolicy is not null||row.Attributes.TradeState is not null)
            ||row.Attributes.Inherited||row.Attributes.InitialAmplification
            ||row.Attributes.MagicSeal is not null||row.Attributes.Mythology is not null||row.Attributes.TitleEnchant is not null
            ||row.Attributes.Selection is not null||row.Raw119.AsSpan(60,9).IndexOfAnyExcept((byte)0)>=0
            ||System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4))!=(row.Attributes.ExpiresAt??0)
            ||LocalFixedExpirationPolicy.EffectiveResourceExpiration(row.Template) is {} end&&(row.Attributes.ExpiresAt is null||row.Attributes.ExpiresAt>end))return false;
        if(row.Attributes.Epic110Options is {} epic110 && (epic110.TransferredMask & ~0x3F)!=0)
            return false;
        // Reuse the ordinary crafting core check without changing the real deadline.
        var raw=row.Raw119.ToArray();raw.AsSpan(56,4).Clear();
        if(row.Attributes.Epic110Options is not null)raw.AsSpan(114,5).Clear();
        var plain=row with {Attributes=row.Attributes with {ExpiresAt=null,Epic110Options=null,TradeState=null},Raw119=raw.ToImmutableArray(),
            Template=row.Template with {ResourceExpiration=null,RelativeLifetimeSeconds=0,DailyDeletion=false,
                WeeklyDeletionDay=null,FatigueTimeMonthlyDeletion=false,AccountAfterFirstTrade=false,TradePolicy=null}};
        return LocalEquipmentCraftRules.Ordinary(plain);
    }
    public static bool TextFits(string? value,int bytes,int characters,bool allowGb18030=false)
    {
        if(value is null || value.Contains('\0') || value.Length>characters)return false;
        try {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);return Encoding.GetEncoding(allowGb18030?54936:936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetByteCount(value)<=bytes;}
        catch(EncoderFallbackException){return false;}
    }
    private static LocalPlayerMailRejectedException Reject(LocalPlayerMailError error,string reason)=>new(error,reason);
}

public sealed class LocalPlayerMailExecutor(ILocalPlayerMailStore store,ILocalPlayerMailPolicy policy,ICommandExecutor inner,TimeProvider? clock=null) : ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalPlayerMailCommand mail)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var assets=context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Failure(LocalPlayerMailStatus status,LocalPlayerMailError error,string? reason=null)=>new("LocalPlayerMail",new LocalPlayerMailOutcome(status,account,assets,Reason:reason,Error:error));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Failure(LocalPlayerMailStatus.LeaseLost,LocalPlayerMailError.Invalid);
        if(!LocalPlayerMailRules.CanUseMailbox(context,account,out _))
            return Failure(LocalPlayerMailStatus.Rejected,LocalPlayerMailError.InvalidPhase,"Player mail requires the selected ready town owner");
        try
        {
            var durable=await store.ReadPlayerMailContextAsync(account,token);token.ThrowIfCancellationRequested();
            var before=durable.Assets;
            if(mail is LocalPlayerMailRecipientCommand query)
                return new("LocalPlayerMail",new LocalPlayerMailOutcome(LocalPlayerMailStatus.RecipientFound,account,before,LocalPlayerMailRules.Recipient(durable.Account,query.Name,query.Mode)));
            var send=(LocalPlayerMailSendCommand)mail;
            if(send.Attachments.IsDefault || send.Attachments.Any(a=>a is null))throw new InvalidDataException("Player mail attachments are unavailable");
            // The 110CN lookup and cross-account route already treat ASCII case variants
            // as one character. Keep the original command for planning and persistence.
            string request=JsonSerializer.Serialize(policy.AllowClient110ExtendedMail && send.Recipient is { } name
                ? send with {Recipient=LocalEntryRules.NameKey(name)} : send);
            if(context.Snapshot.Get<LocalPlayerMailReplay>() is {} replay && replay.Request==request
                && replay.SenderRevision==before.Revision && replay.AccountRevision==before.AccountRevision
                && replay.Result.Account.OwnerGuid==account.OwnerGuid && replay.Result.Account.Epoch==account.Epoch
                && replay.Result.Account.Selected?.Id==account.Selected!.Id
                && durable.Account.Characters.SingleOrDefault(c=>c.Id==replay.Result.Recipient?.Id)?.Revision==replay.RecipientRevision)
                return new("LocalPlayerMail",replay.Result with {Result=LocalPlayerMailStatus.Replayed,Account=account,Assets=before,Apply=true,Replay=replay});
            long now=(clock??TimeProvider.System).GetUtcNow().ToUnixTimeSeconds();
            var plan=LocalPlayerMailRules.Plan(durable.Account,before,send,policy,now,Guid.NewGuid());
            var write=await store.PreparePlayerMailAsync(account,before,plan,token);
            try{return new("LocalPlayerMail",Prepared:new Prepared(write,account,before,plan,request));}
            catch{write.Dispose();throw;}
        }
        catch(LocalPlayerMailRejectedException ex){return Failure(LocalPlayerMailStatus.Rejected,ex.Error,ex.Message);}
        catch(LocalEntryLeaseException){return Failure(LocalPlayerMailStatus.LeaseLost,LocalPlayerMailError.Invalid);}
        catch(LocalEntryPersistenceException ex){return Failure(LocalPlayerMailStatus.PersistenceFailure,LocalPlayerMailError.PersistenceFailure,ex.Phase);}
        catch(InvalidDataException ex){return Failure(LocalPlayerMailStatus.Rejected,LocalPlayerMailError.InvalidAttachment,ex.Message);}
        catch(OverflowException){return Failure(LocalPlayerMailStatus.Rejected,LocalPlayerMailError.Invalid,"Player mail quantity or wallet overflow");}
    }
    private sealed class Prepared : IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite _write;private readonly CommandEffect _failure;private int _disposed;
        public CommandEffect Success { get; }
        public Prepared(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalPlayerMailPlan plan,string request)
        {
            _write=write;LocalPlayerMailValidation.ValidatePrepared(account,before,plan,write.ProposedAccount,write.ProposedAssets);
            var recipient=write.ProposedAccount.Characters.Single(c=>c.Id==plan.Recipient.Id);
            var result=new LocalPlayerMailOutcome(LocalPlayerMailStatus.Sent,write.ProposedAccount,write.ProposedAssets,recipient,plan.MailId,plan.Fee,Apply:true);
            var replay=new LocalPlayerMailReplay(request,write.ProposedAssets.Revision,recipient.Revision,write.ProposedAssets.AccountRevision,result);
            Success=new("LocalPlayerMail",result with {Replay=replay});
            _failure=new("LocalPlayerMail",new LocalPlayerMailOutcome(LocalPlayerMailStatus.PersistenceFailure,account,before,Reason:"Commit",Error:LocalPlayerMailError.PersistenceFailure));
        }
        public CommandEffect? Commit(){try{_write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return _failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0)_write.Dispose();}
    }
}

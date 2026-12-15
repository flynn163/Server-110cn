using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

public interface ILocalItemTemplates
{
    LocalItemTemplate? Get(uint template);
    // A matching prepared resource can classify legacy saved templates without rewriting them.
    bool IsMythology(LocalItemTemplate saved)=>Get(saved.TemplateId) is {MythologyHash:not null} prepared&&prepared.ResourceHash==saved.ResourceHash;
    // Only the matching 110 resource can opt a legacy instance into binding on wear.
    bool BindsOnWear(LocalItemTemplate saved)=>false;
    // 旧版曾把部分 `[etc]` 道具误落为材料栏 (121..176)；通过权威 PVF 模板确认其实际属于消耗品栏 (65..120)。
    bool IsConsumableBagItem(LocalItemTemplate saved)=>Get(saved.TemplateId) is {Kind:LocalItemKind.Stackable,FirstBagSlot:65,LastBagSlot:120} prepared&&prepared.ResourceHash==saved.ResourceHash;
}
public sealed record LocalMailAttachment(long ClaimId,LocalItemAsset Asset,bool Claimed=false);
public sealed record LocalMail(long MailId,string DeliveryKey,string Fingerprint,string Sender,string Title,string Body,uint Gold,uint Created,
    ImmutableArray<LocalMailAttachment> Attachments,bool Read=false,bool Saved=false,bool Deleted=false,bool GoldClaimed=false)
{
    public bool FullyClaimed=>(Gold==0 || GoldClaimed) && Attachments.All(a=>a.Claimed);
}
public sealed record LocalMailDeliveryReceipt(string Fingerprint,long MailId);
public sealed record LocalMailExpiredDiscardReceipt(long ClaimId,LocalItemAsset Source,uint DiscardedAt);
public sealed record LocalMailboxState(ImmutableArray<LocalMail> Mails,ImmutableDictionary<string,LocalMailDeliveryReceipt> DeliveryReceipts)
{
    public static LocalMailboxState Empty { get; }=new([],ImmutableDictionary<string,LocalMailDeliveryReceipt>.Empty);
    // A claim that merges an escrow instance records exactly where its quantity went.
    // Historical claimed attachments remain intact; only unclaimed assets are active owners.
    public ImmutableDictionary<long,LocalMailTransferReceipt> ClaimTransfers { get; init; }=ImmutableDictionary<long,LocalMailTransferReceipt>.Empty;
    public ImmutableDictionary<long,LocalMailExpiredDiscardReceipt> ExpiredDiscards { get; init; }=ImmutableDictionary<long,LocalMailExpiredDiscardReceipt>.Empty;
}
public sealed record LocalMailTransferTarget(Guid InstanceId,ushort Slot,uint Count);
public sealed record LocalMailTransferReceipt(long ClaimId,LocalItemAsset Source,ImmutableArray<LocalMailTransferTarget> Targets);
public sealed partial record LocalGameplayProfile
{
    public LocalMailboxState Mailbox {get;init;}=LocalMailboxState.Empty;
    partial void MaterializeReservedAssets(Func<Guid> allocate,ref LocalGameplayProfile next)
    {
        if(!Mailbox.Mails.Any(m=>m.Attachments.Any(a=>a.Asset.InstanceId==Guid.Empty)))return;
        next=next with {Mailbox=Mailbox with {Mails=Mailbox.Mails.Select(m=>m with {Attachments=m.Attachments.Select(a=>a.Asset.InstanceId==Guid.Empty
            ?a with {Asset=a.Asset with {InstanceId=allocate()}}:a).ToImmutableArray()}).ToImmutableArray()}};
    }
    partial void AppendReservedAssets(List<LocalItemAsset> assets)
    {assets.AddRange(Mailbox.Mails.SelectMany(m=>m.Attachments.Where(a=>!a.Claimed).Select(a=>a.Asset)));}
    partial void MapReservedAssets(Func<LocalItemAsset,LocalItemAsset> map,ref LocalGameplayProfile next)
    {next=next with {Mailbox=Mailbox with {Mails=Mailbox.Mails.Select(m=>m with
        {Attachments=m.Attachments.Select(a=>a.Claimed?a:a with {Asset=map(a.Asset)}).ToImmutableArray()}).ToImmutableArray()}};}
}
public sealed record LocalSystemMailDraft(string Sender,string Title,string Body,uint Gold,ImmutableArray<LocalAssetGrant> Attachments);
public sealed record LocalMailClaimPlan(LocalMailboxState Mailbox,ImmutableArray<LocalAssetGrant> Grants,long Gold,
    ImmutableArray<(long Mail,long Claim)> Claims);
public static partial class LocalMailboxRules
{
    public static (LocalMailClaimPlan Claim,LocalAssetsSnapshot Assets) ClaimIntoInventory(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,ImmutableArray<long> ids)
    {
        var claim=Claim(account.Selected!.Gameplay.Mailbox,ids);
        var next=LocalAssetMutations.PlanChange(account,before,[],[],new(Gold:claim.Gold));
        var transfers=claim.Mailbox.ClaimTransfers;
        foreach(var grant in claim.Grants)
        {
            var source=account.Selected.Gameplay.ReservedAssets().Single(a=>a.InstanceId==grant.PreserveIdentity);
            var transfer=LocalAssetMutations.PlanMailTransfer(account,next,source);
            next=transfer.Assets;
            long id=account.Selected.Gameplay.Mailbox.Mails.SelectMany(m=>m.Attachments).Single(a=>a.Asset.InstanceId==source.InstanceId && !a.Claimed).ClaimId;
            transfers=transfers.Add(id,new(id,source,transfer.Targets));
        }
        return(claim with {Mailbox=claim.Mailbox with {ClaimTransfers=transfers}},next);
    }
    public static long StableId(string key)=>(BinaryPrimitives.ReadInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(key)))&long.MaxValue) is var id && id>0?id:1;
    public static (LocalMailboxState Next,long MailId,bool Created) Deliver(ushort recipient,LocalMailboxState before,string key,LocalSystemMailDraft draft,uint created,bool allowSupportedNew=false)
    {
        if(string.IsNullOrWhiteSpace(key) || key.Length>200 || key!=key.Trim() || key.Any(char.IsControl)
            || draft.Attachments.IsDefault || draft.Attachments.Length>100)throw new InvalidDataException("System mail identity or attachment capacity is invalid");
        Text(draft.Sender,30);Text(draft.Title,512);Text(draft.Body,512);
        var frozenDraft=draft with {Attachments=draft.Attachments.Select(g=>g with
            {Raw119=g.Raw119.IsDefault?ImmutableArray.CreateRange(new byte[119]):g.Raw119,Detail=g.Detail.IsDefault?[]:g.Detail}).ToImmutableArray()};
        string fingerprint=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(frozenDraft)));
        long mailId=StableId($"mail:{recipient}:{key}");
        if(before.DeliveryReceipts.TryGetValue(key,out var receipt))
        {if(receipt.Fingerprint!=fingerprint || receipt.MailId!=mailId)throw new InvalidDataException("Delivery key already identifies a different payload");return(before,mailId,false);}
        if(before.Mails.Any(m=>m.MailId==mailId || m.DeliveryKey==key) || before.DeliveryReceipts.Any(p=>p.Value.MailId==mailId))
            throw new InvalidDataException("System mail identity collision");
        if(before.Mails.Count(m=>!m.Deleted)>=100)throw new InvalidDataException("Visible mailbox is full");
        var attachments=frozenDraft.Attachments.Select((grant,index)=>
        {
            if(!LocalItemRules.ValidTemplate(grant.Template) || grant.Count==0 || grant.Count>LocalItemRules.StackCapacity(grant.Template)
                || grant.PreserveIdentity!=Guid.Empty || grant.Attributes.Locked)
                throw new InvalidDataException("System mail requires complete supported equipment or bounded stacks");
            if(!allowSupportedNew && (!grant.Detail.IsDefaultOrEmpty
                || grant.Attributes.Reinforcement!=0 || grant.Attributes.Forge!=0 || grant.Attributes.AmplificationType!=0
                || grant.Attributes.AmplificationValue!=0 || grant.Attributes.Enchantment!=0))
                throw new InvalidDataException("System mail requires complete supported equipment or bounded stacks");
            var raw=grant.Raw119.IsDefault?ImmutableArray.CreateRange(new byte[119]):grant.Raw119;
            if(allowSupportedNew&&grant.Template.OzmaFilmVariants is {} film&&raw.Length==119&&raw[114]==0)
                raw=raw.SetItem(114,film.Option(grant.Attributes.QualitySeed));
            byte location=grant.Template.AccountCommonInventory?LocalItemRules.CommonInventoryLocation:LocalItemRules.BagLocation(grant.Template);
            ushort slot=grant.Template.AccountCommonInventory?(ushort)0:LocalItemRules.BagFirstSlot(grant.Template);
            var asset=new LocalItemAsset(Guid.Empty,grant.Template,grant.Count,location,slot,grant.Attributes,
                raw,allowSupportedNew&&!grant.Detail.IsDefault?grant.Detail:[]);
            // Odd mail is an intact dedicated instance, never an ordinary equipment conversion.
            bool odd=asset.Template.Kind==LocalItemKind.WeiyangOdd && !draft.Attachments[index].Raw119.IsDefault && CompleteOddAttachment(asset);
            bool validCore=allowSupportedNew?LocalItemRules.SupportedNew(asset)||odd:LocalItemRules.OrdinaryNew(asset)||odd;
            // OrdinaryNew verifies PVF binding/expiration and their wire bytes together.
            if(!validCore || LocalFixedExpirationPolicy.IsExpired(asset,created)
                || asset.Attributes.Durability>asset.Template.MaximumDurability
                || asset.Template.Kind!=LocalItemKind.Stackable && (asset.Count!=1 || asset.Attributes.QualitySeed is 0 or >=999999999))
                throw new InvalidDataException("System mail attachment core is invalid");
            return new LocalMailAttachment(StableId($"mail:{recipient}:{key}:attachment:{index}"),asset);
        }).ToImmutableArray();
        var identities=before.Mails.SelectMany(m=>m.Attachments.Select(a=>a.ClaimId).Append(m.MailId)).Concat(attachments.Select(a=>a.ClaimId).Append(mailId)).ToArray();
        if(identities.Distinct().Count()!=identities.Length)throw new InvalidDataException("Mail or claim identity collision");
        var mail=new LocalMail(mailId,key,fingerprint,draft.Sender,draft.Title,draft.Body,draft.Gold,created,attachments);
        var next=before with {Mails=before.Mails.Add(mail),DeliveryReceipts=before.DeliveryReceipts.Add(key,new(fingerprint,mailId))};Validate(next);return(next,mailId,true);
    }
    public static LocalMailClaimPlan Claim(LocalMailboxState before,ImmutableArray<long> ids,uint? now=null)
    {
        Batch(ids);var allowed=Project(before).ClaimToMail;
        if(ids.Any(id=>!allowed.ContainsKey(id)))throw new InvalidDataException("Mail claim is outside the published mailbox page");
        var mails=before.Mails.ToArray();var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();var claims=ImmutableArray.CreateBuilder<(long,long)>();long gold=0;
        var discards=before.ExpiredDiscards;uint at=now??checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        foreach(long id in ids)
        {
            var candidates=mails.SelectMany((mail,position)=>mail.Deleted?[]:mail.Attachments.Any(a=>!a.Claimed)
                ?mail.Attachments.Select((attachment,index)=>(mail,position,attachment:(LocalMailAttachment?)attachment,index)).Where(x=>!x.attachment!.Claimed && x.attachment.ClaimId==id)
                :mail.MailId==id?[(mail,position,(LocalMailAttachment?)null,-1)]:[]).ToArray();
            if(candidates.Length!=1)throw new InvalidDataException("Mail claim is absent, deleted or already claimed");
            var (mail,position,attachment,index)=candidates[0];if(mail.FullyClaimed)throw new InvalidDataException("Mail assets are already claimed");
            bool includesGold=index<0 || index==Enumerable.Range(0,mail.Attachments.Length).FirstOrDefault(n=>!mail.Attachments[n].Claimed,-1);
            if(attachment is not null)
            {
                var asset=attachment.Asset;if(asset.InstanceId==Guid.Empty)throw new InvalidDataException("Mail attachment has no committed identity");
                if(LocalFixedExpirationPolicy.IsExpired(asset,at))
                    discards=discards.Add(attachment.ClaimId,new(attachment.ClaimId,asset,at));
                else grants.Add(new(asset.Template,asset.Count,asset.Attributes,asset.Raw119,asset.Detail,asset.InstanceId));
                mail=mail with {Attachments=mail.Attachments.SetItem(index,attachment with {Claimed=true})};
            }
            if(includesGold && !mail.GoldClaimed){gold=checked(gold+mail.Gold);mail=mail with {GoldClaimed=true};}
            mails[position]=mail with {Read=true};claims.Add((mail.MailId,id));
        }
        return new(before with {Mails=mails.ToImmutableArray(),ExpiredDiscards=discards},grants.ToImmutable(),gold,claims.ToImmutable());
    }
    public static LocalMailboxState Change(LocalMailboxState before,ImmutableArray<long> ids,ushort state)
        =>ChangeVisible(before,ids,state);
    public static void Validate(LocalMailboxState mailbox)
    {
        if(mailbox.Mails.IsDefault || mailbox.Mails.Count(m=>!m.Deleted)>100 || mailbox.Mails.Sum(m=>!m.Deleted?Math.Max(1,m.Attachments.Count(a=>!a.Claimed)):0)>255)
            throw new InvalidDataException("Mail visible/summary capacity exceeded");
        var identities=new HashSet<long>();
        var claims=new Dictionary<long,(LocalMail Mail,LocalMailAttachment Attachment)>();
        foreach(var mail in mailbox.Mails)
        {if(mail.MailId<=0 || !identities.Add(mail.MailId) || mail.Attachments.IsDefault || mail.Deleted && !mail.FullyClaimed)throw new InvalidDataException("Mail identity/state invalid");
            Text(mail.Sender,30);Text(mail.Title,512);Text(mail.Body,512);foreach(var a in mail.Attachments)
            {
                if(a.ClaimId<=0 || !identities.Add(a.ClaimId))throw new InvalidDataException("Mail claim identity duplicated");
                claims.Add(a.ClaimId,(mail,a));
                if((LocalWeiyangAssetRules.IsWeiyang(a.Asset.Template)||a.Asset.Template.Weiyang is not null
                    ||a.Asset.Attributes.WeiyangOdd is not null||a.Asset.Attributes.WeiyangCompass is not null)
                    && !(CompleteOddAttachment(a.Asset)
                        || (mail.DeliveryKey.StartsWith("player:",StringComparison.Ordinal) || mail.DeliveryKey.StartsWith("auction:",StringComparison.Ordinal))
                            && CompletePlayerWeiyangAttachment(a.Asset)))
                    throw new InvalidDataException("Mail requires a complete supported odd attachment");
            }}
        foreach(var pair in mailbox.ClaimTransfers)
        {
            var receipt=pair.Value;var attachment=claims.GetValueOrDefault(pair.Key).Attachment;
            if(receipt.ClaimId!=pair.Key || attachment is null || !attachment.Claimed || !LocalItemRules.Same(receipt.Source,attachment.Asset)
                || receipt.Source.InstanceId==Guid.Empty || receipt.Targets.IsDefaultOrEmpty || receipt.Targets.Any(t=>t.InstanceId==Guid.Empty || t.Count==0)
                || receipt.Targets.Select(t=>t.InstanceId).Distinct().Count()!=receipt.Targets.Length
                || receipt.Targets.Sum(t=>(long)t.Count)!=receipt.Source.Count)
                throw new InvalidDataException("Saved mail transfer receipt is invalid");
        }
        foreach(var pair in mailbox.ExpiredDiscards)
        {
            var receipt=pair.Value;var (mail,attachment)=claims.GetValueOrDefault(pair.Key);
            if(receipt.ClaimId!=pair.Key || receipt.Source.InstanceId==Guid.Empty || receipt.DiscardedAt==0
                || receipt.Source.Attributes.ExpiresAt is not {} expiry || expiry>receipt.DiscardedAt
                || mail is null || !mail.Deleted && !mail.Read
                || attachment is not {Claimed:true}
                || !LocalItemRules.Same(receipt.Source,attachment.Asset) || mailbox.ClaimTransfers.ContainsKey(pair.Key))
                throw new InvalidDataException("Expired mail discard receipt is invalid");
        }
    }
    private static bool CompleteOddAttachment(LocalItemAsset asset)=>asset.Template.Kind==LocalItemKind.WeiyangOdd
        && asset.Slot==LocalWeiyangAssetRules.FirstBagSlot(asset.Template) && LocalWeiyangAssetRules.SupportedNew(asset)
        && asset.Attributes.TitleEnchant is null && asset.Attributes.Selection is null;
    private static bool CompletePlayerWeiyangAttachment(LocalItemAsset asset)=>LocalWeiyangAssetRules.IsWeiyang(asset.Template)
        && LocalWeiyangAssetRules.Position(asset) && !LocalWeiyangAssetRules.Worn(asset) && LocalWeiyangAssetRules.SupportedNew(asset)
        && asset.Attributes.TitleEnchant is null && asset.Attributes.Selection is null;
    private static void Batch(ImmutableArray<long> ids){if(ids.IsDefault || ids.Length is <1 or >100 || ids.Any(id=>id<=0) || ids.Distinct().Count()!=ids.Length)throw new InvalidDataException("Mail batch identity/count invalid");}
    private static void Text(string text,int maximum)
    {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);if(text is null || Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetByteCount(text)>maximum)throw new InvalidDataException("Mail text exceeds native capacity");}
}

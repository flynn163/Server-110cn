using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Runtime.CompilerServices;

namespace Serve100.Game;

/// <summary>A bounded projection of the existing mailbox aggregate, never a second asset owner.</summary>
public sealed record LocalMailboxPage(ImmutableArray<LocalMail> Mails,int NotLoaded,int Unread,string UnreadStamp,
    ImmutableHashSet<long> UnreadIds,ImmutableDictionary<long,long> ClaimToMail,ImmutableHashSet<long> AllowedMessages);

public static partial class LocalMailboxRules
{
    public const int OrdinaryPageSize=20,SavedMailLimit=10;
    private sealed record MailView(ImmutableDictionary<long,int> ActiveSlots,LocalMailboxPage Page);
    private static readonly ConditionalWeakTable<LocalMailboxState,MailView> Views=new();

    public static LocalMailboxPage Project(LocalMailboxState mailbox)
        =>Views.GetValue(mailbox,IndexMailbox).Page;

    private static MailView IndexMailbox(LocalMailboxState mailbox)
    {
        Validate(mailbox);
        var slots=ImmutableDictionary.CreateBuilder<long,int>();
        for(int i=0;i<mailbox.Mails.Length;i++)
            if(!mailbox.Mails[i].Deleted)slots.Add(mailbox.Mails[i].MailId,i);
        return BuildView(mailbox,slots.ToImmutable());
    }

    private static MailView BuildView(LocalMailboxState mailbox,ImmutableDictionary<long,int> slots)
    {
        var active=slots.Values.Select(index=>mailbox.Mails[index]).ToArray();
        var ordinary=active.Where(mail=>!mail.Saved).OrderBy(mail=>mail.Created).ThenBy(mail=>mail.MailId).ToArray();
        // Keep every historical saved letter reachable, including aggregates saved before the ten-letter policy.
        var mails=ordinary.Take(OrdinaryPageSize).OrderByDescending(mail=>mail.Created).ThenByDescending(mail=>mail.MailId)
            .Concat(active.Where(mail=>mail.Saved).OrderByDescending(mail=>mail.Created).ThenByDescending(mail=>mail.MailId)).ToImmutableArray();
        var claims=ImmutableDictionary.CreateBuilder<long,long>();
        foreach(var mail in mails)
        {
            var attachments=mail.Attachments.Where(attachment=>!attachment.Claimed).ToArray();
            foreach(var attachment in attachments)claims.Add(attachment.ClaimId,mail.MailId);
            if(attachments.Length==0 && mail.Gold>0 && !mail.GoldClaimed)claims.Add(mail.MailId,mail.MailId);
        }
        var unread=active.Where(mail=>!mail.Read).Select(mail=>mail.MailId).ToImmutableHashSet();
        // IDs are historical positive 63-bit hashes. Their numeric maximum is not an arrival sequence.
        var identityBytes=new byte[unread.Count*sizeof(long)];int index=0;
        foreach(long id in unread.Order())BinaryPrimitives.WriteInt64LittleEndian(identityBytes.AsSpan(index++*sizeof(long)),id);
        string stamp=unread.IsEmpty?string.Empty:Convert.ToHexString(SHA256.HashData(identityBytes));
        return new(slots,new(mails,Math.Max(0,ordinary.Length-OrdinaryPageSize),unread.Count,stamp,unread,claims.ToImmutable(),
            mails.Select(mail=>mail.MailId).ToImmutableHashSet()));
    }

    public static LocalMailboxState ChangeVisible(LocalMailboxState before,ImmutableArray<long> ids,ushort state,uint? now=null)
    {
        Batch(ids);
        if(state is not (0 or 2 or 3))throw new InvalidDataException("Unsupported mail state");
        var view=Views.GetValue(before,IndexMailbox);
        if(ids.Any(id=>!view.Page.AllowedMessages.Contains(id)))throw new InvalidDataException("Mail state identity is outside the current page");
        int saved=view.ActiveSlots.Values.Count(i=>before.Mails[i].Saved);
        ImmutableArray<LocalMail>.Builder? next=null;
        var discards=before.ExpiredDiscards;uint at=now??checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        foreach(long id in ids)
        {
            int index=view.ActiveSlots[id];var mail=before.Mails[index];
            if(state==0 && !mail.FullyClaimed)
            {
                if(mail.Gold>0 && !mail.GoldClaimed || mail.Attachments.Any(a=>!a.Claimed
                    && (LocalFixedExpirationPolicy.EffectiveExpiry(a.Asset) is not {} expiry || expiry>at)))
                    throw new InvalidDataException("Mail assets must be claimed before deletion");
                var attachments=mail.Attachments.Select(a=>
                {
                    if(a.Claimed)return a;
                    discards=discards.Add(a.ClaimId,new(a.ClaimId,a.Asset,at));
                    return a with {Claimed=true};
                }).ToImmutableArray();
                mail=mail with {Attachments=attachments};
            }
            if(state==3 && !mail.Saved && saved++>=SavedMailLimit)throw new InvalidDataException("Saved mailbox is full");
            var updated=state switch
            {
                0=>mail with {Deleted=true},
                2=>mail with {Read=true},
                _=>mail.Saved?mail:mail with {Saved=true,Read=true}
            };
            if(updated!=mail)(next??=before.Mails.ToBuilder())[index]=updated;
        }
        if(next is null)return before;
        var changed=before with {Mails=next.ToImmutable(),ExpiredDiscards=discards};
        var active=state==0?view.ActiveSlots.RemoveRange(ids):view.ActiveSlots;
        Views.Add(changed,BuildView(changed,active));
        return changed;
    }
}

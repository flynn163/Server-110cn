using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class MailboxManagementTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN B9 trade mailbox protects a suppressed weekly attachment through delete and claim",()=>Run(()=>SuppressedDiscard(false)));
        yield return("110CN B9 trade mailbox protects a suppressed fixed attachment without changing prior receipts",()=>Run(()=>SuppressedDiscard(true)));
        yield return("Mailbox oldest page keeps historical IDs saved overflow and complete unread facts",()=>Run(Page));
        yield return("Mailbox claim projection excludes text and claimed assets without rewriting identities",()=>Run(Claims));
        yield return("Mailbox save limit and visible actions preserve batch atomicity and historical saved letters",()=>Run(Management));
        yield return("Expired timed mail can be discarded with a durable exact-asset record",()=>Run(ExpiredDiscard));
        yield return("Claiming expired timed attachment retains gold and records item discard",()=>Run(ExpiredClaimGold));
        yield return("Mailbox alarms detect smaller new hashes and advance only after successful sends for the original owner",()=>Run(Alarms));
        foreach(var test in MailboxProjectionTests.Cases())yield return test;
    }
    private static Task Run(Action test){test();return Task.CompletedTask;}
    private static LocalMail Letter(int number,bool saved=false,bool read=false,uint gold=0)
        =>new((1L<<50)+number,"history-"+number,"fingerprint-"+number,"系统","标题","正文",gold,(uint)number,[],Read:read,Saved:saved);
    private static LocalMailboxState State(params LocalMail[] mails)=>new(mails.ToImmutableArray(),ImmutableDictionary<string,LocalMailDeliveryReceipt>.Empty);

    private static void Page()
    {
        var ordinary=Enumerable.Range(1,25).Select(number=>Letter(number,read:number==1)).ToArray();
        var saved=Enumerable.Range(101,12).Select(number=>Letter(number,saved:true)).ToArray();
        var before=State([..ordinary,..saved]);string original=JsonSerializer.Serialize(before);var page=LocalMailboxRules.Project(before);
        Check.Equal(32,page.Mails.Length);Check.Equal(5,page.NotLoaded);Check.Equal(36,page.Unread);
        Check.Equal(ordinary[19].MailId,page.Mails[0].MailId);Check.Equal(ordinary[0].MailId,page.Mails[19].MailId);
        Check.True(saved.All(mail=>page.AllowedMessages.Contains(mail.MailId)));
        Check.True(!page.AllowedMessages.Contains(ordinary[20].MailId));Check.True(page.UnreadIds.Contains(ordinary[24].MailId));
        Check.Equal(original,JsonSerializer.Serialize(before));Check.Equal(0,page.ClaimToMail.Count);
        Check.True(ReferenceEquals(page,LocalMailboxRules.Project(before)),"A frozen mailbox should publish one validated page");
        var reordered=LocalMailboxRules.Project(State(before.Mails.Reverse().ToArray()));Check.Equal(page.UnreadStamp,reordered.UnreadStamp);
        Check.True(page.Mails.Select(mail=>mail.MailId).SequenceEqual(reordered.Mails.Select(mail=>mail.MailId)));
        // A newly delivered hash can be numerically smaller than every old ID.
        var smaller=Letter(99) with {MailId=7,Created=200};
        var arrival=LocalMailboxRules.Project(State([..before.Mails,smaller]));Check.True(arrival.UnreadStamp!=page.UnreadStamp);
        Check.True(arrival.UnreadIds.Except(page.UnreadIds).SequenceEqual([7L]));
        var empty=LocalMailboxRules.Project(State());Check.Equal(0,empty.Unread);Check.Equal(string.Empty,empty.UnreadStamp);
    }

    private static void Claims()
    {
        var template=new LocalItemTemplate(3033,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('A',64));
        LocalMailAttachment Attachment(long id,bool claimed=false)=>new(id,new(Guid.NewGuid(),template,2,0,121,new(0,0),
            ImmutableArray.CreateRange(new byte[119]),[]),claimed);
        var first=Attachment((1L<<51)+1,true);var second=Attachment((1L<<51)+2);var third=Attachment((1L<<51)+3);
        var text=Letter(1);var gold=Letter(2,gold:5);var mixed=Letter(3,gold:7) with {Attachments=[first,second,third]};
        var claimed=Letter(4,gold:9) with {Attachments=[Attachment((1L<<51)+4,true)],GoldClaimed=true};
        var deleted=Letter(5) with {Deleted=true};var page=LocalMailboxRules.Project(State(text,gold,mixed,claimed,deleted));
        Check.Equal(3,page.ClaimToMail.Count);Check.Equal(gold.MailId,page.ClaimToMail[gold.MailId]);
        Check.Equal(mixed.MailId,page.ClaimToMail[second.ClaimId]);Check.Equal(mixed.MailId,page.ClaimToMail[third.ClaimId]);
        Check.True(!page.ClaimToMail.ContainsKey(first.ClaimId));Check.True(!page.ClaimToMail.ContainsKey(mixed.MailId));
        Check.True(!page.ClaimToMail.ContainsKey(text.MailId));Check.True(!page.ClaimToMail.ContainsKey(claimed.MailId));
        Check.True(!page.AllowedMessages.Contains(deleted.MailId));
        Check.Equal(second.Asset.InstanceId,page.Mails.Single(mail=>mail.MailId==mixed.MailId).Attachments[1].Asset.InstanceId);
    }

    private static void Management()
    {
        var before=State(Enumerable.Range(1,25).Select(number=>Letter(number)).ToArray());string original=JsonSerializer.Serialize(before);
        var ten=before.Mails.Take(10).Select(mail=>mail.MailId).ToImmutableArray();var saved=LocalMailboxRules.ChangeVisible(before,ten,3);
        Check.Equal(10,saved.Mails.Count(mail=>mail.Saved));Check.True(saved.Mails.Take(10).All(mail=>mail.Read));
        Check.True(LocalMailboxRules.Project(saved).AllowedMessages.Contains(before.Mails[24].MailId));
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ChangeVisible(saved,[before.Mails[10].MailId],3));
        Check.True(ReferenceEquals(saved,LocalMailboxRules.ChangeVisible(saved,ten,3)));
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ChangeVisible(before,before.Mails.Take(11).Select(mail=>mail.MailId).ToImmutableArray(),3));
        Check.Equal(original,JsonSerializer.Serialize(before));
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ChangeVisible(before,[before.Mails[20].MailId],2));
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ChangeVisible(before,[before.Mails[0].MailId,before.Mails[0].MailId],2));
        var oldSaved=State(Enumerable.Range(101,12).Select(number=>Letter(number,saved:true)).ToArray());
        Check.True(ReferenceEquals(oldSaved,LocalMailboxRules.ChangeVisible(oldSaved,[oldSaved.Mails[0].MailId],3)));
        var read=LocalMailboxRules.ChangeVisible(before,[before.Mails[0].MailId],2);
        Check.Equal(24,LocalMailboxRules.Project(read).Unread);Check.True(ReferenceEquals(read,LocalMailboxRules.ChangeVisible(read,[before.Mails[0].MailId],2)));
        var deleted=LocalMailboxRules.ChangeVisible(saved,[before.Mails[0].MailId],0);
        var replacement=LocalMailboxRules.ChangeVisible(deleted,[before.Mails[10].MailId],3);Check.Equal(10,replacement.Mails.Count(mail=>!mail.Deleted && mail.Saved));
        var unclaimed=State(Letter(1,gold:1));Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ChangeVisible(unclaimed,[unclaimed.Mails[0].MailId],0));
    }

    private static void SuppressedDiscard(bool fixedOnly)
    {
        bool oldAll=LocalFixedExpirationPolicy.DisableAllItemExpirations,oldFixed=LocalFixedExpirationPolicy.DisableFixedExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableAllItemExpirations=LocalFixedExpirationPolicy.DisableFixedExpirations=false;
            const uint now=1793311200;
            var template=new LocalItemTemplate(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,10,0,1,ushort.MaxValue,new string('A',64))
                {PvfGiftItem=true,ResourceExpiration=fixedOnly?now-1:null,WeeklyDeletionDay=fixedOnly?null:4};
            var grant=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.FromUnixTimeSeconds(now-8*86400));
            var asset=new LocalItemAsset(Guid.NewGuid(),template,1,0,121,grant.Attributes,grant.Raw119,[]);
            var letter=Letter(1) with {Attachments=[new LocalMailAttachment(2001,asset)]};
            var other=Letter(2);
            var before=State(letter,other);
            var receipt=LocalMailboxRules.ChangeVisible(before,[letter.MailId],0,now);
            Check.Equal(asset,receipt.ExpiredDiscards[2001].Source);
            LocalFixedExpirationPolicy.DisableFixedExpirations=true;
            if(!fixedOnly)
            {
                Check.Equal(asset,LocalMailboxRules.ChangeVisible(before,[letter.MailId],0,now).ExpiredDiscards[2001].Source);
                LocalFixedExpirationPolicy.DisableAllItemExpirations=true;
            }
            LocalMailboxRules.Validate(receipt);
            Check.True(!LocalFixedExpirationPolicy.IsExpired(asset,now));
            Check.Equal(1,LocalMailboxRules.Claim(before,[2001],now).Grants.Length);
            Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ChangeVisible(before,[other.MailId,letter.MailId],0,now));
            Check.True(before.ExpiredDiscards.IsEmpty&&before.Mails.All(mail=>!mail.Deleted));
            Check.True(LocalMailboxRules.ChangeVisible(before,[other.MailId],0,now).Mails[1].Deleted);
        }
        finally{LocalFixedExpirationPolicy.DisableFixedExpirations=oldFixed;LocalFixedExpirationPolicy.DisableAllItemExpirations=oldAll;}
    }

    private static void ExpiredDiscard()
    {
        uint now=checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var template=new LocalItemTemplate(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,10,0,1,ushort.MaxValue,new string('A',64));
        var asset=new LocalItemAsset(Guid.NewGuid(),template,1,0,121,new(0,0){ExpiresAt=now-1},
            ImmutableArray.CreateRange(new byte[119]),[]);
        var letter=Letter(1) with {Attachments=[new LocalMailAttachment(2001,asset)]};
        var before=State(letter);
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ChangeVisible(before,[letter.MailId],0,now-2));
        var discarded=LocalMailboxRules.ChangeVisible(before,[letter.MailId],0,now);
        Check.True(discarded.Mails.Single().Deleted && discarded.Mails.Single().Attachments.Single().Claimed);
        Check.Equal(asset,discarded.ExpiredDiscards[2001].Source);
        Check.Equal(now,discarded.ExpiredDiscards[2001].DiscardedAt);
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ChangeVisible(State(letter with {Gold=1}),[letter.MailId],0,now));
        Check.True(!before.Mails.Single().Attachments.Single().Claimed);
    }

    private static void ExpiredClaimGold()
    {
        uint now=checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var template=new LocalItemTemplate(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,10,0,1,ushort.MaxValue,new string('A',64));
        var asset=new LocalItemAsset(Guid.NewGuid(),template,1,0,121,new(0,0){ExpiresAt=now-1},
            ImmutableArray.CreateRange(new byte[119]),[]);
        var letter=Letter(1,gold:7) with {Attachments=[new LocalMailAttachment(2001,asset)]};
        var before=State(letter);
        Check.Equal(1,LocalMailboxRules.Claim(before,[2001],now-2).Grants.Length);
        var claim=LocalMailboxRules.Claim(before,[2001],now);
        Check.True(claim.Grants.IsEmpty);
        Check.Equal(7L,claim.Gold);
        Check.True(claim.Mailbox.Mails.Single().FullyClaimed);
        Check.Equal(asset,claim.Mailbox.ExpiredDiscards[2001].Source);
        Check.True(LocalMailboxRules.ChangeVisible(claim.Mailbox,[letter.MailId],0,now).Mails.Single().Deleted);
    }

    private static void Alarms()
    {
        var owner=Guid.NewGuid();var character=new LocalCharacter(1,0,"TEST",0,10,0,1,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new string('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Mailbox=State(Letter(1))}};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        var initial=LocalMailAlarmRules.Plan(account,null,false,false);Check.Equal(1,initial.Count);
        Check.True(LocalMailAlarmRules.CanPublish(account,null,initial));
        // A failed/unfinished send leaves the baseline null and therefore keeps the initial notification pending.
        Check.Equal(1,LocalMailAlarmRules.Plan(account,null,false,false).Count);
        var sent=initial.Next;Check.Equal<int?>(null,LocalMailAlarmRules.Plan(account,sent,false,false).Count);
        var smaller=Letter(2) with {MailId=7};var nextCharacter=character with {Revision=2,Gameplay=character.Gameplay with {Mailbox=State(Letter(1),smaller)}};
        var nextAccount=account with {Characters=[nextCharacter],Selected=nextCharacter};
        var newMail=LocalMailAlarmRules.Plan(nextAccount,sent,false,false);Check.Equal(2,newMail.Count);
        Check.True(!LocalMailAlarmRules.CanPublish(nextAccount,null,newMail));Check.True(!LocalMailAlarmRules.CanPublish(nextAccount,sent,initial));
        Check.True(!LocalMailAlarmRules.CanPublish(nextAccount with {OwnerGuid=Guid.NewGuid()},sent,newMail));
        Check.True(!LocalMailAlarmRules.CanPublish(nextAccount with {Epoch=2},sent,newMail));
        var fewerCharacter=nextCharacter with {Revision=3,Gameplay=nextCharacter.Gameplay with {Mailbox=State(Letter(1,read:true),smaller)}};
        var fewer=nextAccount with {Characters=[fewerCharacter],Selected=fewerCharacter};
        var reduction=LocalMailAlarmRules.Plan(fewer,newMail.Next,false,false);Check.Equal<int?>(null,reduction.Count);
        var readCharacter=fewerCharacter with {Revision=4,Gameplay=fewerCharacter.Gameplay with {Mailbox=State(Letter(1,read:true),smaller with {Read=true})}};
        var read=fewer with {Characters=[readCharacter],Selected=readCharacter};
        var clear=LocalMailAlarmRules.Plan(read,reduction.Next,false,false);Check.Equal(0,clear.Count);
        Check.Equal<int?>(null,LocalMailAlarmRules.Plan(read,clear.Next,false,false).Count);
        Check.Equal<int?>(null,LocalMailAlarmRules.Plan(nextAccount,sent,true,false).Count);
        Check.Equal(2,LocalMailAlarmRules.Plan(nextAccount,newMail.Next,false,true).Count);
        var other=nextCharacter with {Id=2};Check.Equal(2,LocalMailAlarmRules.Plan(nextAccount with {Characters=[other],Selected=other},newMail.Next,false,false).Count);
    }
}

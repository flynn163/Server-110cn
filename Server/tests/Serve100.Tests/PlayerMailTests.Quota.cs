using Serve100.Game;

namespace Serve100.Tests;

internal static partial class PlayerMailTests
{
    private static readonly long QuotaBoundary = new DateTimeOffset(2026,1,1,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
    private static LocalPlayerMailSendCommand MoneyLetter(uint gold)
        => new(1,"MailReceiver",gold,[],"quota");

    private static void ExpectDailyLimit(Func<LocalPlayerMailPlan> plan)
    {
        try { plan(); }
        catch(LocalPlayerMailRejectedException ex)
        {
            Check.Equal(LocalPlayerMailError.DailyGoldLimit,ex.Error);
            return;
        }
        throw new InvalidOperationException("Mail spent gold outside the committed day's allowance");
    }

    private static async Task QuotaBackwardGold()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var f=await New(lease);
        var sent=await SendCommit(f.Store,f.Account,f.Assets,f.Policy,MoneyLetter(250000),QuotaBoundary);
        var receiver=sent.Account.Characters[1];
        var remote=new LocalAccountSnapshot("cloud:945",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[receiver],receiver);
        ExpectDailyLimit(()=>LocalPlayerMailRules.PlanToRecipient(sent.Account,sent.Assets,remote,receiver.Id,
            MoneyLetter(1),f.Policy,QuotaBoundary-1,Guid.NewGuid()));
        ExpectDailyLimit(()=>LocalPlayerMailRules.Plan(sent.Account,sent.Assets,MoneyLetter(1),
            f.Policy,QuotaBoundary-1,Guid.NewGuid()));
        var saved=await f.Store.ReadLocalEntryAsync(sent.Account.OwnerGuid,sent.Account.Epoch,default);
        Check.Equal(1,saved.Characters[1].Gameplay.Mailbox.Mails.Length);
        Check.Equal(sent.Assets.Gold,(await f.Store.ReadAssetsAsync(saved,default)).Gold);
    }

    private static async Task QuotaBackwardLetter()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var f=await New(lease);
        var full=await SendCommit(f.Store,f.Account,f.Assets,f.Policy,MoneyLetter(250000),QuotaBoundary);
        var text=await SendCommit(f.Store,full.Account,full.Assets,f.Policy,MoneyLetter(0),QuotaBoundary-1);
        var item=await SendCommit(f.Store,text.Account,text.Assets,f.Policy,Send(text.Assets,1,0),QuotaBoundary-2);
        Check.Equal(full.Assets.Gold-1100,item.Assets.Gold);
        Check.Equal(9u,item.Assets.Items.Single().Count);
        await database.Factory.ClearPoolAsync();
        var cold=OpenStore(lease,f.Policy);
        var saved=await cold.ReadLocalEntryAsync(item.Account.OwnerGuid,item.Account.Epoch,default);
        Check.Equal(new LocalMailSendQuota(20260101,250000),saved.Selected!.Gameplay.MailSendQuota);
        Check.Equal(3,saved.Characters[1].Gameplay.Mailbox.Mails.Length);
        var after=await cold.ReadAssetsAsync(saved,default);
        ExpectDailyLimit(()=>LocalPlayerMailRules.Plan(saved,after,MoneyLetter(1),f.Policy,QuotaBoundary,Guid.NewGuid()));
    }

    private static async Task QuotaStalePlan()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var f=await New(lease);
        var current=await SendCommit(f.Store,f.Account,f.Assets,f.Policy,MoneyLetter(500),QuotaBoundary);
        // Simulate an old writer which cleared the counter when the date decreased.
        var plan=LocalPlayerMailRules.Plan(current.Account,current.Assets,MoneyLetter(0),f.Policy,QuotaBoundary-1,Guid.NewGuid());
        var stale=plan with { Sender=plan.Sender with { Gameplay=plan.Sender.Gameplay with { MailSendQuota=new(20251231,0) } } };
        Check.Throws<InvalidDataException>(()=>LocalPlayerMailValidation.ValidatePlan(current.Account,current.Assets,stale));
        await Check.ThrowsAsync<InvalidDataException>(async ()=>
        {
            using var write=await f.Store.PreparePlayerMailAsync(current.Account,current.Assets,stale,default);
        });
        var saved=await f.Store.ReadLocalEntryAsync(current.Account.OwnerGuid,current.Account.Epoch,default);
        Check.Equal(new LocalMailSendQuota(20260101,500),saved.Selected!.Gameplay.MailSendQuota);
        Check.Equal(1,saved.Characters[1].Gameplay.Mailbox.Mails.Length);
    }

    private static async Task QuotaForward()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var f=await New(lease);
        var yesterday=await SendCommit(f.Store,f.Account,f.Assets,f.Policy,MoneyLetter(250000),QuotaBoundary-1);
        Check.Equal(new LocalMailSendQuota(20251231,250000),yesterday.Account.Selected!.Gameplay.MailSendQuota);
        var today=await SendCommit(f.Store,yesterday.Account,yesterday.Assets,f.Policy,MoneyLetter(249999),QuotaBoundary);
        var last=await SendCommit(f.Store,today.Account,today.Assets,f.Policy,MoneyLetter(1),QuotaBoundary+1);
        Check.Equal(new LocalMailSendQuota(20260101,250000),last.Account.Selected!.Gameplay.MailSendQuota);
        ExpectDailyLimit(()=>LocalPlayerMailRules.Plan(last.Account,last.Assets,MoneyLetter(1),f.Policy,QuotaBoundary+2,Guid.NewGuid()));
    }
}

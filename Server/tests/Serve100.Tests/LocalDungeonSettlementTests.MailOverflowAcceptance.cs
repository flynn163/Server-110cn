using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private static async Task AutomaticOverflowMailAcceptance()
    {
        var reward = PaidItem();
        var frozen = new LocalDungeonCardRewardPlan("SyntheticFreeGold/v1",new('C',64),37,[reward]);
        foreach (var (full,mailboxFull) in new[]{(false,false),(true,false),(true,true)})
        {
            var clock = new CardClock();
            await using var f = await Seed(mailboxFull ? "card-mail-regression-mailbox-full" : full ? "card-mail-regression-full" : "card-mail-regression-space");
            await Kill(f,402); await Kill(f,403); await Execute(f,Boss(),timeProvider:clock);
            await Execute(f,Play(),rewards:new CardRewards(frozen:frozen),timeProvider:clock);
            await Execute(f,new LocalDungeonCardLayoutCommand(),timeProvider:clock);
            if (full)
            {
                int capacity = LocalItemRules.BagLastSlot(reward.Template,f.Assets)-reward.Template.FirstBagSlot+1;
                var fill = Enumerable.Repeat(new LocalAssetGrant(reward.Template,1,reward.Attributes,reward.Raw119,reward.Detail),
                    capacity).ToImmutableArray();
                await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],fill,new()));
                Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Free(),timeProvider:clock)).Result);
                Check.Equal(0,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
            }
            if(mailboxFull)
            {
                var ch=f.Account.Selected!;
                var mail=ch.Gameplay.Mailbox;
                for(int i=0;i<100;i++)
                    mail=LocalMailboxRules.Deliver(ch.Id,mail,$"full-mailbox-fixture:{i}",
                        new LocalSystemMailDraft("System","Fixture","Fixture",1,[]),1).Next;
                var next=ch with {Gameplay=ch.Gameplay with {Mailbox=mail}};
                var assets=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new());
                using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,next,assets,default);
                write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
            }
            long oldCount=f.Assets.Items.Where(i=>i.Template.TemplateId==reward.Template.TemplateId).Sum(i=>(long)i.Count);
            var auto=new LocalDungeonCardTimeoutCommand(f.Run.RunId,f.Settlement!.FreeCardOpenedAt!.Value){Client110Bridge=true};
            clock.Tick=3999;
            Check.Equal(LocalDungeonSettlementStatus.CardTimeoutSkipped,(await Execute(f,auto,timeProvider:clock)).Result);
            clock.Tick=4000;
            if(mailboxFull)
            {
                long blockedRevision=f.Assets.Revision;
                Check.Equal(LocalDungeonSettlementStatus.CardTimeoutBlocked,(await Execute(f,auto,timeProvider:clock)).Result);
                Check.Equal(blockedRevision,f.Assets.Revision);
                Check.Equal(0L,f.Assets.Gold);
                Check.Equal(100,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
                Check.True(!f.Settlement!.EmptyCardRevealed);
                Check.Equal(LocalDungeonSettlementStatus.CardTimeoutSkipped,(await Execute(f,auto,timeProvider:clock)).Result);
                var one=f.Assets.Items.First(i=>i.Template.TemplateId==reward.Template.TemplateId);
                await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[new(one.InstanceId,1,one)],[],new()));
                Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,Free(),timeProvider:clock)).Result);
                Check.Equal(37L,f.Assets.Gold);
                Check.Equal(100,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
                continue;
            }
            Check.Equal(LocalDungeonSettlementStatus.FreeCard,(await Execute(f,auto,timeProvider:clock)).Result);
            Check.Equal(37L,f.Assets.Gold);
            Check.Equal(oldCount+(full?0:1),f.Assets.Items.Where(i=>i.Template.TemplateId==reward.Template.TemplateId).Sum(i=>(long)i.Count));
            var mails=f.Account.Selected!.Gameplay.Mailbox.Mails;
            Check.Equal(full?1:0,mails.Length);
            if(full)
            {
                var attachment=mails.Single().Attachments.Single();
                Check.Equal(reward.Template.TemplateId,attachment.Asset.Template.TemplateId);
                Check.Equal(1u,attachment.Asset.Count);
                Check.True(attachment.Asset.InstanceId!=Guid.Empty);
            }
            var revision=f.Assets.Revision;
            await Execute(f,auto,timeProvider:clock);
            await Execute(f,Free(),timeProvider:clock);
            Check.Equal(revision,f.Assets.Revision);
            Check.Equal(37L,f.Assets.Gold);
            Check.Equal(full?1:0,f.Account.Selected!.Gameplay.Mailbox.Mails.Length);
        }
    }
}

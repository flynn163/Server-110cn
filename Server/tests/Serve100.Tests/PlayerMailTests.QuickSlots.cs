using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class PlayerMailTests
{
    private static LocalItemTemplate Consumable => Stack with {TemplateId=130,FirstBagSlot=65,LastBagSlot=120};

    private static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalMailAttachment Attachment)
        QuickMail(LocalItemTemplate template,uint count)
    {
        var delivery=LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"quick-mail",
            new("System","Reward","",5,[new(template,count,new(0,0))]),1);
        var mail=delivery.Next.Mails.Single();
        var pending=mail.Attachments.Single();
        var attachment=pending with {Asset=pending.Asset with {InstanceId=Guid.NewGuid()}};
        var mailbox=delivery.Next with {Mails=[mail with {Attachments=[attachment]}]};
        var character=new LocalCharacter(1,0,"MailQuick",0,5,0,0,new(ImmutableDictionary<string,long>.Empty),
            38,0,0,0,0,0,template.ResourceHash){Gameplay=LocalGameplayProfile.Empty with {Mailbox=mailbox}};
        var owner=Guid.NewGuid();
        return(new("local",owner,1,LocalEntryPhase.TownReady,[character],character),
            new(owner,1,1,0,[]){BagExpansion=0},attachment);
    }

    private static Task QuickSlotRemainder()
    {
        var (account,assets,source)=QuickMail(Consumable,6);
        var quick=source.Asset with {InstanceId=Guid.NewGuid(),Slot=3,Count=9};
        var bag=source.Asset with {InstanceId=Guid.NewGuid(),Slot=70,Count=8};
        var before=assets with {Items=[bag,quick]};
        var (claim,after)=LocalMailboxRules.ClaimIntoInventory(account,before,[source.ClaimId]);
        var receipt=claim.Mailbox.ClaimTransfers[source.ClaimId];
        Check.True(receipt.Targets.SequenceEqual(new LocalMailTransferTarget[]
            {new(quick.InstanceId,3,1),new(bag.InstanceId,70,2),new(source.Asset.InstanceId,4,3)}));
        Check.Equal(10u,after.Items.Single(row=>row.InstanceId==quick.InstanceId).Count);
        Check.Equal(10u,after.Items.Single(row=>row.InstanceId==bag.InstanceId).Count);
        Check.True(LocalItemRules.Same(source.Asset with {Slot=4,Count=3},
            after.Items.Single(row=>row.InstanceId==source.Asset.InstanceId)));
        var selected=account.Selected!;
        var next=selected with {Gameplay=selected.Gameplay with {Mailbox=claim.Mailbox}};
        LocalAssetsRules.ValidateGameplayPlan(account,before,next,after);
        var forged=receipt with {Targets=receipt.Targets.SetItem(2,receipt.Targets[2] with {Slot=65})};
        var bad=claim.Mailbox with {ClaimTransfers=claim.Mailbox.ClaimTransfers.SetItem(source.ClaimId,forged)};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,before,
            next with {Gameplay=next.Gameplay with {Mailbox=bad}},after));
        return Task.CompletedTask;
    }

    private static Task QuickSlotCapacity()
    {
        var (account,assets,source)=QuickMail(Consumable,2);
        var full=assets with {Items=Enumerable.Range(3,6).Concat(Enumerable.Range(65,32))
            .Select(slot=>source.Asset with {InstanceId=Guid.NewGuid(),Slot=(ushort)slot,Count=10}).ToImmutableArray()};
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ClaimIntoInventory(account,full,[source.ClaimId]));
        Check.True(!account.Selected!.Gameplay.Mailbox.Mails.Single().FullyClaimed);
        Check.True(account.Selected.Gameplay.Mailbox.ClaimTransfers.IsEmpty);
        Check.Equal(0L,full.Gold);
        foreach(ushort free in new ushort[]{8,68})
        {
            var before=full with {Items=full.Items.Where(row=>row.Slot!=free).ToImmutableArray()};
            var (claim,after)=LocalMailboxRules.ClaimIntoInventory(account,before,[source.ClaimId]);
            Check.Equal(free,after.Items.Single(row=>row.InstanceId==source.Asset.InstanceId).Slot);
            Check.Equal(new LocalMailTransferTarget(source.Asset.InstanceId,free,2),
                claim.Mailbox.ClaimTransfers[source.ClaimId].Targets.Single());
            Check.Equal(5L,after.Gold);
            Check.True(claim.Mailbox.Mails.Single().FullyClaimed);
        }
        return Task.CompletedTask;
    }

    private static Task QuickSlotIsolation()
    {
        foreach(var (template,location,slot) in new (LocalItemTemplate,byte,ushort)[]
        {
            (Stack,0,121),(Stack with {TemplateId=3033},0,363),(Stack with {AccountCommonInventory=true},45,0),
            (Stack with {TemplateId=10341835,AccountMaterialInventory=true},44,24),
            (Stack with {FirstBagSlot=216,LastBagSlot=271,PetConsumable=true},7,216)
        })
        {
            var (account,before,source)=QuickMail(template,1);
            var (_,after)=LocalMailboxRules.ClaimIntoInventory(account,before,[source.ClaimId]);
            Check.True(LocalItemRules.Same(source.Asset with {Location=location,Slot=slot},after.Items.Single()));
            if(template!=Stack)continue;
            var full=before with {Items=Enumerable.Range(121,32)
                .Select(n=>source.Asset with {InstanceId=Guid.NewGuid(),Slot=(ushort)n,Count=10}).ToImmutableArray()};
            Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ClaimIntoInventory(account,full,[source.ClaimId]));
        }
        return Task.CompletedTask;
    }

    private static async Task QuickSlotColdRead()
    {
        await using var database=await MySqlTestDatabase.CreateAsync();
        await using var lease=await MySqlLocalEntryTests.Activate(database);
        var (store,account,assets,policy)=await New(lease);
        var selected=account.Selected!;
        var delivery=LocalMailboxRules.Deliver(selected.Id,selected.Gameplay.Mailbox,"quick-cold",
            new("System","Reward","",0,[new(Consumable,6,new(0,0))]),1);
        var seeded=LocalAssetsRules.PlanGrant(account,assets,new LocalAssetGrant(Consumable,8,new(0,0)));
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,
            selected with {Gameplay=selected.Gameplay with {Mailbox=delivery.Next}},seeded,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        var initial=assets.Items.Single(row=>row.Slot==3);
        var attachment=account.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single();
        var (claim,after)=LocalMailboxRules.ClaimIntoInventory(account,assets,[attachment.ClaimId]);
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,
            account.Selected with {Gameplay=account.Selected.Gameplay with {Mailbox=claim.Mailbox}},after,default))
        {write.Commit();account=write.ProposedAccount;}
        var cold=OpenStore(lease,policy);
        var saved=await cold.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var inventory=await cold.ReadAssetsAsync(saved,default);
        var receipt=saved.Selected!.Gameplay.Mailbox.ClaimTransfers[attachment.ClaimId];
        Check.True(receipt.Targets.SequenceEqual(new LocalMailTransferTarget[]
            {new(initial.InstanceId,3,2),new(attachment.Asset.InstanceId,4,4)}));
        Check.True(LocalItemRules.Same(initial with {Count=10},inventory.Items.Single(row=>row.Slot==3)));
        Check.True(LocalItemRules.Same(attachment.Asset with {Count=4,Slot=4},inventory.Items.Single(row=>row.Slot==4)));
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.ClaimIntoInventory(saved,inventory,[attachment.ClaimId]));
    }
}

using Serve100.Game;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private const uint GiftUseOuter=970001,GiftUseEgg=970002,GiftUsePet=970003,GiftUseInner=970004,
        GiftUseAvatar=970005,GiftUseDisabledAvatar=970006,GiftUseUnrelatedAvatar=970007,GiftUseUnsupportedEgg=970008,GiftUseOnDemand=970009;

    private static string GiftUseBox(string kind,string rows)=>
        "[stackable type]\n`[booster selection]` 0\n[attach type]\n`[account]`\n[minimum level]\n1\n"
        +"[usable job]\n`[all]`\n[stack limit]\n10\n[booster category num]\n1 1\n[booster selection num]\n1\n"
        +"[booster select category]\n0 0\n["+kind+"]\n"+rows+"\n[/"+kind+"]\n[/booster select category]\n";

    private static Task GiftOnlyHatchPreparation()
    {
        foreach(bool prepareBeforeGifts in new[]{false,true})
        {
            var commerce=CommerceTests.FixtureCatalog(change:(texts,indices)=>
            {
                texts["stackable/gift-use-outer.stk"]=GiftUseBox("etc","970004 1");
                texts["stackable/gift-use-inner.stk"]=GiftUseBox("etc","970002 1\n970008 1");
                var stackable=(Dictionary<long,string>)indices["stackable"];
                stackable[GiftUseOuter]="stackable/gift-use-outer.stk";stackable[GiftUseInner]="stackable/gift-use-inner.stk";
                const string egg="[name]\n`Egg`\n[equipment type]\n`[creature]` 0\n[sub type]\n1\n[attach type]\n`[sealing trade]`\n";
                texts["equipment/gift-use-egg.equ"]=egg+"[output index]\n970003\n";
                texts["equipment/gift-use-unsupported-egg.equ"]=egg;
                texts["equipment/gift-use-pet.equ"]="[name]\n`Pet`\n[equipment type]\n`[creature]` 0\n[sub type]\n0\n[attach type]\n`[trade]`\n";
                var equipment=(Dictionary<long,string>)indices["equipment"];
                equipment[GiftUseEgg]="equipment/gift-use-egg.equ";equipment[GiftUsePet]="equipment/gift-use-pet.equ";
                equipment[GiftUseUnsupportedEgg]="equipment/gift-use-unsupported-egg.equ";
            });
            // Get resolves a known egg on demand. Compare bulk preparation counts without priming its cache.
            int? before=prepareBeforeGifts?commerce.PreparePetHatches([]):null;
            commerce.PrepareGiftBoxes([GiftUseOuter]);
            Check.True(commerce.FindGiftBox(GiftUseOuter) is not null);
            var rewards=commerce.FindGiftBox(GiftUseInner)!.Categories.Single().Rewards;
            Check.True(rewards.Single(reward=>reward.TemplateId==GiftUseEgg).SpecialProduct is {Template.Kind:LocalSpecialItemKind.Pet});
            Check.True(!commerce.GiftTemplateIds.Contains(GiftUseEgg),"Special gifts must not become ordinary item roots");
            int prepared=commerce.PreparePetHatches([]);
            if(before is int count)Check.Equal(count+1,prepared);
            Check.Equal(GiftUsePet,commerce.PetHatches.Get(GiftUseEgg)!.Pet.TemplateId);
            Check.True(commerce.PetHatches.Get(GiftUseUnsupportedEgg) is null);
            Check.Equal(prepared,commerce.PreparePetHatches([]));
            Check.Equal(GiftUsePet,commerce.PetHatches.Get(GiftUseEgg)!.Pet.TemplateId);
        }
        return Task.CompletedTask;
    }

    private static Task GiftOnlyOnDemandPreparation()
    {
        var commerce=CommerceTests.FixtureCatalog(change:(texts,indices)=>
        {
            texts["stackable/gift-use-ondemand.stk"]=GiftUseBox("etc","970004 1\n970008 1");
            ((Dictionary<long,string>)indices["stackable"])[GiftUseOnDemand]="stackable/gift-use-ondemand.stk";
        });
        Check.True(commerce.FindGiftBox(GiftUseOnDemand) is null);
        var gift=commerce.EnsureGiftBox(GiftUseOnDemand);
        Check.True(gift is not null,commerce.GiftBoxUnavailableReasons.GetValueOrDefault(GiftUseOnDemand)??"available");
        Check.True(commerce.FindGiftBox(GiftUseOnDemand) is not null);
        Check.True(ReferenceEquals(gift,commerce.EnsureGiftBox(GiftUseOnDemand)));
        // An unindexed row keeps its recorded failure reason and is not reparsed.
        Check.True(commerce.EnsureGiftBox(970010) is null);
        Check.True(commerce.GiftBoxUnavailableReasons.ContainsKey(970010));
        Check.True(commerce.EnsureGiftBox(970010) is null);
        return Task.CompletedTask;
    }

    private static Task GiftOnlyDyePreparation()
    {
        foreach(bool prepareBeforeGifts in new[]{false,true})
        {
            var commerce=CommerceTests.FixtureCatalog(change:(texts,indices)=>
            {
                texts["stackable/gift-use-avatar.stk"]=GiftUseBox("avatar","970005 1 3 0\n970006 1 3 0");
                ((Dictionary<long,string>)indices["stackable"])[GiftUseOuter]="stackable/gift-use-avatar.stk";
                const string avatar="[equipment type]\n`[hat avatar]` 0\n[attach type]\n`[trade]`\n[grade]\n2\n"
                    +"[avatar type select]\n7 0 0 0 0 0 0\n30 0 0 0 0 0 0\n0 0 0 0 0 0 0\n[/avatar type select]\n";
                texts["equipment/gift-use-avatar.equ"]=avatar+"[enable dye]\n1 0\n";
                texts["equipment/gift-use-disabled-avatar.equ"]=avatar+"[enable dye]\n0 0\n";
                texts["equipment/gift-use-unrelated-avatar.equ"]=avatar+"[enable dye]\n1 0\n";
                var equipment=(Dictionary<long,string>)indices["equipment"];
                equipment[GiftUseAvatar]="equipment/gift-use-avatar.equ";equipment[GiftUseDisabledAvatar]="equipment/gift-use-disabled-avatar.equ";
                equipment[GiftUseUnrelatedAvatar]="equipment/gift-use-unrelated-avatar.equ";
            });
            if(prepareBeforeGifts){commerce.PrepareDyes([]);Check.True(commerce.AvatarDyes.GetTarget(GiftUseAvatar) is null);}
            commerce.PrepareGiftBoxes([GiftUseOuter]);
            Check.True(commerce.FindGiftBox(GiftUseOuter)!.Categories.Single().Rewards.All(reward=>reward.SpecialProduct is {Template.Kind:LocalSpecialItemKind.Avatar}));
            Check.True(!commerce.GiftTemplateIds.Contains(GiftUseAvatar),"Special gifts must retain their own acquisition owner");
            commerce.PrepareDyes([]);
            Check.True(commerce.AvatarDyes.GetTarget(GiftUseAvatar) is {Enabled:true,Grade:2});
            Check.True(commerce.AvatarDyes.GetTarget(GiftUseDisabledAvatar) is {Enabled:false});
            Check.True(commerce.AvatarDyes.GetTarget(GiftUseUnrelatedAvatar) is null);
            commerce.PrepareDyes([]);
            Check.True(commerce.AvatarDyes.GetTarget(GiftUseAvatar) is {Enabled:true});
        }
        return Task.CompletedTask;
    }
}

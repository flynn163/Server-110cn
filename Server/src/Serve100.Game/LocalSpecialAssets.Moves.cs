using System.Collections.Immutable;

namespace Serve100.Game;

public static class LocalSpecialMoveRules
{
    public static bool IsSpecialRoute(LocalAssetMove move)=>move.SourceList is 1 or 46 || move.DestinationList is 1 or 46
        || move.SourceList==7 && move.SourceSlot<LocalItemRules.FirstPetConsumableSlot
        || move.DestinationList==7 && move.DestinationSlot<LocalItemRules.FirstPetConsumableSlot
        || move.SourceList is 3 or 17 && move.SourceSlot is <=11 or >=26 and <=29 or 33
        || move.DestinationList is 3 or 17 && move.DestinationSlot is <=11 or >=26 and <=29 or 33
        || move.SourceList==3&&move.SourceSlot is >=34 and <=36
        || move.DestinationList==3&&move.DestinationSlot is >=34 and <=36;
    public static (LocalGameplayProfile Next,LocalAssetMoveResult Result) Plan(LocalAccountSnapshot account,LocalGameplayProfile profile,LocalAssetMove request,bool allowPremium=true)
    {
        LocalSpecialAssetsRules.Validate(profile.SpecialAssets);
        if(request.Count>1 || request.ActorIndex!=uint.MaxValue || request.State0!=0 || request.State1!=0 || request.DestinationStack>1)
            throw new InvalidDataException("Unsupported special move count, actor or state");
        LocalSpecialItemKind kind;
        if(request.SourceList==1 || request.DestinationList==1
            ||request.SourceList is 3 or 17&&request.SourceSlot<=11
            ||request.DestinationList is 3 or 17&&request.DestinationSlot<=11)kind=LocalSpecialItemKind.Avatar;
        else if(request.SourceList==3 && request.SourceSlot is 26 or 33 || request.DestinationList==3 && request.DestinationSlot is 26 or 33
            || request.SourceList==7 && request.DestinationList==7 && request.SourceSlot<=159 && request.DestinationSlot<=159)
            kind=LocalSpecialItemKind.Pet;
        else if(request.SourceList==46&&request.DestinationList==46&&profile.SpecialAssets.Items
            .Where(r=>r.Location==46&&(r.Slot==request.SourceSlot||r.Slot==request.DestinationSlot)).Any(r=>r.Template.Kind==LocalSpecialItemKind.RuneStone))
            kind=LocalSpecialItemKind.RuneStone;
        else if(request.SourceList==46||request.DestinationList==46
            ||request.SourceList==3&&request.SourceSlot is >=34 and <=36
            ||request.DestinationList==3&&request.DestinationSlot is >=34 and <=36)kind=LocalSpecialItemKind.RuneTotem;
        else kind=LocalSpecialItemKind.PetArtifact;
        var bag=LocalSpecialAssetsRules.Bag(kind,profile.SpecialAssets.AvatarExpansion);byte sourceList=request.SourceList==17 && kind==LocalSpecialItemKind.Avatar?(byte)3:request.SourceList;
        byte destinationList=request.DestinationList==17 && kind==LocalSpecialItemKind.Avatar?(byte)3:request.DestinationList;
        bool bagOnly=sourceList==bag.List && destinationList==bag.List;
        bool sourceWorn=sourceList==3 && destinationList==bag.List,destinationWorn=sourceList==bag.List && destinationList==3;
        bool petWorn=kind==LocalSpecialItemKind.Pet && sourceList==3 && destinationList==3
            && request.SourceSlot is 26 or 33 && request.DestinationSlot is 26 or 33 && request.SourceSlot!=request.DestinationSlot;
        bool auraWorn=kind==LocalSpecialItemKind.Avatar&&sourceList==3&&destinationList==3
            &&request.SourceSlot is 9 or 11&&request.DestinationSlot is 9 or 11&&request.SourceSlot!=request.DestinationSlot;
        bool runeWorn=kind==LocalSpecialItemKind.RuneTotem&&sourceList==3&&destinationList==3
            &&request.SourceSlot is >=34 and <=36&&request.DestinationSlot is >=34 and <=36&&request.SourceSlot!=request.DestinationSlot;
        if(!bagOnly && !sourceWorn && !destinationWorn && !petWorn&&!auraWorn&&!runeWorn)throw new InvalidDataException("Special ownership route is unsupported");
        ushort sourceSlot=request.SourceSlot,destinationSlot=request.DestinationSlot;
        var rows=profile.SpecialAssets.Items.ToList();
        if(bagOnly)
        {
            if(sourceSlot<bag.First || sourceSlot>bag.Last || destinationSlot<bag.First || destinationSlot>bag.Last || sourceSlot==destinationSlot)
                throw new InvalidDataException("Special bag endpoints are invalid");
        }
        else if(!petWorn&&!auraWorn&&!runeWorn)
        {
            ushort worn=sourceWorn?sourceSlot:destinationSlot;
            if(!(kind==LocalSpecialItemKind.Avatar?worn<=11:kind==LocalSpecialItemKind.Pet?worn is 26 or 33:
                kind==LocalSpecialItemKind.RuneTotem?worn is >=34 and <=36:worn is >=27 and <=29))
                throw new InvalidDataException("Special worn endpoint is invalid");
            ushort bagSlot=sourceWorn?destinationSlot:sourceSlot;
            if(bagSlot==ushort.MaxValue)
            {
                if(rows.All(r=>r.Location!=3 || r.Slot!=worn) || (sourceWorn?request.DestinationTemplate:request.SourceTemplate)!=0)
                    throw new InvalidDataException("Automatic special bag endpoint has no equipped instance");
                int free=Enumerable.Range(bag.First,bag.Last-bag.First+1).FirstOrDefault(n=>rows.All(r=>r.Location!=bag.List || r.Slot!=n),-1);
                if(free<0)throw new InvalidDataException("Special bag is full");bagSlot=(ushort)free;
                if(sourceWorn)destinationSlot=bagSlot;else sourceSlot=bagSlot;
            }
            if(bagSlot<bag.First || bagSlot>bag.Last)throw new InvalidDataException("Special bag endpoint is outside its category");
        }
        var source=rows.SingleOrDefault(r=>r.Location==sourceList && r.Slot==sourceSlot);
        var target=rows.SingleOrDefault(r=>r.Location==destinationList && r.Slot==destinationSlot);
        if(source is null && target is null || source is null && bagOnly && request.Count!=0
            || (source?.Template.TemplateId??0)!=request.SourceTemplate || (target?.Template.TemplateId??0)!=request.DestinationTemplate
            || source is not null && source.Template.Kind!=kind || target is not null && target.Template.Kind!=kind)
            throw new InvalidDataException("Special move does not match complete current endpoint instances");
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        void Check(LocalSpecialAsset row,byte list,ushort slot)
        {
            bool removingAvatar=row.Avatar is not null && row.Location==3 && list==bag.List;
            if(row.Attributes.Locked && !(request.Client110WearMove && kind==LocalSpecialItemKind.Avatar) || !removingAvatar && row.Attributes.ExpiresAt is {} expiry && expiry<=now)
                throw new InvalidDataException("Special source is locked or expired");
            if(list==3&&slot==11&&row.Template.Kind==LocalSpecialItemKind.Avatar&&!profile.AuraSkinUnlocked)throw new InvalidDataException("Aura skin slot is not unlocked");
            if(list==3&&slot==33&&!profile.PetSkinUnlocked)throw new InvalidDataException("Pet skin slot is not unlocked");
            if(list==3&&row.Template.Rune is {} rune&&(rune.Job!=account.Selected!.Job
                ||rune.GrowType!=(profile.Progression.GrowType&15)||account.Selected.Level<row.Template.MinimumLevel))
                throw new InvalidDataException("Talisman does not match the wearer's level or profession");
            if(list==3 && (!LocalSpecialAssetsRules.FitsWornSlot(row.Template,slot) || !LocalPremiumRules.AllowsLevel(account,row.Template.MinimumLevel,row.Template.Kind==LocalSpecialItemKind.Avatar,DateTimeOffset.FromUnixTimeSeconds(now),allowPremium)
                || !LocalItemRules.PermitsJob(row.Template.UsableJobs,account.Selected!.Job)))throw new InvalidDataException("Special instance does not fit the current wearer or endpoint");
        }
        if(source is not null){Check(source,destinationList,destinationSlot);rows[rows.IndexOf(source)]=source with {Location=destinationList,Slot=destinationSlot};}
        if(target is not null){Check(target,sourceList,sourceSlot);rows[rows.IndexOf(target)]=target with {Location=sourceList,Slot=sourceSlot};}
        if(kind==LocalSpecialItemKind.RuneTotem)
        {
            var removed=source?.Location==3&&(destinationList==bag.List||target is null)?source:
                target?.Location==3&&(sourceList==bag.List||source is null)?target:null;
            if(removed is not null&&!LocalRuneStoneRules.TryReturnSocketedRunes(rows,removed.Slot,now))
                throw new InvalidDataException("Cannot return the socketed runes: check rune bag capacity, locks and expiration");
        }
        var next=profile with {SpecialAssets=profile.SpecialAssets with {Items=rows.ToImmutableArray()}};
        LocalSpecialAssetsRules.ValidateSpecialTransition(profile,next);
        return(next,new(request.SourceList,request.SourceSlot,request.Count,request.DestinationList,destinationSlot));
    }
}

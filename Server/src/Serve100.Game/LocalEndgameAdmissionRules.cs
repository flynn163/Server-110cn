using System.Collections.Immutable;

namespace Serve100.Game;

internal sealed record LocalEndgameAdmissionPlan(LocalCharacter Character,LocalAssetsSnapshot Assets,
    uint ConsumedTicketId,ushort ChargedFatigue,ushort Error=0,string? Reason=null,bool Replay=false);

public static partial class LocalEndgameAdmissionRules
{
    // Single and shared starts must use the same ticket priority, lifetime and fatigue rules.
    internal static LocalEndgameAdmissionPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalEndgameAdmissionCommand admission,DateTimeOffset admissionNow)
    {
        var character=account.Selected??throw new LocalEntryLeaseException();
        if(string.IsNullOrWhiteSpace(admission.DeliveryKey)||admission.DeliveryKey.Length>200
            ||admission.DeliveryKey!=admission.DeliveryKey.Trim()||admission.DeliveryKey.Any(char.IsControl))
            throw new InvalidDataException("Endgame admission identity is invalid");
        string admissionKey=$"endgame-admission:{admission.DeliveryKey}";
        if(before.Receipts.ContainsKey(admissionKey))
            return new(character,before,0,0,Replay:true);
        var nextCharacter=character;var next=before;uint consumedTicketId=0;ushort chargedFatigue=0;
        long admissionUnix=admissionNow.ToUnixTimeSeconds();
        var admissionDebits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        var bagRows=LocalItemRules.All(before);
        var refreshedBefore=admission.FatigueCost>0
            ?LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression,admissionNow)
            :character.Gameplay.Progression;
        bool fatigueAvailable=admission.FatigueCost==0
            ||(refreshedBefore.Fatigue>0 && (!admission.RequireFullFatigue || refreshedBefore.Fatigue>=admission.FatigueCost));
        bool IsFreeFatigueTicket(uint id)=>!admission.FreeFatigueTicketIds.IsDefaultOrEmpty && admission.FreeFatigueTicketIds.Contains(id);
        bool IsPriorityTicket(uint id)=>!admission.PriorityTicketIds.IsDefaultOrEmpty && admission.PriorityTicketIds.Contains(id);
        LocalItemAsset? PickBestTicket(ImmutableArray<uint> candidates,bool requireFreeFatigue)
        {
            LocalItemAsset? best=null;
            (int PriorityTier,int HasExp,long ExpAt,int OrderIdx,ushort Slot) bestKey=default;
            for(int idx=0;idx<candidates.Length;idx++)
            {
                uint candidateId=candidates[idx];
                if(requireFreeFatigue && !IsFreeFatigueTicket(candidateId))continue;
                int priorityTier=IsPriorityTicket(candidateId)?0:1;
                foreach(var row in bagRows)
                {
                    if(row.Template.TemplateId!=candidateId||!LocalEndgameAdmissionRules.UsableTicket(before,row,admissionUnix))continue;
                    var deadline=LocalFixedExpirationPolicy.EffectiveDeadline(row);
                    var key=(priorityTier,deadline.HasValue?0:1,deadline??long.MaxValue,idx,row.Slot);
                    if(best is null || key.CompareTo(bestKey)<0){best=row;bestKey=key;}
                }
            }
            return best;
        }
        if(!admission.RequiredTicketIds.IsDefaultOrEmpty)
        {
            // 0 疲劳时优先筛选免疲劳必需门票；若仍未命中再回退普通必需门票（随后由疲劳校验报 19）
            var hit=!fatigueAvailable && !admission.FreeFatigueTicketIds.IsDefaultOrEmpty
                ?PickBestTicket(admission.RequiredTicketIds,requireFreeFatigue:true)
                    ??PickBestTicket(admission.RequiredTicketIds,requireFreeFatigue:false)
                :PickBestTicket(admission.RequiredTicketIds,requireFreeFatigue:false);
            if(hit is null)
                return new(character,before,0,0,18,"Required entry ticket unavailable");
            admissionDebits.Add(new(hit.InstanceId,1,hit));
            consumedTicketId=hit.Template.TemplateId;
        }
        else if(!admission.OptionalTicketIds.IsDefaultOrEmpty)
        {
            // 0 疲劳时优先从可选门票中挑选免疲劳门票兜底放行
            var hit=!fatigueAvailable && !admission.FreeFatigueTicketIds.IsDefaultOrEmpty
                ?PickBestTicket(admission.OptionalTicketIds,requireFreeFatigue:true)
                :PickBestTicket(admission.OptionalTicketIds,requireFreeFatigue:false);
            if(hit is not null)
            {
                admissionDebits.Add(new(hit.InstanceId,1,hit));
                consumedTicketId=hit.Template.TemplateId;
            }
        }
        bool freeFatigue=consumedTicketId!=0 && IsFreeFatigueTicket(consumedTicketId);
        ushort effectiveFatigue=freeFatigue?(ushort)0:admission.FatigueCost;
        if(effectiveFatigue>0)
        {
            if(!fatigueAvailable)
                return new(character,before,0,0,19,"Insufficient fatigue for endgame entry");
            var charged=LocalProgressionRules.ChargeFatigue(refreshedBefore,admissionNow,entry:true,cost:effectiveFatigue);
            chargedFatigue=checked((ushort)(refreshedBefore.Fatigue-charged.Fatigue));
            nextCharacter=character with {Gameplay=character.Gameplay with {Progression=charged}};
        }
        if(admissionDebits.Count>0 || chargedFatigue>0)
            next=LocalAssetMutations.PlanChange(account,before,admissionDebits.ToImmutable(),[],new(),nextCharacter:nextCharacter,debitTime:admissionNow);
        next=LocalReceiptChanges.Add(next,new(admissionKey,"{}","{}"));
        return new(nextCharacter,next,consumedTicketId,chargedFatigue);
    }
}

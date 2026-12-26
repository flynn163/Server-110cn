using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>Frozen, server-authored craft intention. Native wire encoding is separate.</summary>
public sealed record LocalEpicBookCraftPlan(uint EquipmentId,DateTimeOffset At,Guid Operation,uint QualitySeed,
    LocalCharacter Character,LocalAssetsSnapshot Assets,ImmutableArray<LocalAssetDebit> Debits);

public static class LocalEpicBookCraftRules
{
    public static LocalEpicBookCraftPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        uint equipmentId,DateTimeOffset at,Guid operation,uint qualitySeed,ILocalEpicPieceCatalog catalog)
    {
        LocalAssetsRules.Validate(before,account);
        if(account.Phase!=LocalEntryPhase.TownReady || account.Selected is not {} character
            || operation==Guid.Empty || qualitySeed is 0 or >=999999999 || at.ToUnixTimeSeconds() is <=0 or >int.MaxValue)
            throw new InvalidDataException("Epic book craft is not a valid town operation");
        var entry=catalog.ByEquipment(equipmentId);
        var template=catalog.EquipmentTemplate(equipmentId);
        if(entry is null || entry.EquipmentId!=equipmentId || entry.PieceId==0
            || catalog.ByPiece(entry.PieceId)?.EquipmentId!=equipmentId
            || entry.MinimumLevel is <65 or >100 || template is null || template.TemplateId!=equipmentId
            || template.MinimumLevel!=entry.MinimumLevel || template.Kind is not (LocalItemKind.Equipment or LocalItemKind.Weapon)
            || !LocalItemRules.ValidTemplate(template)
            || entry.Recipe.Count<2 || !entry.Recipe.TryGetValue(entry.PieceId,out uint pieces)
            || pieces==0 || pieces>int.MaxValue || entry.Recipe.Any(x=>x.Key==0||x.Value==0))
            throw new InvalidDataException("Equipment has no complete native epic book recipe");
        string key="epic-book-craft:"+operation.ToString("N");
        if(before.Receipts.ContainsKey(key))throw new InvalidDataException("Epic book craft operation was already committed");
        if(before.EpicPieces.GetValueOrDefault(entry.PieceId)<pieces)
            throw new InvalidDataException("Epic book fragments are insufficient");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        foreach(var cost in entry.Recipe.Where(x=>x.Key!=entry.PieceId).OrderBy(x=>x.Key))
        {
            // A distinct epic-piece wallet identity is never an ordinary material.
            if(catalog.ByPiece(cost.Key) is not null)throw new InvalidDataException("Epic book recipe contains a foreign ledger fragment");
            uint left=cost.Value;
            foreach(var row in LocalItemRules.All(before)
                .Where(x=>x.Template.TemplateId==cost.Key&&x.Template.Kind==LocalItemKind.Stackable
                    &&x.Location is 0 or LocalItemRules.CommonInventoryLocation
                    &&!x.Attributes.Locked&&LocalItemRules.OrdinaryNew(x)
                    &&(LocalItemQuickSlots.OpenInventory(x,before)||LocalSharedMaterialRules.IsShared(x)||x.Location==LocalItemRules.CommonInventoryLocation)
                    &&(LocalFixedExpirationPolicy.EffectiveExpiry(x) is not {} end||end>at.ToUnixTimeSeconds()))
                .OrderBy(x=>x.Location).ThenBy(x=>x.Slot))
            {
                uint taken=Math.Min(left,row.Count);
                if(taken!=0)debits.Add(new(row.InstanceId,taken,row));
                left-=taken;
                if(left==0)break;
            }
            if(left!=0)throw new InvalidDataException("Epic book recipe materials are insufficient");
        }
        var grant=LocalGiftBoxRules.Grant(template,1,at,qualitySeed);
        var ledger=LocalEpicBookRules.Apply(before,new Dictionary<uint,int>{{entry.PieceId,-checked((int)pieces)}},catalog);
        var receipt=new LocalRewardReceipt(key,JsonSerializer.Serialize(new{EquipmentId=equipmentId,At=at,QualitySeed=qualitySeed,CharacterId=character.Id}),
            JsonSerializer.Serialize(new{EquipmentId=equipmentId,PieceId=entry.PieceId,Amount=pieces}));
        var assets=LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[grant],new(),receipt,character,
            preferQuickSlots:false,debitTime:at) with {EpicPieces=ledger.EpicPieces};
        LocalAssetsRules.ValidateGameplayPlan(account,before,character,assets with {EpicPieces=before.EpicPieces});
        return new(equipmentId,at,operation,qualitySeed,character,assets,debits.ToImmutable());
    }

    public static void Verify(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalEpicBookCraftPlan plan,ILocalEpicPieceCatalog catalog)
    {
        var expected=Plan(account,before,plan.EquipmentId,plan.At,plan.Operation,plan.QualitySeed,catalog);
        if(expected.Assets.Owner!=plan.Assets.Owner || expected.Assets.Epoch!=plan.Assets.Epoch || expected.Assets.CharacterId!=plan.Assets.CharacterId || expected.Assets.Revision!=plan.Assets.Revision
            || !LocalItemRules.SameAssets(expected.Assets,plan.Assets)
            || !LocalAssetsRules.SameAccountFacts(account with {Selected=expected.Character},account with {Selected=plan.Character})
            || expected.Debits.Length!=plan.Debits.Length
            || expected.Debits.Zip(plan.Debits).Any(pair=>pair.First.InstanceId!=pair.Second.InstanceId
                || pair.First.Count!=pair.Second.Count || pair.First.Expected is not {} a || pair.Second.Expected is not {} b || !LocalItemRules.Same(a,b)))
            throw new InvalidDataException("Epic book craft differs from complete native recipe proof");
    }

    public static LocalEpicBookMutationProof Proof(LocalEpicBookCraftPlan plan,ILocalEpicPieceCatalog catalog)
        =>new CraftProof(plan,catalog);

    private sealed class CraftProof(LocalEpicBookCraftPlan plan,ILocalEpicPieceCatalog catalog):LocalEpicBookMutationProof
    {
        public override LocalCharacter Character=>plan.Character;
        public override LocalAssetsSnapshot Assets=>plan.Assets;
        internal override void VerifyCore(LocalAccountSnapshot account,LocalAssetsSnapshot before)
            =>LocalEpicBookCraftRules.Verify(account,before,plan,catalog);
    }
}

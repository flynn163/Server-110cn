using System.Collections.Immutable;

namespace Serve100.Game;

internal sealed record LocalEpicDisassemblyCredit(Guid Source,uint Piece,int Amount);

// Cannot be instantiated by protocol callers. The original equipment
// debit, original native mapping and exact ledger delta are independently
// checked before the storage owner allows an account book mutation.
internal sealed class LocalEpicBookDisassemblyProof(LocalDisassembleCommand request,LocalCharacter character,
    LocalAssetsSnapshot assets,ImmutableArray<LocalEpicDisassemblyCredit> credits,ILocalEpicPieceCatalog pieces,
    ILocalCommerceCatalog commerce,LocalChannelTownScene? scene):LocalEpicBookMutationProof
{
    public override LocalCharacter Character=>character;
    public override LocalAssetsSnapshot Assets=>assets;
    public override LocalInventoryAction? InventoryAction=>LocalInventoryAction.Disassemble;
    internal override void VerifyCore(LocalAccountSnapshot account,LocalAssetsSnapshot before)
    {
        if(request.List!=0||request.Tool!=ushort.MaxValue||request.Assistant is not null||request.Slots.IsDefaultOrEmpty
            ||request.Slots.Length>56||request.Slots.Distinct().Count()!=request.Slots.Length||credits.IsDefaultOrEmpty
            ||credits.Select(x=>x.Source).Distinct().Count()!=credits.Length)throw new InvalidDataException("Invalid epic piece disassembly proof");
        commerce.RequireDisassembly(scene?.TownCharacter(account)??account.Selected!,request.Npc);
        var delta=new Dictionary<uint,int>();int verified=0;
        var range=pieces.DisassemblyRange;
        if(range.Minimum<=0||range.Maximum<range.Minimum)throw new InvalidDataException("Epic piece disassembly range unavailable");
        foreach(ushort slot in request.Slots)
        {
            var source=LocalItemRules.All(before).SingleOrDefault(x=>x.Location==0&&x.Slot==slot)
                ??throw new InvalidDataException("Epic piece disassembly source is absent");
            if(LocalItemRules.All(assets).Any(x=>x.InstanceId==source.InstanceId))throw new InvalidDataException("Disassembly source was not consumed");
            if(pieces.ByEquipment(source.Template.TemplateId) is not {} mapping)continue;
            var credit=credits.SingleOrDefault(x=>x.Source==source.InstanceId)
                ??throw new InvalidDataException("Mapped disassembly source lacks its own credit");
            if(slot is <9 or >64||source.Count!=1||source.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)
                ||source.Attributes.Locked||source.Attributes.DisjointRestricted||source.Attributes.Amalgamation is not null
                ||!LocalItemQuickSlots.OpenInventory(source,before)||!LocalDisassemblySource.From(source).SupportedUpgrade()
                ||!LocalDisassemblySource.From(source).MatchesCore()||LocalItemRules.All(assets).Any(x=>x.InstanceId==source.InstanceId)
                ||mapping.EquipmentId!=source.Template.TemplateId||credit.Piece!=mapping.PieceId
                ||credit.Amount<range.Minimum||credit.Amount>range.Maximum)
                throw new InvalidDataException("Epic piece credit does not match a consumed source");
            delta[credit.Piece]=checked(delta.GetValueOrDefault(credit.Piece)+credit.Amount);verified++;
        }
        if(verified!=credits.Length||!LocalEpicBookRules.Same(LocalEpicBookRules.Apply(before,delta,pieces),assets))
            throw new InvalidDataException("Epic piece credit differs from consumed equipment and native mapped amounts");
    }
}

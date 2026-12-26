using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial record LocalAssetsSnapshot
{
    public ImmutableDictionary<uint,int> EpicPieces {get;init;}=ImmutableDictionary<uint,int>.Empty;
}

public sealed record LocalEpicBookSelection(ushort Slot,byte Category,byte Subcategory,uint Piece,DateTimeOffset At);

public abstract class LocalEpicBookMutationProof
{
    internal LocalEpicBookMutationProof(){}
    public abstract LocalCharacter Character {get;}
    public abstract LocalAssetsSnapshot Assets {get;}
    public virtual LocalInventoryAction? InventoryAction=>null;
    internal abstract void VerifyCore(LocalAccountSnapshot account,LocalAssetsSnapshot before);
    public void Verify(LocalAccountSnapshot account,LocalAssetsSnapshot before)=>VerifyCore(account,before);
}

public partial interface ILocalAssetsStore
{
    ValueTask<IPreparedLocalAssetsWrite> PrepareEpicBookMutationAsync(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalEpicBookMutationProof proof,CancellationToken token,LocalChannelTownScene? scene=null)
        =>throw new NotSupportedException("Epic book mutations require an atomic source-bound account update");
    ValueTask<IPreparedLocalAssetsWrite> PrepareEpicBookSelectionAsync(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,LocalEpicBookSelection selection,
        ILocalCommerceCatalog catalog,LocalChannelTownScene? scene,CancellationToken token)
        =>throw new NotSupportedException("Epic book selections require an atomic account update");
}

public static class LocalEpicBookRules
{
    public static void RequireDisassemblyRewardCapacity(int ordinary,int pieces)
    {
        if(ordinary<0||pieces<0||(long)ordinary+pieces>byte.MaxValue)throw new InvalidDataException("Disassembly exceeds ACK26 reward capacity");
    }
    public static LocalAssetsSnapshot Apply(LocalAssetsSnapshot before,IReadOnlyDictionary<uint,int> deltas,ILocalEpicPieceCatalog catalog)
    {
        var pieces=before.EpicPieces.ToBuilder();
        foreach(var (piece,delta) in deltas)
        {
            if(delta==0||catalog.ByPiece(piece) is not { } mapping||mapping.PieceId!=piece)throw new InvalidDataException("Unregistered epic piece mutation");
            int balance=checked(pieces.GetValueOrDefault(piece)+delta);
            if(balance<0)throw new InvalidDataException("Epic piece balance is insufficient");
            if(balance==0)pieces.Remove(piece);else pieces[piece]=balance;
        }
        return before with {EpicPieces=pieces.ToImmutable()};
    }
    public static bool Same(LocalAssetsSnapshot a,LocalAssetsSnapshot b)=>ReferenceEquals(a.EpicPieces,b.EpicPieces)
        ||a.EpicPieces.Count==b.EpicPieces.Count&&a.EpicPieces.All(row=>b.EpicPieces.TryGetValue(row.Key,out int n)&&row.Value==n);

    public static void Verify(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,
        LocalEpicBookSelection selection,ILocalCommerceCatalog catalog)
    {
        var source=before.Items.SingleOrDefault(row=>row.Location==0&&row.Slot==selection.Slot)
            ??throw new InvalidDataException("Epic book gift source is absent");
        var definition=catalog.FindGiftBox(source.Template.TemplateId)
            ??throw new InvalidDataException("Epic book gift is absent from the prepared catalog");
        var plan=LocalGiftBoxRules.Plan(account,before,source.Slot,[new(selection.Piece,0)],definition,selection.At,selection.Category,selection.Subcategory);
        if(plan.Rewards is not [{EpicPiece:true}]||!LocalItemRules.SameAssets(plan.Assets,next)
            ||!LocalItemRules.SameProfile(character.Gameplay,plan.Character.Gameplay))
            throw new InvalidDataException("Epic book credit must match its source debit and selected reward");
    }
}

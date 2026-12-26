using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalEpicPieceEntry(uint EquipmentId,uint PieceId,int MinimumLevel,uint CreationWeight,
    ImmutableDictionary<uint,uint> Recipe);

public interface ILocalEpicPieceCatalog
{
    LocalEpicPieceEntry? ByEquipment(uint equipment);
    LocalEpicPieceEntry? ByPiece(uint piece);
    LocalItemTemplate? EquipmentTemplate(uint equipment)=>null;
    (int Minimum,int Maximum) DisassemblyRange=>(0,0);
}

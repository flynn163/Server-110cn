namespace Serve100.Protocol;

public static class LocalRevivalPackets
{
    public static (ushort X,ushort Y,ushort Related) ReadDeath(ReadOnlySpan<byte> body)
    {var r=new PacketReader(body);var value=(r.U16(),r.U16(),r.U16());r.End();return value;}
    public static ushort ReadRevive(ReadOnlySpan<byte> body)
    {var r=new PacketReader(body);ushort value=r.U16();r.End();return value;}
    public static byte[] State(ushort actor,bool alive)=>new PacketWriter(4).U16(actor).U8(alive?(byte)1:(byte)0).U8(0).Bytes();
    // Class-1 opcode 42 (DNF.exe 0x143F4FE60, registered on the class-1 table
    // 0x1445C8D20). The uncleared-return button (0x142D127D0) sets character+3290
    // after it queues C42, and the item click (0x144693C20) then returns without
    // sending C44. Flag 1 clears that byte and applies queued town effects
    // (0x1445E9FC0). The class-1 parser reads only this byte when the flag is
    // non-zero. Class 0 opcode 42 does not reach this handler.
    public static byte[] GiveUpPenaltyApplied()=>[1];
    public static byte[] BlessingRevived(ushort actor)=>new PacketWriter(4).U16(actor).U8(2).U8(0).Bytes();
    public static byte[] Accepted(ushort actor)=>new PacketWriter(4).U8(1).U16(actor).U8(0).Bytes();
    public static byte[] Rejected()=>[0,0,0];
    public static byte[] Coin(uint count)=>LocalAssetsPackets.OrdinaryBagUpdate(null,[],coin:count);
}

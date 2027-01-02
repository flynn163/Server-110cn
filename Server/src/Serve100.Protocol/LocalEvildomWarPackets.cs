namespace Serve100.Protocol;

public readonly record struct LocalEvildomWarDungeonView(int DungeonIndexRaw,byte RawA,byte RawB,byte RawC);
public readonly record struct LocalEvildomWarItemRewardView(byte CardKindRaw,uint ItemId,uint Count,uint Raw2);
public sealed record LocalEvildomWarMemberRewardView(byte Slot,IReadOnlyList<LocalEvildomWarItemRewardView> Items);

/// <summary>Matching-client decoded bodies. Unknown dungeon bytes retain their raw meanings.</summary>
public static class LocalEvildomWarPackets
{
    public const ushort StartOpcode=1644,ProgressOpcode=1659,CountersOpcode=537,RewardsOpcode=1661;
    public static void ReadMovieCompleted(ReadOnlySpan<byte> body)
    {
        if(body.Length!=1||body[0]!=1)throw new ProtocolException("Evildom1645 requires the complete native ending byte01");
    }
    public static byte[] Counters(uint dungeon,byte dailyRemaining,byte weeklyRemaining)
        =>new PacketWriter(6).U32(dungeon).U8(dailyRemaining).U8(weeklyRemaining).Bytes();
    public static byte[] Rewards(uint resultRaw,IReadOnlyList<LocalEvildomWarMemberRewardView> members)
        =>WriteRewards(resultRaw,members,extra110:null);
    // 110CN DNF.exe 0x3fd6510 实证：N1661 在 resultRaw 后多读 1 个 U32(extra110=0) 再读 memberCount。
    public static byte[] Rewards110(uint resultRaw,IReadOnlyList<LocalEvildomWarMemberRewardView> members,uint extra110=0)
        =>WriteRewards(resultRaw,members,extra110:extra110);
    private static byte[] WriteRewards(uint resultRaw,IReadOnlyList<LocalEvildomWarMemberRewardView> members,uint? extra110)
    {
        if(members is null||members.Count is <1 or >4||members.Any(member=>member is null||member.Slot>3
            ||member.Items is null||member.Items.Count>64)||members.Select(member=>member.Slot).Distinct().Count()!=members.Count)
            throw new ProtocolException("Evildom rewards require actual unique member slots and bounded complete rows");
        var writer=new PacketWriter(5+(extra110.HasValue?4:0)+members.Sum(member=>2+13*member.Items.Count)).U32(resultRaw);
        if(extra110 is {} extra)writer.U32(extra);
        writer.U8((byte)members.Count);
        foreach(var member in members)
        {
            writer.U8(member.Slot).U8((byte)member.Items.Count);
            foreach(var item in member.Items)writer.U8(item.CardKindRaw).U32(item.ItemId).U32(item.Count).U32(item.Raw2);
        }
        return writer.Bytes();
    }
    public static void ReadStart(ReadOnlySpan<byte> body)
    {
        if(!body.IsEmpty)throw new ProtocolException("Evildom1644 has an empty decoded body");
    }
    public static byte[] Progress(byte stateRaw,byte raw1,int remainingSeconds,IReadOnlyList<LocalEvildomWarDungeonView> dungeons)
    {
        if(dungeons is null||dungeons.Count>6)
            throw new ProtocolException("Evildom progress exceeds the prepared six-dungeon mode");
        var writer=new PacketWriter(10+7*dungeons.Count).U8(stateRaw).U8(raw1).I32(remainingSeconds).I32(dungeons.Count);
        foreach(var dungeon in dungeons)
            writer.I32(dungeon.DungeonIndexRaw).U8(dungeon.RawA).U8(dungeon.RawB).U8(dungeon.RawC);
        return writer.Bytes();
    }
}

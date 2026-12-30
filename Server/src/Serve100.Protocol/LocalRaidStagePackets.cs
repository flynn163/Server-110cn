namespace Serve100.Protocol;

public sealed record LocalRaidDungeonStateView(uint Dungeon,byte StateRaw);
public sealed record LocalRaidDungeonParticipationView(uint Dungeon,byte KindRaw,IReadOnlyList<ushort> Members);
public sealed record LocalRaidSanityView(uint MemberUid,uint CurrentSanity,uint MaxSanity,byte SanityStateBool);
public sealed record LocalRaidRewardCardView(byte CardTypeRaw,uint ItemId,ushort Count,byte IsGoldRaw,uint Param1Raw=0,uint Param2Raw=0);
public sealed record LocalRaidRewardPlayerView(ushort MemberUid,byte SlotRaw,byte[] NameBytes,byte FlagRaw,
    IReadOnlyList<LocalRaidRewardCardView> Cards);

/// <summary>Complete matching-client notification bodies. Raw values have no
/// authority to create dungeon, stage or reward facts.</summary>
public static class LocalRaidStagePackets
{
    public const ushort SymbolsOpcode=570,ParticipationOpcode=571,DungeonStatesOpcode=572,
        DungeonStateOpcode=573,MessageOpcode=575,MemberStateOpcode=576,TimerOpcode=583,RemainingOpcode=584,
        RewardListOpcode=587,ResultOpcode=588,SanityInfoOpcode=2066;
    public const ushort MapGroupsOpcode110=621;

    // N621 rebuilds the group/UID index used by the card controls in addition
    // to N571. No monster HP overrides: -1 skips 39b2190, zero trailing values.
    public static byte[] MapGroups110(IReadOnlyList<(byte Group,ushort[] Members)> groups)
    {
        Count(groups.Count);
        var writer=Writer().U8((byte)groups.Count);
        var seen=new HashSet<ushort>();
        foreach(var (group,members) in groups)
        {
            Count(members.Length);
            if(members.Length==0)throw new ProtocolException("Empty map group");
            writer.U16(group).U8((byte)members.Length);
            foreach(ushort uid in members)
            {
                if(!seen.Add(uid))throw new ProtocolException("Duplicate map member");
                writer.U16(uid);
            }
            writer.U32(0).U32(uint.MaxValue).U8(0);
        }
        return writer.Bytes();
    }
    public const byte ResultSuccess=0,ResultFailure=1;
    public const byte PartyCardRewardKind=0,IndividualRewardKind=3;
    public const int RewardCardTailBytes110=21;
    private static readonly byte[] RewardCardZeroTail110=new byte[RewardCardTailBytes110];

    public static byte[] Symbols(IReadOnlyList<LocalRaidPairView> rows)
    {
        Count(rows.Count);
        var writer=Writer().U8((byte)rows.Count);
        foreach(var row in rows)writer.U32(row.Key).U32(row.Value);
        return writer.Bytes();
    }
    public static byte[] Participation(IReadOnlyList<LocalRaidDungeonParticipationView> rows)
    {
        Count(rows.Count);
        var writer=Writer().U8((byte)rows.Count);
        foreach(var row in rows)
        {
            Count(row.Members.Count);
            writer.U32(row.Dungeon).U8(row.KindRaw).U8((byte)row.Members.Count);
            foreach(ushort member in row.Members)writer.U16(member);
        }
        return writer.Bytes();
    }
    // The final U32 is unconditional, including empty lists and a zero value.
    public static byte[] DungeonStates(byte prefixRaw,IReadOnlyList<LocalRaidDungeonStateView> rows,uint tailRaw250)
    {
        Count(rows.Count);
        var writer=Writer().U8(prefixRaw).U8((byte)rows.Count);
        foreach(var row in rows)writer.U32(row.Dungeon).U8(row.StateRaw);
        return writer.U32(tailRaw250).Bytes();
    }
    public static byte[] DungeonState(uint dungeon,byte unusedRaw,byte stateRaw)
        =>Writer().U32(dungeon).U8(unusedRaw).U8(stateRaw).Bytes();
    public static byte[] Message(byte prefixRaw,ReadOnlySpan<byte> encodedText)
    {
        if(encodedText.Length>255||encodedText.Contains((byte)0))
            throw new ProtocolException("Raid message exceeds its native text capacity or contains NUL");
        return Writer().U8(prefixRaw).Block(encodedText).Bytes();
    }
    public static byte[] MemberState(ushort member,byte stateRaw)=>Writer().U16(member).U8(stateRaw).Bytes();
    // Type3 consumes B as relative seconds. Types6/7 consume A as a deadline
    // in N1's Unix-second clock. Host/domain own those meanings and validation.
    public static byte[] Timer(sbyte keyKindRaw,uint keyIndexRaw,uint valueRawA,uint valueRawB)
        =>Writer().U8(unchecked((byte)keyKindRaw)).U32(keyIndexRaw).U32(valueRawA).U32(valueRawB).Bytes();
    public static byte[] Remaining(byte keyRaw,uint remainingSeconds)=>Writer().U8(keyRaw).U32(remainingSeconds).Bytes();
    // 02D3E7F0..02D3E89B reads U8 resultKind + U8 phaseIndex + U32 clearSeconds + U16 + U8 + U8.
    public static byte[] Result(byte resultKindRaw,byte phaseIndexRaw,uint clearSeconds,ushort raw0=0,byte raw1=0,byte raw2=0)
        =>new PacketWriter(10).U8(resultKindRaw).U8(phaseIndexRaw).U32(clearSeconds).U16(raw0).U8(raw1).U8(raw2).Bytes();
    // 02D40020 reads the reward kind and player count. The 02B969C0 table
    // maps raw 0/1 to the same selection group and raw 3 to individual rewards.
    public static byte[] RewardList(byte rewardKindRaw,IReadOnlyList<LocalRaidRewardPlayerView> players)
        =>RewardList(rewardKindRaw,players,client110:false);
    // Native 110CN N587 (0x39ab510..0x39ab933) unconditionally reads 21 zero bytes (0x15) after each card's Param2Raw (16B -> 37B/card).
    public static byte[] RewardList110(byte rewardKindRaw,IReadOnlyList<LocalRaidRewardPlayerView> players)
        =>RewardList(rewardKindRaw,players,client110:true);
    public static byte[] RewardList(byte rewardKindRaw,IReadOnlyList<LocalRaidRewardPlayerView> players,bool client110)
    {
        Count(players.Count);
        var writer=Writer().U8(rewardKindRaw).U8((byte)players.Count);
        foreach(var player in players)
        {
            if(player.NameBytes.Length>LocalRaidPackets.MaximumTextBytes||player.NameBytes.Contains((byte)0))
                throw new ProtocolException("Raid reward player name exceeds its native text capacity or contains NUL");
            Count(player.Cards.Count);
            writer.U16(player.MemberUid).U8(player.SlotRaw).Block(player.NameBytes).U8(player.FlagRaw).U8((byte)player.Cards.Count);
            foreach(var card in player.Cards)
            {
                writer.U8(card.CardTypeRaw).U32(card.ItemId).U16(card.Count).U8(card.IsGoldRaw).U32(card.Param1Raw).U32(card.Param2Raw);
                if(client110)writer.Raw(RewardCardZeroTail110);
            }
        }
        return writer.Bytes();
    }
    // 02D39C30..02D39CD7 reads U32 count + { U32 uid, U32 current, U32 max, U8 bool }[count].
    public static byte[] SanityInfo(IReadOnlyList<LocalRaidSanityView> rows)
    {
        if(rows.Count is <0 or >255)throw new ProtocolException("Raid sanity row count exceeds bounded roster capacity");
        var writer=Writer().U32((uint)rows.Count);
        foreach(var row in rows)writer.U32(row.MemberUid).U32(row.CurrentSanity).U32(row.MaxSanity).U8(row.SanityStateBool);
        return writer.Bytes();
    }
    private static PacketWriter Writer()=>new(WireRules.MaximumFrameBytes-16);
    private static void Count(int count)
    {
        if(count is <0 or >255)throw new ProtocolException("Raid notification count exceeds its U8 field");
    }
}

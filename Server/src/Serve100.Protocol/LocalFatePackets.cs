using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Protocol;

public sealed record LocalFateWireState(int Points,IReadOnlyList<int> Blessings,IReadOnlyList<int> Sins,
    int SinSpent,IReadOnlyList<int> Equipped,bool StoryLocked,int StoryCount,int FullClears);
public sealed record LocalFateWireReward(int ItemId,int Count);
public sealed record LocalFateNodeRequest(byte Phase,byte Node,uint ReportedShopPoints,
    ImmutableArray<byte> Unknown0To12,ImmutableArray<byte> CompleteBody);
public sealed record LocalFateResultRequest(ImmutableArray<byte> Unknown0To3,ImmutableArray<byte> CompleteBody);
public sealed record LocalFateRankRequest(int Action,int Id,ImmutableArray<byte> CompleteBody);
public sealed record LocalFateStoryCloseRequest(ImmutableArray<byte> CompleteBody);
public sealed record LocalFateFactionRequest(int Faction,ImmutableArray<byte> CompleteBody);
public sealed record LocalFateAbilityReportRequest(uint Kind,uint ReportedId,ImmutableArray<byte> CompleteBody);
public sealed record LocalFateResultExitRequest(byte Action,byte Option,ImmutableArray<byte> CompleteBody);
public sealed record LocalFateShopRequest(int Kind,int ProductId,int ReportedPrice,int ReportedRemaining,
    ImmutableArray<byte> CompleteBody);
public sealed record LocalFateEquipmentRequest(int EquipmentId,int Slot,ImmutableArray<byte> CompleteBody);
public sealed record LocalFatePickupRequest(uint Scene,byte Field5,ushort ReportedPlayerX,ushort ReportedPlayerY,
    ushort Field10,ushort ReportedGroundX,ushort ReportedGroundY,ushort Field16,ushort Field18,
    ImmutableArray<byte> CompleteBody);
public sealed record LocalFateNpcTownRequest(uint Town,byte Area,ushort X,ushort Y,byte Direction,
    uint PreviousTown,byte PreviousArea,uint DestinationNpc,byte Mode,ImmutableArray<byte> CompleteBody);
public sealed record LocalFateEmptyConsumptionRequest(byte StateFlag,ImmutableArray<byte> CompleteBody);
public sealed record LocalFateWireActor(ushort AttachParameter,uint DefinitionIndex,ushort EntityId,uint MonsterId,
    byte Level,byte Type,byte Classification,byte Attached,uint Team,byte PresenceExcluded);
public sealed record LocalFateWireObject(byte SourceOrdinal,uint SceneSlot,uint TemplateId,uint StackCount,
    ushort Field13,byte Field15,ushort X,ushort Y,byte Field20);

/// <summary>Destiny2 byte contracts. Request operands and opaque bytes confer no run, node,
/// currency, equipment, or reward authority; Host must publish a Game decision first.</summary>
public static class LocalFatePackets
{
    public const int EventId=4171;
    public const ushort AuthorizeOpcode=1918,NodeOpcode=1919,ResultOpcode=1894,RankShopOpcode=681,
        EquipmentOpcode=1895,AbilityReportOpcode=1896,StateOpcode=2055;
    public const byte CollectionList=44;
    // 110CN, E33229FD: 153B500 registers both responses alongside N2055 and ACK1894/1895.
    public const ushort AuthorizeOpcode110=1943,NodeOpcode110=1944;

    public static bool IsEvent110(ReadOnlySpan<byte> body)=>
        body.Length>=4 && BinaryPrimitives.ReadInt32LittleEndian(body)==EventId;

    // C681 is shared with other events. Determine the application length before the
    // codec validates the zero padding. Do not trim a legitimate zero faction or price.
    public static int? EventRequestLength110(ReadOnlySpan<byte> body)
    {
        if(body.Length<8 || !IsEvent110(body))return null;
        return BinaryPrimitives.ReadInt32LittleEndian(body[4..]) switch
        {
            3 or 6 or 7=>8,         // 1549080 / 15490D0 / 11A0F0D
            1 or 2 or 4 or 5 or 9=>12, // 153DF6D / 153E0D4 / 1549130
            8=>24,                // 119A655
            _=>null
        };
    }

    // 153B390 reads 0xB6 bytes into event+0x10. The known counters, ranks, effects,
    // story and clear count retain their offsets. The four new bytes are reserved here.
    public static byte[] State182(LocalFateWireState state)=>State(state,182);

    public static byte[] Info110(LocalDungeonWireRun run)
    {
        var body=Client110DungeonPackets.DungeonStateN28(run);
        // 3FB6147..3FB6188 reads a byte (default 11) at +18 into +280. Preserve
        // the activity value here, independently of the constrained mode at +30.
        body[18]=11;
        return body;
    }

    // Reference DLL951DED…: Client100Destiny2BodyBuilder.State (IL06006ADB),
    // EquipmentBodyBuilder state offsets134/138/142. No Game/PVF access here.
    public static byte[] State178(LocalFateWireState state)=>State(state,178);
    private static byte[] State(LocalFateWireState state,int width)
    {
        if(state.Points<0 || state.SinSpent<0 || state.StoryCount is <0 or >6 || state.FullClears<0
            || state.Blessings.Count!=7 || state.Sins.Count!=7 || state.Equipped.Count!=3
            || state.Blessings.Any(v=>v<0) || state.Sins.Any(v=>v<0) || state.Equipped.Any(v=>v<0))
            throw new ProtocolException("Invalid fate state projection");
        var body=new byte[width];
        I32(body,1,state.Points);I32(body,73,state.SinSpent);
        for(int index=0;index<7;index++)
        {
            I32(body,17+8*index,index+1);I32(body,21+8*index,state.Blessings[index]);
            I32(body,77+8*index,index+1);I32(body,81+8*index,state.Sins[index]);
        }
        for(int index=0;index<3;index++)I32(body,134+4*index,state.Equipped[index]);
        body[151]=state.StoryLocked?(byte)1:(byte)0;I32(body,152,state.StoryCount);
        body.AsSpan(156,state.StoryCount).Fill(1);I32(body,170,state.FullClears);
        return body;
    }
    public static void ReadAuthorize(ReadOnlySpan<byte> body)
    {if(!body.IsEmpty)throw new ProtocolException("Fate authorization has no fields");}
    public static byte[] Presets10(IReadOnlyList<int> presets)
    {
        if(presets.Count!=10 || presets.Any(v=>v is <0 or >byte.MaxValue))
            throw new ProtocolException("Fate authorization requires five byte-sized grid/preset pairs");
        return presets.Select(v=>(byte)v).ToArray();
    }
    public static byte[] Authorize15(IReadOnlyList<int> presets)=>new PacketWriter(15).U8(1)
        .Raw(new byte[4]).Raw(Presets10(presets)).Bytes();
    public static byte[] AuthorizeRejected()=>new byte[3];
    // Reference951DED entry builder0600683F uses its K(cipher) one-byte ACK,
    // followed by N3, N28 and the two-U8 grade1774 notification.
    public static byte[] EntryAccepted()=>[1];
    public static byte[] Grade()=>[0,0];
    // MatchedAF044: event manager37B64F0 registers N108 at37B65EF,
    // callback37B6B50 calls event rows37BCE50 then extras37BBD60.
    // Empty DSTRs and HasDetail0 still insert the event identity in the
    // event map37BD640..37BD779. Battle Pass timing is a separate verified extra.
    public static byte[] EventVisibility108()=>EventVisibility108(new ushort[]{EventId});
    public static byte[] EventVisibility108(IReadOnlyList<ushort> activeEvents,uint? battlePassEndsAt=null)
    {
        if(activeEvents.Count is <1 or >11 || activeEvents.Distinct().Count()!=activeEvents.Count
            || activeEvents.Any(id=>id is not (EventId or 2520 or 2554 or 2156 or 266 or 2535 or 414 or 2284 or 462 or 482 or 2449)))
            throw new ProtocolException("Only verified local activity visibility entries are registered");
        // The matched 2021 PVF gates the autumn flower basket on event2156
        // Mileage on event266 and Weiyang town NPCs on event2535.
        // They use the same detail-free event row. Prey selector024DFFC5
        // checks event414 through037B8E50 after the native quest8935 gate.
        // AF044 038428A0 reads the relic PVF usable event and checks the
        // same event map through037B8E50. Events2554/2284 need no detail/extra tail.
        // AF044 037BCECF reads U16 count, 037BCF30 repeats the event row.
        // 00669E70 checks event2520 before opening BattlePass. Visibility alone
        // supplies no account entitlement. Extras belong after the entire list.
        var writer=new PacketWriter(3+15*activeEvents.Count+(battlePassEndsAt.HasValue?50:0)).U16(checked((ushort)activeEvents.Count));
        foreach(ushort id in activeEvents)writer.U16(id).U32(0).U32(0).U32(0).U8(0);
        if(battlePassEndsAt is null)return writer.U8(0).Bytes();
        if(!activeEvents.Contains((ushort)2520)||battlePassEndsAt is 0 or >int.MaxValue)
            throw new ProtocolException("Battle Pass end date requires its active event and native signed Unix seconds");
        // AF044 037BBF25..F96: U16 event + twelve U32; 037BCCC5 passes
        // the first two words to D11EA0 (absolute end, social refresh marker).
        // Only event2520 is populated; other opaque event-specific words retain zero defaults.
        return writer.U8(1).U16(2520).U32(battlePassEndsAt.Value).Raw(new byte[44]).Bytes();
    }
    // MatchedAF044 sender3B28BE0 sets both scalar presences. Only when
    // dynamic field2 is zero and there are no entries does it emit this
    // canonical nine-byte body. State0/1 is the existing local policy;
    // the native getter3379780 itself returns a full U8.
    public static bool IsEmptyReport110(ReadOnlySpan<byte> body)=>
        body.Length==9 && body[..8].SequenceEqual<byte>([4,0,0,0,16,0,32,0]) && body[8]<=1;
    public static LocalFateEmptyConsumptionRequest ReadEmptyConsumption9(ReadOnlySpan<byte> body)
    {
        if(!IsEmptyReport110(body))
            throw new ProtocolException("Unsupported native fate empty consumption fields");
        return new(body[8],Copy(body));
    }
    // Reference DLL951DED… Client100DeleteItemRequest.A: the separate
    // finalized16 view permits optional zero scalar fields and zero tail.
    // Neither shape confers permission to consume an inventory entry.
    public static LocalFateEmptyConsumptionRequest ReadEmptyConsumption16(ReadOnlySpan<byte> body)
    {
        Width(body,16);uint length=BinaryPrimitives.ReadUInt32LittleEndian(body);
        if(length>4)throw new ProtocolException("Invalid fate empty consumption protobuf length");
        byte state=body[4+(int)length];if(state>1)throw new ProtocolException("Invalid fate empty consumption state");
        Zero(body[(5+(int)length)..]);var message=body.Slice(4,(int)length);int offset=0;bool space=false,context=false;
        while(offset<message.Length)
        {
            uint tag=EmptyVarint(message,ref offset);
            if(tag==16 && !space)space=true;
            else if(tag==32 && !context)context=true;
            else throw new ProtocolException("Invalid or duplicate fate empty consumption field");
            if(EmptyVarint(message,ref offset)!=0)throw new ProtocolException("Fate consumption must contain no entries or quantities");
        }
        return new(state,Copy(body));
    }
    // MatchedAF044 ACK18 registration33CD018 ->33A49B0 reads U32 length,
    // then protobuf fields1/3 (serializer151BF0); no repeated field2 entries.
    public static byte[] EmptyConsumptionAccepted9()=>[1,4,0,0,0,8,0,24,0];
    // ACK18 reads its protobuf before testing the common flag. A common
    // three-byte failure alone is truncated; field3=0 selects its generic
    // failure path and clears waiting without running the deletion loop.
    public static byte[] EmptyConsumptionRejected11()=>[0,0,0,4,0,0,0,8,0,24,0];
    private static uint EmptyVarint(ReadOnlySpan<byte> message,ref int offset)
    {
        uint value=0;
        for(int shift=0;shift<=28;shift+=7)
        {
            if(offset==message.Length)throw new ProtocolException("Truncated fate empty consumption varint");
            byte part=message[offset++];
            if(shift==28 && (part&0xF0)!=0)throw new ProtocolException("Fate empty consumption varint overflow");
            value|=(uint)(part&0x7F)<<shift;if((part&0x80)==0)return value;
        }
        throw new ProtocolException("Unterminated fate empty consumption varint");
    }

    // Matched AF044 C1919 sender1D041C/1D0450 writes19 bytes: phase13,
    // node14 and U32 shop points15. The first13 bytes remain opaque.
    public static LocalFateNodeRequest ReadNode19(ReadOnlySpan<byte> body)
    {Width(body,19);return NodeFields(body);}
    // The reference IL06006ADC uses a finalized24-byte coder8 view.
    // Its additional five bytes must remain zero, not native fields.
    public static LocalFateNodeRequest ReadNode24(ReadOnlySpan<byte> body)
    {Width(body,24);Zero(body[19..]);return NodeFields(body);}
    private static LocalFateNodeRequest NodeFields(ReadOnlySpan<byte> body)
    {
        if(body[13]>4)throw new ProtocolException("Invalid fate phase width");
        return new(body[13],body[14],BinaryPrimitives.ReadUInt32LittleEndian(body[15..]),
            Copy(body[..13]),Copy(body));
    }
    // Matched AF044 sender462100/46239F: zero U32, kind U32, reported ID U32.
    // The native event applies its transient effect before sending this report.
    // N1896's counted ID list is a separate notification, not a success ACK.
    public static LocalFateAbilityReportRequest ReadAbilityReport12(ReadOnlySpan<byte> body)
    {
        Width(body,12);return AbilityReportFields(body);
    }
    // 110CN 客户端把该报告补零到 16 字节，保留完整原始字段。
    public static LocalFateAbilityReportRequest ReadAbilityReport16(ReadOnlySpan<byte> body)
    {
        Width(body,16);Zero(body[12..]);return AbilityReportFields(body);
    }
    private static LocalFateAbilityReportRequest AbilityReportFields(ReadOnlySpan<byte> body)
    {
        Zero(body[..4]);
        return new(BinaryPrimitives.ReadUInt32LittleEndian(body[4..]),BinaryPrimitives.ReadUInt32LittleEndian(body[8..]),Copy(body));
    }
    // Matched AF044 sender45B1C0 writes an opaque caller U32 then fixed zero U32;
    // 45B1F4 passes8 bytes. The reference uses a separate finalized16-byte view.
    public static LocalFateResultRequest ReadResult8(ReadOnlySpan<byte> body)
    {Width(body,8);return ResultFields(body);}
    public static LocalFateResultRequest ReadResult16(ReadOnlySpan<byte> body)
    {Width(body,16);return ResultFields(body);}
    private static LocalFateResultRequest ResultFields(ReadOnlySpan<byte> body)
    {Zero(body[4..]);return new(Copy(body[..4]),Copy(body));}
    public static LocalFateRankRequest ReadRank16(ReadOnlySpan<byte> body)
    {
        Width(body,16);Event(body);Zero(body[12..]);
        // Preserve action/id, including unsupported values, for the Game decision.
        return new(BinaryPrimitives.ReadInt32LittleEndian(body[4..]),BinaryPrimitives.ReadInt32LittleEndian(body[8..]),Copy(body));
    }
    // Matched AF044 46195C/461E13 write event/action/id for native rank changes.
    public static LocalFateRankRequest ReadRank12(ReadOnlySpan<byte> body)
    {
        Width(body,12);Event(body);int action=BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
        if(action is 3 or 6)throw new ProtocolException("Native fate reset has no rank field");
        return new(action,BinaryPrimitives.ReadInt32LittleEndian(body[8..]),Copy(body));
    }
    // AF044 button btn_reset_bless ->92079D ->46C8D0 writes action3;
    // adjacent btn_reset_sin ->9207BC ->46C920 writes action6. Both send
    // only event4171/action. The Game operand0 is
    // an explicit projection of the missing rank, not an extra received field.
    public static LocalFateRankRequest ReadReset8(ReadOnlySpan<byte> body)
    {
        Width(body,8);Event(body);int action=BinaryPrimitives.ReadInt32LittleEndian(body[4..]);if(action is not (3 or 6))
            throw new ProtocolException("Invalid native fate reset selector");
        return new(action,0,Copy(body));
    }
    // AF044 story root7198A60+40 ->211BE0, reached by the active window
    // removal queue4967550/4966920. This is a lifecycle report, not a claim.
    public static bool IsStoryClose(ReadOnlySpan<byte> body)=>body.Length>=8
        && BinaryPrimitives.ReadInt32LittleEndian(body)==EventId
        && BinaryPrimitives.ReadInt32LittleEndian(body[4..])==7;
    public static LocalFateStoryCloseRequest ReadStoryClose8(ReadOnlySpan<byte> body)
    {
        Width(body,8);if(!IsStoryClose(body))throw new ProtocolException("Invalid native story-window close selector");
        return new(Copy(body));
    }
    // MatchedAF044 C681 writer46C980 writes event4171/action9/faction:
    // three I32 fields, unlike the finalized16-byte camp rank request.
    public static bool IsFaction(ReadOnlySpan<byte> body)=>body.Length>=8
        && BinaryPrimitives.ReadInt32LittleEndian(body)==EventId
        && BinaryPrimitives.ReadInt32LittleEndian(body[4..])==9;
    public static LocalFateFactionRequest ReadFaction12(ReadOnlySpan<byte> body)
    {
        Width(body,12);return FactionFields(body);
    }
    // 110CN 客户端发送 event/action9/faction 再加 4 字节零尾（共 16 字节）。
    public static LocalFateFactionRequest ReadFaction16(ReadOnlySpan<byte> body)
    {
        Width(body,16);Zero(body[12..]);return FactionFields(body);
    }
    private static LocalFateFactionRequest FactionFields(ReadOnlySpan<byte> body)
    {
        if(!IsFaction(body))throw new ProtocolException("Invalid fate faction selector");
        return new(BinaryPrimitives.ReadInt32LittleEndian(body[8..]),Copy(body));
    }
    public static bool IsShop(ReadOnlySpan<byte> body)=>body.Length>=8
        && BinaryPrimitives.ReadInt32LittleEndian(body)==EventId
        && BinaryPrimitives.ReadInt32LittleEndian(body[4..])==8;
    public static LocalFateShopRequest ReadShop32(ReadOnlySpan<byte> body)
    {Width(body,32);Zero(body[24..]);return ShopFields(body);}
    // Matched AF044 20A140 writes six I32 fields, ending at24 bytes.
    public static LocalFateShopRequest ReadShop24(ReadOnlySpan<byte> body)
    {Width(body,24);return ShopFields(body);}
    private static LocalFateShopRequest ShopFields(ReadOnlySpan<byte> body)
    {
        if(!IsShop(body))throw new ProtocolException("Invalid fate shop selector");
        int kind=BinaryPrimitives.ReadInt32LittleEndian(body[8..]),product=BinaryPrimitives.ReadInt32LittleEndian(body[12..]),
            price=BinaryPrimitives.ReadInt32LittleEndian(body[16..]),remaining=BinaryPrimitives.ReadInt32LittleEndian(body[20..]);
        if(kind is <0 or >2 || product<0 || price<0 || remaining<0 || (long)price+remaining>int.MaxValue)
            throw new ProtocolException("Invalid fate shop report operands");
        return new(kind,product,price,remaining,Copy(body));
    }
    public static LocalFateEquipmentRequest ReadEquipment8(ReadOnlySpan<byte> body)
    {
        Width(body,8);int equipment=BinaryPrimitives.ReadInt32LittleEndian(body),slot=BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
        if(equipment<0 || slot is <0 or >2)throw new ProtocolException("Invalid fate equipment selector");
        return new(equipment,slot,Copy(body));
    }
    public static LocalFatePickupRequest ReadPickup24(ReadOnlySpan<byte> body)
    {Width(body,24);Zero(body[20..]);return PickupFields(body);}
    // Matched AF044 shared ground-item sender3B35320 writes20 bytes.
    // This is only a byte parser; frozen activity ground ownership is checked by Game.
    public static LocalFatePickupRequest ReadPickup20(ReadOnlySpan<byte> body)
    {Width(body,20);return PickupFields(body);}
    private static LocalFatePickupRequest PickupFields(ReadOnlySpan<byte> body)
    {
        if(body[4]!=0)throw new ProtocolException("Invalid fate pickup fixed field");
        var r=new PacketReader(body);uint scene=r.U32();r.U8();byte field5=r.U8();
        return new(scene,field5,r.U16(),r.U16(),r.U16(),r.U16(),r.U16(),r.U16(),r.U16(),Copy(body));
    }
    // MatchedAF044 C36 writer4F55F00 emits21 fields; reference finalized
    // Coder8 adds three zero bytes. PreviousArea is U16, NPC is U32@16,
    // mode is U8@20. Native route constructor4F44190 supplies mode0.
    // This only chooses a parser; a routing hint never grants transition authority.
    public static bool IsNpcActivityTownRequest(ReadOnlySpan<byte> body,uint campTown,uint campNpc)
        =>body.Length is 21 or 24 && (BinaryPrimitives.ReadUInt32LittleEndian(body)==campTown
            || BinaryPrimitives.ReadUInt32LittleEndian(body[10..])==campTown
            || BinaryPrimitives.ReadUInt32LittleEndian(body[16..])==campNpc);
    public static LocalFateNpcTownRequest ReadNpcTown21(ReadOnlySpan<byte> body)
    {Width(body,21);return NpcTownFields(body);}
    public static LocalFateNpcTownRequest ReadNpcTown24(ReadOnlySpan<byte> body)
    {Width(body,24);Zero(body[21..]);return NpcTownFields(body);}
    // Observed Obes return21: -1/-1 is a return marker, not a wire destination.
    // The caller must still resolve the frozen event route and submit it to the owner.
    public static bool IsNpcReturnSentinel(LocalFateNpcTownRequest request)
        =>request.Town==uint.MaxValue && request.Area==byte.MaxValue && request.X==0 && request.Y==0
            && request.Direction==5 && request.DestinationNpc==0 && request.Mode==0;
    private static LocalFateNpcTownRequest NpcTownFields(ReadOnlySpan<byte> body)
    {
        var r=new PacketReader(body);uint town=r.U32();byte area=r.U8();ushort x=r.U16(),y=r.U16();byte direction=r.U8();
        uint previousTown=r.U32();ushort previousArea=r.U16();uint npc=r.U32();byte mode=r.U8();
        if(previousArea>byte.MaxValue || mode!=0)throw new ProtocolException("Invalid fate native NPC town fields");
        return new(town,area,x,y,direction,previousTown,(byte)previousArea,npc,mode,Copy(body));
    }
    // MatchedAF044 N28 registered33E809D ->33D7FC0. Mode is U8@18,
    // not the second U16@16. Native trailing U16 at33D940B is omitted by
    // the matched launcher Absent16 patch, reducing38 native fields to36.
    public static byte[] Info36(LocalDungeonWireRun run)=>new PacketWriter(36).U32(run.Dungeon).U8(0).U16(0)
        .U8(run.Maze).U8(run.BossX).U8(run.BossY).Raw(new byte[4]).U16(0).U16(0).U8(11).U8(0)
        .U32(uint.MaxValue).Raw(new byte[8]).Raw(new byte[4]).Bytes();
    public static byte[] StartLayered(LocalDungeonWireRun run,IReadOnlyList<LocalFateWireObject> objects)
    {
        if(run.Monsters.Count>byte.MaxValue || run.Monsters.Count>0
            && (run.ActorBase<402 || (uint)run.ActorBase+run.Monsters.Count>ushort.MaxValue))
            throw new ProtocolException("Fate actors exceed their reserved identity range");
        var actors=run.Monsters.Select((m,index)=>new LocalFateWireActor(0,(uint)index,
            checked((ushort)(run.ActorBase+index)),m.Code,m.Level,m.Type,0,0,100,0)).ToArray();
        return StartLayered(run,actors,objects);
    }
    // MatchedAF044 N29 registered33E80B3 ->33E2AD0: prefix13+load kind;
    // first load reads map/count at33E31F6/3204. Actors21 after the launcher
    // AbsentFlag255@33E3355 supplies AttachmentIndex without consuming bytes.
    // Objects33E3528..357F retain the full21-byte native source rows.
    public static byte[] StartLayered(LocalDungeonWireRun run,IReadOnlyList<LocalFateWireActor> actors,
        IReadOnlyList<LocalFateWireObject> objects)
    {
        if(!run.CreateRoom || actors.Count>byte.MaxValue || objects.Count>byte.MaxValue
            || actors.Any(a=>a.EntityId is <402 or ushort.MaxValue)
            || actors.Select(a=>a.EntityId).Distinct().Count()!=actors.Count
            || objects.Any(o=>o.SceneSlot is 0 or >=ushort.MaxValue || o.TemplateId==0 || o.StackCount==0)
            || objects.Select(o=>o.SceneSlot).Distinct().Count()!=objects.Count)
            throw new ProtocolException("Invalid fate first layered scene projection");
        var w=new PacketWriter(23+21*(actors.Count+objects.Count)).U8(run.X).U8(run.Y).U8(1).U32(run.Seed)
            .U8(0).U8(0).U32(0).U8(1).U32(run.Map).U8((byte)actors.Count);
        foreach(var actor in actors)w.U16(actor.AttachParameter).U32(actor.DefinitionIndex).U16(actor.EntityId).U32(actor.MonsterId)
            .U8(actor.Level).U8(actor.Type).U8(actor.Classification).U8(actor.Attached).U32(actor.Team).U8(actor.PresenceExcluded);
        w.U8((byte)objects.Count);
        foreach(var obj in objects)w.U8(obj.SourceOrdinal).U32(obj.SceneSlot).U32(obj.TemplateId).U32(obj.StackCount)
            .U16(obj.Field13).U8(obj.Field15).U16(obj.X).U16(obj.Y).U8(obj.Field20);
        return w.U8(0).U8(0).U8(255).Bytes();
    }
    public static byte[] NodeAck()=>[1];
    // AF044 ACK1919 registers the empty45AAC0 consumer. Its failure still
    // passes through the common U8 flag/U16 error reader before dispatch.
    // Error0 asserts no unverified business-message meaning.
    public static byte[] NodeRejected()=>[0,0,0];
    // AF044 C37/40/42 callbacks337BC00/337B6E0/337C370 have no
    // failure tail after the common U8 flag/U16 error. Error0 makes
    // no claim about a client business-message meaning.
    public static byte[] SceneReportRejected()=>[0,0,0];
    // Matched ACK1894 failure reads the common U8 flag/U16 error envelope only.
    // Zero error conveys no asserted client business-message meaning.
    public static byte[] ResultRejected()=>[0,0,0];
    // Matched sender4D47FE0 emits action/option/fixed1. Only the proved
    // activity return option is authorized by Game, not by this byte reader.
    public static LocalFateResultExitRequest ReadResultExit3(ReadOnlySpan<byte> body)
    {
        Width(body,3);if(body[0] is not (1 or 2) || body[1]>3 || body[2]!=1)
            throw new ProtocolException("Invalid native fate result exit fields");
        return new(body[0],body[1],Copy(body));
    }
    // Unsettled 110CN retreat is distinct from a confirmed result. Preserve the
    // original opcode so the existing return transaction can be acknowledged on C72.
    public static bool IsRetreat110(ReadOnlySpan<byte> body)=>body.SequenceEqual<byte>([1,2,0]);
    public static bool IsResultExit110(ReadOnlySpan<byte> body)=>body is [1 or 2,2,1] or [2,2,0];
    public static byte[] ResultExitAccepted(byte action,byte option)=>[1,action,option];
    // Matched ACK72 consumer337B820 reads option even when flag is zero.
    public static byte[] ResultExitRejected(byte option)=>[0,0,0,option];
    public static byte[] Result57(int completedPhases,int earnedPoints,IReadOnlyList<LocalFateWireReward> rewards)
    {
        if(completedPhases is <0 or >5 || earnedPoints<0 || rewards.Count>5
            || rewards.Any(r=>r.ItemId<=0 || r.Count<=0))throw new ProtocolException("Invalid fate result projection");
        var w=new PacketWriter(57).U8(1).I32(completedPhases).I32(earnedPoints);
        for(int index=0;index<5;index++)
            w.I32(index<rewards.Count?rewards[index].ItemId:-1).I32(index<rewards.Count?rewards[index].Count:0);
        return w.Raw(new byte[8]).Bytes();
    }
    public static byte[] RankAck(bool accepted)=>EventAck(accepted,0);
    // Same-hash ACK681 consumer3386E90 consumes event+ten I32 slots.
    // Event4171's vtable724DAB0+40 ->45B140 refreshes UI without
    // reading any slot or echoing the client's stored faction choice.
    public static byte[] FactionAck(bool accepted)=>EventAck(accepted,0);
    public static byte[] ShopAck(bool accepted)=>EventAck(accepted,10);
    private static byte[] EventAck(bool accepted,ushort error)
    {
        var w=new PacketWriter(accepted?45:47).U8(accepted?(byte)1:(byte)0);
        if(!accepted)w.U16(error);return w.I32(EventId).Raw(new byte[40]).Bytes();
    }
    public static byte[] EquipmentAck(bool accepted)=>accepted?[1]:[0,21,0];
    public static byte[] BuffAdd17(int id)=>new PacketWriter(17).U8(1).I32(Buff(id)).Raw(new byte[12]).Bytes();
    public static byte[] BuffActivate6(int id)=>new PacketWriter(6).U8(1).U8(0).I32(Buff(id)).Bytes();
    public static byte[] BuffRemove5(int id)=>new PacketWriter(5).U8(1).I32(Buff(id)).Bytes();
    private static int Buff(int id)=>id>0?id:throw new ProtocolException("Invalid fate buff identity");

    // Matched clientAF044678…; N13 handler3401C60 common row call34022A7
    // reads a complete native item. List44 is3+153*N.
    public static byte[] Collection44(IReadOnlyList<byte[]> itemCores153,bool client110=false)
    {
        int rowBytes=client110?Client110CommercePackets.ItemRow110Bytes:153;
        if(itemCores153.Count>ushort.MaxValue || itemCores153.Count>(WireRules.MaximumFrameBytes-16-3)/rowBytes
            || itemCores153.Any(core=>core.Length!=153))throw new ProtocolException("Invalid fate153-byte collection rows");
        var w=new PacketWriter().U8(CollectionList).U16((ushort)itemCores153.Count);
        foreach(byte[] core in itemCores153)w.Raw(client110?Client110CommercePackets.ToItemRow188(core):core);
        return w.Bytes();
    }
    // Same-hash N40 registered341DCB9 ->33F7E30 consumes3*U16,U32,
    // raw153 at33F7ECB, U8,U16. This raw call is NOT patched to119.
    public static byte[] Ground40(ushort player,ushort x,ushort y,ushort scene,ReadOnlySpan<byte> itemCore153,bool client110=false)
    {
        Identity(player);Identity(scene);Width(itemCore153,153);
        // 110CN: N40 registration 3FF925B -> 3FD3610, raw item width 188 at 3FD3698.
        var writer=new PacketWriter(client110?201:166).U16(player).U16(x).U16(y).U32(scene);
        if(client110)writer.Raw(Client110CommercePackets.ToItemRow188(itemCore153));
        else writer.Raw(itemCore153);
        return writer.U8(0).U16(player).Bytes();
    }
    public static byte[] GroundCore153(uint template,uint count=1)
    {
        if(template is 0 or >int.MaxValue || count is 0 or >int.MaxValue)
            throw new ProtocolException("Invalid fate transient ground core fields");
        var core=new byte[153];BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(2),template);
        BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(6),count);return core;
    }
    // AF044 N39's ordinary-object branch33FEA90..33FEAC3 consumes
    // object U32, picker U16, eight opaque zeros, picker U16, slot U16,
    // flag0. The matched Destiny2 handler selects the signed-slot N39
    // overload; N41's byte field is a different special-object action.
    public static byte[] CollectionPickup39(ushort scene,ushort player,ushort collectionSlot)
    {
        Identity(scene);Identity(player);
        if(collectionSlot>short.MaxValue)throw new ProtocolException("Activity pickup requires a nonnegative native slot");
        return new PacketWriter(19).U32(scene).U16(player).Raw(new byte[8]).U16(player).U16(collectionSlot).U8(0).Bytes();
    }
    private static void Identity(ushort value)
    {if(value is 0 or ushort.MaxValue)throw new ProtocolException("Invalid fate scene/player identity");}
    private static void I32(byte[] body,int offset,int value)=>BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(offset),value);
    private static ImmutableArray<byte> Copy(ReadOnlySpan<byte> body)=>body.ToArray().ToImmutableArray();
    private static void Width(ReadOnlySpan<byte> body,int width)
    {if(body.Length!=width)throw new ProtocolException($"Fate body must contain{width} bytes");}
    private static void Zero(ReadOnlySpan<byte> body)
    {if(body.IndexOfAnyExcept((byte)0)>=0)throw new ProtocolException("Invalid fate fixed zero fields");}
    private static void Event(ReadOnlySpan<byte> body)
    {if(BinaryPrimitives.ReadInt32LittleEndian(body)!=EventId)throw new ProtocolException("Invalid fate event selector");}
}

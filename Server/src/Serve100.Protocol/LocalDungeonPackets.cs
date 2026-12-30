using System.Collections.Immutable;

namespace Serve100.Protocol;

public sealed record LocalDungeonWireMonster(uint Code,byte Level,byte Type)
{
    public byte? AiScriptIndex {get;init;}
    public uint? NativeSpawnIndex {get;init;}
    public byte? SpecialPassiveObjectIndex {get;init;}
    public ushort HellPhase {get;init;}
    public bool ClassicHellApc {get;init;}
}
public sealed record LocalDungeonWireCompanion(uint Code,byte Level,byte Type,byte ScriptIndex);
public readonly record struct LocalDungeonWirePassiveItem(byte Association,ushort SceneSlot,uint Item);
public readonly record struct LocalDungeonWireExtraItem(byte ObjectIndex,uint ObjectKey,uint ItemId,uint StackCount);
public sealed record LocalDungeonWireRun(uint Dungeon,byte Maze,byte BossX,byte BossY,byte X,byte Y,uint Map,uint Seed,
    IReadOnlyList<LocalDungeonWireMonster> Monsters,ushort ActorBase=402,bool CreateRoom=true)
{
    public IReadOnlyList<LocalDungeonWireExtraItem> ExtraItems { get; init; }=[];
    public IReadOnlyList<LocalDungeonWireCompanion> Companions { get; init; }=[];
    public IReadOnlyList<LocalDungeonWirePassiveItem> PassiveItems { get; init; }=[];
    public byte Difficulty { get; init; }
    public ushort ChallengeStage {get;init;}
    public byte TransitionMode { get; init; }
    public bool Wisdom {get;init;}
    public byte HellX {get;init;}=0xFF;
    public byte HellY {get;init;}=0xFF;
    public byte? ClassicHellX {get;init;}
    public byte? ClassicHellY {get;init;}
    public byte HellType {get;init;}
    public bool HellPartyFlag {get;init;}
}
public sealed record LocalDungeonDeathEntry(ushort Field0,ushort Field2,ulong Field4,ushort Field12);
/// <summary>The native client's death report. ReportedOwnerKey and the statistics
/// are client data; parsing them does not authenticate a kill or damage event.</summary>
public sealed record LocalDungeonDeathReport(uint ActorKey,ushort ReportedOwnerKey,ulong Field6,uint Field14,
    ulong Field18,uint Field26,ImmutableArray<LocalDungeonDeathEntry> Entries,ImmutableArray<byte> NativeTail,
    ImmutableArray<byte> OpaqueTrailer,ImmutableArray<byte> CompleteBody);
/// <summary>Matched launcher wire layout, distinct from the unpatched native consumer.
/// Protocol owns no business or PVF state.</summary>
public static class LocalDungeonPackets
{
    public const ushort OperationHopeSelectOpcode=1590;
    // The successful native callback reads a signed default -1 and then
    // continues C15/C16 with the dungeon and difficulty saved by its sender.
    public static byte[] OperationHopeSelection(bool accepted)=>accepted
        ?new PacketWriter(5).U8(1).U32(uint.MaxValue).Bytes():[0,0,0];
    public static uint ReadSelector(ReadOnlySpan<byte> body)
    {
        // Retain the established four-byte dispatch form. Native Oculus
        //025CEBB0 additionally writes a zero U16; the launcher only shortens
        //C16, so that exact six-byte request reaches this common reader.
        if(body.Length is not (4 or 6))throw new ProtocolException("Selector request must contain four or six bytes");
        var r=new PacketReader(body);uint target=r.U32();
        if(body.Length==6&&r.U16()!=0)throw new ProtocolException("Native selector suffix must be zero");
        r.End();
        // Native result-option0 fallback04F3703A sends a four-byte -1 after
        // reopening the selector. It has no concrete target; the ordinary
        // zero path still derives the current gate and qualified permissions.
        if(body.Length==4&&target==uint.MaxValue)return 0;
        if(target>int.MaxValue)throw new ProtocolException("Selector target exceeds native signed width");return target;
    }
    public static bool NormalOptions(EnterDungeonRequest request)=>request.Dungeon<=int.MaxValue
        && request.Difficulty==0 && request.Field5==0 && request.Field7==0 && request.Field8==0
        && request.Field9 is 0 or ushort.MaxValue && request.Field11==0 && request.Field15==0
        && request.Flag==0 && request.NativeExtension is null or 0;
    public static bool SupportedOptions(EnterDungeonRequest request)
    {
        // Poongjin's existing gate102/5000 entry uses the native training
        // marker at offset8. Its resource designates difficulty0; this does
        // not grant selector permission or admit this marker for other maps.
        if(request.Dungeon==5000&&request.Field8==1)
            return NormalOptions(request with {Field8=0});
        // Watcher and Terminal Guide share native type95 and its offset7
        // mode1 sender. Difficulty and every other option remain ordinary.
        if(request.Dungeon is 100002511 or 100002512&&request.Field7==1)
            return NormalOptions(request with {Field7=0});
        // On retry the Wisdom sender echoes the previous N28 presentation
        // at offset8 (3 for epic, 6 for mythic) with offset7 cleared.
        if(request.Dungeon==100000151&&request.Difficulty<=1&&request.Field5==0
            &&(request.Field7,request.Field8) is (0,0 or 1 or 3 or 6) or (1,0))
            return NormalOptions(request with {Difficulty=0,Field7=0,Field8=0});
        if(request.Difficulty>4||request.Field5>5)return false;
        // The native challenge selector keeps the ordinary option fields but
        // sets Field7=6. It is a mode marker, not an unsupported extension;
        // every other nonzero field remains rejected by NormalOptions.
        if(request.Field7!=0&&!(request.Difficulty==4&&request.Field7==6))return false;
        return NormalOptions(request with {Difficulty=0,Field5=0,Field7=0});
    }
    public static void ReadLoaded(ReadOnlySpan<byte> body)
    {if(body.Length is not (8 or 16))throw new ProtocolException("Load completion must contain 8 or 16 bytes");}
    public static (byte State,byte Kind) ReadSceneControl(ReadOnlySpan<byte> body)
    {
        if(body.Length!=2)throw new ProtocolException("Dungeon scene control must contain two bytes");
        return(body[0],body[1]);
    }
    public static byte[] SceneControl(ushort actor,byte state,byte kind=0)
    {
        if(state>1)throw new ProtocolException("Unsupported dungeon scene control state");
        if(kind>3)throw new ProtocolException("Unsupported dungeon scene control kind");
        // AF044 N170/033D7DC0 (110CN 0x3fb5480) reads actorU16, stateU8, kindU8 and accepts kind 0..3.
        // Kind0 dispatches opposite scene-control branches for state0 and state1;
        // C1B772 kind1 uses the actor branch for both states across dungeon scenes;
        // kind2/kind3 share the story-map cinematic scene-control branch (0x3fb550f).
        return [(byte)actor,(byte)(actor>>8),state,kind];
    }
    public static (byte X,byte Y,bool Layer) ReadMove(ReadOnlySpan<byte> body)
    {
        if(body.Length is not (64 or 100))throw new ProtocolException("Room movement must contain64 or100 bytes");
        if(body[10]>1)throw new ProtocolException("Room movement layer flag is not a native boolean");
        return(body[0],body[1],body[10]==1);
    }
    public static LocalDungeonDeathReport ReadDeathReport(ReadOnlySpan<byte> body)
    {
        // Matched native sender3CE2680: fixed74 bytes plus14 per entry.
        // The final4 bytes have not been proved to be a checksum; retain them.
        if(body.Length<74 || body.Length!=74+14*body[30])
            throw new ProtocolException("Death report must contain74 plus14 bytes per declared entry");
        var r=new PacketReader(body);
        uint actor=r.U32();ushort owner=r.U16();ulong field6=r.U64();uint field14=r.U32();
        ulong field18=r.U64();uint field26=r.U32();byte count=r.U8();
        var entries=ImmutableArray.CreateBuilder<LocalDungeonDeathEntry>(count);
        for(int i=0;i<count;i++)entries.Add(new(r.U16(),r.U16(),r.U64(),r.U16()));
        var tail=r.Raw(39).ToArray().ToImmutableArray();var trailer=r.Raw(4).ToArray().ToImmutableArray();r.End();
        return new(actor,owner,field6,field14,field18,field26,entries.MoveToImmutable(),tail,trailer,body.ToArray().ToImmutableArray());
    }
    // CMD16 carries native error U16 plus member U8; the four-byte body is
    // already complete and must not use the launcher's two-byte expansion.
    public static byte[] EntryRejected()=>[0,4,0,0];
    // Native ACK16 error22 resolves the member slot and displays dstr49061.
    // Local solo entry uses slot0. This branch has no conditional packet tail.
    public static byte[] EntryFatigueRejected(byte memberSlot=0)=>[0,22,0,memberSlot];
    // Native ACK16 error14 displays dstr46710 (party member level too low).
    // The shared failure reader consumes member U8; this branch has no tail.
    public static byte[] EntryLevelRejected(byte memberSlot=0)=>[0,14,0,memberSlot];
    public static byte[] EntryAccepted(ushort actor)=>new PacketWriter(4).U8(1).U8(3).U16(actor).Bytes();
    // Matched AF044 N27 callback34281C0 switches scene2 at342821D before
    // any body read. Twenty fixed reads cover47 bytes when every list count
    // and optional flag is0; opaque scalar fields keep the existing solo
    // selector's zero projection. This prepares the scene, not a loaded ACK.
    public static byte[] SelectorPreparation47()=>new byte[47];
    public static byte[] DeathRejected(uint actor)=>new PacketWriter(3).U8(0).U16(actor<ushort.MaxValue?(ushort)actor:ushort.MaxValue).Bytes();
    public static byte[] DeathNotice(ushort actor)=>new PacketWriter(8).U16(actor).U16(0).Raw([0,0,255,0]).Bytes();
    public static byte[] Permissions(IReadOnlyList<uint> ids)
        =>Permissions(ids,static _=>true);
    public static byte[] Permissions(IReadOnlyList<uint> ids,Func<uint,bool> allowed)
    {
        if(ids.Count>ushort.MaxValue)throw new ProtocolException("Too many dungeon permissions");
        var w=new PacketWriter(2+ids.Count*5).U16((ushort)ids.Count);
        foreach(uint id in ids)w.U32(id).U8(allowed(id)?(byte)1:(byte)0);
        return w.Bytes();
    }
    /// <summary>
    /// 原生 N5（DNF.exe 0x3fb6bd0）：每项 U32(dungeonId) + I8(permissionLevel)。
    /// 110CN 普通/神界/升级白图使用 0..4；110 英豪白图 0=未解锁、-3(0xFD)=英豪·普通、1..4=英豪·冒险~噩梦。
    /// </summary>
    public static byte[] Permissions(IReadOnlyList<(uint DungeonId,sbyte Level)> rows)
    {
        if(rows.Count>ushort.MaxValue)throw new ProtocolException("Too many dungeon permissions");
        var w=new PacketWriter(2+rows.Count*5).U16((ushort)rows.Count);
        foreach(var (id,level) in rows)w.U32(id).U8(unchecked((byte)level));
        return w.Bytes();
    }
    public static byte[] Info(LocalDungeonWireRun run)=>new PacketWriter(36).U32(run.Dungeon).U8(run.Difficulty).U16(run.ChallengeStage)
        .U8(run.Maze).U8(run.BossX).U8(run.BossY).U8(run.Wisdom?run.BossX:(byte)255).U8(run.Wisdom?run.BossY:(byte)255).U8(run.Wisdom?run.HellType:(byte)0).U8(0).U16(0).U16(12)
        .Raw(new byte[2]).U32(uint.MaxValue).Raw(new byte[6]).U8(0).U8(0).Raw(new byte[4]).Bytes();
    // AF044 N1774/033DE110 reads two U8 values and calls04407F10.
    // N28's mode does not initialize the pillar's presentation globals.
    // This compatibility projection fixes both values to the already frozen
    // outcome:0 R,3 SR epic,6 SSR mythic. It performs no random draw.
    public static byte[] WisdomPreparedDrop(byte type)=>type is 0 or 3 or 6
        ?[type,type]:throw new ProtocolException("Unsupported Wisdom pillar presentation");
    public static byte[] Start(LocalDungeonWireRun run)
    {
        if(run.TransitionMode>2)throw new ProtocolException("Unsupported native scene transition");
        // Native33E3042/33E363E skips map/spawn data for a cached scene and
        // immediately consumes group count then owner. It is not a zero-spawn create.
        if(!run.CreateRoom)return new PacketWriter(16).U8(run.X).U8(run.Y).U8(run.TransitionMode).U32(run.Seed)
            .U8(2).U8(0).U32(1).U8(0).U8(0).U8(255).Bytes();
        foreach(var monster in run.Monsters)
            if(monster.HellPhase!=0&&(!(run.Dungeon==100000151&&monster.HellPhase is 1 or 2 or 3 or 8
                    ||run.Dungeon==100003305u&&monster.HellPhase is 1 or 2
                    ||run.Dungeon is 7191u or 291100268u or 291100293u or 291100308u or 291100309u or 291100317u or 291100319u&&monster.HellPhase is 1 or 2)
                    ||monster.AiScriptIndex is not null||monster.NativeSpawnIndex is not null)
                ||(monster.AiScriptIndex is {} index
                ?index>=64||monster.Code==0||monster.Level==0||monster.Type is not (0 or 3)
                :monster.Type>3)||monster.NativeSpawnIndex is {} source&&(source<10000||source>=20000||monster.Code==0||monster.Level==0)
                ||monster.AiScriptIndex is not null&&monster.NativeSpawnIndex is not null)
                throw new ProtocolException("Dungeon actor lacks a supported native category or AIC script index");
        foreach(var companion in run.Companions)
            if(companion.Code==0 || companion.Level==0 || companion.Type!=5 || companion.ScriptIndex>=64)
                throw new ProtocolException("Dungeon companion lacks a supported native template, level, category or script index");
        long total=run.CreateRoom?(long)run.Monsters.Count+run.Companions.Count:0;
        if(total>byte.MaxValue)throw new ProtocolException("Dungeon spawn count exceeds the native byte width");
        int count=(int)total;
        if(count>byte.MaxValue || count>0&&(run.ActorBase<402 || (uint)run.ActorBase+count>ushort.MaxValue))
            throw new ProtocolException("Dungeon actors exceed their reserved native identity range");
        var w=new PacketWriter(23+count*21).U8(run.X).U8(run.Y).U8(run.TransitionMode).U32(run.Seed)
            .U8(2).U8(0).U32(1).U8(run.CreateRoom?(byte)1:(byte)0).U32(run.Map).U8((byte)count);
        for(int i=0;run.CreateRoom&&i<run.Monsters.Count;i++)
        {
            var m=run.Monsters[i];
            if(m.AiScriptIndex is >=64)throw new ProtocolException("Hostile APC script index exceeds its native bound");
            // Native33E3355 reads an additional U8. The matched SceneCompat
            // AbsentFlag255 stub supplies255 without consuming wire bytes.
            // Event sources have no static map team row. Native3B701B0 passes
            // this U32 directly to the team setter; zero makes them player allies.
            uint team=m.HellPhase!=0||m.NativeSpawnIndex is not null?100U:0U;
            w.U16(m.HellPhase).U32(m.AiScriptIndex is {} script?(uint)script:m.NativeSpawnIndex??(uint)i).U16(checked((ushort)(run.ActorBase+i))).U32(m.Code).U8(m.Level)
                .U8(m.HellPhase!=0?(byte)0:m.AiScriptIndex is null?m.Type:m.Type==3?(byte)8:(byte)5).U8(0).U8(m.HellPhase!=0?(byte)1:(byte)0).U32(team).U8(0);
        }
        for(int i=0;run.CreateRoom&&i<run.Companions.Count;i++)
        {
            var companion=run.Companions[i];
            // Native category5 selects the MapScript AIC vector by ScriptIndex;
            // it shares the patched21-byte spawn grammar, not monster ownership.
            w.U16(0).U32(companion.ScriptIndex).U16(checked((ushort)(run.ActorBase+run.Monsters.Count+i)))
                .U32(companion.Code).U8(companion.Level).U8(companion.Type).U8(0).U8(0).U32(0).U8(0);
        }
        return w.Raw(new byte[3]).U8(255).Bytes();
    }
    // Shared N29 consumes this recipient's actual physical party slot. Solo
    // callers keep the established FF suffix through the existing Start API.
    public static byte[] StartShared(LocalDungeonWireRun run,byte recipientSlot)
    {
        if(recipientSlot>3)throw new ProtocolException("Shared scene requires the actual recipient slot0..3");
        var body=Start(run);body[^1]=recipientSlot;return body;
    }
    // Native33FB3EB reads U64; the following native U32 remains independent.
    // Requires the resource compatibility tool to replace the launcher's U32 shim.
    public static byte[] Loaded(byte level,ulong experience,ushort sp=0,ushort tp=0,uint masteryLevel=0,ulong masteryExperience=0)
        =>new PacketWriter(91).U8(level).U64(experience).U32(0)
            .U16(sp).U16(sp).U16(tp).U16(tp).Raw(new byte[38]).U32(masteryLevel).U64(masteryExperience).Raw(new byte[20]).Bytes();
    public static byte[] State(ushort actor)=>new PacketWriter(4).U8(1).U16(actor).U8(1).Bytes();
}

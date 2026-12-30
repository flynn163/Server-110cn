using System.Buffers.Binary;
using System.Text;

namespace Serve100.Protocol;

public sealed record LocalCreateCharacterRequest(byte Job, string Name, byte[] Options);
public sealed record LocalSelectCharacterRequest(ushort Index);
public sealed record LocalCharacterRequest(ushort Target,byte Mode);
public sealed record LocalBootstrapRequest(byte[] Opaque)
{
    // Native tutorial sender: U8(0), U32(stage), U8(1). Other guide stages
    // remain opaque and must not complete a pending opening.
    public bool CompletesOpening=>Opaque is [0,31,0,0,0,1];
}
public sealed record LocalExitRequest(byte Reason);
public sealed record LocalPingRequest(byte[] Opaque, uint Tick);
public sealed record LocalQuestAcceptRequest(ushort QuestId);
public sealed record LocalTownChangeRequest(uint Town, byte Area, ushort X, ushort Y, byte Direction,
    uint PreviousTown, byte PreviousArea, byte[] OpaqueTail)
{
    public bool IsAirshipReservedDestination => Town == uint.MaxValue - 1 && Area == byte.MaxValue - 1
        && X == 0 && Y == 0 && Direction == 5 && PreviousTown == 76 && PreviousArea == 0
        && OpaqueTail is [0, 0, 0, 0, 0, 0];

    // The matched WarpGate producer writes previousArea U16, an opaque U32=0
    // and kind5/6. Retain the historical DTO and unrelated six-byte tails.
    public byte CanonicalSeriaWarpKind => OpaqueTail.Length==6 && OpaqueTail.AsSpan(0,5).IndexOfAnyExcept((byte)0)<0
        && OpaqueTail[5] is 5 or 6 ? OpaqueTail[5] : (byte)0;
    // NPC confirmation window 0x543 writes target NPC U32 at body16;
    // previousArea's high byte and transfer kind remain zero.
    public uint CanonicalTargetNpcId => OpaqueTail.Length==6 && OpaqueTail[0]==0 && OpaqueTail[5]==0
        ?System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(OpaqueTail.AsSpan(1,4)):0;
}
public sealed record LocalPositionRequest(ushort X, ushort Y, byte GridDirection, ushort Speed);
public sealed record LocalMotionRequest(ushort X, ushort Y, byte GridDirection, ushort Speed,
    byte VisualState, ushort StateParameter);

/// <summary>Native stat fields used by the current local actor projection.</summary>
public sealed record LocalStatsView(uint HpMax, uint MpMax, ushort Strength, ushort Vitality,
    ushort Intelligence, ushort Spirit, short FireResistance, short WaterResistance,
    short DarkResistance, short LightResistance, uint InventoryLimit, ushort HpRegenSpeed,
    ushort MpRegenSpeed, uint MoveSpeed, ushort AttackSpeed, ushort CastSpeed,
    ushort HitRecovery, ushort JumpPower, uint Weight);

/// <summary>
/// Wire projection of a local character with an optional plain weapon, no learned skills or pet.
/// Stats is the independently validated native 92-byte stat block. This DTO owns
/// no gameplay state and does not reference the Game project.
/// </summary>
public sealed record LocalCharacterView(ushort Id, string Name, byte Job, byte Level, byte GrowType,
    uint Created, byte[] Stats, bool TutorialDone, byte Town=38, byte Area=1, ushort X=450,
    ushort Y=234, byte Direction=5, byte AreaState=3, ulong Experience=0,
    ushort FatigueUsed=0, ushort FatigueLimit=156, LocalWeaponView? Weapon=null)
{
    public IReadOnlyList<LocalEquipmentView> Worn { get; init; } = [];
    public IReadOnlyList<uint> EquippedRunes { get; init; } = [];
    public IReadOnlyList<LocalWeiyangWornView> WeiyangWorn {get;init;} = [];
    public LocalCreatureView? Pet { get; init; }
    public LocalCreatureView? PetSkin { get; init; }
    public LocalNameTagView? NameTag { get; init; }
    public IReadOnlyList<LocalActorSkillView> Skills { get; init; } = [];
    public IReadOnlyList<LocalActorSkillView>? SecondSkills {get;init;}
    public byte SkillStyle {get;init;}=255;
    public (byte First, byte Second) AttackTypes {get;init;}
    public ushort BuffSkill {get;init;}
    public byte EquipmentSlotMask { get; init; }
    public bool RenamePending {get;init;}
    public bool PurchasedRename {get;init;}
    public byte ServerGroup { get; init; }
    public byte Channel { get; init; }
    public LocalDisguiseView? Disguise { get; init; }
    public LocalUniqueAvatarActionView? UniqueAvatarAction {get;init;}
    public byte? ShowcasePosition {get;init;}
    public LocalGuildMembershipView? Guild {get;init;}
    public uint PersonalPowerWarPoints {get;init;}
    public string? AdventureName {get;init;}
    public uint AdventureLevel {get;init;}
    public LocalMarriageBonusView? MarriageBonuses {get;init;}
    public byte ExpertJob {get;init;}
    public uint ExpertExperience {get;init;}
    public uint MasteryLevel {get;init;}
    public ulong MasteryExperience {get;init;}
    public uint Fame {get;init;}
    public uint PartyFrameId {get;init;}
    public uint PartyRequestFrameId {get;init;}
    public uint CharacterInfoBgId {get;init;}
    public uint PartyListFrameId {get;init;}
    public uint CloneTitleId {get;init;}
    public uint WeaponSkinId {get;init;}
    public LocalEquipmentSpecificityView? EquipmentSpecificity {get;init;}
    // Native 110CN N2 Mode 1/3 8B pocket counts (0x143fca5c4 -> 0x1448a5600 -> CUser+0x11b48):
    // [0..3] I32 pocket gold (0x143c7dda6), [4..5] I16 avatar count (0x143c753c9), [6..7] I16 hatched creature count (0x144628a50).
    public uint PocketGold {get;init;}
    public ushort PocketAvatarCount {get;init;}
    public ushort PocketCreatureCount {get;init;}
    // Native 110CN N2 Mode 0 (0x4306826 -> userInfo+0x400):
    // BlackDiamond=true renders #FADC64 yellow name + diamond badge (pcroompremiumreward.img frame 3).
    public bool BlackDiamond {get;init;}
    // Native 110CN N2 Mode 1 (+0x12, 0x4305a98) / Mode 3 (+0x0a, 0x43088d3) -> 0x14489dab0 (CUser+0x119b1):
    // Crystal contract selection (0=Black/Dark, 1=White/Light, 2=Red/Fire, 3=Blue/Ice, 4=Clear, 5=Gold, 0xFF=inactive).
    public byte CrystalContractSelection {get;init;}=byte.MaxValue;
}
public sealed record LocalEquipmentSpecificityView(
    uint TotalOptionLevel,
    byte Category,
    byte SelectedCount,
    uint Slot0,
    uint Slot1,
    uint Slot2,
    uint Slot3,
    uint Slot4,
    uint Slot5 = 0);
public sealed record LocalGuildMembershipView(uint Id,string Name,uint Mark);
public sealed record LocalMarriageBonusView(byte RingLevel,uint RoomScore);
public sealed record LocalUniqueAvatarActionView(byte Action,byte Kind);
public sealed record LocalDisguiseView(byte Kind,uint TemplateId);
public sealed record LocalActorSkillView(ushort Slot,ushort Id,byte Level);
public sealed record LocalNameTagView(uint TemplateId,uint ExpiresAt);

public sealed record LocalWeaponView(uint TemplateId,uint QualitySeed,ushort Durability);
public sealed record LocalWeiyangWornView(byte Slot,uint TemplateId,byte[] Native16);

/// <summary>
/// Local account/character/town bytes from fixed fae508c character and scene
/// builders. These methods return bodies; PacketCodec owns headers and CRC.
/// Unimplemented inventory/quest/skill notices are not fabricated here.
/// </summary>
public static class LocalEntryPackets
{
    public const byte RequestClass=1, NotificationClass=0;
    public const int StatsBytes=92, MaximumCharacters=100;
    public const ushort LoginOpcode=1, RosterOpcode=2, ExitOpcode=3, SelectOpcode=4,
        CreateOpcode=5, ReturnOpcode=7, ListOpcode=8, PositionOpcode=22, AreaOpcode=23,
        TownOpcode=24, FatigueOpcode=36, TownChangeOpcode=36, MotionOpcode=623,
        RoomReturnOpcode=1418, SyncOpcode=120, BootstrapOpcode=143,
        SceneIndexInitializeOpcode=376, SceneCompleteOpcode=124, ActorDisplayOpcode=9, QuestAcceptOpcode=31,
        EmptyRosterProbeOpcode=679, NameOpcode=692, LevelOpcode=1378, PingOpcode=1715;
    public const byte NameUnavailable=20, CreateNameUnavailable=18, SlotsFull=4;
    private static readonly Encoding CharacterEncoding=CreateEncoding();

    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    public static void ReadListRequest(ReadOnlySpan<byte> body)
    {
        if(!body.SequenceEqual(new byte[]{255,255,2}))
            throw new ProtocolException("Local roster request must be FF FF 02");
    }
    // C1 contains legacy identity/credential material. Transport admission is
    // authoritative; only validate its envelope, never log or authenticate it.
    public static void ValidateTransportLoginEnvelope(ReadOnlySpan<byte> body)
    {
        if(body.Length is 0 or >4096)throw new ProtocolException("Legacy login body exceeds its bounded envelope");
    }
    public static LocalCharacterRequest ReadCharacterRequest(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);ushort target=reader.U16();byte mode=reader.U8();reader.End();
        if(mode==2)ReadListRequest(body);
        else if(mode!=3)throw new ProtocolException("Unsupported local character request mode");
        return new(target,mode);
    }
    public static void ReadEmptyRosterProbeRequest(ReadOnlySpan<byte> body)
    {
        // Fixed fae source gates this one-time probe after a truly empty
        // roster. No independent captured request has been found; the owner
        // supplies the phase/empty-roster condition and returns failure 00 00.
        if(!body.SequenceEqual(new byte[]{32,0}))
            throw new ProtocolException("Empty roster probe must be 20 00");
    }
    public static void ReadEmptyRequest(ReadOnlySpan<byte> body)
    {
        if(!body.IsEmpty)throw new ProtocolException("Local request must have an empty body");
    }
    public static LocalTownChangeRequest ReadTownChangeRequest(ReadOnlySpan<byte> body)
    {
        if(body.Length!=21)throw new ProtocolException("Town change request must contain 21 bytes");
        var reader=new PacketReader(body);uint town=reader.U32();byte area=reader.U8();
        ushort x=reader.U16(),y=reader.U16();byte direction=reader.U8();
        uint previousTown=reader.U32();byte previousArea=reader.U8();
        // Retain the six bytes for ordinary sources. CanonicalSeriaWarpKind
        // separately recognizes the matched WarpGate producer's zero prefix.
        byte[] opaque=reader.Raw(6).ToArray();reader.End();
        var request = new LocalTownChangeRequest(town,area,x,y,direction,previousTown,previousArea,opaque);
        if (previousTown > int.MaxValue || town > int.MaxValue && !request.IsAirshipReservedDestination)
            throw new ProtocolException("Town request exceeds the fixed fae signed identifier boundary");
        return request;
    }

    public static void ReadRoomReturnRequest(ReadOnlySpan<byte> body)=>ReadEmptyRequest(body);
    public static LocalPositionRequest ReadPositionRequest(ReadOnlySpan<byte> body)
    {
        // Native35 producer03C3FE20 uses the same actor+DC8/+DC4 grid
        // calculation as623:1..9. This byte is not the actor's stored facing.
        if(body.Length!=7)throw new ProtocolException("Native town position request must contain 7 bytes");
        var reader=new PacketReader(body);ushort x=reader.U16(),y=reader.U16();byte grid=reader.U8();
        ushort speed=reader.U16();reader.End();
        if(grid is <1 or >9)throw new ProtocolException("Native position axis code must be 1 to 9");
        return new(x,y,grid,speed);
    }
    public static LocalMotionRequest ReadMotionRequest(ReadOnlySpan<byte> body)
    {
        // Native producer03C3FC00..03C3FE13 writes this complete 13-byte body.
        // Its grid code is1..9, also written by the seven-byte C2S35 producer.
        if(body.Length!=13)throw new ProtocolException("Native town motion request must contain 13 bytes");
        var reader=new PacketReader(body);ushort x=reader.U16(),y=reader.U16();byte grid=reader.U8();
        ushort speed=reader.U16();byte state=reader.U8();ushort parameter=reader.U16();
        byte reservedByte=reader.U8();ushort reservedWord=reader.U16();reader.End();
        if(grid is <1 or >9)throw new ProtocolException("Native motion axis code must be 1 to 9");
        if(reservedByte!=0 || reservedWord!=0)throw new ProtocolException("Native motion reserved tail must be zero");
        // The owner decides which state/parameter forms it implements. These
        // are not silently truncated into the seven-byte legacy35 request.
        return new(x,y,grid,speed,state,parameter);
    }
    public static LocalQuestAcceptRequest ReadQuestAcceptRequest(ReadOnlySpan<byte> body)
    {
        // Fixed fae ClientRequests.Quest accepts a U16 ID, optionally
        // preceded by U16 opcode echo. The matched live client uses four bytes.
        if(body.Length is not (2 or 4))throw new ProtocolException("Quest accept request must be two or four bytes");
        var reader=new PacketReader(body);
        if(body.Length==4 && reader.U16()!=QuestAcceptOpcode)throw new ProtocolException("Quest accept opcode echo mismatch");
        ushort id=reader.U16();reader.End();
        if(id is 0 or >=30000)throw new ProtocolException("Quest accept ID outside fixed fae boundary");
        return new(id);
    }
    public static string ReadNameRequest(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);string name=ReadName(ref reader);reader.End();return name;
    }
    public static LocalCreateCharacterRequest ReadCreateRequest(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);byte job=reader.U8();
        if(job>15)throw new ProtocolException("Character creation job exceeds the native field range");
        string name=ReadName(ref reader);
        if(reader.Remaining>64)throw new ProtocolException("Character creation options exceed the fae opaque boundary");
        // The supported native twelve-byte tail is validated separately, before
        // converting its selected branch into a Game command.
        return new(job,name,reader.Raw(reader.Remaining).ToArray());
    }
    public static bool IsSupportedCreateOptions(byte job,ReadOnlySpan<byte> options)
    {
        // Native 007E53CE..007E54CE writes twelve U8 fields after the name;
        // offset8 comes from the selected branch, followed by three zero bytes.
        // Keep the remaining flags constrained to the observed ordinary shape.
        return job<=15 && (options.IsEmpty
            || options.Length==12 && options[..8].SequenceEqual(new byte[]{0,0,0,0,0,0,255,0})
                && options[8]<=5 && options[9..].IndexOfAnyExcept((byte)0)<0);
    }
    public static byte ReadCreateGrowType(byte job,ReadOnlySpan<byte> options)
    {
        if(!IsSupportedCreateOptions(job,options))throw new ProtocolException("Unsupported character creation options");
        return options.IsEmpty?(byte)0:options[8];
    }
    public static LocalSelectCharacterRequest ReadSelectRequest(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);var result=new LocalSelectCharacterRequest(reader.U16());reader.End();return result;
    }
    public static LocalBootstrapRequest ReadBootstrapRequest(ReadOnlySpan<byte> body)
    {
        if(body.Length!=6)throw new ProtocolException("Local bootstrap request must have six opaque bytes");
        return new(body.ToArray());
    }
    public static LocalExitRequest ReadExitRequest(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);var result=new LocalExitRequest(reader.U8());reader.End();return result;
    }
    public static LocalPingRequest ReadPingRequest(ReadOnlySpan<byte> body)
    {
        var reader=new PacketReader(body);byte[] opaque=reader.Raw(13).ToArray();
        var result=new LocalPingRequest(opaque,reader.U32());reader.End();return result;
    }
    internal static string ReadName(ref PacketReader reader)
    {
        ReadOnlySpan<byte> raw=reader.Block(30);
        if(raw.Length<2)throw new ProtocolException("Character name must contain 2 to 30 encoded bytes");
        string name;
        try{name=CharacterEncoding.GetString(raw).TrimEnd('\0');}
        catch(DecoderFallbackException){throw new ProtocolException("Character name is invalid GB18030");}
        // Semantic name rules belong to the business owner so a known name/
        // create rejection can use its verified failure envelope. The parser
        // owns strict decoding and the encoded block boundary only.
        return name;
    }
    public static byte[] EncodeCharacterName(string name)=>NameBytes(name);
    private static byte[] NameBytes(string name)
    {
        ValidateName(name);byte[] bytes;
        try{bytes=CharacterEncoding.GetBytes(name);}
        catch(EncoderFallbackException){throw new ProtocolException("Character name cannot be encoded as GB18030");}
        if(bytes.Length is <2 or >30)throw new ProtocolException("Character name must contain 2 to 30 encoded bytes");
        return bytes;
    }
    private static void ValidateName(string name)
    {
        if(name is null || name.Length<2 || name.Any(c=>char.IsControl(c) || char.IsWhiteSpace(c)))
            throw new ProtocolException("Invalid character name");
    }
    private static PacketWriter String(PacketWriter writer,string name)=>writer.Block(NameBytes(name));
    private static void Validate(LocalCharacterView character,bool allowClient110=false)
    {
        ArgumentNullException.ThrowIfNull(character);
        byte maxJob=allowClient110?Client110EntryPackets.MaximumJob:(byte)15;
        if(character.Id==0 || character.Job>maxJob || character.Level==0 || character.Stats is null
            || character.Stats.Length!=StatsBytes || character.Stats[84]>100 || character.FatigueUsed>character.FatigueLimit)
            throw new ProtocolException("Invalid local character wire projection");
        _=NameBytes(character.Name);
        if(character.Disguise is {} disguise&&(disguise.Kind is <1 or >3||disguise.TemplateId is 0 or >int.MaxValue))
            throw new ProtocolException("Disguise projection requires a verified native kind and template");
        if(character.NameTag is {} nameTag && (nameTag.TemplateId is 0 or uint.MaxValue || nameTag.ExpiresAt is 0 or >int.MaxValue))
            throw new ProtocolException("Name tag requires its native template and absolute deadline");
        if(character.Weapon is {} weapon && (weapon.TemplateId is 0 or uint.MaxValue
            || weapon.QualitySeed is 0 or >=999_999_999))throw new ProtocolException("Invalid plain weapon projection");
        if(character.Worn is null || character.Worn.Count>33 || character.Worn.Select(row=>row.Slot).Distinct().Count()!=character.Worn.Count)
            throw new ProtocolException("Invalid complete worn projection");
        foreach(var row in character.Worn)LocalEquipmentPackets.Validate(row);
        if(character.Pet is {} pet)_=LocalSpecialAssetsPackets.Creatures([pet]);
        if(character.PetSkin is {} skin)_=LocalSpecialAssetsPackets.Creatures(character.Pet is {} equipped?[equipped,skin]:[skin]);
        if(character.Skills is null || character.Skills.Count>255 || character.Skills.Any(s=>s.Id==0 || s.Level==0)
            || character.Skills.Select(s=>s.Id).Distinct().Count()!=character.Skills.Count || character.Skills.Select(s=>s.Slot).Distinct().Count()!=character.Skills.Count)
            throw new ProtocolException("Invalid actual learned actor skill set");
        if(character.SkillStyle is not (0 or 1 or 255)||character.SkillStyle!=255&&character.SecondSkills is null
            ||character.SecondSkills is {} other&&(other.Count>255||other.Any(s=>s.Id==0||s.Level==0)
                ||other.Select(s=>s.Id).Distinct().Count()!=other.Count||other.Select(s=>s.Slot).Distinct().Count()!=other.Count))
            throw new ProtocolException("Invalid ordinary actor skill styles");
    }

    public static byte[] Ack()=>[1];
    // Native class1 dispatch consumes resultU8/errorU16; op36 then consumes
    // targetTownU32/targetAreaU8. Error0 takes the native transition cleanup
    // path without selecting an unconfirmed localized failure reason.
    public static byte[] TownChangeRejected(uint town,byte area)=>new PacketWriter(8).U8(0).U16(0).U32(town).U8(area).Bytes();
    // Fixed fae case1418 and independent retry packets726/728. FFFFFFFF
    // preserves the native no-match return selector, followed by actual23/24.
    public static byte[] RoomReturnAccepted()=>[1,255,255,255,255];
    // Verified legacy U8 failure grammar: use only routes with known native
    // failure envelopes. Sync120 and Bootstrap143 have no proven failure form.
    public static byte[] Failure(byte code)=>[0,code];
    public static byte[] BootstrapAccepted()=>[1,0];
    public static byte[] SyncAccepted()=>[0,0];
    // Distinct class0 notification, not the class1 synchronization reply.
    // Fixed fae InitialTown and independent pcap packets234/452 have this
    // body; native033DE190 reads two U8 fields. Their precise semantics and
    // any visual loading-barrier implication remain PENDING.
    public static byte[] TownScene()=>[0,0];
    // Fixed fae InitialTown sends this before actor Mode0. The matching
    // launcher remaps 376 to native 362, whose three-U8 reader initializes
    // the scene container index subsequently read by the Mode0 consumer.
    public static byte[] SceneIndexInitialize()=>[0,0,0];
    // Fixed fae and three independent captured town sequences use an empty
    // notice. The matched launcher synthesizes the native state U32 at its
    // read call without consuming wire bytes. Preserve the empty wire body.
    public static byte[] SceneComplete()=>[];
    public static byte[] ActorDisplayRemove(LocalCharacterView character,bool nativePartyNotices=false)
        =>ActorDisplayRemove(character,nativePartyNotices,allowClient110:false);
    public static byte[] ActorDisplayRemove(LocalCharacterView character,bool nativePartyNotices,bool allowClient110)
    {
        Validate(character,allowClient110);
        if(nativePartyNotices)return LocalPartyPackets.Remove(character.Id,character.ServerGroup,character.Channel);
        // Fixed CharacterPackets.Display(c,true), action3. The fixed9999
        // field is preserved without assigning an unconfirmed gameplay name.
        return new PacketWriter(10).U16(1).U16(9999).U16(character.Id).U8(character.ServerGroup).U8(character.Channel).U8(0).U8(3).Bytes();
    }
    public static byte[] ActorDisplayAdd(LocalCharacterView character,bool nativePartyNotices=false)
        =>ActorDisplayAdd(character,nativePartyNotices,allowClient110:false);
    public static byte[] ActorDisplayAdd(LocalCharacterView character,bool nativePartyNotices,bool allowClient110)
    {
        Validate(character,allowClient110);
        if(nativePartyNotices)return LocalPartyPackets.Self(character.Id,character.ServerGroup,character.Channel);
        var writer=new PacketWriter(128).U16(1).U16(9999).U16(character.Id).U8(character.ServerGroup).U8(character.Channel).U8(0).U8(0).Raw(new byte[2]);
        return String(writer,character.Name).U8(character.Job).U8(character.Level).U32(0).U8(character.GrowType)
            .U16(0).Raw(new byte[2]).U16(0).Raw(new byte[5]).Bytes();
    }
    // Native reader03423D60 consumes status plus three I32 balances. Fixed fae
    // obtains the first from actual account Cera, clamps its wire range and
    // leaves the other two balance categories at zero (names remain PENDING).
    public static byte[] AccountWallet(long cera)=>new PacketWriter(13).U8(1)
        .I32((int)Math.Clamp(cera,0,int.MaxValue)).I32(0).I32(0).Bytes();
    public static byte[] Stats(LocalStatsView stats)
    {
        ArgumentNullException.ThrowIfNull(stats);
        return new PacketWriter(StatsBytes).U32(stats.HpMax).U32(stats.MpMax)
            .U16(stats.Strength).U16(stats.Vitality).U16(stats.Intelligence).U16(stats.Spirit)
            .U16(unchecked((ushort)stats.FireResistance)).U16(unchecked((ushort)stats.WaterResistance))
            .U16(unchecked((ushort)stats.DarkResistance)).U16(unchecked((ushort)stats.LightResistance))
            .Raw(new byte[36]).U32(stats.InventoryLimit).U16(stats.HpRegenSpeed).U16(stats.MpRegenSpeed)
            .U32(stats.MoveSpeed).U16(stats.AttackSpeed).U16(stats.CastSpeed).U16(stats.HitRecovery)
            .U16(stats.JumpPower).U32(stats.Weight).U8(100).Raw(new byte[7]).Bytes();
    }
    public static byte[] PingAccepted(uint tick)=>new PacketWriter(5).U8(1).U32(tick).Bytes();
    public static byte[] Login(uint gamePort,byte channelType=1,uint peerKey=0xde509f65,string advertisedAddress="127.0.0.1",ushort relayCandidatePort=0)
    {
        if(gamePort is 0 or >ushort.MaxValue)throw new ProtocolException("Invalid local game port");
        // fae ScenePackets.Login: native login state and admitted endpoint;
        // no user-supplied account/password request exists in this profile.
        if(channelType is not (1 or 8 or 13 or 22 or 23 or 32 or 36 or 45 or 50 or 52 or 54 or 63 or 66 or 67 or 68 or 69 or 71 or 72 or 73 or 74 or 75 or 76 or 78 or 80 or 81 or 82 or 83 or 84 or 87 or 88 or 91))throw new ProtocolException("Unsupported local channel type");
        // Native ACK1 third payload byte after result is game+1148's channel type.
        return new PacketWriter(64).Raw([1,1,1,channelType,1]).U32(peerKey)
            .Block(ChannelDirectoryPackets.AddressBytes(advertisedAddress)).U32(gamePort).U32(relayCandidatePort).Raw(new byte[2]).Raw([1,1]).Raw(new byte[20]).Bytes();
    }
    // Native ACK3 reads an I32 after success even for channel-change reason1.
    // Zero skips the optional post-exit action before closing the old connection.
    public static byte[] ExitAccepted()=>[1,0,0,0,0];
    public static byte[] CreateAccepted(LocalCharacterView character)
    {
        Validate(character);return String(new PacketWriter(37).U8(1).U16(character.Id),character.Name).Bytes();
    }
    public static byte[] Roster(IReadOnlyList<LocalCharacterView> characters,byte capacity=32,bool showcaseFirstCharacter=false)
    {
        ArgumentNullException.ThrowIfNull(characters);
        if(capacity is <32 or >MaximumCharacters||characters.Count>capacity)throw new ProtocolException("Roster exceeds the purchased native character capacity");
        var writer=new PacketWriter(32768).U8(2).U8((byte)characters.Count).U8(5)
            .U16(capacity).U16(capacity).U16((ushort)characters.Count).U32(0).U16((ushort)characters.Count);
        var ids=new HashSet<ushort>();
        var showcaseSlots=new HashSet<byte>();
        for(int index=0;index<characters.Count;index++)
        {
            var character=characters[index];Validate(character);
            if(character.Job>15)throw new ProtocolException("Legacy 100-cap roster does not support Job > 15");
            if(!ids.Add(character.Id))throw new ProtocolException("Roster contains a duplicate character identity");
            if(character.PurchasedRename&&!character.RenamePending)throw new ProtocolException("Purchased rename projection requires pending entitlement");
            String(writer.U16((ushort)index),character.Name).U8(character.RenamePending?(byte)1:(byte)0)
                .U8(character.PurchasedRename?(byte)1:(byte)0).U8(character.Job)
                .U8(character.GrowType).U8(character.Level).Raw(new byte[2]);
            var worn=Equipment(character);writer.U8(checked((byte)worn.Count));
            foreach(var row in worn)writer.Raw(LocalEquipmentPackets.Summary(row));
            // Native100 tail[65]: 0 is ordinary, positive values are showcase slot+1.
            byte showcase=character.ShowcasePosition??(showcaseFirstCharacter&&index==0?(byte)1:(byte)0);
            if(showcase!=0&&!showcaseSlots.Add(showcase))throw new ProtocolException("Roster showcase positions conflict");
            writer.Raw(new byte[65]).U8(showcase).U16(0);
        }
        return writer.U8(1).U8(0).U32(0).U32(0).Bytes();
    }
    public static byte[] Select(LocalCharacterView character,uint initialTown=0,ulong conquerorRemaining=0,ulong skillMasterRemaining=0,ulong crystalRemaining=0,bool nativeOpening=false,IReadOnlyList<ushort>? questNotifications=null)
    {
        Validate(character);
        if(conquerorRemaining>253402300799UL||skillMasterRemaining>253402300799UL||crystalRemaining>253402300799UL)throw new ProtocolException("Premium duration exceeds supported native range");
        byte count=(byte)((conquerorRemaining==0?0:1)+(skillMasterRemaining==0?0:1)+(crystalRemaining==0?0:1));
        var writer=new PacketWriter(234+count*9).U8(1).U32(0).U32(character.Created).U16(character.Id)
            .U16(character.FatigueUsed).U16(character.FatigueLimit).U16(0).U8(count);
        // AF044 0338C490: count at offset17, followed by type U8 / seconds U64.
        if(conquerorRemaining!=0)writer.U8(22).U64(conquerorRemaining);
        if(skillMasterRemaining!=0)writer.U8(27).U64(skillMasterRemaining);
        if(crystalRemaining!=0)writer.U8(97).U64(crystalRemaining);
        writer.U32(0);
        for(int index=0;index<30;index++)writer.U16(ushort.MaxValue).U32(0);
        if(questNotifications is {Count:>4} || questNotifications?.Any(id=>id is 0 or >=30000)==true
            || questNotifications is not null&&questNotifications.Distinct().Count()!=questNotifications.Count)
            throw new ProtocolException("Invalid saved quest notification projection");
        writer.U32(0); // Additional U16/U32 quest rows.
        // 0338CAC4 -> 0301CAF0 clears the old tracker and reads exactly four
        // U32 IDs, appending nonzero values in order without saving them again.
        for(int index=0;index<4;index++)writer.U32(index<(questNotifications?.Count??0)?questNotifications![index]:0U);
        if(nativeOpening)
        {
            // 0338CAED's installed TownByte reader consumes one byte. The next
            // reader 04F19250 consumes flag/count followed by completed U8 keys.
            writer.U8(checked((byte)initialTown)).U8(0);
        }
        else writer.U8(38).U8(0);
        if(character.TutorialDone)writer.U8(1).U8(31);else writer.U8(0);
        // Legacy profiles retain their direct-town policy. Native opening
        // profiles project the persisted pending/completed state instead.
        return writer.U16(0).U16(0).U8(0).U16(0).U8(0).Bytes();
    }
    public static byte[] Level(LocalCharacterView character)
    {Validate(character);return new PacketWriter(4).U32(character.Level).Bytes();}
    public static (uint Template,string Name,byte Equipped) TownPetAppearance(LocalCharacterView character)
    {
        var pet=character.Pet;
        return pet is {TownDisplay:true}
            ?(character.PetSkin is {RemainingSeconds:not 0} skin?skin.TemplateId:pet.TemplateId,pet.Name,(byte)1)
            :(0u,string.Empty,pet is null?(byte)0:(byte)1);
    }

    public static byte[] Mode0(LocalCharacterView character)=>Mode0(character,false);
    public static byte[] Mode0(LocalCharacterView character,bool nativeTownProfile140)
    {
        Validate(character);var writer=new PacketWriter(1024).U8(0).U16(1).U8(character.ServerGroup).U8(character.Channel);
        // AF044 03750C6D copies raw[10] to player info+4DC: the reservation
        // event flag, not character level. 039F845D rejects class tickets when
        // it is positive. Ordinary characters have no reservation entitlement.
        if(character.UniqueAvatarAction is {} action&&(action.Action is <1 or >3||action.Kind>31||!nativeTownProfile140))
            throw new ProtocolException("Unique avatar action requires a matching native140 town profile");
        var raw=new byte[nativeTownProfile140?140:71];raw[7]=1;raw[44]=1;Array.Fill(raw,(byte)255,67,4);
        if(character.MarriageBonuses is {} marriage)
        {
            // 037515C5 installs the bonus state, ring tier and room score on this actor.
            raw[22]=4;
            raw[23]=marriage.RingLevel;
            BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(24),marriage.RoomScore);
        }
        if(character.AdventureName is {} adventureName)
        {
            var name=CharacterEncoding.GetBytes(adventureName);
            if(name.Length is 0 or >16)throw new ProtocolException("Invalid adventure nameplate length");
            name.CopyTo(raw,50);
        }
        if(nativeTownProfile140){raw[131]=character.UniqueAvatarAction?.Action??1;raw[132]=character.UniqueAvatarAction?.Kind??0;}
        String(writer.Raw(raw).U16(character.Id),character.Name).U8(character.Job).U8(character.GrowType)
            .U8(character.Level).Raw(new byte[3]);
        writer.U8(14);
        var equipment=Equipment(character);
        for(byte slot=0;slot<14;slot++)
        {
            if(equipment.SingleOrDefault(row=>row.Slot==slot) is {} row)writer.Raw(LocalEquipmentPackets.Summary(row));
            else writer.U8(slot).U32(uint.MaxValue).U32(0).U8(0).U32(0).U32(0).U8(0);
        }
        writer.U32(character.NameTag?.TemplateId??0).U32(character.NameTag?.ExpiresAt??0)
            .U32(uint.MaxValue).U32(uint.MaxValue).U8(0).U32(character.Guild?.Id??0).U8(0);
        // Pinned100 3749D90 consumes the optional town pet template, bounded name and actual alive flag.
        var pet=TownPetAppearance(character);
        writer.U32(pet.Template).Block(CharacterEncoding.GetBytes(pet.Name)).U8(pet.Equipped)
            .U8(0).U8(0).U32(0);
        // Native374F9A2 stores this guild id at info+3F0; 374FB26 calls
        // 374A930, which consumes the corresponding DSTR and U32 mark.
        if(character.Guild is {} guild)
        {
            if(guild.Id is 0 or uint.MaxValue||guild.Mark is 0 or >15||!LocalGuildName(guild.Name))throw new ProtocolException("Invalid actor guild projection");
            writer.Block(CharacterEncoding.GetBytes(guild.Name)).U32(guild.Mark);
        }
        else writer.U32(0).U32(0);
        if(character.ExpertJob>4||character.ExpertExperience>int.MaxValue)throw new ProtocolException("Invalid expert job actor projection");
        writer.U32(1)
            // 0374BD75/0374FBB2 -> 0374A5A0 reads job U8/experience U32 into info+490/+494.
            .Raw(new byte[3]).U8(character.ExpertJob).U32(character.ExpertExperience)
            // 0374BD8E/98 -> temporary profile+4A8/+4AC. The accepted Legacy71
            // SceneCompatSites entry AA1E is Absent16 and consumes no bytes.
            // BDC9/BDE3 consume U32/U16 after the form, not before it.
            .U8(character.Disguise?.Kind??0).U32(character.Disguise?.TemplateId??0).U32(0).U16(0);
        // Native37509A5 reads this separate town-bar percentage into info+43C.
        // The town HUD uses it for both strips; the dungeon HUD reads separate
        // actor HP/MP getters. Preserve the owner's existing condition percent
        // (stat byte84), rather than initializing the town cache to zero.
        // 037529A0 decodes bit0 into profile+439; 03747A4B then overwrites
        // actor+1978, the native click/menu guard. Retain the existing bits1/2
        // and keep interaction enabled after every appearance refresh.
        // Mode0 installs the baseline without the N37 level-change notification.
        return writer.U32(character.MasteryLevel).U64(character.MasteryExperience).U8(7).U32(0).U8(character.Stats[84]).U16(0).U8(0).U16(0).U8(0)
            .U16(0).U8(character.SkillStyle).U8(0).U32(0).Bytes();
    }
    private static bool LocalGuildName(string name)
    {
        try{return !string.IsNullOrWhiteSpace(name)&&!name.Any(char.IsControl)&&CharacterEncoding.GetByteCount(name)<=14;}
        catch(EncoderFallbackException){return false;}
    }
    public static byte[] Mode1(LocalCharacterView character,bool full=false)
    {
        Validate(character);var writer=new PacketWriter(8192).U8(1).U16(1).U8(character.ServerGroup).U8(character.Channel).Raw(new byte[16])
            .U16(character.Id).U64(character.Experience).U32(StatsBytes).Raw(character.Stats).U8(character.EquipmentSlotMask);
        EquipmentRows(writer,full?Equipment(character):[],full?character.Pet:null,full?character.PetSkin:null,character.WeiyangWorn);
        // 0374CEE0 reads the selected BUFF skill and an equipment-row count here.
        // This is not an actor binding ID; full only controls the worn rows above.
        // Native0374B1C0 is the slot30 NameTag endpoint, not a pet template/serial pair.
        writer.U16(character.BuffSkill).U8(0).U32(character.NameTag?.TemplateId??0).U32(character.NameTag?.ExpiresAt??0).U8(character.SkillStyle);
        // Both native actor trees use their own learned set; shortcut slots are in the separate noti19 protobuf.
        for(int tree=0;tree<2;tree++)
        {var skills=tree==0?character.Skills:character.SecondSkills??character.Skills;
            writer.U8((byte)skills.Count);foreach(var skill in skills.OrderBy(s=>s.Id))writer.U16(skill.Id).U8(skill.Level);}
        // 0374E296 installs the account level on the actor before native stat recomputation.
        return writer.U8(character.Pet?.Level??0).Raw(new byte[5]).U32(0).U32(character.AdventureLevel).U32(0).U8(0).U8(0).Bytes();
    }
    public static byte[] Mode3(LocalCharacterView character)
    {
        // The inspected actor carries its own level at offset zero of the eight-byte detail header.
        Validate(character);var writer=new PacketWriter(8192).U8(3).U16(1).U8(character.ServerGroup).U8(character.Channel).U32(character.AdventureLevel).U32(0)
            .U16(character.Id).U64(character.Experience).U32(StatsBytes).Raw(character.Stats).U8(character.EquipmentSlotMask);
        EquipmentRows(writer,Equipment(character),character.Pet,character.PetSkin,character.WeiyangWorn);
        return writer.U32(character.NameTag?.TemplateId??0).U32(character.NameTag?.ExpiresAt??0).U8(character.SkillStyle).Raw(new byte[2]).U8(character.Pet?.Level??0)
            // Mode3 dispatch03748D0B ->03752010, then0375269F ->0374B4E0.
            // Its U16/U32/DSTR/U8/U8 block writes this U32 to actor info+488.
            .Raw(new byte[12]).Raw(new byte[5]).U32(0).U16(0).U32(character.PersonalPowerWarPoints).U32(0).U8(0)
            .U8(0).U32(0).U8(0).U8(0).Bytes();
    }
    private static IReadOnlyList<LocalEquipmentView> Equipment(LocalCharacterView character)=>character.Worn.Count!=0
        ?character.Worn.OrderBy(row=>row.Slot).ToArray():character.Weapon is {} weapon
            ?[new(12,weapon.TemplateId,weapon.QualitySeed,weapon.Durability,new byte[119])]:[];
    private static void EquipmentRows(PacketWriter writer,IReadOnlyList<LocalEquipmentView> worn,LocalCreatureView? pet,
        LocalCreatureView? skin,IReadOnlyList<LocalWeiyangWornView> jade)
    {
        writer.U8(checked((byte)(worn.Count+(pet is null?0:1)+(skin is null?0:1))));
        foreach(var row in worn)writer.Raw(LocalEquipmentPackets.ActorRow(row));
        if(pet is not null)writer.Raw(LocalEquipmentPackets.ActorCreature(pet));
        if(skin is not null)writer.Raw(LocalEquipmentPackets.ActorCreature(skin,33));
        writer.U32(0);
        // Native033EDC30 reads the jade block at033EEE0F after the U32 at033EEAFB.
        // It clears actor slots200..208 first, including for a stats-only Mode1.
        if(jade is null||jade.Count>9||jade.Any(row=>row is null||row.Slot is <200 or >208
            ||row.TemplateId is 0 or uint.MaxValue||row.Native16 is not {Length:16})
            ||jade.Select(row=>row.Slot).Distinct().Count()!=jade.Count)
            throw new ProtocolException("Actor jade requires unique worn slots and complete native16 rows");
        writer.U8(checked((byte)jade.Count));
        foreach(var row in jade)writer.U8(row.Slot).U32(row.TemplateId).Raw(row.Native16);
    }
    public static byte[] Position(LocalCharacterView character)
    {Validate(character);return Position(character.Id,character.X,character.Y,character.Direction);}
    public static byte[] Position(ushort id,ushort x,ushort y,byte direction,ushort speed=100)
    {
        if(id==0)throw new ProtocolException("Town position requires a character ID");
        return new PacketWriter(9).U16(id).U16(x).U16(y).U8(direction).U16(speed).Bytes();
    }
    public static byte[] Area(LocalCharacterView character)
    {Validate(character);return Area(character.Id,character.Town,character.Area,character.X,character.Y,character.Direction,character.AreaState);}
    public static byte[] Area(ushort id,byte town,byte area,ushort x,ushort y,byte direction,byte state)
    {
        if(id==0)throw new ProtocolException("Town area requires a character ID");
        return new PacketWriter(13).U16(id).U32(town).U8(area).U16(x).U16(y).U8(direction).U8(state).Bytes();
    }
    public static byte[] Town(LocalCharacterView character)
    {Validate(character);return new PacketWriter(12).U8(character.Town).U8(character.Area).U16(1).U16(character.Id).U16(character.X).U16(character.Y).U8(character.Direction).U8(character.AreaState).Bytes();}
    public static byte[] Fatigue(LocalCharacterView character)
    {Validate(character);return new PacketWriter(10).U16(character.FatigueUsed).U16(character.FatigueLimit).U16(0).U16(0).U16(0).Bytes();}
}

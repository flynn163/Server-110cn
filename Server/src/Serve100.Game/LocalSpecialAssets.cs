using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

/// <summary>Compactly encodes byte arrays (e.g. 153-byte special cores) as Base64 while seamlessly reading legacy JSON number arrays.</summary>
public sealed class CompactImmutableByteArrayJsonConverter : JsonConverter<ImmutableArray<byte>>
{
    public override ImmutableArray<byte> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
            return reader.GetBytesFromBase64().ToImmutableArray();
        if (reader.TokenType == JsonTokenType.Null)
            return default;
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("Expected Base64 string or byte array.");
        var builder = ImmutableArray.CreateBuilder<byte>(153);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndArray)
                return builder.ToImmutable();
            builder.Add(reader.GetByte());
        }
        throw new JsonException("Unterminated byte array.");
    }

    public override void Write(Utf8JsonWriter writer, ImmutableArray<byte> value, JsonSerializerOptions options)
    {
        if (value.IsDefault)
        {
            writer.WriteNullValue();
            return;
        }
        writer.WriteBase64StringValue(value.AsSpan());
    }
}

public enum LocalSpecialItemKind { Avatar,Pet,PetArtifact,RuneTotem=3,RuneStone=4 }
public sealed record LocalAvatarSocketLayout(ushort First,ushort Second=0,ushort Third=0,ushort Fourth=0,ushort Fifth=0)
{
    public ushort At(int index)=>index switch {0=>First,1=>Second,2=>Third,3=>Fourth,4=>Fifth,_=>throw new ArgumentOutOfRangeException(nameof(index))};
}
// PVF default worn type; an ordinary aura (9) also fits the native appearance endpoint (11).
public sealed record LocalSpecialTemplate(uint TemplateId,LocalSpecialItemKind Kind,ushort WornSlot,
    ushort MaximumDurability,byte MinimumLevel,ushort UsableJobs,string ResourceHash)
{
    // Frozen PVF creation model; existing instances retain their complete detail independently.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public byte InitialAvatarSocketCount {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public ushort InitialAvatarSocketType {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalAvatarSocketLayout? InitialAvatarSocketLayout {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public long? ResourceExpiration {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint RelativeLifetimeSeconds {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool DailyDeletion {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public byte? WeeklyDeletionDay {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool InitialSealed {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalRuneTemplate? Rune {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalRuneStoneTemplate? RuneStone {get;init;}
}
public sealed record LocalAvatarDetail(Guid DetailId,ImmutableArray<byte> Sockets,ImmutableArray<byte> Colors,uint Option);
public sealed record LocalPetDetail(Guid DetailId,uint NativeSerial,string Name,byte Level,uint Exp,byte Satiety,
    long SatietyMicros,byte ModeFlag,byte Evolution,byte EvolutionProgress,byte TailFlag)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalPetSatietyClock? SatietyClock {get;init;}
}
public sealed record LocalPetArtifactDetail(Guid DetailId,byte Color);
public sealed record LocalRuneDetail(Guid DetailId)
{
    public byte First {get;init;}
    public byte Second {get;init;}
    public byte Third {get;init;}
}
public sealed record LocalRuneStoneTemplate(byte Job,ushort GrowTypes,byte Rarity,byte Camp,uint SkillIndex);
public sealed record LocalRuneStoneDetail(Guid DetailId);
public sealed record LocalSpecialAsset(Guid InstanceId,LocalSpecialTemplate Template,byte Location,ushort Slot,
    LocalItemAttributes Attributes,
    [property: JsonConverter(typeof(CompactImmutableByteArrayJsonConverter))] ImmutableArray<byte> Core153,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] LocalAvatarDetail? Avatar=null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] LocalPetDetail? Pet=null,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] LocalPetArtifactDetail? Artifact=null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalRuneDetail? Rune {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalRuneStoneDetail? RuneStone {get;init;}
}
public sealed record LocalSpecialAssetGrant(LocalSpecialTemplate Template,LocalItemAttributes Attributes,
    ImmutableArray<byte> Core153,LocalAvatarDetail? Avatar=null,LocalPetDetail? Pet=null,LocalPetArtifactDetail? Artifact=null)
{
    public LocalRuneDetail? Rune {get;init;}
    public LocalRuneStoneDetail? RuneStone {get;init;}
}
public sealed record LocalSpecialAssetsState(ImmutableArray<LocalSpecialAsset> Items,bool TownDisplay=false)
{
    public ushort AvatarExpansion {get;init;}
    public static LocalSpecialAssetsState Empty {get;}=new([]);
}
public sealed partial record LocalGameplayProfile
{
    public LocalSpecialAssetsState SpecialAssets {get;init;}=LocalSpecialAssetsState.Empty;
    // Called by the one actual prepared transaction. The native32 serial has its own durable allocator.
    public LocalGameplayProfile MaterializeSpecialAssets(Func<Guid> allocateIdentity,Func<uint> allocatePetSerial)
    {
        if(!SpecialAssets.Items.Any(row=>row.InstanceId==Guid.Empty))return this;
        return this with {SpecialAssets=SpecialAssets with {Items=SpecialAssets.Items.Select(row=>row.InstanceId!=Guid.Empty?row:row with
        {InstanceId=allocateIdentity(),Avatar=row.Avatar is {} a?a with {DetailId=allocateIdentity()}:null,
            Pet=row.Pet is {} p?p with {DetailId=allocateIdentity(),NativeSerial=allocatePetSerial()}:null,
            Artifact=row.Artifact is {} r?r with {DetailId=allocateIdentity()}:null,
            Rune=row.Rune is {} rune?rune with {DetailId=allocateIdentity()}:null,
            RuneStone=row.RuneStone is {} stone?stone with {DetailId=allocateIdentity()}:null}).ToImmutableArray()}};
    }
}

public static class LocalSpecialAssetsRules
{
    internal const string DestinationFullReason="Special destination category is full";
    public static bool FitsWornSlot(LocalSpecialTemplate template,ushort slot)=>template.Kind==LocalSpecialItemKind.RuneTotem
        ?slot is >=LocalRuneAssetsRules.FirstWornSlot and <=LocalRuneAssetsRules.LastWornSlot:template.Kind!=LocalSpecialItemKind.RuneStone&&(template.WornSlot==slot
        || template.Kind==LocalSpecialItemKind.Pet&&slot==33
        || template.Kind==LocalSpecialItemKind.Avatar&&template.WornSlot==9&&slot==11);
    public static (byte List,ushort First,ushort Last) Bag(LocalSpecialItemKind kind,ushort expansion=0)
    {
        if(expansion>LocalCashAvatarCapacityRules.MaximumExpansion || expansion%8!=0)throw new InvalidDataException("Avatar expansion is outside its native stages");
        return kind switch
        {LocalSpecialItemKind.Avatar=>(1,0,checked((ushort)(119+expansion))),LocalSpecialItemKind.Pet=>(7,0,159),LocalSpecialItemKind.PetArtifact=>(7,160,215),
            LocalSpecialItemKind.RuneTotem=>(46,LocalRuneAssetsRules.FirstBagSlot,LocalRuneAssetsRules.LastBagSlot),
            LocalSpecialItemKind.RuneStone=>(46,LocalRuneAssetsRules.FirstRuneBagSlot,LocalRuneAssetsRules.LastRuneBagSlot),
            _=>throw new InvalidDataException("Unknown special asset kind")};
    }
    public static Guid DetailIdentity(LocalSpecialAsset row)=>row.Avatar?.DetailId??row.Pet?.DetailId??row.Artifact?.DetailId??row.Rune?.DetailId??row.RuneStone?.DetailId??Guid.Empty;
    public static bool ValidTemplate(LocalSpecialTemplate t)=>t.TemplateId is >0 and <uint.MaxValue && t.MinimumLevel>0 && t.UsableJobs>0
        && (t.ResourceExpiration is null or >0 and <=int.MaxValue) && t.RelativeLifetimeSeconds<=int.MaxValue
        && (t.WeeklyDeletionDay is null or <=6) && !(t.DailyDeletion && t.WeeklyDeletionDay is not null)
        && (t.InitialAvatarSocketLayout is {} layout
            ? t.Kind==LocalSpecialItemKind.Avatar && t.InitialAvatarSocketCount is >=1 and <=5 && t.InitialAvatarSocketType==0
                && Enumerable.Range(0,5).All(i=>i<t.InitialAvatarSocketCount?SocketType(layout.At(i)):layout.At(i)==0)
            : t.InitialAvatarSocketCount==0 && t.InitialAvatarSocketType==0
            || t.Kind==LocalSpecialItemKind.Avatar && t.InitialAvatarSocketCount is >=1 and <=5
                && SocketType(t.InitialAvatarSocketType))
        && (t.Kind==LocalSpecialItemKind.RuneTotem?t.Rune is not null:t.Rune is null)
        && (t.Kind==LocalSpecialItemKind.RuneStone?t.RuneStone is not null:t.RuneStone is null)
        && t.ResourceHash is {Length:64} && IsHex64(t.ResourceHash) && t.Kind switch
        {LocalSpecialItemKind.Avatar=>t.WornSlot<=11 && t.MaximumDurability>0,LocalSpecialItemKind.Pet=>t.WornSlot==26 && t.MaximumDurability==0,
            LocalSpecialItemKind.PetArtifact=>t.WornSlot is >=27 and <=29 && t.MaximumDurability>0,
            LocalSpecialItemKind.RuneTotem=>LocalRuneAssetsRules.ValidTemplate(t),
            LocalSpecialItemKind.RuneStone=>LocalRuneStoneRules.ValidTemplate(t),_=>false};
    private static bool IsHex64(string hash)
    {
        for(int i=0;i<hash.Length;i++)if(!Uri.IsHexDigit(hash[i]))return false;
        return true;
    }
    public static void Validate(LocalSpecialAssetsState state,bool pending=false)
    {
        if(state.AvatarExpansion>LocalCashAvatarCapacityRules.MaximumExpansion || state.AvatarExpansion%8!=0 || state.Items.IsDefault || state.Items.Length>LocalRuneAssetsRules.MaximumSpecialAssets)
            throw new InvalidDataException("Special asset containers or slots are invalid");
        var slots=new HashSet<(byte,ushort)>(state.Items.Length);
        var identities=new HashSet<Guid>(state.Items.Length*2);
        HashSet<uint>? serials=null,runeSkills=null;
        HashSet<(int,byte,uint)>? runeStoneKeys=null;
        foreach(var row in state.Items)
        {
            if(!slots.Add((row.Location,row.Slot)))
                throw new InvalidDataException("Special asset containers or slots are invalid");
            var bag=Bag(row.Template.Kind,state.AvatarExpansion);bool creating=pending && row.InstanceId==Guid.Empty;
            if(!ValidTemplate(row.Template) || (!creating && (!identities.Add(row.InstanceId) || row.InstanceId==Guid.Empty))
                || row.Core153.IsDefault || row.Core153.Length!=153
                || (row.Template.Kind==LocalSpecialItemKind.Avatar?row.Attributes.Durability>254:row.Attributes.Durability>row.Template.MaximumDurability)
                || row.Template.Kind is not (LocalSpecialItemKind.Pet or LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone) && (row.Core153[0x27]>2 || row.Core153[0x3c]>2 || row.Core153[0x47]>3)
                || row.Template.Kind!=LocalSpecialItemKind.Pet && row.Attributes.QualitySeed is 0 or >=999999999
                || !(row.Location==bag.List && row.Slot>=bag.First && row.Slot<=bag.Last
                    // Existing instances from the former shared layout must remain readable until the owner's atomic repair.
                    ||!creating&&row.Location==46&&row.Slot<=319&&row.Template.Kind is LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone
                    ||row.Template.Kind==LocalSpecialItemKind.RuneStone&&row.Location==46&&row.Slot is >=320 and <=328|| row.Location==3
                    && FitsWornSlot(row.Template,row.Slot))
                || (row.Avatar is not null?1:0)+(row.Pet is not null?1:0)+(row.Artifact is not null?1:0)+(row.Rune is not null?1:0)+(row.RuneStone is not null?1:0)!=1)
                throw new InvalidDataException("Special asset complete core, instance or position is invalid");
            Guid detail=DetailIdentity(row);if(creating?detail!=Guid.Empty:detail==Guid.Empty || !identities.Add(detail))
                throw new InvalidDataException("Special detail identity is absent, duplicated or mismatched");
            switch(row.Template.Kind)
            {
                case LocalSpecialItemKind.Avatar:
                    if(row.Avatar is not {} a || a.Sockets.IsDefault || a.Sockets.Length>30 || a.Colors.IsDefault || a.Colors.Length>4)
                        throw new InvalidDataException("Avatar requires bounded socket and color details");break;
                case LocalSpecialItemKind.Pet:
                    if(row.Pet is not {} p || (creating?p.NativeSerial!=0:p.NativeSerial==0 || !(serials??=[]).Add(p.NativeSerial))
                        || p.Level is <1 or >100 || p.Satiety>100 || p.SatietyMicros<0 || p.ModeFlag>1 || p.TailFlag>1)
                        throw new InvalidDataException("Pet complete state or serial is invalid");
                    Text(p.Name);if(p.SatietyClock is {} clock)LocalPetCareRules.ValidateClock(clock);break;
                case LocalSpecialItemKind.PetArtifact:
                    if(row.Artifact is not {} artifact || artifact.Color!=row.Template.WornSlot)
                        throw new InvalidDataException("Pet artifact detail color does not match its native endpoint");break;
                case LocalSpecialItemKind.RuneTotem:
                    if(row.Rune is null || !LocalRuneAssetsRules.Valid(row))
                        throw new InvalidDataException("Talisman requires its complete native core and independent detail identity");
                    if(row.Location==3&&!(runeSkills??=[]).Add(row.Template.Rune!.SkillIndex))
                        throw new InvalidDataException("Equipped talismans cannot repeat the same skill");break;
                case LocalSpecialItemKind.RuneStone:
                    if(!LocalRuneStoneRules.Valid(row))throw new InvalidDataException("Rune stone requires its complete native count and detail identity");
                    if(row.Slot>=320&&!(runeStoneKeys??=[]).Add(((row.Slot-320)/3,row.Template.RuneStone!.Camp,row.Template.RuneStone.SkillIndex)))
                        throw new InvalidDataException("One talisman cannot contain repeated rune camp and skill pairs");break;
            }
        }
    }
    private static void Text(string name)
    {Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);if(name is null || Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetByteCount(name)>29)
            throw new InvalidDataException("Pet name exceeds pinned100 native capacity");}
    public static bool Same(LocalSpecialAsset a,LocalSpecialAsset b)=>a.InstanceId==b.InstanceId && a.Template==b.Template
        && a.Location==b.Location && a.Slot==b.Slot && a.Attributes==b.Attributes && LocalItemRules.Bytes(a.Core153,b.Core153)
        && (a.Avatar is null && b.Avatar is null || a.Avatar is {} x && b.Avatar is {} y && x.DetailId==y.DetailId && x.Option==y.Option
            && LocalItemRules.Bytes(x.Sockets,y.Sockets) && LocalItemRules.Bytes(x.Colors,y.Colors)) && a.Pet==b.Pet && a.Artifact==b.Artifact && a.Rune==b.Rune&&a.RuneStone==b.RuneStone;
    public static bool SameState(LocalSpecialAssetsState a,LocalSpecialAssetsState b)=>a.TownDisplay==b.TownDisplay && a.AvatarExpansion==b.AvatarExpansion && a.Items.Length==b.Items.Length
        && a.Items.All(x=>b.Items.Any(y=>Same(x,y)));
    // An emblem socket change may alter only the avatar detail's socket bytes.
    private static bool SameExceptAvatarSockets(LocalSpecialAsset a,LocalSpecialAsset b)=>a.InstanceId==b.InstanceId&&a.Template==b.Template
        &&a.Location==b.Location&&a.Slot==b.Slot&&a.Attributes==b.Attributes&&LocalItemRules.Bytes(a.Core153,b.Core153)
        &&a.Avatar is {} x&&b.Avatar is {} y&&x.DetailId==y.DetailId&&x.Option==y.Option&&LocalItemRules.Bytes(x.Colors,y.Colors)
        &&a.Pet==b.Pet&&a.Artifact==b.Artifact&&a.Rune==b.Rune&&a.RuneStone==b.RuneStone;
    // New detail follows the source mailbox baseline; only explicit frozen gift lifetimes extend its time fields.
    private static bool SocketType(ushort type)=>type is 1 or 2 or 4 or 8 or 16 or 0xFFEF;
    private static bool NewExpiry(LocalSpecialAsset row)=>row.Template.RelativeLifetimeSeconds>0 || row.Template.DailyDeletion || row.Template.WeeklyDeletionDay is not null
        ? row.Attributes.ExpiresAt is >0 and <=int.MaxValue && (row.Template.ResourceExpiration is null || LocalFixedExpirationPolicy.DisableFixedExpirations || row.Attributes.ExpiresAt<=row.Template.ResourceExpiration)
            && BinaryPrimitives.ReadInt32LittleEndian(row.Core153.AsSpan(56,4))==row.Attributes.ExpiresAt
        : (row.Attributes.ExpiresAt==row.Template.ResourceExpiration || LocalFixedExpirationPolicy.DisableFixedExpirations && row.Attributes.ExpiresAt is null)
            && BinaryPrimitives.ReadInt32LittleEndian(row.Core153.AsSpan(56,4))==(row.Attributes.ExpiresAt??0);
    // GM 直接创建的宠物可携带附魔（卡片模板 ID 写 Core153[14..17]，升级档写 [18]），
    // 装扮可按初始孔位类型写入已镶嵌的徽章（其余字节保持新建基线）。
    private static bool GMNewPetEnchant(LocalSpecialAsset row)
        => row.Template.Kind==LocalSpecialItemKind.Pet && row.Attributes.Enchantment!=0 && row.Attributes.EnchantUpgradeCount<=2
            && BinaryPrimitives.ReadUInt32LittleEndian(row.Core153.AsSpan(14,4))==row.Attributes.Enchantment
            && row.Core153[18]==row.Attributes.EnchantUpgradeCount;
    private static bool GMNewAvatarEmblems(LocalSpecialAsset row)
    {
        if(row.Template.Kind!=LocalSpecialItemKind.Avatar || row.Avatar is not {} detail) return false;
        var initial=InitialAvatarSockets(row.Template);
        if(detail.Sockets.Length!=initial.Length) return false;
        int active=row.Template.InitialAvatarSocketCount*6;
        for(int i=0;i<active;i+=6)
        {
            if(BinaryPrimitives.ReadUInt16LittleEndian(detail.Sockets.AsSpan(i,2))!=BinaryPrimitives.ReadUInt16LittleEndian(initial.AsSpan(i,2))) return false;
            int emblem=BinaryPrimitives.ReadInt32LittleEndian(detail.Sockets.AsSpan(i+2,4));
            if(emblem is not -1 and <=0) return false;
        }
        for(int i=active;i<initial.Length;i++)
            if(detail.Sockets[i]!=initial[i]) return false;
        return detail.Colors.IsEmpty && detail.Option==0;
    }
    private static bool NewBaselineDetails(LocalSpecialAsset row)
    {
        bool petEnchant=GMNewPetEnchant(row);
        return !row.Attributes.Locked && row.Attributes.TitleEnchant is null && NewExpiry(row) && row.Attributes.Reinforcement==0 && row.Attributes.Forge==0
        && row.Attributes.AmplificationType==0 && row.Attributes.AmplificationValue==0
        && (petEnchant || row.Attributes.Enchantment==0 && row.Attributes.EnchantUpgradeCount==0)
        && row.Attributes.Binding==(row.Template.InitialSealed?1:0) && row.Core153[13]==row.Attributes.Binding
        && (row.Template.Kind==LocalSpecialItemKind.RuneTotem?LocalRuneAssetsRules.NewCore(row):
            row.Core153.Where((_,i)=>i is not (>=0 and <=9) and not (11 or 12 or 13) and not (>=56 and <=59)
                && !(petEnchant && i is >=14 and <=18)).All(b=>b==0))
        && (row.Avatar is null || GMNewAvatarEmblems(row))
        && (row.Pet is null || row.Pet is {NativeSerial:0,Level:1,Exp:0,Satiety:100,SatietyMicros:0,ModeFlag:0,Evolution:0,EvolutionProgress:0,TailFlag:0,SatietyClock:null});
    }
    private static bool NewBaseline(LocalSpecialAsset row,ushort expansion)=>row.Location==Bag(row.Template.Kind,expansion).List
        &&row.Slot>=Bag(row.Template.Kind,expansion).First&&row.Slot<=Bag(row.Template.Kind,expansion).Last
        && NewBaselineDetails(row);
    private static bool NewPendingWornRune(LocalSpecialAsset row)
        => row.Template.Kind==LocalSpecialItemKind.RuneTotem && row.Location==3 && row.Slot is >=LocalRuneAssetsRules.FirstWornSlot and <=LocalRuneAssetsRules.LastWornSlot
            && NewBaselineDetails(row)
        || row.Template.Kind==LocalSpecialItemKind.RuneStone && row.Location==46 && row.Slot is >=320 and <=328
            && NewBaselineDetails(row);
    public static void ValidateSpecialTransition(LocalGameplayProfile before,LocalGameplayProfile next,ImmutableHashSet<Guid>? socketed=null,bool allowRemoval=false,bool allowPetArtifactDisassembly=false,bool allowPendingRuneEquip=false)
    {
        Validate(before.SpecialAssets);
        if(ReferenceEquals(before.SpecialAssets,next.SpecialAssets))return;
        Validate(next.SpecialAssets,true);
        if(before.SpecialAssets.TownDisplay!=next.SpecialAssets.TownDisplay)throw new InvalidDataException("Pet display mutation is outside ordinary move/grant scope");
        var nextById=new Dictionary<Guid,LocalSpecialAsset>(next.SpecialAssets.Items.Length);
        foreach(var item in next.SpecialAssets.Items)
            if(item.InstanceId!=Guid.Empty)nextById[item.InstanceId]=item;
        var beforeIds=new HashSet<Guid>(before.SpecialAssets.Items.Length);
        foreach(var row in before.SpecialAssets.Items)
        {
            beforeIds.Add(row.InstanceId);
            nextById.TryGetValue(row.InstanceId,out var actual);
            if(actual is null)
            {
                if(!row.Attributes.Locked && (allowRemoval && row.Location is 1 or 7 or 46
                    || allowPetArtifactDisassembly && row is {Location:7,Template.Kind:LocalSpecialItemKind.PetArtifact}
                        && !row.Attributes.DisjointRestricted && row.Attributes.Amalgamation is null))
                    continue;
                throw new InvalidDataException("Special move must preserve complete instance, core and detail identity");
            }
            var normalized=row with {Location=actual.Location,Slot=actual.Slot};
            if(!(ReferenceEquals(row,actual) || Same(normalized,actual)
                || LocalInventorySortRules.IsOnlySpecialBagSortLockChange(row,actual)
                || LocalItemLockRules.IsOnlySpecialItemLockChange(row,actual)
                || Same(LocalRuneAssetsRules.RepairDuplicateCamps(normalized),actual)
                || socketed is {} allowed && allowed.Contains(row.Avatar?.DetailId??Guid.Empty) && SameExceptAvatarSockets(normalized,actual)))
                throw new InvalidDataException("Special move must preserve complete instance, core and detail identity");
            if(actual.Location==46&&actual.Slot<=319&&(actual.Location!=row.Location||actual.Slot!=row.Slot)
                &&actual.Template.Kind is LocalSpecialItemKind.RuneTotem or LocalSpecialItemKind.RuneStone
                &&!LocalRuneAssetsRules.NativeBagSlot(actual.Template.Kind,actual.Slot))
                throw new InvalidDataException("Rune inventory moves must remain in the item's native page");
            if(actual.Location==3 && actual.Slot==33 && (row.Location!=3 || row.Slot!=33) && !next.PetSkinUnlocked)
                throw new InvalidDataException("Pet skin slot is not unlocked");
            if(actual.Location==3 && actual.Slot==11 && (row.Location!=3 || row.Slot!=11) && !next.AuraSkinUnlocked)
                throw new InvalidDataException("Aura skin slot is not unlocked");
        }
        foreach(var row in next.SpecialAssets.Items)
            if(!beforeIds.Contains(row.InstanceId) && (row.InstanceId!=Guid.Empty
                || !(NewBaseline(row,next.SpecialAssets.AvatarExpansion) || allowPendingRuneEquip && NewPendingWornRune(row))))
                throw new InvalidDataException("Special creation must use complete pending ordinary details");
    }
    public static ImmutableArray<byte> InitialAvatarSockets(LocalSpecialTemplate template)
    {
        if(!ValidTemplate(template))throw new InvalidDataException("Avatar socket creation model is invalid");
        if(template.InitialAvatarSocketCount==0)return [];
        var data=new byte[30];
        for(int i=0;i<template.InitialAvatarSocketCount;i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i*6),template.InitialAvatarSocketLayout?.At(i)??template.InitialAvatarSocketType);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(i*6+2),-1);
        }
        return data.ToImmutableArray();
    }
    public static bool MatchesSpecialMaterialization(LocalGameplayProfile planned,LocalGameplayProfile actual)
    {
        try{Validate(actual.SpecialAssets);}catch(InvalidDataException){return false;}
        if(ReferenceEquals(planned.SpecialAssets,actual.SpecialAssets))return true;
        if(planned.SpecialAssets.TownDisplay!=actual.SpecialAssets.TownDisplay || planned.SpecialAssets.AvatarExpansion!=actual.SpecialAssets.AvatarExpansion
            || planned.SpecialAssets.Items.Length!=actual.SpecialAssets.Items.Length)return false;
        var actualByPos=new Dictionary<(byte Location,ushort Slot),LocalSpecialAsset>(actual.SpecialAssets.Items.Length);
        foreach(var item in actual.SpecialAssets.Items)actualByPos[(item.Location,item.Slot)]=item;
        foreach(var row in planned.SpecialAssets.Items)
        {
            if(!actualByPos.TryGetValue((row.Location,row.Slot),out var real))return false;
            if(row.InstanceId!=Guid.Empty){if(!ReferenceEquals(row,real)&&!Same(row,real))return false;continue;}
            var normalized=real with {InstanceId=Guid.Empty,Avatar=real.Avatar is {} a?a with {DetailId=Guid.Empty}:null,
                Pet=real.Pet is {} p?p with {DetailId=Guid.Empty,NativeSerial=0}:null,Artifact=real.Artifact is {} r?r with {DetailId=Guid.Empty}:null,
                Rune=real.Rune is {} rune?rune with {DetailId=Guid.Empty}:null,
                RuneStone=real.RuneStone is {} stone?stone with {DetailId=Guid.Empty}:null};
            if(!Same(row,normalized))return false;
        }
        return true;
    }
    public static LocalGameplayProfile PlanGrant(LocalGameplayProfile before,ImmutableArray<LocalSpecialAssetGrant> grants)
    {
        if(grants.IsDefault || grants.Length is <1 or >255)throw new InvalidDataException("Special grant batch is invalid");
        var rows=before.SpecialAssets.Items.ToList();foreach(var grant in grants)
        {
            var bag=Bag(grant.Template.Kind,before.SpecialAssets.AvatarExpansion);int slot=Enumerable.Range(bag.First,bag.Last-bag.First+1).FirstOrDefault(n=>rows.All(x=>x.Location!=bag.List || x.Slot!=n),-1);
            if(slot<0)throw new InvalidDataException(DestinationFullReason);
            rows.Add(new(Guid.Empty,grant.Template,bag.List,(ushort)slot,grant.Attributes,grant.Core153,grant.Avatar,grant.Pet,grant.Artifact){Rune=grant.Rune,RuneStone=grant.RuneStone});
        }
        var next=before with {SpecialAssets=before.SpecialAssets with {Items=rows.ToImmutableArray()}};ValidateSpecialTransition(before,next);return next;
    }
}

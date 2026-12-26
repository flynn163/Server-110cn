using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalGameplayProfile
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonCheckpoint? DungeonCheckpoint {get;init;}
}

// A value in the existing character aggregate, committed by the same gameplay
// writer as fatigue, deaths and pickups. It is not a second session/asset owner.
public sealed record LocalDungeonCheckpoint(string Policy,string RunJson,uint ElapsedMilliseconds)
{
    public LocalDungeonCheckpointResource? Resource {get;init;}
    public const string Version="OrdinarySoloCheckpoint/v1";
    private const int MaximumBytes=1024*1024;
    private static readonly JsonSerializerOptions Json=new(){IncludeFields=true,IgnoreReadOnlyProperties=true};

    public static bool Supports(LocalDungeonState run)=>!run.DisableCheckpoint&&run is {RunId:var id,Definition:{} d,PartyMemberCount:1,
        SharedPartyGeneration:var shared,WeiyangEntry:null,ExileEntry:null,BlackPurgatoryEntry:null,
        EvildomWarProof:null,EvildomChallengeProof:null,AbaddonEntry:null,RubyEntry:null,GuildParty:null}
        &&id!=Guid.Empty&&shared==Guid.Empty&&run.Gate>=0&&run.Gate<1000&&run.Gate!=LocalTutorialRules.Gate
        &&d.QuestConnections.IsEmpty&&d.UsesOrdinaryRewards&&d.UsesOrdinaryMonsterDrops&&d.HarlemHell is null
        &&d.OperationHope is null&&d.Watcher is null&&d.Tournament is null&&!d.Abaddon
        &&d.WisdomReward is null&&!LocalStormLaneRules.Supported(d.Id)&&!LocalGuildDungeonRules.Supported(d.Id)
        &&(!LocalStormWrathWeeklyRules.Supports(d.Id)||run.StormWrathWeek!=0)
        &&d.Id!=LocalDungeonSpecialRewardRules.MemoryLand&&d.ResourceHash.Length==64&&d.ResourceHash.All(Uri.IsHexDigit)
        &&d.Rooms.Prepend(d.Start).All(room=>room.CinematicLayer is null)
        &&run.DeadPassiveObjects.All(row=>row.Code<ushort.MaxValue)&&run.PendingBossCleanup.IsEmpty&&run.PendingWisdomLayer is null
        &&!run.InCinematicLayer&&run.NativeSummon is null&&run.MerchantSummon is null&&run.GmApcs.IsEmpty;

    public static LocalCharacter Capture(LocalCharacter character,LocalDungeonState run)
    {
        LocalDungeonCheckpoint? saved=null;
        if(Supports(run)&&run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
        {
            var definition=run.Definition!;var room=run.Room??definition.Start;
            // Resource graphs are prepared once from the PVF. Persist only the
            // immutable identity and mutable facts, never rooms/maps/templates.
            string value=JsonSerializer.Serialize(run with {Definition=null,Room=null},Json);
            long now=Stopwatch.GetTimestamp();
            uint elapsed=run.StartedAtTimestamp<=0||now<run.StartedAtTimestamp?0:
                (uint)Math.Min(uint.MaxValue,(now-run.StartedAtTimestamp)*1000d/Stopwatch.Frequency);
            var checkpoint=new LocalDungeonCheckpoint(Version,value,elapsed)
                {Resource=new(definition.Id,definition.ResourceHash,definition.Difficulty,definition.MazeIndex,
                    definition.ChallengeStage,definition.ResourceVariant,room.X,room.Y,room.MapId){ClassicHellActive=definition.ClassicHellActive,ClassicHellFinalReward=definition.ClassicHell?.FinalReward}};
            // Oversized optional recovery state must not reject a valid game
            // mutation or leave an older checkpoint that could resurrect it.
            // Only serialize the wrapper for exact sizing near the 1 MiB ceiling;
            // ordinary checkpoints are a few KiB and avoid a redundant double encode.
            int valueBytes=Encoding.UTF8.GetByteCount(value);
            if(valueBytes<=MaximumBytes/2-4096||Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(checkpoint,Json))<=MaximumBytes)
                saved=checkpoint;
        }
        return saved==character.Gameplay.DungeonCheckpoint?character:
            character with {Gameplay=character.Gameplay with {DungeonCheckpoint=saved}};
    }

    internal bool IsLegacyStormWrath()
    {
        if(Resource is not {} source||!LocalStormWrathWeeklyRules.Supports(source.Dungeon)
            ||Encoding.UTF8.GetByteCount(RunJson)>MaximumBytes)return false;
        try
        {
            using var json=JsonDocument.Parse(RunJson);
            return json.RootElement.ValueKind==JsonValueKind.Object
                &&(!json.RootElement.TryGetProperty(nameof(LocalDungeonState.StormWrathWeek),out var week)
                    ||week.ValueKind==JsonValueKind.Number&&week.TryGetInt64(out long value)&&value==0);
        }
        catch(JsonException){return false;}
    }

    public LocalDungeonState Restore(LocalAccountSnapshot account,ILocalDungeonCatalog catalog)
    {
        if(Policy!=Version||Resource is not {} original||original.ResourceHash.Length!=64||!original.ResourceHash.All(Uri.IsHexDigit)
            ||Encoding.UTF8.GetByteCount(RunJson)>MaximumBytes||account.Selected is not {} character)
            throw new InvalidDataException("Ordinary dungeon checkpoint identity or capacity is invalid");
        var saved=JsonSerializer.Deserialize<LocalDungeonState>(RunJson,Json)
            ??throw new InvalidDataException("Ordinary dungeon checkpoint is absent");
        if(saved.Definition is not null||saved.Room is not null||saved.CharacterId!=character.Id||saved.Owner==Guid.Empty||saved.Epoch<=0
            ||saved.Phase is not (LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)||saved.Death is not null
            ||character.Gameplay.Progression.Hp==0)
            throw new InvalidDataException("Ordinary dungeon checkpoint does not describe a living supported run");
        var prepared=catalog.GetForCharacter(saved.Gate,original.Dungeon,character,0,[],original.Difficulty,saved.Seed,original.ChallengeStage);
        if(prepared is not null&&prepared.SuddenMissionConfig is not null)
            prepared=LocalSuddenDungeonMissionRules.ApplyEntry(prepared,saved.Seed);
        if(prepared is null||prepared.ResourceHash!=original.ResourceHash||prepared.MazeIndex!=original.MazeIndex
            ||prepared.Id!=original.Dungeon||prepared.Difficulty!=original.Difficulty||prepared.ChallengeStage!=original.ChallengeStage
            ||prepared.ResourceVariant!=original.ResourceVariant)
            throw new InvalidDataException("Ordinary dungeon checkpoint resource has changed");
        if(original.ClassicHellActive)
            prepared=LocalClassicHellRules.Activate(prepared,catalog.PrepareClassicHell(saved.Gate,prepared,saved.Seed)
                ??throw new InvalidDataException("已保存的旧深渊房间配置已变更。"));
        if(original.ClassicHellActive&&prepared.ClassicHell?.FinalReward!=original.ClassicHellFinalReward)
            throw new InvalidDataException("Classic hell checkpoint reward policy changed; return to town before starting a new run");
        var room=prepared.Rooms.Prepend(prepared.Start).FirstOrDefault(r=>r.X==original.RoomX&&r.Y==original.RoomY&&r.MapId==original.MapId)
            ??throw new InvalidDataException("Ordinary dungeon checkpoint room is no longer prepared");
        if(!Supports(saved with {Definition=prepared,Room=room}))
            throw new InvalidDataException("Ordinary dungeon checkpoint resource is no longer supported");
        return saved with {Owner=account.OwnerGuid,Epoch=account.Epoch,Definition=prepared,Room=room,
            ReceiptOwner=saved.FactOwner,ReceiptEpoch=saved.FactEpoch,Phase=LocalDungeonPhase.Loading,
            InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty,InitializedLayers=ImmutableHashSet<(byte,byte)>.Empty,
            PendingBossCleanup=ImmutableDictionary<ushort,LocalDungeonPendingCleanup>.Empty,PendingWisdomLayer=null,
            StartedAtTimestamp=Stopwatch.GetTimestamp()-(long)(ElapsedMilliseconds*(double)Stopwatch.Frequency/1000)};
    }
}

public sealed record LocalDungeonCheckpointResource(uint Dungeon,string ResourceHash,byte Difficulty,byte MazeIndex,
    ushort ChallengeStage,uint ResourceVariant,byte RoomX,byte RoomY,uint MapId)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool ClassicHellActive {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalClassicHellFinalReward? ClassicHellFinalReward {get;init;}
}

public sealed record LocalDungeonResumeCommand(bool DiscardOnly=false):SessionCommand;

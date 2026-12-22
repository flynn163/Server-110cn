using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalSkillBuild(ImmutableArray<LocalLearnedSkill> Skills,ushort Sp,ushort Tp)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<byte>? CommandLocks {get;init;}
}

public sealed partial record LocalGameplayProfile
{
    // Absence is the migration marker; never replace an existing duel build.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalSkillBuild? DuelSkills { get; init; }
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<byte>? CommandLocks {get;init;}
    /// <summary>
    /// Raw 20-byte (5 * [U16 skillId, U8 enabled, U8 pad]) per-skill additional
    /// On/Off settings uploaded by C1904 and replayed via N2079 on login.
    /// </summary>
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<byte>? SkillAdditionalData {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableDictionary<ushort,ImmutableArray<byte>>? SkillCommands {get;init;}
    /// <summary>
    /// The six combination chains as the client last uploaded them through C2S
    /// class1/500. The client owns the sequencing and rewrites the PVF preset
    /// itself (observed: root 122 arrived as [58] while the PVF declares [31]),
    /// so once this field exists it replaces the preset as the projection source.
    /// Absent means "never uploaded": fall back to the PVF preset trimmed by what
    /// the character actually learned.
    /// </summary>
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public ImmutableArray<LocalComboGroup>? ComboChains {get;init;}
}

public sealed record LocalSkillCommandUpdate(ushort Id,ImmutableArray<byte> Keys);

public static class LocalSkillCommands
{
    public const int MaximumEntries=64,MaximumKeys=8;
    public static void Validate(ImmutableDictionary<ushort,ImmutableArray<byte>>? commands)
    {
        if(commands is not {} map)return;
        if(map.Count>MaximumEntries||map.Any(pair=>pair.Key==0||pair.Value.IsDefault
            ||pair.Value.Length>MaximumKeys))throw new InvalidDataException("Invalid skill command configuration");
    }
    // The native save carries the complete desired command list: an empty list
    // clears every custom command, a row with an empty key sequence removes that
    // skill, and duplicate skill rows are rejected. The committed profile is the
    // normalized list, so the ACK, JSON profile and login N19 projection agree.
    public static LocalGameplayProfile Save(LocalGameplayProfile profile,IReadOnlyList<LocalSkillCommandUpdate> entries)
    {
        Validate(profile.SkillCommands);
        if(!profile.Initialized)throw new LocalSkillRuleException("Skill profile is not initialized",7);
        if(entries.Count>MaximumEntries)
            throw new LocalSkillRuleException("Skill command list exceeds its native bound",7);
        if(entries.Select(entry=>entry.Id).Distinct().Count()!=entries.Count)
            throw new LocalSkillRuleException("Skill command list contains duplicate skills",7);
        var learned=profile.Skills.Select(skill=>skill.Id).ToHashSet();
        var map=ImmutableDictionary.CreateBuilder<ushort,ImmutableArray<byte>>();
        foreach(var entry in entries)
        {
            if(entry.Id==0||!learned.Contains(entry.Id))
                throw new LocalSkillRuleException("Skill command requires a learned skill",7);
            if(entry.Keys.IsDefault||entry.Keys.Length>MaximumKeys)
                throw new LocalSkillRuleException("Skill command sequence exceeds its native width",7);
            if(entry.Keys.Length==0)continue;
            map[entry.Id]=entry.Keys;
        }
        var next=map.ToImmutable();
        var before=profile.SkillCommands??ImmutableDictionary<ushort,ImmutableArray<byte>>.Empty;
        bool same=before.Count==next.Count&&next.All(pair=>before.TryGetValue(pair.Key,out var keys)&&keys.SequenceEqual(pair.Value));
        return same?profile:profile with {SkillCommands=next};
    }
}
public static class LocalSkillBuilds
{
    public static bool IsDuel(LocalChannelState? channel)=>channel?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel;
    public static LocalSkillBuild Capture(LocalGameplayProfile profile)=>new(profile.Skills,profile.Progression.Sp,profile.Progression.Tp){CommandLocks=profile.CommandLocks};
    public static void Validate(LocalGameplayProfile profile)
    {
        LocalSkillCombinations.Validate(profile.ComboChains);
        // Historical uninitialized gameplay JSON has no progression yet. Reading
        // it must not invent progress or prevent the database upgrade from reopening.
        if(profile.Progression is {} progression)LocalDungeonLuckRules.Validate(progression);
        else if(profile.Initialized)throw new InvalidDataException("Initialized gameplay profile is missing progression");
        LocalSkillCommandLocks.Validate(profile.CommandLocks);
        LocalSkillAdditionalData.Validate(profile.SkillAdditionalData);
        LocalSkillCommands.Validate(profile.SkillCommands);
        if(profile.DuelSkills is {} duel){LocalSkillsRules.Validate(duel.Skills);LocalSkillCommandLocks.Validate(duel.CommandLocks);}
    }
    public static LocalGameplayProfile InitializeDuel(LocalGameplayProfile profile)
    {
        Validate(profile);
        return profile.DuelSkills is null?profile with {DuelSkills=Capture(profile)}:profile;
    }
    // A temporary rule/projection value only, never published as the character's
    // ordinary build. Shared progression and quest eligibility remain current.
    public static LocalGameplayProfile ForDuel(LocalGameplayProfile profile)
    {
        var build=profile.DuelSkills??Capture(profile);
        LocalSkillsRules.Validate(build.Skills);
        // Ordinary custom command codes are owned by the ordinary skill pages; the
        // duel projection must not carry them into the duel pages or its N19 rows.
        return profile with {Skills=build.Skills,CommandLocks=build.CommandLocks,Progression=profile.Progression with {Sp=build.Sp,Tp=build.Tp},DuelSkills=null,SkillStyles=null,SkillCommands=null};
    }
    public static LocalCharacter Display(LocalCharacter character,bool duel)=>duel?character with {Gameplay=ForDuel(character.Gameplay)}:character;
    public static LocalGameplayProfile SaveDuel(LocalGameplayProfile original,LocalGameplayProfile planned)=>original with {DuelSkills=Capture(planned)};
    public static LocalGameplayProfile ApplyProgression(LocalGameplayProfile before,LocalProgressionState next)
    {
        var duel=before.DuelSkills;
        // Only earned progression deltas are shared; purchases/refunds never
        // pass through this function or copy another build's remaining balance.
        if(duel is not null)duel=duel with {
            Sp=checked((ushort)(duel.Sp+next.Sp-before.Progression.Sp)),
            Tp=checked((ushort)(duel.Tp+next.Tp-before.Progression.Tp))};
        var styles=before.SkillStyles;
        if(styles is not null)styles=styles with {Other=styles.Other with {
            Sp=checked((ushort)(styles.Other.Sp+next.Sp-before.Progression.Sp)),
            Tp=checked((ushort)(styles.Other.Tp+next.Tp-before.Progression.Tp))}};
        return before with {Progression=next,DuelSkills=duel,SkillStyles=styles};
    }
}

public static class LocalSkillCommandLocks
{
    public const int Length=512;
    public const int Client110Length=1024;
    public static void Validate(ImmutableArray<byte>? value)
    {
        if(value is {} bytes && (bytes.IsDefault || bytes.Length is not (Length or Client110Length)))
            throw new InvalidDataException("Invalid native skill command lock configuration");
    }
    public static LocalGameplayProfile Save(LocalGameplayProfile profile,ImmutableArray<byte> value)
    {
        Validate(value);
        if(!profile.Initialized)throw new LocalSkillRuleException("Skill profile is not initialized",7);
        return profile.CommandLocks is {} before && before.AsSpan().SequenceEqual(value.AsSpan())?profile:profile with {CommandLocks=value};
    }
}

public static class LocalSkillAdditionalData
{
    public const int Length=20;
    public static void Validate(ImmutableArray<byte>? value)
    {
        if(value is {} bytes && (bytes.IsDefault || bytes.Length!=Length))
            throw new InvalidDataException("Invalid native skill additional data configuration");
    }
    public static LocalGameplayProfile Save(LocalGameplayProfile profile,ImmutableArray<byte> value)
    {
        Validate(value);
        if(!profile.Initialized)throw new LocalSkillRuleException("Skill profile is not initialized",7);
        return profile.SkillAdditionalData is {} before && before.AsSpan().SequenceEqual(value.AsSpan())?profile:profile with {SkillAdditionalData=value};
    }
}

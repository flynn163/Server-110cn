using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

public sealed record LocalQuestDropRule(uint Code,byte EnemyKind,int Dungeon,int Difficulty,uint Template,uint Count,byte Rate,int MaximumHeld);
public sealed record LocalQuestDropRoll(ushort Quest,string ObjectiveHash,int Row,LocalQuestDropRule Rule,ulong HeldBefore,uint Limit,uint Rolled,uint Granted);
public sealed record LocalQuestDropReceipt(string Version,ImmutableArray<LocalQuestDropRoll> Rolls);
public sealed record LocalQuestDropPlan(ImmutableArray<LocalAssetGrant> Grants,LocalQuestDropReceipt? Receipt);

// Explicit local policy: per-unit percentage trials, stable for a run/object/quest/rule.
// No client-provided probability, item count or quest identity participates in the draw.
public static class LocalQuestDrops
{
    public const string Version="QuestCollectionDrops/v2";
    public const string LegacyVersion="MainlineQuestDrops/v1";
    private const int MaximumRows=128,MaximumTrials=4096;
    // PVF collection instructions say the designated difficulty or above.
    // This is a resource-backed compatibility policy, not proof of the original server RNG.
    public static bool MeetsDifficulty(int required,int actual,int maxDifficulty=4)=>required>=-1&&required<=maxDifficulty&&actual>=0&&actual<=maxDifficulty
        &&(required==-1||actual>=required);
    public static bool Matches(LocalQuestDropRule row,uint dungeon,uint code,byte kind,int difficulty,int maxDifficulty=4)=>
        difficulty>=0&&difficulty<=maxDifficulty && row.Code==code&&row.EnemyKind==kind&&(row.Dungeon==-1||row.Dungeon==dungeon)
        &&MeetsDifficulty(row.Difficulty,difficulty,maxDifficulty);
    public static bool Qualifies(LocalCharacter character,LocalQuestDefinition quest,ILocalQuestCatalog quests)=>
        quest.UnsupportedReason is null
        &&(quest.Client110Verified
            ?quest.Kind is LocalQuestKind.Seeking or LocalQuestKind.SeekAndMeetNpc
            :quest.Kind==LocalQuestKind.Seeking&&(quest.Grade is "epic" or "side" or "mission" or "achievement" or "daily mission"))
        &&!quest.DropRules.IsDefaultOrEmpty
        &&(quest.Grade!="daily mission"||LocalDailyQuestRules.Supported(quest)||quest.Client110Verified)
        &&LocalQuestsRules.IsCurrentDungeonCandidate(character,quest,quests);
    public static bool BelongsToDungeon(LocalQuestDefinition quest,uint dungeon,int difficulty)
    {
        int maxDiff=quest.Client110Verified?9:4;
        return (quest.DestinationRequirements.IsDefaultOrEmpty||quest.DestinationRequirements.Any(row=>row.Dungeon==dungeon&&MeetsDifficulty(row.MinimumDifficulty,difficulty,maxDiff)))
            &&(quest.DestinationDungeons.IsEmpty
            ?quest.DropRules.Any(row=>(row.Dungeon==-1&&quest.Client110Verified||row.Dungeon==dungeon)&&MeetsDifficulty(row.Difficulty,difficulty,maxDiff))
            :quest.DestinationDungeons.Contains(checked((int)dungeon))
                // Listed dungeons are alternative sources, not requirements
                // that every reward row must refer to the current dungeon.
                // Completion separately requires a matching source for each
                // hand-in material; keep dungeon and difficulty on one row.
                &&quest.DropRules.Any(row=>(row.Dungeon==-1||row.Dungeon==dungeon)
                    &&MeetsDifficulty(row.Difficulty,difficulty,maxDiff)));
    }
    public static bool HasSource(LocalCharacter character,ILocalQuestCatalog quests,uint dungeon,uint code,byte kind,int difficulty)=>
        character.Gameplay.Quests.Active.Keys.Select(quests.Get).Any(q=>q is not null&&Qualifies(character,q,quests)
            &&BelongsToDungeon(q,dungeon,difficulty)
            &&q.DropRules.Any(row=>Matches(row,dungeon,code,kind,difficulty,q.Client110Verified?9:4)));
    public static LocalQuestDropPlan Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,
        string eventKey,uint code,byte kind,ILocalQuestCatalog quests,Func<uint,LocalItemTemplate?>? items,bool repeatedPassive=false)
    {
        int maxDiff=quests.TolerateCrossVersionActive?9:4;
        if(!run.Current(account)||!assets.Current(account)||run.RunId==Guid.Empty||run.Definition is null||run.Definition.Difficulty>maxDiff||kind is not (1 or 2 or 3))
            throw new InvalidDataException("Quest drop has no current dungeon owner or source");
        if(!run.Definition.AllowsOrdinaryMonsterDrops)return new([],null);
        var held=LocalItemRules.All(assets).Where(item=>item.Location==0).GroupBy(item=>item.Template.TemplateId)
            .ToDictionary(g=>g.Key,g=>g.Aggregate(0UL,(sum,item)=>checked(sum+item.Count)));
        var grants=ImmutableArray.CreateBuilder<LocalAssetGrant>();var rolls=ImmutableArray.CreateBuilder<LocalQuestDropRoll>();int trials=0;
        foreach(ushort id in account.Selected!.Gameplay.Quests.Active.Keys.Order())
        {
            if(quests.Get(id) is not {} quest||!Qualifies(account.Selected,quest,quests)
                ||!BelongsToDungeon(quest,run.Definition.Id,run.Definition.Difficulty)||repeatedPassive&&id is not (3545 or 3735)&&!quest.Client110Verified)continue;
            int qMaxDiff=quest.Client110Verified?9:4;
            for(int ordinal=0;ordinal<quest.DropRules.Length;ordinal++)
            {
                var row=quest.DropRules[ordinal];if(!Matches(row,run.Definition.Id,code,kind,run.Definition.Difficulty,qMaxDiff))continue;
                ValidateRule(row,maxDifficulty:qMaxDiff);
                if(rolls.Count>=MaximumRows||checked(trials+(int)row.Count)>MaximumTrials)
                    throw new InvalidDataException("Quest drop planning exceeds its per-death capacity");
                ulong required=quest.Materials.Where(m=>m.Template==row.Template).Aggregate(0UL,(sum,m)=>checked(sum+m.Count));
                if(required is 0 or >uint.MaxValue)throw new InvalidDataException("Quest drop is not a required collection item");
                uint limit=checked((uint)(row.MaximumHeld<0?required:Math.Min(required,(ulong)row.MaximumHeld)));
                ulong before=held.GetValueOrDefault(row.Template);uint rolled=0;
                if(before<limit)
                {
                    trials+=checked((int)row.Count);
                    for(uint n=0;n<row.Count;n++)if(row.Rate==100||row.Rate!=0&&Draw(Version,run,eventKey,quest.Id,quest.Hash,ordinal,n)<row.Rate)rolled++;
                }
                uint count=checked((uint)Math.Min(rolled,before>=limit?0UL:limit-before));
                if(!quest.Client110Verified)
                {
                    rolls.Add(new(quest.Id,quest.Hash,ordinal,row,before,limit,rolled,count));
                    if(count==0)continue;
                    var template=items?.Invoke(row.Template)??throw new InvalidDataException("Quest drop item template is unprepared");
                    if(template.TemplateId!=row.Template||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=177||template.LastBagSlot!=232
                        ||template.ResourceExpiration is not null||!LocalItemRules.ValidTemplate(template))
                        throw new InvalidDataException("Quest drop requires an ordinary unexpired quest-bag template");
                    grants.Add(new(template,count,new(0,0)));held[row.Template]=checked(before+count);
                }
                else
                {
                    var template=count==0?null:items?.Invoke(row.Template);
                    if(count>0&&(template is null||template.TemplateId!=row.Template||template.Kind!=LocalItemKind.Stackable
                        ||template.FirstBagSlot!=177||template.LastBagSlot!=232||template.ResourceExpiration is not null||!LocalItemRules.ValidTemplate(template)))
                        continue;
                    rolls.Add(new(quest.Id,quest.Hash,ordinal,row,before,limit,rolled,count));
                    if(count==0)continue;
                    grants.Add(new(template!,count,new(0,0)));held[row.Template]=checked(before+count);
                }
            }
        }
        return new(grants.ToImmutable(),rolls.Count==0?null:new(Version,rolls.ToImmutable()));
    }
    private static void ValidateRule(LocalQuestDropRule row,bool legacy=false,int maxDifficulty=4)
    {
        if(row.Code==0||row.EnemyKind is not (1 or 2 or 3)||row.Dungeon is 0 or <-1||row.Difficulty<-1||row.Difficulty>maxDifficulty||legacy&&row.Difficulty is not (-1 or 0)
            ||row.Template==0||row.Count is 0 or >100||row.Rate>100||row.MaximumHeld<-1)
            throw new InvalidDataException("Quest drop rule exceeds supported source or probability semantics");
    }
    private static uint Draw(string version,LocalDungeonState run,string key,ushort quest,string hash,int row,uint trial)
    {
        // Rejection sampling gives an unbiased integer0..99. Replanning after a
        // known rollback produces the same trials without a second mutable RNG owner.
        for(uint salt=0;salt<32;salt++)
        {
            byte[] bytes=SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
                $"{version}|{run.RunId:N}|{run.Seed}|{key}|{quest}|{hash}|{row}|{trial}|{salt}")));
            uint value=BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            if(value<4294967200U)return value%100;
        }
        throw new InvalidDataException("Quest drop deterministic draw exhausted its rejection budget");
    }
    public static void ValidateReceipt(LocalQuestDropReceipt? drops,LocalRewardReceipt receipt,LocalDungeonState run,
        string key,uint code,byte kind)
    {
        if(run.Definition is null||run.Definition.Difficulty>9)throw new InvalidDataException("Quest drop difficulty is outside the native range");
        if(drops is null){if(!receipt.Grants.IsDefaultOrEmpty)throw new InvalidDataException("Death contains grants without a quest-drop rule");return;}
        bool legacy=drops.Version==LegacyVersion;
        // v2 is shared by both catalogs. Only the 110CN catalog and a verified
        // objective can plan rolls above 4. Replay uses the frozen run and rule.
        int maxDifficulty=legacy?4:9;
        if(run.Definition.Difficulty>maxDifficulty)throw new InvalidDataException("Quest drop difficulty is outside the native range");
        if(legacy?run.Definition.DisableDrops||!run.Definition.UsesOrdinaryRewards:!run.Definition.AllowsOrdinaryMonsterDrops)
            throw new InvalidDataException("This dungeon cannot contain quest item rewards");
        if(drops.Version!=Version&&!legacy||drops.Rolls.IsDefaultOrEmpty||drops.Rolls.Length>MaximumRows||receipt.Grants.IsDefault)
            throw new InvalidDataException("Quest drop receipt has an unsupported version or row count");
        var expected=new Dictionary<uint,ulong>();var held=new Dictionary<uint,ulong>();var identities=new HashSet<(ushort,int)>();int trials=0;
        foreach(var row in drops.Rolls)
        {
            ValidateRule(row.Rule,legacy,maxDifficulty);
            if(row.Quest is 0 or >=40000||row.Row<0||!identities.Add((row.Quest,row.Row))||row.ObjectiveHash is not {Length:64}
                ||!row.ObjectiveHash.All(Uri.IsHexDigit)||!Matches(row.Rule,run.Definition!.Id,code,kind,run.Definition.Difficulty,maxDifficulty)
                ||legacy&&row.Rule.Difficulty!=-1&&row.Rule.Difficulty!=run.Definition.Difficulty
                ||row.Rule.MaximumHeld>=0&&row.Limit>row.Rule.MaximumHeld||row.Rolled>row.Rule.Count
                ||held.TryGetValue(row.Rule.Template,out ulong previous)&&previous!=row.HeldBefore)
                throw new InvalidDataException("Quest drop frozen source, objective or cap is inconsistent");
            uint rolled=0;
            if(row.HeldBefore<row.Limit)
            {
                trials=checked(trials+(int)row.Rule.Count);if(trials>MaximumTrials)throw new InvalidDataException("Quest drop trials exceed capacity");
                for(uint n=0;n<row.Rule.Count;n++)if(row.Rule.Rate==100||row.Rule.Rate!=0&&Draw(drops.Version,run,key,row.Quest,row.ObjectiveHash,row.Row,n)<row.Rule.Rate)rolled++;
            }
            uint granted=checked((uint)Math.Min(rolled,row.HeldBefore>=row.Limit?0UL:row.Limit-row.HeldBefore));
            if(row.Rolled!=rolled||row.Granted!=granted)throw new InvalidDataException("Quest drop receipt differs from its frozen trials");
            held[row.Rule.Template]=checked(row.HeldBefore+granted);
            if(granted>0)expected[row.Rule.Template]=checked(expected.GetValueOrDefault(row.Rule.Template)+granted);
        }
        var actual=receipt.Grants.GroupBy(g=>g.TemplateId).ToDictionary(g=>g.Key,g=>g.Aggregate(0UL,(sum,row)=>checked(sum+row.Granted)));
        if(receipt.Grants.Any(g=>g.InstanceId==Guid.Empty||g.Location!=0||g.Slot is <177 or >232||g.Granted==0)
            ||actual.Count!=expected.Count||expected.Any(row=>actual.GetValueOrDefault(row.Key)!=row.Value))
            throw new InvalidDataException("Quest drop receipt does not match its committed asset grants");
    }
}

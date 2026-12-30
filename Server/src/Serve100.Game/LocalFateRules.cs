using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;

namespace Serve100.Game;

public static class LocalFateRules
{
    public const string Policy="LocalClientDelegatedDestiny2/v1";
    public static ImmutableArray<ushort> AuxiliaryReportOpcodes { get; }=[46,69,70,71,117,449,1929,1930];
    public static string WeekKey(DateTimeOffset now)
    {
        var local=now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).Date;
        int days=((int)local.DayOfWeek-(int)DayOfWeek.Thursday+7)%7;
        return local.AddDays(-days).ToString("yyyyMMdd",CultureInfo.InvariantCulture);
    }
    public static string DayKey(DateTimeOffset now)=>LocalProgressionRules.DayKey(now).ToString(CultureInfo.InvariantCulture);
    public static int SinSpent(LocalFateProfile profile,LocalFateDefinition definition)=>Spent(profile.Sins,definition.Sins);
    private static int Spent(ImmutableArray<int> ranks,ImmutableArray<LocalFateRankRule> rules)
        =>ranks.Select((value,index)=>checked(value*rules[index].Cost)).Sum();
    public static void ValidateDefinition(LocalFateDefinition definition)
    {
        if(definition.EventId!=4171 || definition.DungeonId==0 || definition.MinimumLevel==0
            || definition.LoadingDungeon.Id!=definition.DungeonId || definition.LoadingDungeon.MinimumLevel!=definition.MinimumLevel
            || !Hash(definition.ResourceHash) || definition.PointLimit<=0 || definition.SinPointLimit<=0
            || definition.StoryCapacity is <1 or >6 || definition.Blessings.Length!=7 || definition.Sins.Length!=7
            || definition.Blessings.Concat(definition.Sins).Any(rank=>rank.Maximum<=0 || rank.Cost<=0)
            || definition.Collection.Length!=24 || definition.Collection.Select(item=>item.Slot).Distinct().Count()!=24
            || definition.Collection.Select(item=>item.EffectId).Distinct().Count()!=24
            || definition.Collection.Select(item=>item.Template.TemplateId).Distinct().Count()!=24
            || definition.Collection.Any(item=>item.Slot>=24 || item.EffectId<=0 || !item.Template.FateCollection || !LocalItemRules.ValidTemplate(item.Template))
            || definition.Rewards.Length!=5 || definition.Rewards.Any(reward=>reward.Count==0 || reward.Template.FateCollection || !LocalItemRules.ValidTemplate(reward.Template))
            || definition.BossPositions.Length!=5 || definition.Layouts.Count==0 || definition.Points.Count==0
            || definition.Points.Values.Any(points=>points.Length!=5 || points.Any(point=>point<0 || point>definition.PointLimit)))
            throw new InvalidDataException("Invalid prepared activity definition");
        definition.Client110Rewards?.Validate();
        if(LocalDungeonNavigation.OrderedRooms(definition.LoadingDungeon).Length!=1)
            throw new InvalidDataException("Activity must use one native layered loading slice");
        for(int grid=0;grid<5;grid++)if(!definition.Layouts.Keys.Any(key=>key.Grid==grid))
            throw new InvalidDataException("Activity layout grid is missing");
        foreach(var pair in definition.Layouts)
        {
            var layout=pair.Value;
            if(pair.Key!=(layout.Grid,layout.Preset) || layout.Grid is <0 or >4 || layout.Preset is <0 or >255
                || layout.Nodes.Count==0 || !layout.Nodes.ContainsKey(0) || layout.Nodes.Count>256
                || layout.Nodes.Any(node=>node.Key!=node.Value.Id || node.Key is <0 or >255
                    || !definition.Points.ContainsKey(node.Value.Type) || node.Value.Next.Distinct().Count()!=node.Value.Next.Length
                    || node.Value.Next.Any(next=>!layout.Nodes.ContainsKey(next))
                    || node.Value.Type==3 && !node.Value.Next.IsEmpty))
                throw new InvalidDataException("Activity layout has ambiguous identities or illegal edges");
        }
    }
    public static void ValidateProfile(LocalFateProfile profile,LocalFateDefinition definition)
    {
        if(profile.ArchangelPoints<0 || profile.ArchangelPoints>definition.PointLimit || profile.FullClears<0
            || profile.Blessings.Length!=7 || profile.Sins.Length!=7 || profile.EquippedEffects.Length!=3
            || profile.StoryCount<0 || profile.StoryCount>definition.StoryCapacity || profile.StoryWeek.Length>8
            || profile.DailyClaims is null || profile.DailyClaims.Any(key=>key.Length!=10 || key[8]!=':' || key[9] is <'0' or >'4')
            || profile.Blessings.Select((value,index)=>value<0 || value>definition.Blessings[index].Maximum).Any(value=>value)
            || profile.Sins.Select((value,index)=>value<0 || value>definition.Sins[index].Maximum).Any(value=>value)
            || Spent(profile.Blessings,definition.Blessings)>profile.ArchangelPoints || SinSpent(profile,definition)>definition.SinPointLimit
            || profile.FullClears==0 && profile.Sins.Any(value=>value!=0)
            || profile.EquippedEffects.Any(effect=>effect!=0 && !definition.Collection.Any(item=>item.EffectId==effect))
            || profile.EquippedEffects.Where(effect=>effect!=0).Distinct().Count()!=profile.EquippedEffects.Count(effect=>effect!=0))
            throw new InvalidDataException("Saved activity progression or spending is invalid");
        if(profile.Run is {} run)
        {
            Client110FateDifficulty.ValidatePresets(definition,run.Client110Tier,run.Presets);
            if(run.Client110Tier!=0 && !run.Settled && run.Client110Tier!=Client110FateDifficulty.Tier(110,profile,definition))
                throw new InvalidDataException("An unfinished activity changed difficulty");
            if(run.RunId==Guid.Empty || run.ResourceHash!=definition.ResourceHash || run.Phase is <0 or >4
                || run.EventId!=definition.EventId || run.DungeonId!=definition.DungeonId
                || !run.PhaseRewards.SequenceEqual(definition.Rewards) || !run.Collection.SequenceEqual(definition.Collection)
                || run.EarnedPoints<0 || run.EarnedPoints>definition.PointLimit || run.CompletedPhases.Any(phase=>phase is <0 or >4)
                || run.CompletedNodes.Count>1280 || run.Drops.Length>5 || run.Drops.Select(drop=>drop.ObjectKey).Distinct().Count()!=run.Drops.Length
                || run.Drops.Any(drop=>drop.ObjectKey!=drop.SceneSlot || drop.SceneSlot is 0 or ushort.MaxValue
                    || drop.Phase is <0 or >4 || drop.RuleHash!=definition.ResourceHash || !definition.Collection.Any(item=>item.EffectId==drop.EffectId && item.Template==drop.Template)))
                throw new InvalidDataException("Saved activity run differs from frozen source facts");
        }
    }
    public static void ValidatePresets(ImmutableArray<int> presets,LocalFateDefinition definition)
    {
        if(presets.Length!=10)throw new InvalidDataException("Activity requires five layout pairs");
        for(int phase=0;phase<5;phase++)
            if(!definition.Layouts.ContainsKey((presets[phase*2],presets[phase*2+1])))
                throw new InvalidDataException("Activity preset is outside prepared layout grid");
    }
    public static ImmutableArray<int> ChoosePresets(LocalFateDefinition definition,Func<int,int> random)
    {
        var result=ImmutableArray.CreateBuilder<int>(10);
        for(int phase=0;phase<5;phase++)
        {
            int[] options=definition.Layouts.Keys.Where(key=>key.Grid==definition.DefaultGrid).Select(key=>key.Preset).Order().ToArray();
            int chosen=random(options.Length);if(chosen<0 || chosen>=options.Length)throw new InvalidDataException("Activity entropy is outside its requested bound");
            result.Add(definition.DefaultGrid);result.Add(options[chosen]);
        }
        return result.MoveToImmutable();
    }
    public static LocalFateProfile Rank(LocalFateProfile before,LocalFateDefinition definition,int action,int id)
    {
        ValidateProfile(before,definition);
        if(action is not (1 or 2 or 3 or 4 or 5 or 6) || (action is 3 or 6?id!=0:id is <1 or >7))
            throw new InvalidDataException("Unknown activity rank mutation");
        if(action>=4 && before.FullClears==0)throw new InvalidDataException("Five-stage clear required to unlock sins");
        LocalFateProfile next;
        if(action==3)next=before with {Blessings=[0,0,0,0,0,0,0]};
        else if(action==6)next=before with {Sins=[0,0,0,0,0,0,0]};
        else
        {
            bool blessing=action is 1 or 2;var ranks=blessing?before.Blessings:before.Sins;
            var changed=ranks.SetItem(id-1,checked(ranks[id-1]+(action is 1 or 4?1:-1)));
            next=blessing?before with {Blessings=changed}:before with {Sins=changed};
        }
        ValidateProfile(next,definition);return next;
    }
    public static LocalFateProfile Equip(LocalFateProfile before,LocalFateDefinition definition,LocalAssetsSnapshot assets,int effect,int slot)
    {
        ValidateProfile(before,definition);
        if(slot is <0 or >2 || effect<0)throw new InvalidDataException("Invalid activity equipment slot");
        if(effect!=0)
        {
            var item=definition.Collection.SingleOrDefault(item=>item.EffectId==effect)??throw new InvalidDataException("Activity effect is not in source catalog");
            if(!assets.Items.Any(row=>row.Location==44 && row.Slot==item.Slot && row.Template==item.Template))
                throw new InvalidDataException("Activity equipment has not been collected by this account");
            if(before.EquippedEffects.Where((_,index)=>index!=slot).Contains(effect))
                throw new InvalidDataException("Activity effect cannot occupy multiple slots");
        }
        return before with {EquippedEffects=before.EquippedEffects.SetItem(slot,effect)};
    }
    public static (LocalFateProfile Profile,bool Replay,int Type) Node(LocalFateProfile before,LocalFateDefinition definition,LocalFateNodeCommand command,DateTimeOffset now)
    {
        ValidateProfile(before,definition);var run=before.Run??throw new InvalidDataException("Activity run is absent");
        if(command.CompleteBody.Length is not (19 or 24) || command.Phase is <0 or >4 || command.Node is <0 or >255
            || command.CompleteBody[13]!=command.Phase || command.CompleteBody[14]!=command.Node
            || BinaryPrimitives.ReadUInt32LittleEndian(command.CompleteBody.AsSpan().Slice(15))!=command.ReportedShopPoints
            || command.CompleteBody.AsSpan().Slice(19).IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("Activity node operands differ from complete native body");
        var layout=definition.Layouts[(run.Presets[command.Phase*2],run.Presets[command.Phase*2+1])];
        var node=layout.Nodes.GetValueOrDefault(command.Node)??throw new InvalidDataException("Activity node is not in frozen layout");
        string key=$"{command.Phase}:{command.Node}",body=Convert.ToBase64String(command.CompleteBody.AsSpan());
        if(run.CompletedNodes.TryGetValue(key,out string? original))
            return original==body?(before,true,node.Type):throw new InvalidDataException("Activity node retry changes its accepted body");
        if(run.Dead || run.Settled)throw new InvalidDataException("Finished activity run cannot advance");
        int phase=run.Phase;
        if(command.Phase==phase+1 && run.CompletedPhases.Contains(phase))
        {
            if(command.Node!=0 && !layout.Nodes[0].Next.Contains(command.Node))throw new InvalidDataException("New phase does not start at its source entry edge");
            phase=command.Phase;
        }
        else if(command.Phase!=phase || run.CompletedPhases.Contains(phase)
            || (run.LastNode is null?command.Node!=0:!layout.Nodes[run.LastNode.Value].Next.Contains(command.Node)))
            throw new InvalidDataException("Activity node does not follow the last committed edge");
        int points=Math.Min(definition.Points[node.Type][phase],definition.PointLimit-before.ArchangelPoints);
        string week=WeekKey(now);bool story=node.Type is 3 or 4 && before.StoryCount<definition.StoryCapacity && before.StoryWeek!=week;
        var nextRun=run with {Phase=phase,LastNode=command.Node,CompletedNodes=run.CompletedNodes.Add(key,body),EarnedPoints=checked(run.EarnedPoints+points)};
        if(node.Type==3)
        {
            nextRun=nextRun with {CompletedPhases=nextRun.CompletedPhases.Add(phase)};
            nextRun=nextRun with {PendingRewards=nextRun.CompletedPhases.Order().Select(index=>definition.Rewards[index]).ToImmutableArray()};
        }
        var next=before with {Run=nextRun,ArchangelPoints=checked(before.ArchangelPoints+points),StoryCount=before.StoryCount+(story?1:0),StoryWeek=story?week:before.StoryWeek};
        ValidateProfile(next,definition);return(next,false,node.Type);
    }
    public static (LocalFateProfile Profile,ImmutableArray<LocalFatePhaseReward> Rewards) Settle(LocalFateProfile before,LocalFateDefinition definition,DateTimeOffset now,bool forfeit=false,string body="")
    {
        ValidateProfile(before,definition);var run=before.Run??throw new InvalidDataException("Activity run is absent");
        if(run.Settled)return(before,[]);
        if(!forfeit && !run.Dead && run.CompletedPhases.Count!=5)return(before,[]);
        string day=DayKey(now);var claims=before.DailyClaims.ToBuilder();var rewards=ImmutableArray.CreateBuilder<LocalFatePhaseReward>();
        foreach(int phase in run.CompletedPhases.Order())if(claims.Add(day+":"+phase))rewards.Add(definition.Rewards[phase]);
        var delivered=rewards.ToImmutable();
        var next=before with {DailyClaims=claims.ToImmutable(),FullClears=checked(before.FullClears+(run.CompletedPhases.Count==5?1:0)),
            Run=run with {Dead=run.Dead || forfeit,Settled=true,ResultBody=body,DeliveredRewards=delivered,
                SettlementDay=day,SettlementCause=forfeit?"forfeit":"native-result"}};
        ValidateProfile(next,definition);return(next,delivered);
    }
    public static LocalAssetsSnapshot Collect(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalFateDefinition definition,LocalFateGroundDrop drop,string body)
    {
        var source=definition.Collection.SingleOrDefault(item=>item.EffectId==drop.EffectId && item.Template==drop.Template)
            ??throw new InvalidDataException("Activity drop is not a frozen collection template");
        var existing=before.Items.SingleOrDefault(row=>row.Location==44 && row.Slot==source.Slot);
        if(existing is not null && existing.Template!=source.Template)throw new InvalidDataException("Account collection slot disagrees with source mapping");
        var next=existing is not null?before:before with {Items=before.Items.Add(new(Guid.Empty,source.Template,1,44,source.Slot,new(0,0),new byte[119].ToImmutableArray(),[]))};
        var run=account.Selected!.Gameplay.Fate.Run!;
        var origin=new LocalFateCollectionOrigin("pickup",run.RunId,definition.ResourceHash,drop.Phase,
            int.Parse(drop.NodeKey.Split(':')[1],CultureInfo.InvariantCulture),drop.ObjectKey,source.EffectId,source.Template.TemplateId,source.Slot,body);
        return LocalAssetMutations.PlanChange(account,next,[],[],new(),new($"fate-pickup:{run.RunId:N}:{drop.ObjectKey}",
            JsonSerializer.Serialize(origin),$"collection:{source.Slot}:{source.Template.TemplateId}"));
    }
    public static void ValidateCollectionTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot next)
    {
        foreach(var row in before.Items.Where(row=>row.Location==44&&row.Template.FateCollection))
            if(!next.Items.Any(current=>LocalItemRules.Same(row,current)))
                throw new InvalidDataException("A permanent activity collection asset cannot be removed, moved or changed");
        foreach(var row in next.Items.Where(row=>row.Location==44&&row.Template.FateCollection && !before.Items.Any(old=>LocalItemRules.Same(old,row))))
        {
            var oldRun=account.Selected!.Gameplay.Fate.Run;
            var run=character.Gameplay.Fate.Run;
            if(oldRun is null || run is null || run.RunId!=oldRun.RunId || run.ResourceHash!=oldRun.ResourceHash
                || oldRun.EventId!=4171 || oldRun.DungeonId==0 || oldRun.Dead || oldRun.Settled
                || run.Client110Tier!=oldRun.Client110Tier || !run.Collection.SequenceEqual(oldRun.Collection) || !run.PhaseRewards.SequenceEqual(oldRun.PhaseRewards)
                || !run.ShopNodes.SetEquals(oldRun.ShopNodes) || !run.ShopProducts.SetEquals(oldRun.ShopProducts)
                || row.InstanceId!=Guid.Empty || row.Count!=1 || !row.Template.FateCollection
                || !oldRun.Collection.Any(item=>item.Slot==row.Slot && item.Template==row.Template))
                throw new InvalidDataException("New collection asset has no existing frozen activity owner");
            var source=oldRun.Collection.Single(item=>item.Slot==row.Slot && item.Template==row.Template);
            bool proved=false;
            foreach(var receipt in next.Receipts.Values.Where(value=>!before.Receipts.ContainsKey(value.Key)
                && value.Key.StartsWith($"fate-pickup:{run.RunId:N}:",StringComparison.Ordinal)))
            {
                LocalFateCollectionOrigin? origin;
                try{origin=JsonSerializer.Deserialize<LocalFateCollectionOrigin>(receipt.Input);}
                catch(JsonException){continue;}
                if(origin is null || origin.RunId!=run.RunId || origin.RuleHash!=run.ResourceHash || origin.TemplateId!=row.Template.TemplateId
                    || origin.Slot!=row.Slot || origin.EffectId!=source.EffectId || origin.Phase!=oldRun.Phase)continue;
                byte[] body;try{body=Convert.FromBase64String(origin.Body);}catch(FormatException){continue;}
                if(origin.Source=="pickup")
                {
                    var frozen=oldRun.Drops.SingleOrDefault(drop=>drop.ObjectKey==origin.ObjectKey);
                    var claimed=run.Drops.SingleOrDefault(drop=>drop.ObjectKey==origin.ObjectKey);
                    proved=frozen is {Claimed:false} && claimed is {Claimed:true} && frozen.Phase==origin.Phase
                        && frozen.EffectId==origin.EffectId && frozen.Template==row.Template && frozen.NodeKey==$"{origin.Phase}:{origin.Node}"
                        && claimed==frozen with {Claimed=true,PickupBody=origin.Body} && body.Length is 20 or 24
                        && receipt.Key==$"fate-pickup:{run.RunId:N}:{origin.ObjectKey}"
                        && BinaryPrimitives.ReadUInt32LittleEndian(body)==origin.ObjectKey
                        && BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(12))==frozen.X
                        && BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(14))==frozen.Y;
                }
                if(proved)break;
            }
            if(!proved)throw new InvalidDataException("New collection asset lacks a committed-source pickup receipt");
        }
    }
    private static bool Hash(string value)=>value is {Length:64} && value.All(Uri.IsHexDigit);
}

using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalQuestCatalog(PvfResourceProvider resources,int experienceMultiplier=1,ILocalExpertJobCatalog? expertJobs=null) : ILocalQuestCatalog,ILocalPastQuestCatalog,ILocalQuestTicketCatalog
{
    private readonly LocalExperienceEventPolicy _experienceEvent=new(experienceMultiplier);
    private readonly Lazy<Client110FameCatalog> _standaloneFameCatalog=new(()=>new(resources));
    private readonly Lazy<Client110GrowthCatalog> _standaloneGrowthCatalog=new(()=>new(resources));
    public Client110FameCatalog? GuideFameCatalog {get;init;}
    public ILocalFateCatalog? Client110Fate {get;init;}
    bool ILocalQuestCatalog.Client110FateReady=>Client110Fate?.Definition is {EventId:4171,ArchivedEventReactivated:true};
    public ILocalClient110GrowthCatalog? GuideGrowthCatalog {get;init;}
    int ILocalQuestCatalog.ReadEquipmentEnchantmentFame(LocalItemAsset item)
        =>(GuideFameCatalog??_standaloneFameCatalog.Value).ReadEquipmentEnchantmentFame(item);
    int ILocalQuestCatalog.ReadEquipmentGrowthGuideCraftFame(LocalItemAsset item,LocalAssetsSnapshot assets)
        =>(GuideFameCatalog??_standaloneFameCatalog.Value).ReadEquipmentGrowthGuideCraftFame(item,assets);
    int ILocalQuestCatalog.ReadEquipmentOptionLevel(LocalItemAsset item)
    {
        var growth=GuideGrowthCatalog??_standaloneGrowthCatalog.Value;
        if(growth.InspectEquipment(item.Template.TemplateId) is not {HasGrowthOptions:true, OnlyGrowthMaterial:false} meta)
            return 0;
        var options=LocalClient110GrowthRules.ResolveEffectiveOptions(item,growth);
        return options is {OptionExp:>0}
            ?growth.LevelForExp(options.OptionExp,isSeon110:item.Template.MinimumLevel==110&&!meta.IsInviolability):0;
    }

    private sealed class QuestDirectory(ImmutableDictionary<ushort,LocalQuestDefinition> quests,ImmutableArray<LocalQuestTicketQuestDefinition> tickets)
    {
        public ImmutableDictionary<ushort,LocalQuestDefinition> ById {get;}=quests;
        public ImmutableArray<LocalQuestDefinition> Ordered {get;}=quests.Values.OrderBy(q=>q.Id).ToImmutableArray();
        public ImmutableArray<LocalQuestDefinition> Manual {get;}=quests.Values
            .Where(q=>q.Kind!=LocalQuestKind.Unsupported&&q.UnsupportedReason is null&&!q.HasUnsupportedEligibility).ToImmutableArray();
        public ImmutableArray<LocalQuestTicketQuestDefinition> Tickets {get;}=tickets;
        public ImmutableArray<LocalQuestTicketQuestDefinition> EquipmentSlots {get;}=tickets.Where(q=>q.EquipmentSlotQuest).ToImmutableArray();
        public ImmutableDictionary<ushort,LocalQuestTicketQuestDefinition> TicketsById {get;}=tickets.ToImmutableDictionary(q=>q.Id);
        public LocalGiftSpecialProduct? DuelGuidePetReward {get;init;}
    }

    private QuestDirectory _directory=new(ImmutableDictionary<ushort,LocalQuestDefinition>.Empty,[]);
    private ImmutableDictionary<ushort,LocalQuestExperiencePolicy> _experience=ImmutableDictionary<ushort,LocalQuestExperiencePolicy>.Empty;
    private LocalQuestExperienceTable? _table;
    public ImmutableArray<LocalQuestDefinition> All=>_directory.Ordered;
    public ImmutableArray<LocalQuestDefinition> ManualCandidates=>_directory.Manual;
    bool ILocalQuestCatalog.TolerateCrossVersionActive=>resources.BudgetPolicy.MaxLevel>LocalProgressionRules.MaximumLevel;
    public ImmutableArray<uint> MaterialTemplateIds=>All.Where(q=>q.UnsupportedReason is null)
        .SelectMany(q=>q.Materials).Select(m=>m.Template).Distinct().Order().ToImmutableArray();
    public ImmutableArray<uint> RewardTemplateIds=>All.Where(q=>q.UnsupportedReason is null)
        .SelectMany(q=>q.Rewards.Concat(q.RewardRows.Select(r=>r.Item)).Concat(q.SelectionRewardRows.Select(r=>r.Item))).Select(r=>r.Template)
        .Concat(All.Where(q=>q.UnsupportedReason is null).SelectMany(q=>q.DropRules).Select(r=>r.Template))
        .Concat(All.Where(q=>q.Id==2674&&q.Kind==LocalQuestKind.DuelTraining&&q.UnsupportedReason is null).Select(_=>LocalQuestDuelTraining.Manual))
        .Concat(TicketQuests.Where(q=>q.UnsupportedReason is null).SelectMany(q=>q.TitleRewards.Concat(q.LegacyUpperAwakening?q.Rewards.Select(r=>r.Template):[])))
        .Distinct().Order().ToImmutableArray();
    public LocalQuestDefinition? Get(ushort id)=>_directory.ById.GetValueOrDefault(id);

    private sealed record PreparedRows(ImmutableDictionary<ushort,LocalQuestDefinition> Quests,
        ImmutableDictionary<ushort,LocalQuestExperiencePolicy> Experience,ImmutableDictionary<ushort,LocalQuestGoldPolicy> Gold,ImmutableArray<LocalPastQuestDefinition> Past,
        ImmutableArray<LocalQuestTicketQuestDefinition> Tickets);
    private sealed record CachedRows([property:JsonConverter(typeof(PreparedRowsConverter))] PreparedRows Value);

    // Answer requirements are value tuples in the three quest definition types.
    private sealed class PreparedRowsConverter : JsonConverter<PreparedRows>
    {
        private static readonly JsonSerializerOptions QuestJson=new(){IncludeFields=true,MaxDepth=128};
        public PreparedRowsConverter(){ }
        public override PreparedRows? Read(ref Utf8JsonReader reader,Type type,JsonSerializerOptions options)
            =>JsonSerializer.Deserialize<PreparedRows>(ref reader,QuestJson);
        public override void Write(Utf8JsonWriter writer,PreparedRows value,JsonSerializerOptions options)
            =>JsonSerializer.Serialize(writer,value,QuestJson);
    }

    public int Prepare(IEnumerable<ushort>? ids=null)
    {
        // Native100 indexes quests in list/quest.lst. Its full entries point
        // into n_quest/; the script directory is not the index category.
        var index=resources.ReadIndex("quest",1024*1024);var selected=ids?.ToHashSet();
        const string ticketPolicyPath="etc/chn_questclearcoupon.etc";
        try{TicketPolicy=ParseTicketPolicy(resources.ReadText(ticketPolicyPath,1024*1024),resources.Probe(ticketPolicyPath).Sha256);}
        catch(FileNotFoundException){TicketPolicy=LocalQuestTicketPolicy.Empty with {UnsupportedReason="Native action110 table is absent"};}
        string parameters=resources.ReadText("n_quest/questparameter.etc",1024*1024);
        _table=LocalQuestExperienceTable.Parse(parameters,resources.BudgetPolicy.IsClient110);
        _goldTable=LocalQuestGoldTable.Parse(parameters);
        // The full directory depends only on this provider's immutable resources.
        // Explicit subsets still read just their own rows and title rewards.
        string cacheKey=resources.BudgetPolicy.IsClient110?"character-eligibility-siroco-phase-110v18":"character-eligibility-siroco-phase";
        var prepared=selected is null
            ?resources.Cached("quest-catalog",cacheKey,()=>new CachedRows(PrepareRows(index,null))).Value
            :PrepareRows(index,selected);
        var directory=new QuestDirectory(prepared.Quests,prepared.Tickets)
            {DuelGuidePetReward=PrepareDuelGuidePetReward(prepared.Quests.GetValueOrDefault(DuelGuideQuestId))};
        _experience=prepared.Experience;_gold=prepared.Gold;PastQuests=prepared.Past;
        _directory=directory;
        return prepared.Quests.Count;
    }

    private PreparedRows PrepareRows(ResourceIndex index,HashSet<ushort>? selected)
    {
        bool isClient110=resources.BudgetPolicy.IsClient110;
        int maxQuestId=isClient110?40000:30000;
        Lazy<Dictionary<uint,List<(ushort Town,ushort Area,ushort X,ushort Y,string MapHash)>>>? client110TownNpcs=
            isClient110?new(()=>BuildClient110TownNpcIndex(resources)):null;
        var creatureTemplates=new Lazy<ImmutableDictionary<int,ImmutableDictionary<uint,string>>>(()=>PrepareCreatureQuestTemplates(resources));
        var rows=ImmutableDictionary.CreateBuilder<ushort,LocalQuestDefinition>();var policies=ImmutableDictionary.CreateBuilder<ushort,LocalQuestExperiencePolicy>();
        var gold=ImmutableDictionary.CreateBuilder<ushort,LocalQuestGoldPolicy>();
        var past=ImmutableArray.CreateBuilder<LocalPastQuestDefinition>();
        var tickets=ImmutableArray.CreateBuilder<LocalQuestTicketQuestDefinition>();
        foreach(var entry in index.Entries)
        {
            if(entry.Key<=0 || entry.Key>=maxQuestId || selected is not null&&!selected.Contains((ushort)entry.Key))continue;
            ushort id=(ushort)entry.Key;string text=resources.ReadText(entry.Value,1024*1024);
            try{tickets.Add(ParseTicket(id,text,isClient110));}
            catch(InvalidDataException ex){tickets.Add(UnsupportedTicket(id,text,ex.Message));}
            try{if(ParsePast(id,text,isClient110) is {} skippable)past.Add(skippable);}
            catch(InvalidDataException){/* Unknown skip qualification remains ineligible. */}
            try
            {
                var quest=Parse(id,text,retainUnsupportedEligibility:true,isClient110:isClient110);
                if(quest.CreatureRequirement is {} creature)
                    quest=quest with {CreatureRequirement=creature with {Templates=creatureTemplates.Value.GetValueOrDefault(creature.Species)
                        ??ImmutableDictionary<uint,string>.Empty}};
                if(quest.ExpertJobAward!=0)quest=PrepareExpertJob(quest);
                if(id==6170)quest=PrepareHopeIntroduction(quest);
                if(LocalQuestChildRangeResources.IsKnown(id))quest=LocalQuestChildRangeResources.Prepare(resources,quest);
                if(quest.Kind==LocalQuestKind.UseItemAndMeetNpc)
                {
                    if(isClient110&&!LocalCommunicatorRules.Client110UseOnly(quest))
                    {
                        try{quest=LocalCommunicatorResources.Prepare(resources,quest);}
                        catch(Exception ex) when(ex is InvalidDataException or FileNotFoundException){quest=quest with {Kind=LocalQuestKind.ClientAction};}
                    }
                    else quest=LocalCommunicatorResources.Prepare(resources,quest);
                }
                if(quest.Kind==LocalQuestKind.Question)
                {
                    var target=LocalQuestQuestionResources.Prepare(resources,quest,client110TownNpcs?.Value);
                    quest=quest with {NpcRangeTarget=target,Hash=Hash(quest.Hash+"\n"+target.ResourceHash)};
                }
                if(quest.Kind==LocalQuestKind.ReachRange && quest.Subtype==0 && quest.Id==3162)
                {
                    var towns=resources.ReadIndex("town",1024*1024);
                    if(!towns.Entries.TryGetValue(40,out string? path))throw new InvalidDataException("Quest3162 town40 is missing from the town index");
                    string townPath=LocalGameplayResourceText.Path(path,"town");
                    string town=resources.ReadText(townPath,1024*1024);
                    var target=TownNpcPlacements.FreezeQuest3162Target(town,resources.Probe(townPath).Sha256,mapPath=>
                        (resources.ReadText(mapPath,1024*1024),resources.Probe(mapPath).Sha256));
                    string hidden=resources.ReadText(TownNpcPlacements.HiddenNpcPath,1024*1024);
                    string npc=resources.ReadText(TownNpcPlacements.Quest3162NpcPath,1024*1024);
                    string hiddenHash=resources.Probe(TownNpcPlacements.HiddenNpcPath).Sha256,npcHash=resources.Probe(TownNpcPlacements.Quest3162NpcPath).Sha256;
                    TownNpcPlacements.ValidateQuest3162Visibility(hidden,npc,npcHash);
                    quest=quest with {NpcRangeTarget=target,Hash=Hash(quest.Hash+"\n"+target.ResourceHash+"\n"+hiddenHash+"\n"+npcHash)};
                }
                if(quest.Kind==LocalQuestKind.ReachRange && quest.Subtype==0 && quest.Id!=3162 && !LocalQuestChildRangeResources.IsKnown(quest.Id))
                {
                    LocalQuestNpcRangeTarget target;
                    if(isClient110)
                    {
                        try{target=MainlineNpcRangeResources.Prepare(resources,quest);}
                        catch(InvalidDataException){target=ResolveClient110NpcRangeTarget(quest,text,client110TownNpcs!.Value);}
                    }
                    else target=MainlineNpcRangeResources.Prepare(resources,quest);
                    quest=quest with {NpcRangeTarget=target,Hash=Hash(quest.Hash+"\n"+target.ResourceHash)};
                }
                if(quest.Kind==LocalQuestKind.Cinematic)
                {
                    var movies=resources.ReadIndex("cinematic",1024*1024);
                    if(!movies.Entries.TryGetValue(checked((uint)quest.Data[0]),out string? path))throw new InvalidDataException("Supported quest movie is missing");
                    string movie=resources.ReadText(path,1024*1024);
                    int movieMap=LocalGameplayResourceText.Scalar(movie,"MAP",0);
                    if(LocalGameplayResourceText.Blocks(movie,"SCENARIO").Length!=1)
                        throw new InvalidDataException("Quest movie is not a scenario");
                    if(quest.TownCinematicTarget is null && isClient110 && movieMap==-1 && quest.DestinationDungeons.IsEmpty)
                    {
                        var townMap=client110TownNpcs!.Value;
                        ushort fallbackTown=38,fallbackArea=0;
                        foreach(string npcTag in new[]{"npc index","complete npc index"})
                        {
                            if(LocalGameplayResourceText.Integers(LastSection(text,npcTag)) is {Length:1} arr && arr[0]>0
                                && townMap.TryGetValue((uint)arr[0],out var hits) && hits.Count>0)
                            {fallbackTown=hits[0].Town;fallbackArea=hits[0].Area;break;}
                        }
                        quest=quest with {TownCinematicTarget=new((uint)quest.Data[0],fallbackTown,fallbackArea)};
                    }
                    if(quest.TownCinematicTarget is not null)
                    {
                        if(movieMap!=-1)throw new InvalidDataException("Town quest movie is not a town scenario");
                    }
                    else
                    {
                        if(movieMap<=0||quest.DestinationDungeons.IsEmpty)throw new InvalidDataException("Dungeon movie has no positive map and dungeon binding");
                        string movieHash=resources.Probe(path).Sha256;
                        quest=quest with {DungeonCinematicTarget=new((uint)quest.Data[0],(uint)movieMap,movieHash),Hash=Hash(quest.Hash+"\n"+movieHash)};
                    }
                }
                var experiencePolicy=ExperiencePolicy(text,isClient110);var goldPolicy=GoldPolicy(text,isClient110);
                rows.Add(id,quest);policies.Add(id,experiencePolicy);gold.Add(id,goldPolicy);
            }
            catch(InvalidDataException ex){rows.Add(id,Unsupported(id,text,ex.Message));}
            catch(FileNotFoundException ex) when(isClient110||id is 3162 or 3868 or 3869 or 6170 or 12122||MainlineNpcRangeResources.IsKnown(id)||LocalQuestChildRangeResources.IsKnown(id)){rows.Add(id,Unsupported(id,text,ex.Message));}
        }
        return new(rows.ToImmutable(),policies.ToImmutable(),gold.ToImmutable(),past.OrderBy(q=>q.Id).ToImmutableArray(),
            PrepareTicketTitles(tickets.OrderBy(q=>q.Id).ToImmutableArray()));
    }
    public uint ExperienceReward(LocalQuestDefinition quest,byte level)
    {
        // Archived activity introduction is reopened for already level100 characters.
        // The matching archive ends its EXP table at90; no level100 EXP is fabricated.
        if(quest.FateIntroduction)return 0;
        if(_table is null || !_experience.TryGetValue(quest.Id,out var policy))throw new InvalidDataException("Quest experience policy is unsupported or unprepared");
        // These enrollment, tutorial and phase commission resources omit EXP difficulty.
        if((quest.ExpertJobAward!=0||quest.ExpertTutorialJob!=0||quest.Kind==LocalQuestKind.RaidPhaseClear)&&policy.Difficulty.Length==0)return 0;
        if(quest.Client110Verified&&(policy.Difficulty.Length==0||!_table.CanCalculate(policy,level)))return 0;
        uint ordinaryReward=_table.Calculate(policy,level);
        return _experienceEvent.Apply(ordinaryReward);
    }
    private static readonly string[] Jobs=["swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader","archer"];
    private static int Job(string text)=>Job(text,false);
    private static int Job(string text,bool isClient110){string tag=LocalGameplayResourceText.Tag(text);int value=Array.IndexOf(Jobs,tag);int maxJob=isClient110?16:15;return tag is "" or "all"?-1:value>=0&&value<=maxJob?value:throw new InvalidDataException("Unknown quest job restriction");}
    public static LocalQuestDefinition Parse(ushort id,string text)=>Parse(id,text,retainUnsupportedEligibility:false,isClient110:false);
    private static bool IsClient110ActionType(string type)=>type is "new equipped item" or "equipped item"
        or "equipped item index" or "equipped switch item index" or "equipment system" or "clear quest"
        or "new clear quest" or "clear multi quest" or "clear main mission" or "awakening" or "first grow"
        or "level up" or "play only" or "custom quest" or "custom multi condition" or "pvp quest" or "pvp match"
        or "use item" or "use stackable" or "use monster piece" or "use option upgrade" or "change equipment texture"
        or "enchant" or "upgrade item" or "upgrade item separate" or "amplify item" or "disjoint item"
        or "encyclopedia bookmark" or "register adventure collection equip item" or "contract" or "get score"
        or "get item" or "check time" or "send chatting" or "use fortune coin" or "use skill" or "clear elvenmere dungeon";

    private static bool IsClient110Grade(string grade)=>grade is "guide" or "110lv growth guide"
        or "dungeon and life" or "dungeon and life normal" or "hidden" or "special daily" or "wedding" or "proof";

    internal static LocalQuestDefinition Parse(ushort id,string text,bool retainUnsupportedEligibility,bool isClient110=false)
    {
        string SectionValue(string name)=>isClient110?LastSection(text,name):LocalGameplayResourceText.Section(text,name);
        string Tag(string name)=>FirstTag(SectionValue(name),isClient110);
        ImmutableArray<int> Data(string name)=>LocalGameplayResourceText.Integers(SectionValue(name));
        int Scalar(string name,int fallback)=>isClient110
            ?(LocalGameplayResourceText.Integers(SectionValue(name)) is {Length:1} one?one[0]:fallback)
            :LocalGameplayResourceText.Scalar(text,name,fallback);
        string sourceHash=Hash(text);
        bool hiddenStory=isClient110&&LocalAccountStoryRules.Client110HiddenSource(id,sourceHash);
        bool accountStory=hiddenStory||id is 3100 or 3101&&Tag("grade")=="side"&&SectionValue("difficulty").Trim(' ','\t','\r','\n','`')=="g"
            &&Tag("type")=="meet npc"&&Scalar("sub type",-1)==-1&&Scalar("npc index",0)==(id==3100?11:144)
            &&Scalar("complete npc index",0)==2&&Data("int data").SequenceEqual(new[]{2})
            &&Data("level").SequenceEqual(new[]{30,10000})&&Tag("job")=="all"&&Scalar("grow type",-1)==-1
            &&Data("pre required quest").IsEmpty&&Data("main quest").IsEmpty&&Data("casecade clear").IsEmpty
            &&Tag("reward type")=="item"&&Data("reward int data").SequenceEqual(new[]{0,0})
            &&LocalGameplayResourceText.Blocks(text,"account quest").Length==1&&Data("account quest").SequenceEqual(new[]{1})
            &&LocalGameplayResourceText.Blocks(text,"exp random set").Length==0&&LocalGameplayResourceText.Blocks(text,"gold random set").Length==0;
        bool accountShared=isClient110&&!accountStory&&(Scalar("account quest",0)!=0||Scalar("synchronization account quest",0)!=0);
        bool legacyUpper=IsLegacyUpperAwakeningHash(sourceHash,isClient110);
        if((id==6413)!=legacyUpper)throw new InvalidDataException("Legacy upper awakening quest ID or source has changed");
        bool fateIntroduction=id is 8884 or 8885 && Scalar("event",0)==1 && Scalar("show quest on event",0)==4171
            && Tag("grade")=="special" && Tag("type")=="meet npc" && Scalar("npc index",0)==400001285
            && Scalar("complete npc index",0)==(id==8884?400001285:400001287)
            && Data("int data").SequenceEqual(new[]{id==8884?400001285:400001287})
            && Data("level").SequenceEqual(new[]{100,10000}) && Scalar("synchronization account quest",0)==1
            && Data("pre required quest").SequenceEqual(id==8884?Array.Empty<int>():new[]{8884})
            && Tag("reward type")=="item" && Data("reward int data").SequenceEqual(new[]{0,100});
        if(!isClient110)
        {
            foreach(string name in new[]{"clear reward item","account collision quest","event quest","is account quest","expertjob level"})
                if(LocalGameplayResourceText.Section(text,name).Length>0)throw new InvalidDataException("Quest owner/reward is unsupported: "+name);
        }
        // Native grade24 is mission, distinct from repeat4 and daily mission26.
        string grade=Tag("grade");
        string type=Tag("type");
        bool isLegacyEvent=isClient110&&!fateIntroduction&&(Scalar("event",0)!=0||Scalar("show quest on event",0)!=0
            ||Scalar("is event",0)!=0||SectionValue("event quest").Length>0);
        // Preserve parsed objectives for saved active quests even if their
        // account, event or other native qualification is unavailable here.
        bool unsupportedEligibility=!isClient110&&(LocalGameplayResourceText.Blocks(text,"account quest").Length>0&&!accountStory
            ||!fateIntroduction&&(Scalar("event",0)!=0||Scalar("show quest on event",0)!=0
                ||Scalar("synchronization account quest",0)!=0&&!WeiyangCharacterIntroduction(id,text))
            ||Scalar("creature kind",-1)>=0||Scalar("expert job type",-1)>=0||Scalar("is event",0)!=0||Scalar("is account",0)!=0);
        unsupportedEligibility|=isClient110&&LocalAccountStoryRules.Client110HiddenQuests.ContainsKey(id)&&!hiddenStory;
        // The archived event also contains an unimplemented dungeon-reward objective.
        // Only its two reviewed NPC introductions can be offered or accepted.
        unsupportedEligibility|=isClient110&&!fateIntroduction&&Scalar("show quest on event",0)==4171;
        if(unsupportedEligibility&&!retainUnsupportedEligibility)
            throw new InvalidDataException(LocalQuestsRules.UnsupportedEligibilityReason);
        // Episode is a narrative grade, not the event/account ownership flag.
        // Restore ordinary episode objectives without relaxing the guards above
        // or changing the resource identity held by already accepted quests.
        if(grade is not ("" or "normal" or "side" or "sub" or "epic" or "episode" or "mission" or "achievement" or "common unique" or "realization" or "system" or "daily mission" or "auto daily mission" or "op hope mission" or "invisible" or "repeat" or "normaly repeat" or "automission" or "daily" or "special" or "title" or "urgent" or "training" or "charac" or "guild" or "party")
            && !fateIntroduction && !(isClient110&&IsClient110Grade(grade)))
            throw new InvalidDataException("Repeated/daily or unknown quest grade is unsupported");
        int subtype=Scalar("sub type",-1);var data=Data("int data");
        LocalQuestCreatureRequirement? creatureRequirement=null;
        if(isClient110&&(LocalGameplayResourceText.Blocks(text,"creature kind").Length!=0
            ||LocalGameplayResourceText.Blocks(text,"creature level").Length!=0))
        {
            var species=Data("creature kind");var creatureLevel=Data("creature level");
            if(species.Length!=1||species[0]<0||creatureLevel.Length!=1||creatureLevel[0] is <1 or >100)
                throw new InvalidDataException("Quest creature species or level is invalid");
            creatureRequirement=new(species[0],(byte)creatureLevel[0],ImmutableDictionary<uint,string>.Empty);
        }
        // The two original Lv70 guides use outdated slot numbers. Their 30/50
        // and Seon counterparts identify the native jewelry and special slots.
        if(isClient110&&grade=="110lv growth guide"&&type=="new equipped item"&&subtype==4)
            data=(id,sourceHash) switch
            {
                (21388,"B0F387FBF01D2DB14D2278297075BBBCB47C238298D4B9255D39390A67E6F05C")
                    =>[3,19,105,70,20,105,70,21,105,70,19,110,1,20,110,1,21,110,1],
                (21389,"5E994BBEB59D661E2908EABC483244123DA60932A9EDEF86336A68D4B6D575D6")
                    =>[3,22,105,70,23,105,70,25,105,70,22,110,1,23,110,1,25,110,1],
                _=>data
            };
        if(data.IsEmpty&&!(isClient110&&(IsClient110ActionType(type)||type is "raid phase clear" or "clear a dungeon")))
            throw new InvalidDataException("Quest objective data is empty");
        if(id is 12196 or 12483)ValidateWatcherQuestSource(id,type,text);
        if(id==6170)ValidateHopeIntroduction(text);
        if(id is 6225 or 8672 or 12313 && type!="meet npc")
            throw new InvalidDataException("Quest requires its original NPC dialogue objective");
        var kind=type switch {"meet npc"=>LocalQuestKind.MeetNpc,"clear map"=>LocalQuestKind.ClearMap,
            "hunt enemy"=>LocalQuestKind.HuntEnemy,"hunt monster"=>LocalQuestKind.HuntMonster,
            "seeking" when isClient110&&!data.IsEmpty&&data[0]<0=>LocalQuestKind.ClientAction,
            "seeking"=>LocalQuestKind.Seeking,
            "seek n meet npc"=>LocalQuestKind.SeekAndMeetNpc,"quest clear"=>LocalQuestKind.QuestClear,"reach the range"=>LocalQuestKind.ReachRange,
            "condition under clear"=>LocalQuestKind.ClearCondition,"clear a dungeon" when id==12483||isClient110=>LocalQuestKind.ClearCondition,
            "clear dungeon index" when isClient110=>LocalQuestKind.ClearDungeonIndex,
            "legion content clear" or "legion operation clear" when isClient110=>LocalQuestKind.LegionContentClear,
            "raid phase clear" when id==8746||isClient110=>LocalQuestKind.RaidPhaseClear,
            "ui click" when id==12196||isClient110=>LocalQuestKind.UiClick,
            "custom quest" when id is 11009 or 11015 or 11018=>LocalQuestKind.ExpertTutorial,
            "self disjoint item" when id==10021=>LocalQuestKind.ExpertTutorial,
            "look cinematic"=>LocalQuestKind.Cinematic,"question"=>LocalQuestKind.Question,"use item n meet npc"=>LocalQuestKind.UseItemAndMeetNpc,
            "use item" when isClient110&&id==12122=>LocalQuestKind.UseItemAndMeetNpc,
            "custom multi condition" when LocalQuestDuelTraining.IsKnown(id)=>LocalQuestKind.DuelTraining,
            _ when isClient110&&IsClient110ActionType(type)=>LocalQuestKind.ClientAction,
            _=>throw new InvalidDataException("Quest objective has no migrated owner: "+type)};
        var materials=ImmutableArray<LocalQuestItemRequirement>.Empty;var children=ImmutableArray<ushort>.Empty;uint goldRequirement=0;
        LocalQuestTownCinematicTarget? cinematicTarget=null;byte questionChoices=0;
        int maxId=isClient110?40000:30000;
        int maxDifficulty=isClient110?9:4;
        switch(kind)
        {
            case LocalQuestKind.ClientAction:break;
            case LocalQuestKind.RaidPhaseClear:
                if(!isClient110||id==8746)
                {
                    if(grade!="daily mission"||subtype!=3||!data.SequenceEqual(new[]{0,6,2,-1,1,6,2,-1})
                        ||!Data("check count").SequenceEqual(new[]{2,0,0})||!Data("level").SequenceEqual(new[]{100,10000})
                        ||!Data("pre required quest").SequenceEqual(new[]{12312})||Tag("reward type")!="item"
                        ||!Data("reward int data").SequenceEqual(new[]{490018347,1}))
                        throw new InvalidDataException("Unsupported Siroco daily phase objective");
                }
                break;
            case LocalQuestKind.ExpertTutorial:ParseExpertTutorial(id,text);break;
            case LocalQuestKind.UiClick:break;
            case LocalQuestKind.DuelTraining:
                if(grade!="side"||subtype!=-1||!data.SequenceEqual(id==2673?new[]{1,0,0,2}:new[]{1,1,1,id==2672?0:1})
                    ||Scalar("npc index",0)!=323||Scalar("complete npc index",0)!=-1
                    ||!Data("pre required quest").SequenceEqual(new[]{id-1})||!Data("level").SequenceEqual(new[]{50,10000}))
                    throw new InvalidDataException("Training quest differs from the supported native chain");
                break;
            case LocalQuestKind.UseItemAndMeetNpc:
                if(isClient110&&id==12122&&type=="use item")
                    LocalCommunicatorResources.Parse(id,grade,subtype,data,text,useOnly:true);
                else if(isClient110)
                {
                    try{LocalCommunicatorResources.Parse(id,grade,subtype,data,text);}
                    catch(InvalidDataException){kind=LocalQuestKind.ClientAction;}
                }
                else LocalCommunicatorResources.Parse(id,grade,subtype,data,text);
                break;
            case LocalQuestKind.Question:questionChoices=LocalQuestQuestionResources.Parse(id,grade,subtype,data,text,isClient110);break;
            case LocalQuestKind.MeetNpc:
                // This native scroll hand-in uses subtype1, but retains the same
                // explicit NPC callback and permanent reward/skill-effect owner.
                bool scroll=subtype==1&&grade=="achievement"&&data.SequenceEqual(new[]{100000263})
                    &&Scalar("job change quest",0)==4&&Scalar("npc index",0)==100000263
                    &&Data("pre required quest").SequenceEqual(new[]{12301})
                    &&Data("casecade clear").SequenceEqual(new[]{6413})
                    &&Data("level").SequenceEqual(new[]{100,10000})
                    &&Tag("reward type")=="item"&&Data("reward int data").SequenceEqual(new[]{10313702,1});
                bool oculusIntroduction=subtype==1&&grade=="episode"
                    &&data.SequenceEqual(new[]{100000320})&&Scalar("npc index",0)==100000327
                    &&Scalar("complete npc index",0)==100000320&&Data("pre required quest").SequenceEqual(new[]{12167})
                    &&Data("level").SequenceEqual(new[]{100,10000})&&Tag("reward type")=="item"
                    &&Data("reward int data").SequenceEqual(new[]{0,0});
                bool fiendWarIntroduction=subtype==1&&grade=="side"
                    &&data.SequenceEqual(new[]{618})&&Scalar("npc index",0)==28
                    &&Scalar("complete npc index",0)==618&&Data("pre required quest").IsEmpty
                    &&Data("level").SequenceEqual(new[]{95,10000})&&Tag("reward type")=="item"
                    &&Data("reward int data").SequenceEqual(new[]{0,0});
                bool client110Meet=isClient110&&subtype is -1 or 0 or 1 or 2&&data.Length==1&&(data[0]>0||grade=="invisible"&&data[0]==-1);
                if(!client110Meet&&(subtype is not (-1 or 1)||data.Length!=1||data[0]<=0))
                    throw new InvalidDataException("Invalid meet-NPC objective");
                if(!isClient110&&((id==12313)!=scroll||(id==6225)!=oculusIntroduction||(id==8672)!=fiendWarIntroduction)
                    ||isClient110&&(id==12313&&!scroll||id==6225&&!oculusIntroduction||id==8672&&!fiendWarIntroduction))
                    throw new InvalidDataException("NPC dialogue does not match the registered quest ID, target, prerequisites and reward");
                break;
            case LocalQuestKind.ClearMap: if(subtype!=-1||data[0]<=0||!(data.Length==1||data.Length==2&&data[1]==-1))throw new InvalidDataException("Invalid clear-map objective");break;
            case LocalQuestKind.HuntEnemy: case LocalQuestKind.HuntMonster:
                if(LocalDailyHuntQuestRules.RegionalData(id,kind,subtype,grade,data)
                    ||LocalDailyHuntQuestRules.HarlemData(id,kind,subtype,grade,data))break;
                if(isClient110&&kind==LocalQuestKind.HuntMonster&&subtype==-1&&data.Length>=5&&data.Length%5==0&&data[0] is -2 or -4
                    &&data.Chunk(5).All(r=>r[0] is -2 or -4&&r[1]>0&&r[2] is >=-1 and <=9&&(r[3]>0||r[3] is -1 or -3 or -5 or -11)&&r[4] is >=1 and <=511))
                    break;
                int stride=kind==LocalQuestKind.HuntEnemy?5:4;
                bool validHunt=isClient110
                    ?subtype is -1 or 0&&data.Length%stride==0&&data.Length/stride is >=1 and <=16
                        &&data.Chunk(stride).All(r=>(r[0]==-1||r[0]>0)&&r[1]>=-1&&r[1]<=maxDifficulty
                            &&(r[2]>0||r[2] is -1 or -3 or -5 or -11)&&r[^1] is >=1 and <=511
                            &&(stride==4||r[3] is 1 or 2 or 3 or 10))
                    :subtype==-1&&data.Length%stride==0&&data.Length/stride is >=1 and <=10
                        &&data.Chunk(stride).All(r=>(r[0]==-1||r[0]>0)&&r[1] is >=-1 and <=4
                            &&(r[2]>0||kind==LocalQuestKind.HuntMonster&&r[2]==-5)&&r[^1] is >=1 and <=511
                            &&(stride==4||r[3] is 1 or 2 or 3));
                if(!validHunt)
                    // Hunt rows may pin a native difficulty (674/675 require 勇士 level 2) or use -1 for any.
                    throw new InvalidDataException("Hunt objective requires a native difficulty, positive monster codes and one to three bounded rows");
                break;
            case LocalQuestKind.Seeking: case LocalQuestKind.SeekAndMeetNpc:
                bool seekingTriples=isClient110&&kind==LocalQuestKind.Seeking&&subtype==20&&data.Length>=3&&data.Length%3==0&&data.Length/3<=32;
                int tupleStep=seekingTriples?3:2;
                int length=data.Length-(kind==LocalQuestKind.SeekAndMeetNpc?1:0);
                bool validCollectionShape=seekingTriples
                    ||(!isClient110
                        ?(kind==LocalQuestKind.Seeking&&subtype is -1 or 0 || kind==LocalQuestKind.SeekAndMeetNpc&&subtype==-1)&&length>=2&&length%2==0&&length/2<=32
                        :(kind==LocalQuestKind.Seeking&&subtype is -1 or 0 or 2 or 25 || kind==LocalQuestKind.SeekAndMeetNpc&&subtype is -1 or 0)&&length>=2&&length%2==0&&length/2<=32);
                if(!validCollectionShape)throw new InvalidDataException("Invalid collection objective");
                // Native slot-expansion collection quests (649/650/2636) declare the gold
                // requirement as a template-0 row; every other row is an item template.
                {
                    var collection=ImmutableArray.CreateBuilder<LocalQuestItemRequirement>();
                    for(int row=0;row<length/tupleStep;row++)
                    {
                        int template=data[row*tupleStep],count=data[row*tupleStep+1];
                        if(count<=0)throw new InvalidDataException("Invalid collection objective");
                        if(template==0)
                        {
                            if(goldRequirement!=0)throw new InvalidDataException("Duplicate quest gold requirement");
                            goldRequirement=checked((uint)count);
                            continue;
                        }
                        if(template<0)throw new InvalidDataException("Invalid collection objective");
                        collection.Add(new LocalQuestItemRequirement((uint)template,(uint)count));
                    }
                    if(collection.Count==0&&goldRequirement==0)throw new InvalidDataException("Invalid collection objective");
                    materials=collection.ToImmutable();
                }
                break;
            case LocalQuestKind.QuestClear: if(subtype!=2||data.Length>511||data.Any(n=>n<=0||n>=maxId)||data.Distinct().Count()!=data.Length)throw new InvalidDataException("Invalid quest-clear children");children=data.Select(n=>(ushort)n).ToImmutableArray();break;
            case LocalQuestKind.ReachRange:
                if(subtype==0)
                {
                    bool client110NpcRange=isClient110&&data.Length==3&&data[0]>0&&data[1]>0&&data[2]>0;
                    if(!client110NpcRange&&!(grade=="epic" && (id==3162&&data.SequenceEqual(new[]{13,350,250}) || MainlineNpcRangeResources.Supports(id,data)))
                        &&!LocalQuestChildRangeResources.Supports(id,grade,subtype,data,text))
                        throw new InvalidDataException("NPC range target or visibility is not confirmed for this quest");
                }
                else if(subtype!=1||data.Length!=6||data[0]<=0||data[1]<0
                    ||(isClient110?data[2]<short.MinValue||data[3]<short.MinValue:data[2]<0||data[3]<0)
                    ||data[4]<=0||data[5]<=0)
                    throw new InvalidDataException("Only saved town/area rectangular reach objectives are supported");
                break;
            case LocalQuestKind.ClearCondition:
                bool client110ClearCondition=isClient110&&(data.IsEmpty
                    ||type=="clear a dungeon"&&subtype==6&&data.Length>=2&&data.Length%2==0&&data.Chunk(2).All(row=>(row[0]==-1||row[0]>0)&&row[1]>=-1&&row[1]<=maxDifficulty)
                    ||(data[0]==-1||data[0]>0));
                if(!client110ClearCondition&&!(subtype==6&&(data.Length==2&&data[0]>0&&data[1]==-1||data.Length==3&&data[0]>0&&data[1]==-1&&data[2] is >0 and <=511)||subtype==11&&data.Length==3&&data[0]>0&&data[1]==-1&&(data[2]==-1||data[2] is >0 and <=511)))throw new InvalidDataException("Clear condition difficulty/runtime is unsupported");break;
            case LocalQuestKind.ClearDungeonIndex:
                bool validClearIndex=isClient110&&subtype==2?(!data.IsEmpty&&data.All(d=>d>0)):(data.Length==2&&data[0]>0&&data[1] is >0 and <=511);
                if(!validClearIndex)throw new InvalidDataException("Clear dungeon index objective is unsupported");break;
            case LocalQuestKind.LegionContentClear:
                bool validLegion=type=="legion operation clear"
                    ?(isClient110&&data.Length>=2&&data[^1] is >0 and <=511)
                    :(data.Length==2&&(isClient110?data[0]>=0:data[0] is >=0 and <=2)&&data[1] is >0 and <=511);
                if(!validLegion)throw new InvalidDataException("Legion content clear objective is unsupported");break;
            case LocalQuestKind.Cinematic:
                bool mainlineChild=id==3817&&grade=="sub"&&Scalar("main quest",0)==3494&&data.SequenceEqual(new[]{2123});
                if(!isClient110&&(subtype!=-1||grade!="epic"&&!mainlineChild)||data.Length!=1||data[0]<=0)
                    throw new InvalidDataException("Town cinematic requires one positive movie ID");
                string areaGuide=SectionValue("go area guide"),npcGuide=SectionValue("go guide");
                if(areaGuide.Length==0&&npcGuide.Length==0)break;
                string npcGuidePattern=isClient110
                    ?@"\A(?<town>\d+)\s+(?<area>\d+)\s+(?:[1-9]\d*|-1)\s+(?:-1|[1-9]\d*)\s+`\[bottom\]`\z"
                    :@"\A(?<town>\d+)\s+(?<area>\d+)\s+[1-9]\d*\s+-1\s+`\[bottom\]`\z";
                var guide=areaGuide.Length>0&&npcGuide.Length==0
                    ?Regex.Match(areaGuide,@"\A(?<town>\d+)\s+(?<area>\d+)\s+\d+\s+\d+\s+`\[bottom\]`\z")
                    :areaGuide.Length==0?Regex.Match(npcGuide,npcGuidePattern):Match.Empty;
                if(!guide.Success||!ushort.TryParse(guide.Groups["town"].Value,out ushort movieTown)||movieTown==0
                    ||!ushort.TryParse(guide.Groups["area"].Value,out ushort movieArea))
                {
                    if(!isClient110)
                        throw new InvalidDataException("Cinematic has no supported explicit town/area guide; dungeon movies need a dungeon callback owner");
                    break;
                }
                string autoAccept=SectionValue("auto accept");
                if(!isClient110&&autoAccept.Length>0&&!Regex.IsMatch(autoAccept,@"\A`enter town`\s+"+movieTown+@"\z"))
                    throw new InvalidDataException("Town cinematic auto-accept conflicts with its guide");
                cinematicTarget=new((uint)data[0],movieTown,movieArea);
                break;
        }
        // Matching mainline3465 repeats the same dungeon-info declaration.
        // Repetition may restate one value, but cannot broaden its destinations.
        var dungeonBlocks=LocalGameplayResourceText.Blocks(text,"dungeon info")
            .Select(LocalGameplayResourceText.Integers)
            .Where(b=>!isClient110||!b.IsEmpty).ToArray();
        var dungeonInfo=dungeonBlocks.Length==0?ImmutableArray<int>.Empty:dungeonBlocks[^1];
        // 110CN 龙跃武器任务 Q29000 (epicjob2_atfght_con01.qst) 的 [dungeon info] 仅写了单个正整数 3085，缺省难度位补 -1。
        if(isClient110&&dungeonInfo.Length==1&&dungeonInfo[0]>0)
            dungeonInfo=[dungeonInfo[0],-1];
        if(!isClient110&&dungeonBlocks.Any(block=>!block.SequenceEqual(dungeonBlocks[0])))
            throw new InvalidDataException("Conflicting quest dungeon info declarations");
        bool collectionDifficulty=kind==LocalQuestKind.Seeking&&grade is "epic" or "side" or "mission" or "achievement" or "daily mission";
        // Hunt rows carry their own native difficulty (674/675 pin 勇士 level 2), so the
        // dungeon-info pair must accept the same 0..4 range for those quest kinds.
        bool nativeDifficulty=isClient110||collectionDifficulty
            ||kind is LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster&&grade is "epic" or "side" or "mission" or "achievement" or "daily mission";
        if(dungeonInfo.Length%2!=0||dungeonInfo.Chunk(2).Any(row=>row[0]<=0||row[1]<-1||row[1]>maxDifficulty||!nativeDifficulty&&row[1]!=-1))
            throw new InvalidDataException("Quest dungeon info requires positive dungeon and native difficulty pairs");
        var destinationDungeons=dungeonInfo.Where((_,index)=>index%2==0).Distinct().ToImmutableArray();
        var destinationRequirements=dungeonInfo.Chunk(2).Select(row=>new LocalQuestDungeonRequirement(row[0],row[1])).Distinct().ToImmutableArray();
        if(LocalDailyHuntQuestRules.RegionalData(id,kind,subtype,grade,data)
            &&(destinationRequirements.IsEmpty||destinationRequirements.Any(row=>row.MinimumDifficulty!=-1)))
            throw new InvalidDataException("Regional daily hunt requires its frozen multi-dungeon destinations");
        // Native kind45 stores its target in int data rather than dungeon info.
        // This one proven pair reuses the domain's authoritative clear owner.
        if(id==12483&&type=="clear a dungeon")
        {
            if(!destinationDungeons.IsEmpty&&!destinationRequirements.SequenceEqual(new LocalQuestDungeonRequirement[]{new(100002576,-1)}))
                throw new InvalidDataException("Watcher story has conflicting dungeon destinations");
            destinationDungeons=[100002576];destinationRequirements=[new(100002576,-1)];
        }
        else if(isClient110&&destinationDungeons.IsEmpty)
        {
            if(type=="clear a dungeon"&&data.Length>=2&&data.Length%2==0)
            {
                var inferred=data.Chunk(2).Where(r=>r[0]>0).Select(r=>new LocalQuestDungeonRequirement(r[0],Math.Clamp(r[1],-1,maxDifficulty))).Distinct().ToImmutableArray();
                if(!inferred.IsEmpty){destinationDungeons=inferred.Select(r=>r.Dungeon).Distinct().ToImmutableArray();destinationRequirements=inferred;}
            }
            else if(kind==LocalQuestKind.ClearDungeonIndex)
            {
                var ids=(subtype==2?data:data.Take(1)).Where(d=>d>0).Distinct().ToImmutableArray();
                if(!ids.IsEmpty){destinationDungeons=ids;destinationRequirements=ids.Select(d=>new LocalQuestDungeonRequirement(d,-1)).ToImmutableArray();}
            }
        }
        if(!isClient110&&kind==LocalQuestKind.Cinematic&&grade=="sub"&&(!destinationDungeons.SequenceEqual(new[]{163})||cinematicTarget is not null))
            throw new InvalidDataException("Mainline cinematic child differs from its frozen dungeon destination");
        if(cinematicTarget is not null&&!destinationDungeons.IsEmpty)
        {
            if(isClient110)cinematicTarget=null;
            else throw new InvalidDataException("Town cinematic cannot authorize a dungeon movie callback");
        }
        if(!isClient110&&kind==LocalQuestKind.Cinematic&&cinematicTarget is null&&destinationDungeons.IsEmpty)
            throw new InvalidDataException("Cinematic requires a town guide or an ordinary dungeon destination");
        var levels=Data("level");if(levels.Length>2 || levels.Any(n=>n<1))throw new InvalidDataException("Invalid quest level restriction");
        int low=levels.IsEmpty?1:(isClient110?Math.Min(255,levels[0]):levels[0]);
        int high=levels.Length<2?255:Math.Min(255,levels[1]);
        if(low>255||high<low)throw new InvalidDataException("Quest level restriction exceeds native level range");
        ushort IdValue(int n)=>n>0&&n<maxId?(ushort)n:throw new InvalidDataException("Quest dependency ID is out of range");
        // An empty [pre required quest] block is native "no prerequisite" (675),
        // not an empty OR-group; drop it instead of broadening eligibility.
        var required=LocalGameplayResourceText.Blocks(text,"pre required quest").Select(b=>LocalGameplayResourceText.Integers(b).Select(IdValue).ToImmutableArray())
            .Where(g=>!g.IsEmpty).ToImmutableArray();
        if(id==3162&&kind==LocalQuestKind.ReachRange&&subtype==0&&(required.Length!=1||required[0].Length!=1||required[0][0]!=3161))
            throw new InvalidDataException("Supported NPC range3162 requires the original quest3161 prerequisite");
        var answers=ImmutableArray.CreateBuilder<(ushort,byte)>();
        foreach(string block in LocalGameplayResourceText.Blocks(text,"pre required quest answer"))
        {var values=LocalGameplayResourceText.Integers(block);if(values.Length%2!=0||values.IsEmpty)throw new InvalidDataException("Invalid prerequisite answer pairs");for(int i=0;i<values.Length;i+=2){if(values[i+1] is <0 or >=255)throw new InvalidDataException("Answer branch out of range");answers.Add((IdValue(values[i]),(byte)values[i+1]));}}
        var collisionSource=LocalGameplayResourceText.Blocks(text,"collision quest").AsEnumerable();
        if(isClient110)collisionSource=collisionSource.Concat(LocalGameplayResourceText.Blocks(text,"account collision quest"));
        var collisions=collisionSource.SelectMany(b=>LocalGameplayResourceText.Integers(b)).Select(IdValue)
            .Where(cid=>!isClient110||cid!=id).Distinct().ToImmutableArray();
        // Matching mainline3320 repeats [job] all. Every declaration must still
        // resolve to the same restriction; conflicting jobs never become all.
        var jobs=LocalGameplayResourceText.Blocks(text,"job").Select(block=>Job(block,isClient110)).Distinct().ToArray();
        if(jobs.Length>1)throw new InvalidDataException("Conflicting quest job declarations");
        // Child3511 repeats the same main quest. Every declaration must name
        // one identical parent; an empty or conflicting declaration is invalid.
        var parents=LocalGameplayResourceText.Blocks(text,"main quest").Select(LocalGameplayResourceText.Integers).ToArray();
        if(parents.Any(row=>row.Length!=1)||parents.Select(row=>row[0]).Distinct().Count()>1)
            throw new InvalidDataException("Conflicting or malformed quest parent declarations");
        int job=jobs.Length==0?-1:jobs[0],grow=Scalar("grow type",-1),awakening=Scalar("grow number",-1),parent=parents.Length==0?0:parents[0][0];
        if(grow is <-1 or >5 || awakening is <-1 or >5 || parent<0 || parent>=maxId)throw new InvalidDataException("Quest branch or parent is invalid");
        var targets=StoryContinuationTargets(id,text,isClient110);var nonTargets=Targets(text,"non target character",isClient110);
        // 110CN Archer branch-2 (Traveler) 2nd-awakening quests Q21142..Q21147 omit [job]
        // and carry a template-copied [grow type] 1 that contradicts [target character] [archer] 2 1.
        // Defer branch filtering to [target character] in that exact 110CN case.
        if(isClient110&&job<0&&grow>=0&&!targets.IsEmpty&&targets.All(t=>t.Grow>=0&&t.Grow!=grow))grow=-1;
        string reward=Tag("reward type");
        string rewardText=SectionValue("reward int data");
        var rewards=ImmutableArray<LocalQuestItemRequirement>.Empty;
        var rewardRows=ImmutableArray<LocalQuestRewardRow>.Empty;LocalQuestAwakening? award=null;
        int chain=Scalar("job change quest",0);uint goldAward=0,creatureEvolutionAward=0;ushort tpAward=0;byte percentExpAward=0;
        byte expertJobAward=0,expertTutorialJob=0;
        if(chain==20||reward=="expert job")
        {
            if(chain==20&&(LocalExpertJobTutorialRules.DialogueOrCollection(id)||LocalExpertJobTutorialRules.Teaching(id)))expertTutorialJob=ParseExpertTutorial(id,text);
            else expertJobAward=ParseExpertJob(id,text);
            chain=0;
        }
        if(isClient110&&chain is 1 or 10)chain=0;
        if(chain is not (0 or 2 or 3 or 4))throw new InvalidDataException("Legacy or unknown class-change quest chain is unsupported");
        if(reward=="awakening type")
        {
            var rewardData=LocalGameplayResourceText.Integers(rewardText);
            if(grade is not ("epic" or "achievement" or "realization")||kind is not (LocalQuestKind.ClearMap or LocalQuestKind.Seeking or LocalQuestKind.MeetNpc)
                ||rewardData.Length!=1||rewardData[0] is <1 or >3||!nonTargets.IsEmpty||chain!=0&&chain!=rewardData[0]+1)
                throw new InvalidDataException("Unsupported advancement reward shape");
            byte stage=(byte)rewardData[0];
            if(chain==0)
            {
                if(stage!=1||grade!="epic"||kind!=LocalQuestKind.ClearMap||job!=-1||grow!=-1||targets.Length!=1||targets[0] is not {Job:9 or 10,Grow:0,Awakening:-1})
                    throw new InvalidDataException("Unsupported unchained advancement reward");
                award=new(targets[0].Job,0,stage);
            }
            else
            {
                if(job<0&&targets.IsEmpty||stage<3&&grow<0&&targets.IsEmpty&&job is not (9 or 10))
                    throw new InvalidDataException("Advancement reward has no character qualification");
                award=new(job,grow,stage);
            }
        }
        else
        {
            if(expertJobAward!=0) { /* Frozen profession state is attached during resource preparation. */ }
            else if(reward=="item"||isClient110&&reward.Length==0&&rewardText.Contains("`[job]`",StringComparison.OrdinalIgnoreCase))
            {
                var parsed=ItemRewards(rewardText,isClient110:isClient110);rewards=parsed.Items;rewardRows=parsed.Rows;goldAward=parsed.Gold??0;
            }
            else if(isClient110&&reward=="percent exp")
            {
                var pct=LocalGameplayResourceText.Integers(rewardText);
                if(pct.Length!=1||pct[0] is <0 or >100)throw new InvalidDataException("Invalid percent EXP reward");
                percentExpAward=(byte)pct[0];
            }
            else if(isClient110&&reward=="creature evolution")
            {
                var evolution=LocalGameplayResourceText.Integers(rewardText);
                if(evolution.Length!=1||evolution[0]<=0)throw new InvalidDataException("Invalid quest creature-evolution reward");
                creatureEvolutionAward=(uint)evolution[0];
            }
            else if(isClient110&&reward is "operation hope" or "hell challenge" or "inferno challenge" or "hell legend" or "cosmo challenge" or "ridable")
            { /* Flag/unlock quest reward represented by durable quest completion. */ }
            else if(reward=="tp"&&id==2674&&kind==LocalQuestKind.DuelTraining&&rewardText.Length==0
                &&Data("sub reward").SequenceEqual(new[]{(int)LocalQuestDuelTraining.Manual}))
            {
                // Explicit local end-of-training reward: two permanent TP, once,
                // with one manual consumed in the same quest-claim transaction.
                tpAward=2;materials=[new(LocalQuestDuelTraining.Manual,1)];
            }
            else if(reward.Length==0&&grade=="achievement"&&kind==LocalQuestKind.Seeking&&chain==2
                &&LocalGameplayResourceText.Integers(rewardText).SequenceEqual(new[]{0,0}))
            { /* Fifteen legacy awakening collections omit the type for an explicit empty item award. */ }
            else if(reward=="slot expansion")
            {
                // Native equipment-slot unlock quests (support/magic stone/earring):
                // materials are gold plus item stacks and the cleared quest itself is the
                // durable unlock fact (LocalEquipmentSlotRules.UnlockMask). No item rows.
                var rewardData=LocalGameplayResourceText.Integers(rewardText);
                if(kind!=LocalQuestKind.Seeking||subtype!=-1||grade!="side"||rewardData.Length!=1
                    ||rewardData[0] is <0 or >2||materials.IsEmpty||goldRequirement==0
                    ||Tag("attribute") is not ("slot expansion" or "magic stone"))
                    throw new InvalidDataException("Unsupported slot expansion reward shape");
            }
            else if(reward.Length==0&&(rewardText.Length==0||LocalGameplayResourceText.Integers(rewardText).SequenceEqual(new[]{0,0})))
            { /* Empty quest reward. */ }
            else if(reward.Length>0||rewardText.Length>0)throw new InvalidDataException("Unknown quest reward type is unsupported");
        }
        var selectionRows=ImmutableArray<LocalQuestRewardRow>.Empty;
        var selectionBlocks=LocalGameplayResourceText.Blocks(text,"reward selection int data")
            .Where(b=>!isClient110||b.Length>0).ToArray();
        if(!isClient110&&LocalGameplayResourceText.Blocks(text,"reward selection int data").Length>1)
            throw new InvalidDataException("Duplicate selectable quest reward declaration");
        string? selectionText=isClient110?(selectionBlocks.Length>0?selectionBlocks[^1]:null)
            :(LocalGameplayResourceText.Blocks(text,"reward selection int data") is {Length:1} oneSel&&oneSel[0].Length>0?oneSel[0]:null);
        if(selectionText is {Length:>0})
        {
            if(!isClient110&&Regex.Matches(text,@"(?im)^\[/reward selection int data\]\s*$").Count!=1||reward is not ("" or "item"))
                throw new InvalidDataException("Selectable quest reward owner is unsupported");
            (_,selectionRows,_)=ItemRewards(selectionText,selection:true,isClient110:isClient110);
            if(selectionRows.IsEmpty||selectionRows.Length>ushort.MaxValue)throw new InvalidDataException("Selectable quest reward rows are empty or exceed the wire index");
        }
        // 弓箭手旧版成就一觉 (2/4) Q21102/Q21139 在 PVF 中要求 D53 minDiff=2，但 D53 仅开放 [0, 1]（普通/冒险）；
        // 与中文描述“要求地下城难度为冒险级以上”对齐，将难度门槛收敛到 1。
        if(isClient110&&id is 21102 or 21139&&kind==LocalQuestKind.HuntMonster&&data.Length>=4&&data[0]==53&&data[1]==2)
            data=data.SetItem(1,1);
        return new(id,kind,subtype,data,sourceHash,(byte)low,(byte)high,job,grow,awakening,grade,(ushort)parent,required,answers.ToImmutable(),collisions,targets,nonTargets,children,materials,rewards,award)
            {ExpertJobAward=expertJobAward,ExpertTutorialJob=expertTutorialJob,FateIntroduction=fateIntroduction,HasUnsupportedEligibility=unsupportedEligibility,AccountStory=accountStory,AccountShared=accountShared,GoldAward=goldAward,GoldRequirement=goldRequirement,TpAward=tpAward,QuestionChoices=questionChoices,CanAbandon=Scalar("cant giveup",0)==0,RewardRows=rewardRows,DestinationDungeons=destinationDungeons,DestinationRequirements=destinationRequirements,AdvancementChain=chain,TownCinematicTarget=cinematicTarget,DropRules=LocalMainlineQuestDrops.Parse(id,grade,kind,materials,destinationDungeons,text,isClient110),
                LegacyUpperAwakening=legacyUpper,AcceptItems=ParseAcceptanceItems(text,kind,materials,isClient110),SelectionRewardRows=selectionRows,CascadeClear=Data("casecade clear").Select(IdValue).Where(cid=>!isClient110||cid!=id).Distinct().ToImmutableArray(),SkillEffects=SkillEffects(text,isClient110),Client110Verified=isClient110,HiddenFromNpc=isClient110&&(LocalSeonHiddenQuestRules.MatchesSource(id,sourceHash)||Scalar("exposed by npc",1)==0||isLegacyEvent||IsClient110UnavailableContentQuest(id,(byte)low)),ObjectiveType=isClient110?type:null,PercentExperienceAward=percentExpAward,
                CreatureRequirement=creatureRequirement,CreatureEvolutionAward=creatureEvolutionAward};
    }
    private static bool IsClient110UnavailableContentQuest(ushort id,byte minimumLevel)
        => minimumLevel>110 // Q999 (Lv255) 及 Lv254/255 废弃称号任务
            || id is 2929 // 悲叹之塔 (D5115..5214 未实装)
                or 4099 or 4100 // 旧异界空图 (D120/D121 无怪物)
                or (>= 4741 and <= 4745) // 旧决斗场主线链 (前置 Q4740 隐藏且 Q4745 要求不存在的物品模板 2)
                or (>= 6400 and <= 6403) // 眩惑之塔 (D7601..7703 未实装)
                or 6405 or 8714 // 魔界大战护石任务 (D5416/5422/5436/100000225/100002670 未实装)
                or 8683 // 超时空之战 (D400000016 未实装)
                or 8755 or 8758 or 8761 or 8764 or 8768 or 8771 or 8774 // 永恒大陆 [巨龙的秘宝] 7 领主未实装
                or 21071 or 21072 or 21073 // 旧循环地下城 (D7147..7149 未实装)
                or 6546 or 6548 or 6558 or 6559 or (>= 6600 and <= 6649) or 6745 or 20858 or 20861; // 已移除旧副本/缺模板的旧称号簿任务
    private static ImmutableArray<LocalQuestItemRequirement> ParseAcceptanceItems(string text,LocalQuestKind kind,
        ImmutableArray<LocalQuestItemRequirement> materials,bool isClient110=false)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,"depend give item");
        if(blocks.Length==0)return [];
        if(!isClient110&&(blocks.Length!=1||Regex.Matches(text,@"(?im)^\[/depend give item\]\s*$").Count!=1))
            throw new InvalidDataException("Duplicate or incomplete acceptance-item declaration");
        var values=LocalGameplayResourceText.Integers(blocks[^1]);
        if(values.IsEmpty)return [];
        if((!isClient110&&kind!=LocalQuestKind.Seeking)||values.Length%2!=0||values.Length>62
            ||values.Chunk(2).Any(row=>row[0]<=0||row[1]<=0||!isClient110&&!materials.Any(m=>m.Template==row[0]&&m.Count>=row[1])))
            throw new InvalidDataException("Acceptance items require positive collection material pairs");
        var rows=values.Chunk(2).Select(row=>new LocalQuestItemRequirement((uint)row[0],(uint)row[1])).ToImmutableArray();
        if(rows.Select(row=>row.Template).Distinct().Count()!=rows.Length)
            throw new InvalidDataException("Acceptance item templates must be unique");
        return rows;
    }
    private static ImmutableArray<LocalSkillQuestEffect> SkillEffects(string text,bool isClient110=false)
    {
        var rows=ImmutableArray.CreateBuilder<LocalSkillQuestEffect>();
        int maxJob=isClient110?16:15;
        foreach(string block in LocalGameplayResourceText.Blocks(text,"check skill on clear"))
        {
            var matches=Regex.Matches(block,@"\G\s*(?<job>\d+)\s+(?<skill>\d+)\s+`(?<effect>sp discount|maximum refund)`\s*");
            if(matches.Count==0||matches[^1].Index+matches[^1].Length!=block.Length)
                throw new InvalidDataException("Unsupported quest skill effect syntax");
            foreach(Match match in matches)
            {
                if(!byte.TryParse(match.Groups["job"].Value,out byte job)||job>maxJob||!ushort.TryParse(match.Groups["skill"].Value,out ushort id)||id==0)
                    throw new InvalidDataException("Quest skill effect target is out of range");
                bool discount=match.Groups["effect"].Value=="sp discount";
                if(rows.Any(row=>row.Job==job&&row.Id==id))throw new InvalidDataException("Duplicate quest skill effect target");
                rows.Add(new(job,id,discount,!discount));
            }
        }
        return rows.ToImmutable();
    }
    // Native100/fd59e68 QuestItemRewards: template [job] job grow count;
    // Unconditioned template0 is a gold row: positive is fixed, zero uses the table.
    // Validate every row before character filtering, including unselected jobs.
    private static (ImmutableArray<LocalQuestItemRequirement> Items,ImmutableArray<LocalQuestRewardRow> Rows,uint? Gold) ItemRewards(string text,bool selection=false,bool isClient110=false)
    {
        var tokens=Regex.Matches(text,@"\G\s*(?<token>-?\d+|`\[job\]`)\s*");
        if(tokens.Count==0?text.Length!=0:tokens[^1].Index+tokens[^1].Length!=text.Length)throw new InvalidDataException("Quest item reward contains unsupported syntax");
        var plain=ImmutableArray.CreateBuilder<LocalQuestItemRequirement>();var rows=ImmutableArray.CreateBuilder<LocalQuestRewardRow>();int at=0;uint? gold=null;
        int maxJob=isClient110?16:15;
        long Integer()=>at<tokens.Count&&long.TryParse(tokens[at++].Groups["token"].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out long value)
            ?value:throw new InvalidDataException("Quest item reward requires complete integer rows");
        while(at<tokens.Count)
        {
            long template=Integer();int job=-1,grow=-1;
            if(at<tokens.Count&&tokens[at].Groups["token"].Value=="`[job]`")
            {
                at++;long jobValue=Integer(),growValue=Integer();
                if(jobValue<0||jobValue>maxJob||growValue is <-1 or >5)throw new InvalidDataException("Quest reward job/grow condition is out of range");
                job=(int)jobValue;grow=(int)growValue;
            }
            long count=Integer();
            if(template==0&&job==-1&&!selection)
            {
                if(gold.HasValue||count is <0 or >2000000)throw new InvalidDataException("Quest fixed gold row is duplicated or outside the native range");
                gold=(uint)count;continue;
            }
            if(isClient110&&template==0&&count==0&&job>=0)continue;
            if(template is <=0 or >uint.MaxValue||count is <=0 or >uint.MaxValue)throw new InvalidDataException("Invalid item reward is unsupported");
            var item=new LocalQuestItemRequirement((uint)template,(uint)count);
            if(job==-1)plain.Add(item);rows.Add(new(item,job,grow));
        }
        return (plain.ToImmutable(),rows.ToImmutable(),gold);
    }
    private static string LastSection(string text,string tag)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,tag);
        if(blocks.Length==0)return "";
        for(int i=blocks.Length-1;i>=0;i--)
            if(!string.IsNullOrWhiteSpace(blocks[i]))return blocks[i];
        return blocks[^1];
    }
    private static string FirstTag(string raw,bool isClient110)
    {
        if(!isClient110)return LocalGameplayResourceText.Tag(raw);
        if(string.IsNullOrWhiteSpace(raw))return "";
        var bracket=Regex.Match(raw,@"`\[(?<t>[^\]`]+)\]`");
        if(bracket.Success)return bracket.Groups["t"].Value.Trim().ToLowerInvariant();
        var quoted=Regex.Match(raw,@"`(?<t>[^`]+)`");
        return quoted.Success?quoted.Groups["t"].Value.Trim().ToLowerInvariant():LocalGameplayResourceText.Tag(raw);
    }
    private static string ConsistentSection(string text,string tag)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,tag);
        if(blocks.Length==0)return "";
        string first=blocks[0];
        if(blocks.Length>1&&blocks.Skip(1).Any(b=>!string.Equals(b,first,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Repeated PVF declaration: "+tag);
        return first;
    }
    private static Dictionary<uint,List<(ushort Town,ushort Area,ushort X,ushort Y,string MapHash)>> BuildClient110TownNpcIndex(PvfResourceProvider resources)
    {
        var result=new Dictionary<uint,List<(ushort Town,ushort Area,ushort X,ushort Y,string MapHash)>>();
        int budget=resources.BudgetPolicy.MaxScriptBytes;
        var towns=resources.ReadIndex("town",resources.BudgetPolicy.MaxListBytes);
        foreach(var entry in towns.Entries.OrderBy(e=>e.Key))
        {
            if(entry.Key is <=0 or >ushort.MaxValue)continue;
            ushort townId=(ushort)entry.Key;
            string townPath;
            string townText;
            try
            {
                townPath=LocalGameplayResourceText.Path(entry.Value,"town");
                townText=resources.ReadText(townPath,budget);
            }
            catch(Exception ex) when(ex is InvalidDataException or FileNotFoundException){continue;}
            foreach(Match areaMatch in Regex.Matches(townText,@"(?ims)^[ \t]*\[area\]\s*(\d+)(.*?)^[ \t]*\[/area\]"))
            {
                if(!ushort.TryParse(areaMatch.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out ushort areaId))continue;
                string areaBody=areaMatch.Groups[2].Value;
                foreach(Match mapMatch in Regex.Matches(areaBody,@"`([^`]+\.map)`",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                {
                    string rawMap=mapMatch.Groups[1].Value.Replace('\\','/');
                    string mapText;string mapHash;
                    try
                    {
                        string path=rawMap.StartsWith("Contents/",StringComparison.OrdinalIgnoreCase)||rawMap.StartsWith("CommonMap/",StringComparison.OrdinalIgnoreCase)
                            ?rawMap:LocalGameplayResourceText.Path(rawMap,"map");
                        mapText=resources.ReadText(path,budget);
                        mapHash=resources.Probe(path).Sha256;
                    }
                    catch(Exception ex) when(ex is InvalidDataException or FileNotFoundException){continue;}
                    foreach(Match npcBlock in Regex.Matches(mapText,@"(?ims)\[NPC\](.*?)\[/NPC\]"))
                    {
                        foreach(Match row in Regex.Matches(npcBlock.Groups[1].Value,@"(\d+)\s+`\[(?:left|right)\]`\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                        {
                            if(!uint.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out uint npcId)||npcId==0
                                ||!short.TryParse(row.Groups[2].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out short x)||x<0
                                ||!short.TryParse(row.Groups[3].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out short y)||y<0)continue;
                            if(!result.TryGetValue(npcId,out var list))result[npcId]=list=[];
                            list.Add((townId,areaId,(ushort)x,(ushort)y,mapHash));
                        }
                    }
                }
            }
        }
        return result;
    }
    private static LocalQuestNpcRangeTarget ResolveClient110NpcRangeTarget(LocalQuestDefinition quest,string text,
        Dictionary<uint,List<(ushort Town,ushort Area,ushort X,ushort Y,string MapHash)>> townNpcs)
    {
        uint npcId=checked((uint)quest.Data[0]);
        if(!townNpcs.TryGetValue(npcId,out var candidates)||candidates.Count==0)
            return new(npcId,0,0,0,0,Hash($"npc-range-110:{quest.Id}:{npcId}")){Client110Dynamic=true};
        (ushort Town,ushort Area)? preferred=npcId switch
        {
            1=>(38,0),
            15=>(39,0),
            39=>(43,0),
            303=>(42,2),
            100000374=>(40,3),
            _=>null
        };
        var chosen=TryClient110QuestNpcRangePlacement(quest,npcId,candidates)
            ??(preferred is {} p
            ?candidates.FirstOrDefault(c=>c.Town==p.Town&&c.Area==p.Area) is {MapHash:not null} hit?hit:candidates[0]
            :ChooseClient110NpcRangePlacement(candidates,text,townNpcs));
        return new(npcId,chosen.Town,chosen.Area,chosen.X,chosen.Y,chosen.MapHash){Client110Dynamic=true};
    }
    // Quest 7978 has no [go guide], and its giver/turn-in NPCs are absent from town maps.
    // Bind Magata pilot Kagon at the West Coast dock instead of the lowest town id.
    private static (ushort Town,ushort Area,ushort X,ushort Y,string MapHash)? TryClient110QuestNpcRangePlacement(
        LocalQuestDefinition quest,uint npcId,
        List<(ushort Town,ushort Area,ushort X,ushort Y,string MapHash)> candidates)
    {
        if(quest.Id!=7978||npcId!=11)return null;
        var exact=candidates.Where(c=>c.Town==40&&c.Area==1&&c.X==1557&&c.Y==149).ToArray();
        if(exact.Length>0)return exact[0];
        var dock=candidates.Where(c=>c.Town==40&&c.Area==1).ToArray();
        return dock.Length>0?dock[0]:null;
    }
    // When the same NPC stands in several towns, bind the placement that matches
    // this quest's guide, giver or turn-in town instead of the lowest town id.
    private static (ushort Town,ushort Area,ushort X,ushort Y,string MapHash) ChooseClient110NpcRangePlacement(
        List<(ushort Town,ushort Area,ushort X,ushort Y,string MapHash)> candidates,string text,
        Dictionary<uint,List<(ushort Town,ushort Area,ushort X,ushort Y,string MapHash)>> townNpcs)
    {
        if(candidates.Count==1)return candidates[0];
        (ushort Town,ushort Area)? guide=ReadClient110QuestGuideTown(text);
        if(guide is {} guided)
        {
            var areaHits=candidates.Where(c=>c.Town==guided.Town&&c.Area==guided.Area).ToArray();
            if(areaHits.Length>0)return areaHits[0];
            var townHits=candidates.Where(c=>c.Town==guided.Town).ToArray();
            if(townHits.Length>0)return townHits[0];
        }
        var contextTowns=Client110QuestContextTowns(text,townNpcs);
        if(contextTowns.Count>0)
        {
            var matched=candidates.Where(c=>contextTowns.Contains(c.Town)).ToArray();
            var towns=matched.Select(c=>c.Town).Distinct().ToArray();
            if(towns.Length==1)
            {
                if(guide is {} areaGuide&&areaGuide.Town==towns[0])
                {
                    var guidedArea=matched.Where(c=>c.Area==areaGuide.Area).ToArray();
                    if(guidedArea.Length>0)return guidedArea[0];
                }
                return matched[0];
            }
        }
        return candidates[0];
    }
    private static HashSet<ushort> Client110QuestContextTowns(string text,
        Dictionary<uint,List<(ushort Town,ushort Area,ushort X,ushort Y,string MapHash)>> townNpcs)
    {
        var giverTowns=Client110NpcTowns(ReadClient110QuestNpcIndex(text,"npc index"),townNpcs);
        var completeTowns=Client110NpcTowns(ReadClient110QuestNpcIndex(text,"complete npc index"),townNpcs);
        if(giverTowns.Count>0&&completeTowns.Count>0)
        {
            var shared=giverTowns.Intersect(completeTowns).ToHashSet();
            if(shared.Count>0)return shared;
        }
        giverTowns.UnionWith(completeTowns);
        return giverTowns;
    }
    private static HashSet<ushort> Client110NpcTowns(uint npcId,
        Dictionary<uint,List<(ushort Town,ushort Area,ushort X,ushort Y,string MapHash)>> townNpcs)
        =>npcId==0||!townNpcs.TryGetValue(npcId,out var hits)?[]:hits.Select(h=>h.Town).ToHashSet();
    private static uint ReadClient110QuestNpcIndex(string text,string tag)
    {
        try
        {
            var values=LocalGameplayResourceText.Integers(LastSection(text,tag));
            return values.Length==1&&values[0]>0?(uint)values[0]:0;
        }
        catch(InvalidDataException){return 0;}
    }
    private static (ushort Town,ushort Area)? ReadClient110QuestGuideTown(string text)
    {
        string section=LastSection(text,"go guide");
        if(string.IsNullOrWhiteSpace(section))return null;
        string[] tokens=section.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length<2
            ||!ushort.TryParse(tokens[0],NumberStyles.None,CultureInfo.InvariantCulture,out ushort town)||town==0
            ||!ushort.TryParse(tokens[1],NumberStyles.None,CultureInfo.InvariantCulture,out ushort area))
            return null;
        return (town,area);
    }
    private static ImmutableArray<LocalQuestTarget> Targets(string text,string tag,bool isClient110=false)
    {
        var result=ImmutableArray.CreateBuilder<LocalQuestTarget>();
        foreach(string block in LocalGameplayResourceText.Blocks(text,tag))
        {
            int offset=0;var matches=Regex.Matches(block,@"\G\s*`\[([^\]]+)\]`\s+(-?\d+)\s+(-?\d+)\s*");
            foreach(Match row in matches){int grow=int.Parse(row.Groups[2].Value),awake=int.Parse(row.Groups[3].Value);if(grow is <-1 or >5||awake is <-1 or >3)throw new InvalidDataException("Invalid target character tuple");result.Add(new(Job(row.Groups[1].Value,isClient110),grow,awake));offset=row.Index+row.Length;}
            if(matches.Count==0||offset!=block.Length)throw new InvalidDataException("Malformed target character tuple");
        }
        return result.ToImmutable();
    }
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static LocalQuestDefinition Unsupported(ushort id,string text,string reason)=>new(id,LocalQuestKind.Unsupported,-1,[],Hash(text),1,255,-1,-1,-1,"",0,[],[],[],[],[],[],[],[],null,reason);
    public static LocalQuestExperiencePolicy ExperiencePolicy(string text)=>ExperiencePolicy(text,false);
    internal static LocalQuestExperiencePolicy ExperiencePolicy(string text,bool isClient110)
    {
        string SectionValue(string name)=>isClient110?LastSection(text,name):LocalGameplayResourceText.Section(text,name);
        var levels=LocalGameplayResourceText.Integers(SectionValue("level"));
        return new(levels.IsEmpty?1:levels[0],FirstTag(SectionValue("difficulty"),isClient110),
            FirstTag(SectionValue("grade"),isClient110)=="epic",
            Regex.IsMatch(text,@"(?im)^\s*\[ignore quest level 4 exp\]"),SectionValue("attribute").Contains("not give exp quest",StringComparison.OrdinalIgnoreCase));
    }
}
public sealed record LocalQuestExperiencePolicy(int Level,string Difficulty,bool Epic,bool IgnoreLevel,bool NoExperience);
public sealed class LocalQuestExperienceTable
{
    private readonly ImmutableArray<long> _base;
    private readonly ImmutableDictionary<string,long> _difficulty;
    private readonly ImmutableDictionary<string,ImmutableArray<int>> _penalties;
    private readonly int _basic;
    private readonly bool _percentageDifficulty;
    private LocalQuestExperienceTable(ImmutableArray<long> values,ImmutableDictionary<string,long> difficulty,ImmutableDictionary<string,ImmutableArray<int>> penalties,int basic,bool percentageDifficulty=false)
    {_base=values;_difficulty=difficulty;_penalties=penalties;_basic=basic;_percentageDifficulty=percentageDifficulty;}
    public static LocalQuestExperienceTable Parse(string text)=>Parse(text,isClient110:false);
    public static LocalQuestExperienceTable Parse(string text,bool isClient110)
    {
        var difficulty=ImmutableDictionary.CreateBuilder<string,long>(StringComparer.OrdinalIgnoreCase);string raw=LocalGameplayResourceText.Section(text,"difficulty");int end=0;
        foreach(Match row in Regex.Matches(raw,@"\G\s*`([^`]+)`\s+(-?\d+)\s*")){long rate=long.Parse(row.Groups[2].Value);if(rate< -1000||!difficulty.TryAdd(row.Groups[1].Value,rate))throw new InvalidDataException("Invalid quest EXP difficulty");end=row.Index+row.Length;}
        var pairs=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,"exp reward table"));
        if(end!=raw.Length||difficulty.Count==0||pairs.IsEmpty||pairs.Length%2!=0||pairs.Where((n,i)=>i%2==0?n<0:n!=-1).Any())throw new InvalidDataException("Quest EXP table requires complete explicit level rows");
        var penalties=ImmutableDictionary.CreateBuilder<string,ImmutableArray<int>>();
        foreach(string name in new[]{"green","grey","epic green","epic grey"}){var row=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,name+" level penalty"));if(row.Length!=3||row[0]>row[1]||row[2]<0)throw new InvalidDataException("Invalid quest EXP penalty");penalties.Add(name,row);}
        int basic=LocalGameplayResourceText.Scalar(text,"basic level penalty",100);if(basic<0)throw new InvalidDataException("Negative basic quest EXP penalty");
        return new(pairs.Where((_,i)=>i%2==0).Select(n=>(long)n).ToImmutableArray(),difficulty.ToImmutable(),penalties.ToImmutable(),basic,isClient110);
    }
    public bool CanCalculate(LocalQuestExperiencePolicy policy,byte playerLevel)
    {
        if(policy.NoExperience)return true;
        int level=policy.IgnoreLevel?playerLevel:policy.Level;
        return level>=1&&level<_base.Length&&_difficulty.ContainsKey(policy.Difficulty);
    }
    public uint Calculate(LocalQuestExperiencePolicy policy,byte playerLevel)
    {
        if(policy.NoExperience)return 0;int level=policy.IgnoreLevel?playerLevel:policy.Level;
        // Native100's paired table includes row zero: RVA 05AECEB6 reads
        // [table + level * 8], with the level passed unchanged by 030057FF.
        if(level<1||level>=_base.Length||!_difficulty.TryGetValue(policy.Difficulty,out long rate))throw new InvalidDataException("Quest EXP level or difficulty is unsupported");
        long penalty=policy.IgnoreLevel?100:_basic;int difference=playerLevel-level;
        if(!policy.IgnoreLevel)foreach(string color in new[]{"green","grey"}){var p=_penalties[(policy.Epic?"epic ":"")+color];if(difference>=p[0]&&difference<=p[1]){penalty=p[2];break;}}
        if(_percentageDifficulty)
        {
            // 110CN DNF.exe 0x146584910 (QuestParameter::GetDifficultyRate) defaults to 100 (100%):
            // [difficulty] values are percentage multipliers (G=30%, A=400%, mainline 1..19/32=1200%).
            if(rate<=0)return 0;
            long scaled=checked(_base[level]*rate)/100*penalty/100;
            return scaled<=0?0u:(uint)Math.Min((long)uint.MaxValue,scaled);
        }
        return checked((uint)(checked(_base[level]*checked(1000+rate))/1000*penalty/100));
    }
}

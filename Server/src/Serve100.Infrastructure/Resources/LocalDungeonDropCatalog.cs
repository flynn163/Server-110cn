using System.Globalization;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record LocalDungeonDropCandidate(uint Id,int Grade,int MinimumLevel,int Rarity,uint CreationWeight,
    string DefinitionHash,LocalItemTemplate? Template,bool Equipment=true)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequiresMagicSeal {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CanRandomUpgrade {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Recipe {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Creature {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalSpecialTemplate? Artifact {get;init;}
}

/// <summary>
/// Server-side PVF ground-drop snapshot. Ordinary monster rewards mirror the
/// native <c>etc/itemdropinfo_monseter.etc</c> channels: gold, generic stackable,
/// equipment and recipe channels are independent rolls. A recipe remains
/// eligible for the generic stackable channel as well as its own channel.
/// Preparation borrows the shared provider; Roll uses only the immutable snapshot.
/// </summary>
public sealed partial class LocalDungeonDropCatalog : ILocalDungeonDropCatalog,ILocalDungeonObjectDropCatalog,ILocalDungeonCompletionRewardCatalog,ILocalDungeonApcDropCatalog,ILocalDungeonItemDropRestrictionCatalog
{
    public const string Policy="PVFMonsterDrops/v33;solo-market-uninitialized-neutral-reference;floating-market-thresholds;solo-gold-bonuses-on-chance-reference;zero-gold-control-preserves-artifacts;native-mon-named-classification;character-difficulty-first-hunt;monster-resource-item-and-gold-restrictions;initial-durability-extra-and-independent-callers-reference;initial-equipment-durability-reference;object-equipment-generation-reference;pvf-generated-equipment-upgrade;creature-channel-and-special-pickup-reference;extra-selection-suppresses-main-items-reference;extra-has-no-gold;dungeon-basis-probability-reference;recipe-channel-pool-reference;solo-boss-gold-tier-reference;ordinary-actor-extra-source;hell-capability-not-run-mode;gold-type-on-chance;gold-percent-variance-reference;combined-rate-before-clamp;zero-gold-suppressed;native-recipe-throw-acquisition;secondary-complete-source-windows;native-secondary-source-kind-routing;native-rarity-control-frozen;native-secondary-monster-object-hell;itemdropinfo-control-level-gold;itemdropinfo-togclearreward-settlement-source;itemdropinfo-monseter-independent-channels;pvf-10000-drop-scale;generic-independent-production;legacy-farming-parse-only;aic-independent-owner;native-only-production;difficulty-party-monster-bonuses;four-rarity-profiles;grade-upper-exclusive-maximum200-reference;ordinary-sealed-and-unopened-magic-acquisition;scoped-equipment-effects-and-native-qualification;static-evolution-recipe-acquisition;legacy-skill-and-scoped-avatar-condition;monster-drop-scope-separated-from-clear-rewards";
    public const byte MinimumPoolLevel=3,MaximumPoolLevel=100;
    // The native PVF pool contains both equipment and ordinary stackable
    // entries.  Keeping the old 16K bound silently rejected a complete
    // itemdropinfo_monseter.etc preparation once stackables were included.
    private const int Budget=1024*1024,MaximumCandidates=65536,MaximumDefinitions=4096;
    private readonly PvfResourceProvider? _resources;
    private readonly LocalPvfItemTemplates? _items;
    private readonly ILocalWisdomEquipmentCatalog? _wisdom;
    private readonly object _gate=new();
    private volatile Snapshot? _snapshot;
    private volatile Task? _backgroundPreparation;
    public void AttachBackgroundPreparation(Task task)=>_backgroundPreparation=task;
    private Snapshot ResolveCurrent()
    {
        if(_snapshot is {} ready)return ready;
        if(_backgroundPreparation is {} pending)
        {
            pending.GetAwaiter().GetResult();
            if(_snapshot is {} completed)return completed;
        }
        throw new InvalidOperationException("Dungeon drops must be prepared before listening");
    }
    private sealed record GoldRow(uint Amount,int Variance);
    private sealed record Window(int Down,int Up);
    private sealed record NativeDropProbability(byte MinimumLevel,byte MaximumLevel,ImmutableArray<uint> Per10000);
    private sealed record NativeDropRules(ImmutableArray<NativeDropProbability> Probabilities,
        ImmutableArray<decimal> DifficultyBonus,ImmutableArray<decimal> PartyBonus,ImmutableArray<decimal> MonsterBonus,
        ImmutableArray<uint> RarityThresholds,NativeDropAuxiliarySections Auxiliary,
        string Hash)
    {
        internal NativeDropProbability? ForLevel(byte level)
            =>Probabilities.FirstOrDefault(row=>level>=row.MinimumLevel&&level<=row.MaximumLevel);
        internal ulong Scale(uint basis,decimal difficulty,decimal party,decimal monster,decimal control=1,uint firstMultiplier=1)
        {
            if(firstMultiplier==0)return 0;
            decimal value=basis*difficulty*party*monster*control;
            if(firstMultiplier!=1)
            {
                try{value*=firstMultiplier;}
                catch(OverflowException){return 10_000;} // No lowering factors remain after this positive integer multiplier.
            }
            if(value<=0)return 0;
            // [drop prob] and the matching serverparameter rows are native
            // 0..10000 values. Keep that denominator through the predicate;
            // converting it to a synthetic 2^32 threshold changes the native
            // rounding boundary for fractional difficulty/party multipliers.
            // Apply the level control before flooring/capping the probability;
            // capping 20000 before multiplying by 0.5 incorrectly yields 5000.
            return checked((ulong)decimal.Floor(Math.Min(10_000m,value)));
        }
        internal ulong GoldChance(uint basis,decimal difficulty,decimal monster,decimal party=1)
            =>Scale(basis,difficulty,party,monster);
    }
    /// <summary>
    /// Parameters that accompany the ordinary monster channels in the native
    /// PVF file. Boss gold uses the older native reconstruction's condition,
    /// quantity and volume algorithm for solo runs. First-boss qualification
    /// and rarity-control offsets remain frozen without inferred application.
    /// Neither the older algorithm nor our SHA stream proves the N9 sampler.
    /// </summary>
    private sealed record NativeDropAuxiliarySections(
        ImmutableArray<int> FirstBossNamedMobHunting,
        ImmutableArray<int> ConditionRate,
        ImmutableArray<int> GoldQuantity,
        ImmutableArray<int> GoldVolume,
        ImmutableArray<int> RarityControl)
    {
        internal static NativeDropAuxiliarySections Empty {get;}=new([],[],[],[],[]);
        internal bool IsPresent=>!FirstBossNamedMobHunting.IsEmpty||!ConditionRate.IsEmpty
            ||!GoldQuantity.IsEmpty||!GoldVolume.IsEmpty||!RarityControl.IsEmpty;
    }
    private sealed record Snapshot(string Hash,ImmutableDictionary<byte,GoldRow> Gold,
        ImmutableDictionary<(byte Level,int Rarity,int Channel),ImmutableArray<LocalDungeonDropCandidate>> Pools,
        ImmutableArray<uint> Rarity,ImmutableArray<LocalDungeonDefinition> Definitions,
        ImmutableArray<byte> Levels,int Candidates,int Unsupported,NativeDropRules? Native)
    {
        // Random native pools retain their source rows. The explicitly
        // authorized local Storm material rule has a separate versioned source.
        public bool NativeOnly {get;init;}
        public bool LegacyCompatibility {get;init;}
        public bool IsClient110 {get;init;}
        internal LocalFarmingBossDropCatalog? FarmingBosses {get;init;}
        internal LocalIndependentDropCatalog? IndependentDrops {get;init;}
        internal LocalMonsterTemplateDropCatalog? MonsterTemplates {get;init;}
        internal LocalDungeonPvFRewardCatalog? PvfRewards {get;init;}
        internal LocalStormLaneMaterialDropCatalog? StormMaterials {get;init;}
        internal LocalAreaMonsterCardGroupingCatalog? AreaMonsterCards {get;init;}
        internal LocalIndependentCardDropCatalog? IndependentCards {get;init;}
        internal LocalDungeonSecondaryDropSource? Secondary {get;init;}
        internal LocalDungeonLuckParameters? LuckParameters {get;init;}
        internal ILocalDungeonFirstHuntPolicy? FirstHunts {get;init;}
        internal LocalDungeonEquipmentGenerationParameters? EquipmentGeneration {get;init;}
        internal LocalClient110EpicDropCatalog? Client110Epics {get;init;}
        internal LocalHarlemHellDropCatalog? HarlemHellDrops {get;init;}
        internal ImmutableArray<LocalDungeonDropCandidate> AllCandidates {get;init;}=[];
        internal ImmutableDictionary<(LocalDungeonSecondaryDropSource.SourceKind Kind,byte Level,int Rarity,int Channel),
            ImmutableArray<LocalDungeonDropCandidate>> SecondaryPools {get;init;}=
                ImmutableDictionary<(LocalDungeonSecondaryDropSource.SourceKind,byte,int,int),ImmutableArray<LocalDungeonDropCandidate>>.Empty;
    }
    public LocalDungeonDropCatalog(PvfResourceProvider resources,LocalPvfItemTemplates items,ILocalWisdomEquipmentCatalog? wisdom=null)
    {_resources=resources;_items=items;_wisdom=wisdom;}
    private LocalDungeonDropCatalog(Snapshot snapshot)=>_snapshot=snapshot;
    public string Hash=>Current.Hash;
    public ImmutableArray<byte> PreparedLevels=>Current.Levels;
    public int PoolCount=>Current.Candidates;
    public int UnsupportedCount=>Current.Unsupported;
    public int FarmingBossTemplateCount=>Current.FarmingBosses?.TemplateCount??0;
    public int IndependentDropRecordCount=>Current.IndependentDrops?.RecordCount??0;
    public int MonsterTemplateDropCount=>Current.MonsterTemplates?.MonsterCount??0;
    public bool IsNamedMonster(uint code)=>Current.MonsterTemplates?.IsNamed(code)==true;
    public int IndependentDropSupportedRecordCount=>Current.IndependentDrops?.SupportedRecordCount??0;
    public int PvfRewardDungeonCount=>Current.PvfRewards?.DungeonCount??0;
    public int PvfRewardGroupCount=>Current.PvfRewards?.GroupCount??0;
    public int AreaMonsterCardGroupCount=>Current.AreaMonsterCards?.GroupCount??0;
    public int AreaMonsterCardItemCount=>Current.AreaMonsterCards?.ItemCount??0;
    public int IndependentCardEntryCount=>Current.IndependentCards?.EntryCount??0;
    public int IndependentCardAreaReferenceCount=>Current.IndependentCards?.AreaReferenceCount??0;
    public int SecondarySourceCount=>Current.Secondary?.Sources.Length??0;
    public int Client110FixedEpicCount=>Current.Client110Epics?.FixedEpicCount??0;
    public int Client110CustomEpicCount=>Current.Client110Epics?.CustomEpicCount??0;
    public int Client110EpicDungeonPoolCount=>Current.Client110Epics?.DungeonPoolCount??0;
    public LocalDungeonLuckParameters? LuckParameters=>Current.LuckParameters;
    public ILocalDungeonLuckPolicy? LuckPolicy=>LuckParameters;
    public LocalDungeonEquipmentGenerationParameters? EquipmentGeneration=>Current.EquipmentGeneration;
    public int SecondaryPoolCount(LocalDungeonSecondaryDropSource.SourceKind kind,byte level)
        =>Current.SecondaryPools.Where(row=>row.Key.Kind==kind&&row.Key.Level==level)
            .SelectMany(row=>row.Value).DistinctBy(row=>row.Id).Count();
    public bool NativeControlLoaded=>Current.Secondary?.Sources.Any(row=>row.Control is not null)==true;
    /// <summary>Whether the optional native monster-drop vectors were present in the frozen PVF.</summary>
    public bool NativeAuxiliarySectionsLoaded=>Current.Native?.Auxiliary.IsPresent==true;
    public int NativeAuxiliaryFieldCount=>Current.Native is {} native
        ?native.Auxiliary.FirstBossNamedMobHunting.Length+native.Auxiliary.ConditionRate.Length
            +native.Auxiliary.GoldQuantity.Length+native.Auxiliary.GoldVolume.Length
            +native.Auxiliary.RarityControl.Length:0;
    public int PvfCompletionDungeonCount=>Current.PvfRewards?.CompletionDungeonCount??0;
    public int PvfCompletionGroupCount=>Current.PvfRewards?.CompletionGroupCount??0;
    private Snapshot Current=>ResolveCurrent();

    public LocalDungeonCompletionRewardPlan? Plan(LocalDungeonState run,uint rewardWeight)
        =>Current.PvfRewards?.Plan(run,rewardWeight);

    public int Prepare(IEnumerable<LocalDungeonDefinition> definitions)=>Prepare(definitions,default);
    public int Prepare(IEnumerable<LocalDungeonDefinition> definitions,CancellationToken cancellationToken,int concurrency=6)
    {
        lock(_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(_snapshot is not null)return _snapshot.Candidates;
            if(_resources is null || _items is null)throw new InvalidOperationException("Synthetic drop snapshot is already prepared");
            var sourceDefinitions=FirstHuntDefinitions(definitions);
            var frozen=Definitions(sourceDefinitions.Where(definition=>definition.AllowsOrdinaryMonsterDrops));
            var levels=Levels(frozen,_resources.BudgetPolicy.IsClient110); // Reject unsupported expansion before resource I/O.
            string common=_resources.ReadText("etc/itemdropinfo_common.etc",Budget);
            string ground=_resources.ReadText("etc/itemdropinfo_monseter.etc",Budget); // Resource spelling is intentional.
            var candidates=_resources.Cached("drop-pool","all",()=>
            {
            var equipmentIndex=_resources.ReadCommerceIndex("equipment").Entries;
            var stackableIndex=_resources.ReadCommerceIndex("stackable").Entries;
            var entries=equipmentIndex.Select(pair=>(Id:checked((uint)pair.Key),pair.Value,Equipment:true))
                .Concat(stackableIndex.Select(pair=>(Id:checked((uint)pair.Key),pair.Value,Equipment:false)))
                .Where(row=>row.Id>2).GroupBy(row=>row.Id).Select(group=>group.First()).OrderBy(row=>row.Id).ToArray();
            var candidates=ImmutableArray.CreateBuilder<LocalDungeonDropCandidate>(Math.Min(entries.Length,MaximumCandidates));
            ResourcePreparationBatch.Run(entries,entry=>
            {
                try
                {
                    return entry.Equipment?ReadEquipmentCandidateUncached(_resources,entry.Id,entry.Value)
                        :ParseStackable(entry.Id,_resources.ReadText(entry.Value,Budget),_resources.ReadRawSha256(entry.Value));
                }
                catch(InvalidDataException){return null;}
            },row=>
            {
                if(row is null)return;
                candidates.Add(row);
                if(candidates.Count>MaximumCandidates)
                    throw new InvalidDataException("PVF ordinary drop candidate count exceeds the bounded preparation capacity");
            },cancellationToken,concurrency);
                return new PreparedCandidatePool(candidates.ToImmutable());
            }).Values;
            // Native recipes/throws use the existing intact ordinary-source
            // acquisition owner. Register the complete parsed template before
            // PreparedCandidate resolves it; ordinary Parse alone omits them.
            _items.RegisterGiftTemplates(candidates.Where(row=>!row.Equipment&&row.Template?.PvfGiftItem==true)
                .Select(row=>row.Template!));
            // Prepare publishes one replacement template dictionary. Splitting this
            // into 32-item batches repeatedly copied the entire growing dictionary.
            // Provider text/chunk budgets still bound each resource read.
            _items.Prepare(candidates.Where(row=>row.Template is not null).Select(row=>row.Id).Distinct());
            var prepared=candidates.Select(row=>PreparedCandidate(row,_items)).ToImmutableArray();
            bool isClient110=_resources.BudgetPolicy.IsClient110;
            var snapshot=Create(common,ground,prepared,frozen,nativeMode:true,isClient110:isClient110);
            if(isClient110)
            {
                try{snapshot=WithNative(snapshot,ParseNative(ground,_resources.Probe("etc/itemdropinfo_monseter.etc").Sha256));}
                catch(InvalidDataException){}
            }
            else snapshot=WithNative(snapshot,ParseNative(ground,_resources.Probe("etc/itemdropinfo_monseter.etc").Sha256));
            LocalAreaMonsterCardGroupingCatalog? areaCards=null;
            LocalIndependentDropCatalog? independentDrops=null;
            LocalDungeonPvFRewardCatalog? pvfRewards=null;
            LocalIndependentCardDropCatalog? independentCards=null;
            LocalDungeonSecondaryDropSource? secondary=null;
            LocalMonsterTemplateDropCatalog? monsterTemplates=null;
            LocalDungeonLuckParameters? luck=null;
            LocalDungeonEquipmentGenerationParameters? equipmentGen=null;
            LocalStormLaneMaterialDropCatalog? stormMaterials=null;
            LocalClient110EpicDropCatalog? client110Epics=null;
            LocalHarlemHellDropCatalog? harlemHellDrops=null;
            var ordinaryRewards=frozen.Where(definition=>definition.Id!=LocalWisdomRules.Dungeon).ToArray();
            Parallel.Invoke(new ParallelOptions { MaxDegreeOfParallelism=4, CancellationToken=cancellationToken },
                ()=>
                {
                    try{areaCards=LocalAreaMonsterCardGroupingCatalog.Prepare(_resources,_items);}
                    catch(FileNotFoundException){}
                    catch(InvalidDataException) when(isClient110){}
                    try{independentCards=LocalIndependentCardDropCatalog.Prepare(_resources,_items,areaCards?.ItemIds);}
                    catch(FileNotFoundException){}
                    catch(InvalidDataException) when(isClient110){}
                },
                ()=>
                {
                    try{independentDrops=LocalIndependentDropCatalog.Prepare(_resources,_items);}
                    catch(FileNotFoundException){}
                    catch(InvalidDataException) when(isClient110){}
                },
                ()=>
                {
                    try{if(ordinaryRewards.Length!=0)pvfRewards=LocalDungeonPvFRewardCatalog.Prepare(_resources,_items,ordinaryRewards);}
                    catch(FileNotFoundException){}
                    catch(InvalidDataException) when(isClient110){}
                },
                ()=>
                {
                    try{monsterTemplates=LocalMonsterTemplateDropCatalog.Prepare(_resources,_items);}
                    catch(InvalidDataException) when(isClient110){}
                },
                ()=>
                {
                    try{secondary=LocalDungeonSecondaryDropSource.Prepare(_resources);}
                    catch(FileNotFoundException){}
                    catch(InvalidDataException) when(isClient110){}
                    try{luck=LocalDungeonLuckParameters.Prepare(_resources);}
                    catch(InvalidDataException) when(isClient110){}
                    try{equipmentGen=LocalDungeonEquipmentGenerationParameters.Prepare(_resources);}
                    catch(InvalidDataException) when(isClient110){}
                    try{stormMaterials=LocalStormLaneMaterialDropCatalog.Prepare(_resources,_items,frozen);}
                    catch(InvalidDataException) when(isClient110){}
                    if(isClient110)
                    {
                        try{client110Epics=LocalClient110EpicDropCatalog.Prepare(_resources,_items,cancellationToken);}
                        catch(InvalidDataException){}
                        try{harlemHellDrops=LocalHarlemHellDropCatalog.Prepare(_resources,_items);}
                        catch(InvalidDataException){}
                    }
                });
            if(areaCards is not null)snapshot=WithAreaMonsterCards(snapshot,areaCards);
            if(independentDrops is not null)snapshot=WithIndependentDrops(snapshot,independentDrops);
            if(pvfRewards is not null)snapshot=WithPvfRewards(snapshot,pvfRewards);
            if(independentCards is not null)snapshot=WithIndependentCards(snapshot,independentCards);
            if(secondary is not null)
            {
                snapshot=WithSecondary(snapshot,secondary);
            }
            if(monsterTemplates is not null)snapshot=WithMonsterTemplates(snapshot,monsterTemplates);
            if(luck is not null)snapshot=WithLuck(snapshot,luck);
            if(equipmentGen is not null)snapshot=WithEquipmentGeneration(snapshot,equipmentGen);
            if(stormMaterials is not null)snapshot=WithStormMaterials(snapshot,stormMaterials);
            if(client110Epics is not null)snapshot=WithClient110Epics(snapshot,client110Epics);
            if(harlemHellDrops is not null)snapshot=WithHarlemHellDrops(snapshot,harlemHellDrops);
            cancellationToken.ThrowIfCancellationRequested();
            _snapshot=WithFirstHunts(snapshot,sourceDefinitions);
            return _snapshot.Candidates;
        }
    }

    public static LocalDungeonDropCatalog Parse(string common,string ground,
        IEnumerable<LocalDungeonDropCandidate> candidates,IEnumerable<LocalDungeonDefinition> definitions,
        LocalFarmingBossDropCatalog? farmingBosses=null,LocalDungeonSecondaryDropSource? secondary=null,
        LocalMonsterTemplateDropCatalog? monsterTemplates=null,LocalIndependentDropCatalog? independentDrops=null,
        LocalDungeonLuckParameters? luck=null,LocalIndependentCardDropCatalog? independentCards=null,
        LocalDungeonEquipmentGenerationParameters? equipmentGeneration=null,
        LocalClient110EpicDropCatalog? client110Epics=null,bool isClient110=false)
    {
        bool native=HasNativeGroundSections(ground);
        var frozen=Definitions(definitions);
        var snapshot=Create(common,ground,candidates,frozen,nativeMode:native,isClient110:isClient110);
        if(native)snapshot=WithNative(snapshot,ParseNative(ground,"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"));
        if(secondary is not null)snapshot=WithSecondary(snapshot,secondary);
        if(monsterTemplates is not null)snapshot=WithMonsterTemplates(snapshot,monsterTemplates);
        if(independentDrops is not null)snapshot=WithIndependentDrops(snapshot,independentDrops);
        if(independentCards is not null)snapshot=WithIndependentCards(snapshot,independentCards);
        if(luck is not null)snapshot=WithLuck(snapshot,luck);
        if(equipmentGeneration is not null)snapshot=WithEquipmentGeneration(snapshot,equipmentGeneration);
        if(client110Epics is not null)snapshot=WithClient110Epics(snapshot,client110Epics);
        if(snapshot.AllCandidates.FirstOrDefault(row=>row.Id==LocalStormLaneMaterialDropCatalog.Iolite)?.Template is {} mineral
            &&frozen.Any(d=>LocalStormLaneRules.Supported(d.Id)))
            snapshot=WithStormMaterials(snapshot,LocalStormLaneMaterialDropCatalog.Parse(mineral,frozen));
        return new(WithFirstHunts(WithFarming(snapshot,farmingBosses),frozen));
    }
    private static Snapshot WithClient110Epics(Snapshot snapshot,LocalClient110EpicDropCatalog? epics)
        =>epics is null?snapshot:snapshot with {Client110Epics=epics,
            Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Hash+"\n"+epics.Hash)))};
    private static Snapshot WithHarlemHellDrops(Snapshot snapshot,LocalHarlemHellDropCatalog? harlem)
        =>harlem is null?snapshot:snapshot with {HarlemHellDrops=harlem,
            Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Hash+"\n"+harlem.Hash)))};
    private static Snapshot WithStormMaterials(Snapshot snapshot,LocalStormLaneMaterialDropCatalog? material)
        =>material is null?snapshot:snapshot with {StormMaterials=material,
            Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Hash+"\n"+material.Hash)))};
    private static Snapshot WithEquipmentGeneration(Snapshot snapshot,LocalDungeonEquipmentGenerationParameters generation)=>snapshot with
        {EquipmentGeneration=generation,Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Hash+"\n"+generation.Hash)))};

    private static Snapshot WithLuck(Snapshot snapshot,LocalDungeonLuckParameters luck)=>snapshot with
        {LuckParameters=luck,Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Hash+"\n"+LocalDungeonLuckRules.Version+"\n"+luck.Hash)))};

    private static Snapshot WithFarming(Snapshot snapshot,LocalFarmingBossDropCatalog? bosses)=>bosses is null?snapshot:
        snapshot with {FarmingBosses=bosses,Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Hash+"\n"+bosses.Hash)))};
    private static Snapshot WithIndependentDrops(Snapshot snapshot,LocalIndependentDropCatalog drops)=>snapshot with
        {IndependentDrops=drops,Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Hash+"\n"+drops.Hash)))};
    private static Snapshot WithMonsterTemplates(Snapshot snapshot,LocalMonsterTemplateDropCatalog drops)=>snapshot with
        {MonsterTemplates=drops,Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Hash+"\n"+drops.Hash)))};
    private static Snapshot WithNative(Snapshot snapshot,NativeDropRules native)=>snapshot with
        {Native=native,NativeOnly=true,Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Hash+"\n"+native.Hash)))};
    private static Snapshot WithPvfRewards(Snapshot snapshot,LocalDungeonPvFRewardCatalog rewards)=>snapshot with
        {PvfRewards=rewards,Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Hash+"\n"+rewards.Hash)))};
    private static Snapshot WithAreaMonsterCards(Snapshot snapshot,LocalAreaMonsterCardGroupingCatalog cards)=>snapshot with
        {AreaMonsterCards=cards,Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Hash+"\n"+cards.Hash)))};
    private static Snapshot WithIndependentCards(Snapshot snapshot,LocalIndependentCardDropCatalog cards)=>snapshot with
        {IndependentCards=cards,Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Hash+"\n"+cards.Hash)))};
    private static Snapshot WithSecondary(Snapshot snapshot,LocalDungeonSecondaryDropSource secondary)
    {
        // Each source's grade window selects from the complete PVF candidates,
        // never from the primary table's already filtered level pools. Share
        // identical windows across sources; the snapshot owns these immutable
        // arrays and no death handler rescans or allocates a candidate list.
        var groups=snapshot.AllCandidates.Where(row=>row.CreationWeight>0).GroupBy(row=>(row.Rarity,row.Equipment))
            .ToDictionary(group=>group.Key,group=>group.ToImmutableArray());
        var windows=new Dictionary<(int Minimum,int Maximum,int Rarity,int Channel),ImmutableArray<LocalDungeonDropCandidate>>();
        var pools=ImmutableDictionary.CreateBuilder<(LocalDungeonSecondaryDropSource.SourceKind,byte,int,int),ImmutableArray<LocalDungeonDropCandidate>>();
        foreach(var source in secondary.Sources.Where(source=>source.Kind is LocalDungeonSecondaryDropSource.SourceKind.MonsterExtra
            or LocalDungeonSecondaryDropSource.SourceKind.MonsterHell or LocalDungeonSecondaryDropSource.SourceKind.Object))
            foreach(var window in source.ItemDropWindows)
                for(int rarity=0;rarity<8;rarity++)
                    for(int channel=1;channel<=4;channel++)
                    {
                        var key=(Minimum:Math.Max(1,window.Level-window.Down),Maximum:Math.Min(201,window.Level+window.Up),Rarity:rarity,Channel:channel);
                        if(!windows.TryGetValue(key,out var pool))
                        {
                            pool=groups.TryGetValue((rarity,channel is 2 or 4),out var rows)
                                ?rows.Where(row=>MatchesChannel(row,channel)&&row.Grade>=key.Minimum&&row.Grade<key.Maximum).ToImmutableArray():[];
                            windows.Add(key,pool);
                        }
                        pools.Add((source.Kind,window.Level,rarity,channel),pool);
                    }
        return snapshot with {Secondary=secondary,SecondaryPools=pools.ToImmutable(),
            Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot.Hash+"\n"+
                string.Join('\n',secondary.Sources.Select(source=>source.Hash))+"\n"+LocalClassicHellFinalReward.Policy)))};
    }

    private sealed record PreparedCandidatePool(ImmutableArray<LocalDungeonDropCandidate> Values);
    private sealed record PreparedCandidateResult(LocalDungeonDropCandidate? Value,string? Rejection);
    private static PreparedCandidateResult CachedCandidateResult(PvfResourceProvider resources,uint id,string path,Func<LocalDungeonDropCandidate?> parse)
    {
        return resources.Cached("drop-candidate-v2",id.ToString(CultureInfo.InvariantCulture)+"|"+path,()=>
        {
            try{return new PreparedCandidateResult(parse(),null);}
            catch(InvalidDataException error){return new PreparedCandidateResult(null,error.Message);}
        });
    }
    private static LocalDungeonDropCandidate? CachedCandidate(PvfResourceProvider resources,uint id,string path,Func<LocalDungeonDropCandidate?> parse)
    {
        var result=CachedCandidateResult(resources,id,path,parse);
        if(result.Rejection is not null)throw new InvalidDataException(result.Rejection);
        return result.Value;
    }
    internal static LocalDungeonDropCandidate ReadEquipmentCandidate(PvfResourceProvider resources,uint id,string path,string script)
        =>CachedCandidate(resources,id,path,()=>ReadEquipmentCandidateCore(resources,id,path,script))!;
    internal static LocalDungeonDropCandidate ReadEquipmentCandidate(PvfResourceProvider resources,uint id,string path)
        =>CachedCandidate(resources,id,path,()=>ReadEquipmentCandidateCore(resources,id,path,resources.ReadText(path,Budget)))!;

    private static LocalDungeonDropCandidate ReadEquipmentCandidateUncached(PvfResourceProvider resources,uint id,string path)
        =>ReadEquipmentCandidateCore(resources,id,path,resources.ReadText(path,Budget),resources.ReadRawSha256(path));

    private static LocalDungeonDropCandidate ReadEquipmentCandidateCore(PvfResourceProvider resources,uint id,string path,string script,string? hash=null)
    {
        IReadOnlyList<LocalItemRequirementToken>? tokens=null;
        if(LocalPvfItemTemplates.HasQualificationField(script))
        {
            try{tokens=resources.ReadWeaponRequirementTokens(path);}
            catch(InvalidDataException){/* Retain its weight as an unsupported qualification, not an excluded row. */}
        }
        return ParseEquipment(id,script,hash??resources.Probe(path).Sha256,tokens);
    }

    public static LocalDungeonDropCandidate ParseEquipment(uint id,string script,string definitionHash,
        IReadOnlyList<LocalItemRequirementToken>? tokens=null)
    {
        int grade=Scalar(script,"grade"),rarity=Scalar(script,"rarity"),
            weight=Scalar(script,"creation rate");
        string type=LocalGameplayResourceText.Section(script,"equipment type").Trim();
        bool creature=Regex.IsMatch(type,@"^`\[(?:creature|artifact red|artifact blue|artifact green)\]`(?:\s|$)");
        int minimum=creature&&string.IsNullOrWhiteSpace(LocalGameplayResourceText.Section(script,"minimum level"))
            ?1:Scalar(script,"minimum level");
        // Artifacts declare creature minimum level, not character minimum level.
        // Their grade still selects the native drop window.
        if(id==0 || grade is <1 or >255 || minimum is <1 or >255 || rarity is <0 or >7 || weight<0 || !HashValid(definitionHash))
            throw new InvalidDataException("Equipment drop metadata is invalid");
        // The native reward builder excludes a top-level [disable random drop]
        // definition from the ordinary candidate list.  It is a qualification
        // exclusion, rather than an unsupported item detail whose creation
        // weight should be retained for a later failed selection.
        RejectDisabledRandomDrop(script);
        LocalItemTemplate? template=null;LocalSpecialTemplate? artifact=null;bool magicSeal=false;
        try
        {
            var acquisition=RequireOrdinaryDrop(script,equipment:true);
            magicSeal=acquisition.MagicSeal;
            if(creature)
            {
                var special=LocalPvfSpecialTemplates.ParseGift(id,script,definitionHash,out long period);
                if(special.Kind!=LocalSpecialItemKind.PetArtifact||magicSeal||period!=0
                    ||special.ResourceExpiration is not null||special.RelativeLifetimeSeconds!=0||special.DailyDeletion||special.WeeklyDeletionDay is not null)
                    throw new InvalidDataException("Creature ground acquisition requires an artifact without random detail");
                artifact=special with {InitialSealed=acquisition.Sealed};
            }
            else
            {
            if(magicSeal&&rarity is not (2 or 3))throw new InvalidDataException("Magic-seal acquisition requires a supported rarity");
            template=LocalPvfItemTemplates.Parse(id,true,script,definitionHash,tokens);
            if(acquisition.Sealed)template=template with {PvfGiftItem=true,InitialSealed=true};
            }
        }
        catch(InvalidDataException){template=null;}
        return new(id,grade,minimum,rarity,checked((uint)weight),definitionHash,template)
            {RequiresMagicSeal=magicSeal,Creature=creature,Artifact=artifact,
                CanRandomUpgrade=template is not null&&RandomUpgradeAllowed(script,type)};
    }

    private static bool RandomUpgradeAllowed(string script,string type)
    {
        // Current typed ordinary containers extend the older weapon/armor/
        // accessory/support predicate to the native earring slot. Titles,
        // avatars, medals and creature items are never randomly reinforced.
        var match=Regex.Match(type,@"^`\[(weapon|coat|shoulder|pants|shoes|waist|amulet|wrist|ring|support|magic stone|earring)\]`(?:\s+\d+)?$");
        if(!match.Success||Regex.IsMatch(script,@"(?im)^[ \t]*\[(?:upgrade impossible|cannot upgrade|no upgrade)\]"))return false;
        return !Regex.Matches(LocalGameplayResourceText.Section(script,"impossible contents"),@"`([^`]+)`")
            .Any(m=>m.Groups[1].Value.Equals("upgrade",StringComparison.OrdinalIgnoreCase));
    }

    // All three acquisition channels share the ordinary template owner and
    // the same unseal catalog. Preserve the source's initial sealing policy
    // when ordinary preparation returns its reusable, unsealed template.
    internal static LocalDungeonDropCandidate PreparedCandidate(LocalDungeonDropCandidate row,LocalPvfItemTemplates items)
    {
        if(row.Template is null)return row;
        var template=items.Get(row.Id);
        if(row.RequiresMagicSeal&&items.GetMagicSeal(row.Id) is null)template=null;
        if(template is not null&&row.Template.InitialSealed)template=template with {PvfGiftItem=true,InitialSealed=true};
        return row with {Template=template};
    }

    public static LocalDungeonDropCandidate ParseStackable(uint id,string script,string definitionHash)
    {
        int grade=Scalar(script,"grade"),rarity=Scalar(script,"rarity"),weight=Scalar(script,"creation rate");
        int minimum=Scalar(script,"minimum level");
        if(id==0 || grade is <1 or >255 || minimum is <1 or >255 || rarity is <0 or >7 || weight<0 || !HashValid(definitionHash))
            throw new InvalidDataException("Stackable drop metadata is invalid");
        string type=LocalGameplayResourceText.Section(script,"stackable type").Trim();
        bool recipe=Regex.IsMatch(type,@"^`\[recipe\]`(?:\s|$)");
        LocalItemTemplate? template;
        try
        {
            RequireOrdinaryDrop(script);
            if(!Regex.IsMatch(type,@"^`\[(?:material|waste|recipe|throw)\]`(?:\s+(?:0|1|2|3|4|8|10))?$"))
                throw new InvalidDataException("Stackable drop type is not a native ordinary channel");
            bool consumable=type=="`[recipe]` 1"||Regex.IsMatch(type,@"^`\[throw\]`\s+[123]$");
            template=consumable?LocalPvfGiftItemTemplates.Parse(id,false,script,definitionHash)
                :LocalPvfItemTemplates.Parse(id,false,script,definitionHash);
            // Ground pickup currently creates a fresh ordinary core. Calendar,
            // expiry and first-trade state need their own acquisition event.
            if(consumable&&(template.ResourceExpiration is not null||template.RelativeLifetimeSeconds!=0
                ||template.DailyDeletion||template.WeeklyDeletionDay is not null||template.FatigueTimeMonthlyDeletion
                ||template.InitialSealed||template.AccountAfterFirstTrade||template.AccountCommonInventory))
                throw new InvalidDataException("Ground consumable requires unsupported lifetime or ownership metadata");
        }
        catch(InvalidDataException){template=null;}
        return new(id,grade,minimum,rarity,checked((uint)weight),definitionHash,template,false){Recipe=recipe};
    }

    // Older native _itemTypeVerify separates recipe type 3 from all stackables
    // in type 1. N9's stackable parser independently maps [recipe] to enum 3.
    // The category selection is a reference reconstruction, not proof of N9 RNG.
    private static bool MatchesChannel(LocalDungeonDropCandidate row,int channel)
        =>channel switch {1=>!row.Equipment,2=>row.Equipment,3=>!row.Equipment&&row.Recipe,4=>row.Equipment&&row.Creature,_=>false};

    private static void RejectDisabledRandomDrop(string script)
    {
        var tags=new List<(string Name,int Start,int End)>();
        for(int at=0;at<script.Length;at++)
        {
            if(script[at]=='`')
            {
                int close=script.IndexOf('`',at+1);
                if(close<0)throw new InvalidDataException("Equipment definition contains an unterminated quoted value");
                at=close;continue;
            }
            if(script[at]!='[')continue;
            int end=script.IndexOf(']',at+1);
            if(end<0 || end-at>130)throw new InvalidDataException("Equipment definition tag exceeds its grammar budget");
            string name=script[(at+1)..end].Trim();
            if(name.Length==0 || name.IndexOfAny(['[','`','\r','\n'])>=0)
                throw new InvalidDataException("Equipment definition contains a malformed tag");
            tags.Add((name,at,end+1));at=end;
            if(tags.Count>4096)throw new InvalidDataException("Equipment definition exceeds its declaration budget");
        }
        var closes=tags.Where(tag=>tag.Name.StartsWith("/",StringComparison.Ordinal))
            .Select(tag=>tag.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var scopes=new Stack<string>();
        for(int index=0;index<tags.Count;index++)
        {
            var tag=tags[index];
            if(tag.Name.StartsWith("/",StringComparison.Ordinal))
            {
                if(scopes.Count>0 && scopes.Peek().Equals(tag.Name,StringComparison.OrdinalIgnoreCase))scopes.Pop();
                continue;
            }
            if(scopes.Count==0 && tag.Name.Equals("disable random drop",StringComparison.OrdinalIgnoreCase))
            {
                int next=index+1<tags.Count?tags[index+1].Start:script.Length;
                if(!string.IsNullOrWhiteSpace(script[tag.End..next]))
                    throw new InvalidDataException("[disable random drop] must be a presence flag");
                throw new InvalidDataException("Equipment is excluded from native ordinary random drops");
            }
            string close="/"+tag.Name;
            if(closes.Contains(close))scopes.Push(close);
        }
    }

    private static (bool Sealed,bool MagicSeal) RequireOrdinaryDrop(string script,bool equipment=false)
    {
        // Fresh magic-seal equipment has no rolled options; its later C393
        // mutation owns that state. Sealed equipment uses the existing typed
        // InitialSealed acquisition policy, including its ground core byte.
        // Scan unquoted tags, including inline and padded declarations. Quoted PVF
        // values such as `[free]` and explain text cannot establish a declaration.
        var tags=new List<(string Name,int Start,int End)>();
        for(int at=0;at<script.Length;at++)
        {
            if(script[at]=='`')
            {
                int close=script.IndexOf('`',at+1);
                if(close<0)throw new InvalidDataException("Ground template contains an unterminated quoted value");
                at=close;continue;
            }
            if(script[at]!='[')continue;
            int end=script.IndexOf(']',at+1);
            if(end<0 || end-at>130)throw new InvalidDataException("Ground template tag exceeds its grammar budget");
            string name=script[(at+1)..end].Trim();
            if(name.Length==0 || name.IndexOfAny(['[','`','\r','\n'])>=0)
                throw new InvalidDataException("Ground template contains a malformed tag");
            tags.Add((name,at,end+1));at=end;
            if(tags.Count>4096)throw new InvalidDataException("Ground template exceeds its declaration budget");
        }
        string Section(string name)
        {
            int found=-1;
            for(int index=0;index<tags.Count;index++)
                if(tags[index].Name.Equals(name,StringComparison.OrdinalIgnoreCase))
                {
                    if(found>=0)throw new InvalidDataException("Ground template contains an ambiguous declaration");
                    found=index;
                }
            return found<0?"":script[tags[found].End..(found+1<tags.Count?tags[found+1].Start:script.Length)].Trim();
        }
        string attach=LocalGameplayResourceText.Tag(Section("attach type"));
        if(attach!="free"&&(!equipment||attach is not ("trade" or "sealing" or "sealing trade")))
            throw new InvalidDataException("Ground template requires unimplemented attachment rules");
        string random=Section("random option");
        if(random.Length>0 && random!="0"&&(!equipment||random!="1"))
            throw new InvalidDataException("Ground template requires unimplemented random-option detail");
        bool evolution=equipment&&StaticEvolutionRecipe(script,tags);
        var closes=tags.Where(tag=>tag.Name.StartsWith('/')).Select(tag=>tag.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var scopes=new Stack<string>();
        foreach(var tag in tags)
        {
            if(tag.Name.StartsWith('/'))
            {
                if(scopes.Count==0||!scopes.Peek().Equals(tag.Name,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Ground template contains an unmatched scope");
                scopes.Pop();continue;
            }
            // These declarations belong to the template's trigger conditions
            // and effects, not to an acquired instance's lifetime or owner.
            // Keep top-level and unrelated nested declarations unsupported.
            bool effect=equipment&&tag.Name.Equals("equipment duration",StringComparison.OrdinalIgnoreCase)
                &&(scopes.SequenceEqual(["/then"],StringComparer.OrdinalIgnoreCase)
                    ||scopes.SequenceEqual(["/then","/multiple then"],StringComparer.OrdinalIgnoreCase));
            bool condition=equipment&&tag.Name.Equals("character",StringComparison.OrdinalIgnoreCase)
                &&scopes.SequenceEqual(["/if"],StringComparer.OrdinalIgnoreCase);
            // The ordinary template parser validates the entire closed native
            // job/I32 vector and persists its equip restriction. Never accept
            // an inline or padded alias that that parser would not recognize.
            bool qualification=equipment&&scopes.Count==0&&(tag.Name is "required job skill" or "required skill")
                &&(tag.Start==0||script[tag.Start-1]=='\n')
                &&script[tag.Start..tag.End]=="["+tag.Name+"]";
            bool recipe=evolution&&(tag.Name=="emancipate"&&scopes.Count==0
                ||tag.Name=="emancipate type"&&scopes.SequenceEqual(["/emancipate"]));
            if(!effect&&!condition&&!qualification&&!recipe&&Regex.IsMatch(tag.Name,@"(?i)^(required(?:\s|$)|permission(?:\s|$)|authority(?:\s|$)|binding(?:\s|$)|account(?:\s|$)|character(?:\s|$)|expiration|expiry|usable period|emancipate|equipment duration$|socket|magic option|unseal)"))
                throw new InvalidDataException("Ground template requires unimplemented permission or instance detail");
            string close="/"+tag.Name;
            if(closes.Contains(close))scopes.Push(close);
        }
        if(scopes.Count!=0)throw new InvalidDataException("Ground template contains an incomplete scope");
        return (attach is "sealing" or "sealing trade",random=="1");
    }

    private static bool StaticEvolutionRecipe(string script,List<(string Name,int Start,int End)> tags)
    {
        // Native052D5D60 stores this recipe on the shared equipment resource:
        // input/output pair vectors and a type selector, not instance detail.
        // Acquisition preserves the source equipment; it never spends input,
        // creates output or implements the separate evolution operation.
        var starts=Enumerable.Range(0,tags.Count).Where(i=>tags[i].Name=="emancipate").ToArray();
        var ends=Enumerable.Range(0,tags.Count).Where(i=>tags[i].Name=="/emancipate").ToArray();
        if(starts.Length==0&&ends.Length==0)return false;
        if(starts.Length!=1||ends.Length!=1||ends[0]<=starts[0])
            throw new InvalidDataException("Equipment evolution recipe must be one closed declaration");
        int begin=starts[0],end=ends[0];
        string Value(int index)=>script[tags[index].End..(index+1<tags.Count?tags[index+1].Start:script.Length)].Trim();
        var fields=tags.Skip(begin+1).Take(end-begin-1).Select(t=>t.Name).ToArray();
        bool pairs=fields.SequenceEqual(["input","/input","output","/output","emancipate type"]);
        if(!pairs&&!fields.SequenceEqual(["emancipate type"])||Value(begin).Length!=0||Value(end).Length!=0)
            throw new InvalidDataException("Equipment evolution recipe has unsupported fields");
        string type=Value(end-1);
        if(!Regex.IsMatch(type,@"^\d+$")||!int.TryParse(type,out _))
            throw new InvalidDataException("Equipment evolution type is not a native nonnegative I32");
        if(pairs)
        {
            foreach(int index in new[]{begin+1,begin+3})
            {
                string value=Value(index);
                var numbers=value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                if(numbers.Length is 0 or >512||numbers.Length%2!=0||!Regex.IsMatch(value,@"^\d+(?:\s+\d+)*$")
                    ||numbers.Any(n=>!int.TryParse(n,out int integer)||integer<=0)||Value(index+1).Length!=0)
                    throw new InvalidDataException("Equipment evolution pairs are incomplete or invalid");
            }
        }
        return true;
    }

    private static Snapshot Create(string common,string ground,IEnumerable<LocalDungeonDropCandidate> candidates,
        ImmutableArray<LocalDungeonDefinition> definitions,bool nativeMode=false,bool isClient110=false)
    {
        int maxLen=isClient110?ResourceBudgetPolicy.Client110MaxScriptBytes:Budget;
        if(common.Length>maxLen || ground.Length>maxLen)throw new InvalidDataException("Drop table text exceeds preparation budget");
        var levels=Levels(definitions,isClient110);
        var gold=ImmutableDictionary.CreateBuilder<byte,GoldRow>();
        var goldTokens=Integers(common,"gold drop ref table");
        if(goldTokens.Length is 0 or >768 || goldTokens.Length%3!=0)throw new InvalidDataException("Gold table requires complete level/amount/variance rows");
        for(int at=0;at<goldTokens.Length;at+=3)
        {
            int level=goldTokens[at],amount=goldTokens[at+1],variance=goldTokens[at+2];
            if(level is <1 or >255 || amount<=0 || variance is <0 or >99 || !gold.TryAdd((byte)level,new((uint)amount,variance)))
                throw new InvalidDataException("Gold drop table has invalid or repeated rows");
        }
        var windows=ImmutableDictionary.CreateBuilder<byte,Window>();
        var ranges=Integers(ground,"item drop ref table");
        if(ranges.Length is 0 or >768 || ranges.Length%3!=0)throw new InvalidDataException("Equipment table requires complete level/down/up rows");
        for(int at=0;at<ranges.Length;at+=3)
        {
            int level=ranges[at],down=ranges[at+1],up=ranges[at+2];
            bool badUp=isClient110?(up is <-255 or >255):(up is <0 or >255);
            if(level is <1 or >255 || down is <0 or >255 || badUp || !windows.TryAdd((byte)level,new(down,up)))
                throw new InvalidDataException("Equipment drop table has invalid or repeated rows");
        }
        var allRarity=Integers(ground,"basis of rarity dicision");
        if(allRarity.Length is not (8 or 32))throw new InvalidDataException("Ground rarity table requires complete eight-column profiles");
        foreach(int[] profile in allRarity.Chunk(8))
            if(profile.Any(value=>value is <0 or >1000004) || !profile.SequenceEqual(profile.Order())
                || profile[^1]<1000000)throw new InvalidDataException("Ground rarity thresholds are invalid");
        var rarity=allRarity.Take(8).Select(value=>(uint)value).ToImmutableArray();
        var rows=candidates.Take(MaximumCandidates+1).OrderBy(row=>row.Id).ToImmutableArray();
        if(rows.IsEmpty || rows.Length>MaximumCandidates || rows.Select(row=>row.Id).Distinct().Count()!=rows.Length)
            throw new InvalidDataException("Equipment compatibility candidate count or identities are invalid");
        foreach(var row in rows)
        {
            if(row.Id==0 || row.Grade is <1 or >255 || row.MinimumLevel is <1 or >255 || row.Rarity is <0 or >7
                || row.Equipment&&row.Recipe || row.Creature&&!row.Equipment
                ||row.CanRandomUpgrade&&(!row.Equipment||row.Creature)
                || row.Artifact is {} artifact&&(!row.Creature||row.Template is not null
                    ||artifact.Kind!=LocalSpecialItemKind.PetArtifact||!LocalSpecialAssetsRules.ValidTemplate(artifact)
                    ||artifact.TemplateId!=row.Id||artifact.ResourceHash!=row.DefinitionHash)
                || !HashValid(row.DefinitionHash) || row.Template is {} template &&
                    (template.TemplateId!=row.Id || !LocalItemRules.ValidTemplate(template)
                        || (row.Equipment?template.Kind==LocalItemKind.Stackable:template.Kind!=LocalItemKind.Stackable)
                        || template.ResourceHash!=row.DefinitionHash))
                throw new InvalidDataException("Drop candidate metadata or ordinary qualification is invalid");
        }
        // Keep ID order within each channel so seeded weighted draws replay identically.
        var byRarityAndChannel=new List<LocalDungeonDropCandidate>?[8,5];
        foreach(var row in rows)
        {
            if(row.CreationWeight==0)continue;
            for(int channel=1;channel<=4;channel++)
                if(MatchesChannel(row,channel))
                    (byRarityAndChannel[row.Rarity,channel]??=[]).Add(row);
        }
        var pools=ImmutableDictionary.CreateBuilder<(byte,int,int),ImmutableArray<LocalDungeonDropCandidate>>();
        foreach(byte level in levels)
        {
            if(isClient110)
            {
                if(!gold.ContainsKey(level))
                {
                    byte fallbackGold=gold.Keys.Where(k=>k<=level).DefaultIfEmpty(gold.Keys.Min()).Max();
                    gold[level]=gold[fallbackGold];
                }
                if(!windows.ContainsKey(level))
                {
                    byte fallbackWindow=windows.Keys.Where(k=>k<=level).DefaultIfEmpty(windows.Keys.Min()).Max();
                    windows[level]=windows[fallbackWindow];
                }
            }
            if(!gold.ContainsKey(level) || !windows.TryGetValue(level,out var window))
                throw new InvalidDataException("Supported monster level is missing its drop table rows");
            int minimumGrade=Math.Max(1,level-window.Down),maximumGrade=Math.Max(minimumGrade,Math.Min(201,level+window.Up));
            for(int r=0;r<8;r++)
                for(int channel=1;channel<=4;channel++)
                    pools[(level,r,channel)]=byRarityAndChannel[r,channel]?.Where(row=>row.Grade>=minimumGrade && row.Grade<maximumGrade
                        && (nativeMode||row.MinimumLevel<=level+2)
                        && (nativeMode||level>=21 || !Level21EquipmentIds.Contains(row.Id))
                        && (nativeMode||level>=22 || !Level22EquipmentIds.Contains(row.Id))
                        && (nativeMode||level>=23 || !ExtendedEquipmentIds.Contains(row.Id)))
                        .ToImmutableArray()??[];
        }
        var eligible=pools.Values.SelectMany(pool=>pool).DistinctBy(row=>row.Id).ToArray();
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Append(string text)
        {
            byte[] bytes=Encoding.UTF8.GetBytes(text);
            Span<byte> length=stackalloc byte[4];BinaryPrimitives.WriteInt32LittleEndian(length,bytes.Length);
            hash.AppendData(length);hash.AppendData(bytes);
        }
        Append(Policy);Append(common);Append(ground);
        if(definitions.Any(definition=>LocalStormLaneRules.Supported(definition.Id)))Append(LocalStormLaneRules.RewardPolicy);
        if(definitions.Any(definition=>LocalClient110GoldRewards.Supported(definition.Id)))Append(LocalClient110GoldRewards.GroundPolicy);
        foreach(var row in rows)Append(JsonSerializer.Serialize(row));
        foreach(var definition in definitions)Append(JsonSerializer.Serialize(new
        {
            definition.Id,definition.MinimumLevel,definition.BasisLevel,definition.MazeIndex,definition.BossX,definition.BossY,
            StartX=definition.Start.X,StartY=definition.Start.Y,definition.ExperienceMultiplier,definition.ResourceHash,
            definition.DisableDrops,definition.UsesOrdinaryMonsterDrops,definition.AllowsOrdinaryMonsterDrops,
            definition.HellDungeon,definition.TowerOfGrief,
            QuestConnections=definition.QuestConnections.Order().ToArray(),
            Rooms=LocalDungeonNavigation.OrderedRooms(definition).Select(room=>new
            {
                room.X,room.Y,room.MapId,room.Gates,MapAliases=room.MapAliases.Order().ToArray(),room.Monsters
            }).ToArray()
        }));
        // Keep the already frozen definition array instead of materializing a
        // second large immutable dictionary during host startup. Drop rolls are
        // sparse and this avoids a native-PVF process memory spike while
        // preserving the same identity and variant checks below.
        return new(Convert.ToHexString(hash.GetHashAndReset()),gold.ToImmutable(),pools.ToImmutable(),rarity,
            definitions,levels,eligible.Length,eligible.Count(row=>row.Template is null&&row.Artifact is null),null)
            {LegacyCompatibility=!nativeMode,IsClient110=isClient110,AllCandidates=rows};
    }

    private static NativeDropRules ParseNative(string text,string sourceHash)
    {
        if(text.Length>Budget||!HashValid(sourceHash))throw new InvalidDataException("PVF monster drop parameters are unavailable");
        var values=Integers(text,"drop prob");
        int count=Scalar(text,"drop prob count");
        if(count<=0||values.Length!=count*7)throw new InvalidDataException("PVF monster drop probability rows are incomplete");
        var rows=ImmutableArray.CreateBuilder<NativeDropProbability>(count);byte expected=1;
        for(int at=0;at<values.Length;at+=7)
        {
            int minimum=values[at],maximum=values[at+1];
            if(minimum<=0||maximum<minimum||maximum>byte.MaxValue||minimum<=expected-1
                ||values.Skip(at+2).Take(5).Any(value=>value<0||value>10000))
                throw new InvalidDataException("PVF monster drop probability range is invalid");
            rows.Add(new((byte)minimum,(byte)maximum,values.Skip(at+2).Take(5).Select(value=>(uint)value).ToImmutableArray()));
            expected=checked((byte)(maximum+1));
        }
        var difficulty=Decimals(text,"dungeon difficulty drop bonusrate",25);
        var party=Decimals(text,"party member drop bonusrate",20);
        var monster=Decimals(text,"monster type drop bonusrate",20);
        var rarity=Integers(text,"basis of rarity dicision");
        if(rarity.Length!=32||rarity.Any(value=>value<0||value>1000004)
            ||rarity.Chunk(8).Any(profile=>profile[^1]<1000000||!profile.SequenceEqual(profile.Order())))
            throw new InvalidDataException("PVF monster rarity profiles are incomplete");
        var auxiliary=new NativeDropAuxiliarySections(
            OptionalUnsigned(text,"first boss/named mob hunting",64),
            OptionalUnsigned(text,"condition rate",128),
            OptionalUnsigned(text,"gold quantity",64),
            OptionalUnsigned(text,"gold volume",64),
            OptionalSigned(text,"item drop rarity control",256));
        ValidateBossGold(auxiliary);
        if(LocalGameplayResourceText.Blocks(text,"first boss/named mob hunting").Any()&&auxiliary.FirstBossNamedMobHunting.Length!=2)
            throw new InvalidDataException("First-hunt weights require exactly two native values");
        string identity=$"etc/itemdropinfo_monseter.etc|{sourceHash.ToUpperInvariant()}|{string.Join(' ',values)}|{string.Join(' ',difficulty)}|{string.Join(' ',party)}|{string.Join(' ',monster)}|{string.Join(' ',rarity)}|aux={string.Join(' ',auxiliary.FirstBossNamedMobHunting)};{string.Join(' ',auxiliary.ConditionRate)};{string.Join(' ',auxiliary.GoldQuantity)};{string.Join(' ',auxiliary.GoldVolume)};{string.Join(' ',auxiliary.RarityControl)}";
        return new(rows.ToImmutable(),difficulty,party,monster,rarity.Select(value=>(uint)value).ToImmutableArray(),auxiliary,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))));
    }
    private static ImmutableArray<int> OptionalUnsigned(string text,string tag,int maximum)
    {
        var values=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,tag));
        if(values.Length>maximum||values.Any(value=>value<0))
            throw new InvalidDataException("PVF monster drop auxiliary section is invalid: "+tag);
        return values;
    }
    private static void ValidateBossGold(NativeDropAuxiliarySections auxiliary)
    {
        if(auxiliary.ConditionRate.IsEmpty&&auxiliary.GoldQuantity.IsEmpty&&auxiliary.GoldVolume.IsEmpty)return;
        if(auxiliary.ConditionRate.Length!=8||auxiliary.GoldQuantity.Length!=4||auxiliary.GoldVolume.Length!=2
            ||auxiliary.ConditionRate.Concat(auxiliary.GoldQuantity).Concat(auxiliary.GoldVolume).Any(value=>value>ushort.MaxValue)
            ||auxiliary.GoldQuantity[0]>auxiliary.GoldQuantity[1]||auxiliary.GoldQuantity[2]>auxiliary.GoldQuantity[3]
            ||auxiliary.GoldQuantity.Any(value=>value>LocalDungeonDropRules.MaximumDropsPerDeath))
            throw new InvalidDataException("PVF Boss gold requires complete condition, quantity and volume rows within the ground-object budget");
    }
    private static ImmutableArray<int> OptionalSigned(string text,string tag,int maximum)
    {
        var values=LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(text,tag));
        if(values.Length>maximum)
            throw new InvalidDataException("PVF monster drop auxiliary section is too large: "+tag);
        return values;
    }
    private static ImmutableArray<decimal> Decimals(string text,string tag,int expected)
    {
        string body=LocalGameplayResourceText.Section(text,tag);
        string[] tokens=body.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        // The native parser accepts integer and floating PVF numeric tokens,
        // including an explicit zero multiplier; only negative/non-finite
        // values are invalid.  Zero is meaningful for a disabled difficulty,
        // party slot or monster type and must not make the whole snapshot fail.
        if(tokens.Length!=expected||tokens.Any(token=>!decimal.TryParse(token,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out decimal value)||value<0))
            throw new InvalidDataException("PVF server drop bonus table is incomplete: "+tag);
        return tokens.Select(token=>decimal.Parse(token,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture)).ToImmutableArray();
    }
    private static bool HasNativeGroundSections(string text)
        =>text.Contains("[drop prob count]",StringComparison.Ordinal)
            &&text.Contains("[drop prob]",StringComparison.Ordinal)
            &&text.Contains("[party member drop bonusrate]",StringComparison.Ordinal)
            &&text.Contains("[dungeon difficulty drop bonusrate]",StringComparison.Ordinal)
            &&text.Contains("[monster type drop bonusrate]",StringComparison.Ordinal);

    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        =>Roll(run,actor,monster,null);
    public bool RestrictsItems(LocalDungeonMonster monster)
        =>monster.AiScriptIndex is null&&Current.MonsterTemplates?.RestrictsItems(monster.Code)==true;
    private bool RestrictsGold(LocalDungeonMonster monster)
        =>monster.AiScriptIndex is null&&Current.MonsterTemplates?.RestrictsGold(monster.Code)==true;
    public bool SupportsApcIndependent(LocalDungeonState run,LocalDungeonMonster monster)
        =>LocalDungeonApcDropRules.Eligible(run,monster)&&Current.IndependentDrops?.HasSupportedEntries(monster.Code,true)==true;
    public LocalDungeonDropPlan Plan(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,LocalCharacter character)
        =>Plan(run,actor,monster,character,null);
    public LocalDungeonDropPlan Plan(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,LocalCharacter character,LocalDungeonFirstHuntProof? firstHunt)
    {
        if(firstHunt is not null)LocalDungeonFirstHuntRules.ValidatePlan(FirstHuntPolicy
            ??throw new InvalidDataException("First-hunt source is absent"),run,monster,firstHunt);
        uint firstMultiplier=firstHunt?.Multiplier??1;
        if(run.CharacterId!=character.Id)throw new InvalidDataException("Luck owner differs from the dungeon character");
        bool arbitratorPity=LocalArbitratorGaugeRules.IsFull(character.Gameplay);
        if(RestrictsItems(monster)||Current.LuckParameters is not {} policy||Current.Native is null||run.PartyMemberCount!=1
            ||!monster.BlocksRoom||monster.Dummy||monster.AiScriptIndex is not null||monster.HellPhase!=0)
            return new(Roll(run,actor,monster,null,firstMultiplier,arbitratorPity));
        LocalDungeonLuckRules.Validate(character.Gameplay.Progression);
        var luck=new LuckDraw(policy,character.Level,character.Gameplay.Progression.LuckPoints);
        var rewards=Roll(run,actor,monster,luck,firstMultiplier,arbitratorPity);
        return new(rewards,luck.Proof());
    }
    private sealed class LuckDraw(LocalDungeonLuckParameters policy,byte level,int before)
    {
        private readonly int _before=before;
        private int _points=before;
        private readonly ImmutableArray<LocalDungeonLuckDebit>.Builder _debits=ImmutableArray.CreateBuilder<LocalDungeonLuckDebit>();
        public long Threshold(ImmutableArray<uint> table,int profile,int rarity,int channel)=>channel==2
            ?LocalDungeonLuckRules.Threshold(table,profile,rarity,policy.LookupMultiplier(_points)):table[profile*8+rarity];
        public void Deduct(LocalDungeonDropCandidate item)
        {
            if(!item.Equipment||item.Rarity!=2)return;
            int percent=policy.LookupRareDeduction(level,Math.Abs(item.Grade-level));
            int after=LocalDungeonLuckRules.Deduct(_points,percent);
            _debits.Add(new(item.Id,item.Grade,percent,_points,after));_points=after;
        }
        public LocalDungeonLuckProof Proof()=>new(LocalDungeonLuckRules.Version,policy.Hash,level,_before,_points,_debits.ToImmutable());
    }
    private ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,LuckDraw? luck,uint firstMultiplier=1,bool arbitratorPity=false)
        =>LocalClient110GoldRewards.GoldRewards(run,LocalStormLaneRules.GoldRewards(run,RollCore(run,actor,monster,luck,firstMultiplier,arbitratorPity)));
    private ImmutableArray<LocalDungeonDropReward> RollCore(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,LuckDraw? luck,uint firstMultiplier,bool arbitratorPity)
    {
        if(run.Definition?.ClassicHellActive==true&&monster.HellPhase!=0)
            return RollClassicHell(run,actor,monster);
        if(run.Definition is {NativeInferno:true} inferno&&monster.Type==3)
            return RollClassicHell(run,actor,monster);
        if(monster.WatcherIntruder)
        {
            if(run.Definition is not {Watcher:{} source,WatcherReward:{Intruder:{} intruder} plan}
                ||!LocalWatcherRules.Supported(run.Definition.Id)||run.PartyMemberCount!=1||monster.Code!=intruder.Code||monster.Type!=intruder.Kind||monster.Level!=135
                ||RestrictsItems(monster)||run.Definition.DisableDrops)
                throw new InvalidDataException("Watcher intruder lacks its qualified frozen equipment source");
            LocalWatcherRules.Validate(source,plan);
            return [LocalWatcherRules.IntrusionReward(plan)];
        }
        if(run.Definition is {Id:LocalWisdomRules.Dungeon,WisdomReward:{PillarRewards:true} pillar} wisdom&&monster.HellPhase is 3 or 8)
        {
            bool party=LocalOperationHopeAdmission.IsWisdomPartyRun(run);
            if(wisdom.DisableDrops||run.PartyMemberCount!=1&&!party||monster.HellPhase==8&&!LocalWisdomRules.IsPillarRewardActor(run,monster))
                throw new InvalidDataException("Wisdom pillar reward requires its admitted phase source");
            if(_wisdom is null||!LocalWisdomRules.Same(party?_wisdom.PlanForMember(run.Seed,run.CharacterId)
                :_wisdom.Plan(run.Seed,pillar.Policy==LocalWisdomRules.PotionPolicy),pillar))
                throw new InvalidDataException("Wisdom outcome differs from its frozen entry seed");
            // This frozen plan already owns the boss's independent materials. Do not
            // append the generic monster channels or duplicate their source rows.
            return LocalWisdomRules.PhaseRewards(pillar,wisdom.Difficulty,monster.HellPhase);
        }
        if(run.Definition is {} bossOnlyDef
            &&(Client110AdvancedClearCards.IsBossOnlyDropDungeon(bossOnlyDef.Id)
                ||LocalDungeonCombatRules.IsArbitratorDropDummy(bossOnlyDef,monster)))
        {
            if(Current.Client110Epics is {} advancedEpics)
            {
                bool isNamed=Current.MonsterTemplates?.IsNamed(monster.Code)==true||LocalDungeonFirstHuntRules.LegacyNamed(monster.Code);
                var advancedDrops=advancedEpics.Roll(run,actor,monster,isNamed,Current.EquipmentGeneration,arbitratorPity);
                return advancedDrops.Length<=LocalDungeonDropRules.MaximumDropsPerDeath
                    ?advancedDrops
                    :advancedDrops.Take(LocalDungeonDropRules.MaximumDropsPerDeath).ToImmutableArray();
            }
            return [];
        }
        var ordinary=RollOrdinary(run,actor,monster,luck,firstMultiplier);
        if(run.Definition is {Id:LocalWatcherRules.EndGuide,Watcher:{EndGuide:true} terminalSource,WatcherReward:{} terminalPlan}
            &&monster.Code==LocalWatcherRules.EndGuideGuardian)
        {
            if(run.PartyMemberCount!=1||monster.Dummy||monster.WatcherIntruder||monster.Level!=135||RestrictsItems(monster)
                ||run.Definition.DisableDrops||run.Room is not {} room||room.X!=run.Definition.BossX||room.Y!=run.Definition.BossY
                ||room.MapId is not (100003473 or 100003503))throw new InvalidDataException("Terminal Guide guardian lacks its admitted boss source");
            LocalWatcherRules.Validate(terminalSource,terminalPlan);
            ordinary=ordinary.Add(terminalPlan.Guaranteed!.Reward!);
        }
        if(RestrictsItems(monster))return ordinary;
        if(monster.AiScriptIndex is not null)
            return SupportsApcIndependent(run,monster)?Current.IndependentDrops!.Roll(run,actor,monster,Current.EquipmentGeneration):[];
        if(run.Definition is {Id:LocalWisdomRules.Dungeon,WisdomReward:{} reward}&&monster.HellPhase==3)
        {
            if(run.PartyMemberCount!=1)throw new InvalidDataException("Wisdom direct material source is prepared for solo entry");
            LocalWisdomRules.Validate(reward);
            if(_wisdom is null||!LocalWisdomRules.Same(_wisdom.Plan(run.Seed,reward.Policy==LocalWisdomRules.PotionPolicy),reward))
                throw new InvalidDataException("Wisdom outcome differs from its frozen entry seed");
            if(reward.Reward is {} equipment)ordinary=ordinary.Add(equipment);
            if(reward.ExtraEpic is {} extra)ordinary=ordinary.Add(extra);
            ordinary=ordinary.AddRange(run.Definition.Difficulty==0?reward.NormalMaterials:reward.AdventureMaterials);
        }
        // Native ordinary sampling handles the extra table first and keeps
        // its selection flag even when the local item instance is unsupported.
        // Only legacy synthetic fixtures retain their separate append path.
        if(Current.Native is null)ordinary=ordinary.AddRange(RollSecondaryMonster(run,actor,monster,out _));
        if(Current.MonsterTemplates is {} templates)
            ordinary=ordinary.AddRange(templates.Roll(run,actor,monster));
        // The formal listener combines the native monster channels with the
        // explicitly selected PVF independent-card source. The dedicated
        // farming-Boss pool below belongs only to explicit Parse compatibility
        // fixtures; formal preparation uses the generic independent owner.
        if(Current.IndependentCards is {} cards)
            ordinary=ordinary.AddRange(cards.Roll(run,actor,monster));
        if(Current.IndependentDrops is {} independent)
            ordinary=ordinary.AddRange(independent.Roll(run,actor,monster,Current.EquipmentGeneration));
        if(Current.IndependentDrops?.HasSupportedEntries(monster.Code)!=true
            &&Current.FarmingBosses is {} bosses&&bosses.Covers(run,actor,monster))
            ordinary=ordinary.AddRange(bosses.Roll(run,actor,monster));
        if(Current.PvfRewards is {} rewards)ordinary=ordinary.AddRange(rewards.Roll(run,actor,monster));
        if(Current.StormMaterials is {} material)ordinary=ordinary.AddRange(material.Roll(run,actor,monster));
        if(!RestrictsItems(monster)&&_items is not null
            &&LocalLostLandObjectDrops.SmallMonsterCrystalItem(run,actor,monster) is uint lostLandCrystal)
        {
            LocalItemTemplate? crystalTemplate;
            try{crystalTemplate=_items.Get(lostLandCrystal);}
            catch(InvalidDataException){crystalTemplate=null;}
            if(crystalTemplate is not null&&LocalMonsterDropItemTemplates.Supported(crystalTemplate,allowCommonInventory:true)
                &&LocalLostLandObjectDrops.RollSmallMonsterCrystal(run,actor,monster,crystalTemplate) is {} crystalReward)
                ordinary=ordinary.Add(crystalReward);
        }
        if(Current.Client110Epics is {} client110Epics)
        {
            bool isNamed=Current.MonsterTemplates?.IsNamed(monster.Code)==true||LocalDungeonFirstHuntRules.LegacyNamed(monster.Code);
            ordinary=ordinary.AddRange(client110Epics.Roll(run,actor,monster,isNamed,Current.EquipmentGeneration,arbitratorPity));
        }
        if(Current.HarlemHellDrops is {} harlemHellDrops)
        {
            ordinary=ordinary.AddRange(harlemHellDrops.Roll(run,actor,monster,Current.EquipmentGeneration));
            if(harlemHellDrops.RollLevelingInvitationDrop(run,actor,monster) is {} levelingInv)
            {
                ordinary=ordinary
                    .Where(r=>r.Template?.TemplateId!=LocalHarlemHellRules.InvitationItemId)
                    .ToImmutableArray()
                    .Add(levelingInv);
            }
        }
        return ordinary.Length<=LocalDungeonDropRules.MaximumDropsPerDeath
            ?ordinary
            :ordinary.Take(LocalDungeonDropRules.MaximumDropsPerDeath).ToImmutableArray();
    }
    public bool SupportsObject(LocalDungeonState run,LocalDungeonRoom room,uint objectCode)
    {
        if(Current.Secondary is not {} secondary||run.Definition is not {} definition||definition.DisableDrops
            ||Client110AdvancedClearCards.IsBossOnlyDropDungeon(definition.Id)
            ||room.PassiveObjectCodes.IsDefault||room.PassiveObjectCodes.Count(code=>code==objectCode)!=1
            ||objectCode<402||objectCode>=ushort.MaxValue)return false;
        var source=secondary.Sources.SingleOrDefault(row=>row.Kind==LocalDungeonSecondaryDropSource.SourceKind.Object);
        return source is not null&&source.ProbabilityRows.Length!=0;
    }
    public ImmutableArray<LocalDungeonDropReward> RollObject(LocalDungeonState run,LocalDungeonRoom room,uint objectCode)
    {
        if(!SupportsObject(run,room,objectCode))return [];
        var source=Current.Secondary!.Sources.Single(row=>row.Kind==LocalDungeonSecondaryDropSource.SourceKind.Object);
        byte level=run.RewardLevel!=0?run.RewardLevel:run.Definition!.MinimumLevel;
        var synthetic=new LocalDungeonMonster(objectCode,level,0,BlocksRoom:false);
        return LocalClient110GoldRewards.GoldRewards(run,LocalStormLaneRules.GoldRewards(run,RollSecondaryChannels(run,checked((ushort)objectCode),synthetic,source,objectMode:true,out _)));
    }
    private ImmutableArray<LocalDungeonDropReward> RollSecondaryMonster(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,out bool itemSelected,LuckDraw? luck=null)
    {
        itemSelected=false;
        var secondary=Current.Secondary;
        if(secondary is null||run.Definition is not {} definition||definition.DisableDrops
            ||!monster.BlocksRoom||monster.Dummy||monster.AiScriptIndex is not null
            ||monster.HellPhase!=0)return [];
        // Current ordinary runs send normal N28 state and phase-zero actors.
        // [hell dungeon] is copied from the resource into the client dungeon
        // object, including normal Ghent; it must not replace this channel.
        // Special hell phases retain their existing dedicated reward owners.
        // A generic hell sampler still needs a proven encounter/actor owner.
        var source=secondary.Sources.SingleOrDefault(row=>row.Kind==LocalDungeonSecondaryDropSource.SourceKind.MonsterExtra);
        return source is null?[]:RollSecondaryChannels(run,actor,monster,source,objectMode:false,out itemSelected,luck);
    }
    private ImmutableArray<LocalDungeonDropReward> RollSecondaryChannels(LocalDungeonState run,ushort actor,
        LocalDungeonMonster monster,LocalDungeonSecondaryDropSource.Snapshot source,bool objectMode,out bool itemSelected,LuckDraw? luck=null)
    {
        itemSelected=false;
        var snapshot=Current;
        if(objectMode!= (source.Kind==LocalDungeonSecondaryDropSource.SourceKind.Object)
            ||!objectMode&&source.Kind is not (LocalDungeonSecondaryDropSource.SourceKind.MonsterExtra
                or LocalDungeonSecondaryDropSource.SourceKind.MonsterHell))return [];
        if(source.ProbabilityRows.IsDefaultOrEmpty||run.Definition is not {} definition)return [];
        byte probabilityLevel=source.Kind==LocalDungeonSecondaryDropSource.SourceKind.MonsterExtra
            ?MonsterProbabilityLevel(definition,monster):monster.Level;
        var row=source.ProbabilityRows.FirstOrDefault(candidate=>probabilityLevel>=candidate.MinimumLevel&&probabilityLevel<=candidate.MaximumLevel);
        if(row is null||row.Values.Length<5)return [];
        var draw=new StableDraw(run.Seed,run.RunId,actor,monster,source.Hash);
        int difficulty=Math.Clamp((int)definition.Difficulty,0,4);
        int party=Math.Clamp((int)run.PartyMemberCount,1,4)-1;
        int monsterKind=Math.Clamp((int)monster.Type,0,3);
        decimal Bonus(ImmutableArray<decimal> values,int stride,int slot,decimal fallback=1)
            =>values.Length==0?fallback:values.Length>=stride*(slot+1)?values[stride*slot+difficulty]:fallback;
        decimal partyBonus=source.PartyBonus.Length>=4*(party+1)?source.PartyBonus[party]:1;
        decimal monsterBonus=source.MonsterBonus.Length>=4*(monsterKind+1)?source.MonsterBonus[monsterKind]:1;
        var rewards=ImmutableArray.CreateBuilder<LocalDungeonDropReward>(4);
        bool IsHit(uint basis,decimal multiplier)
            =>basis!=0&&draw.Next(10_000)<checked((ulong)Math.Clamp(decimal.Floor(basis*multiplier),0,10_000));
        if(source.Kind==LocalDungeonSecondaryDropSource.SourceKind.MonsterHell)
        {
            // Hell uses one five-column difficulty row rather than the normal
            // difficulty/party/type multiplier matrices. Select the active
            // native difficulty column once, then use its first rarity profile.
            uint chance=row.Values[Math.Clamp(difficulty,0,row.Values.Length-1)];
            if(!IsHit(chance,EquipmentDropControl(snapshot,monster.Level,difficulty,run.PartyMemberCount)*LocalStormLaneRules.ItemMultiplier(run)))return [];
            // Hell's single equipment channel is still an ordinary ground
            // reward.  Route it through the same native control table as the
            // main monster channel so a level-specific PVF control row cannot
            // be skipped merely because the source came from the Hell table.
            return ApplyControls(PickSecondaryItem(snapshot,source,run,actor,draw,monster,0,channel:2,out itemSelected),monster.Level,run.PartyMemberCount);
        }
        // The older special-monster sampler starts at channel1; its copied
        // gold column is not a second gold roll. Objects have their own gold
        // channel and retain their existing probability/amount calculation.
        if(objectMode)
        {
            if(!snapshot.Gold.TryGetValue(monster.Level,out var gold))return [];
            decimal goldDifficulty=Bonus(source.DifficultyBonus,5,0);
            if(IsHit(row.Values[0],goldDifficulty*partyBonus*monsterBonus))
            {
                uint value=RollGoldAmount(gold,run.PartyMemberCount==1?1:goldDifficulty*partyBonus,draw);
                if(value>0)rewards.Add(new(value));
            }
        }
        for(int channel=1;channel<=4;channel++)
        {
            decimal multiplier=Bonus(source.DifficultyBonus,5,channel)*
                (source.PartyBonus.Length>=4*(party+1)?source.PartyBonus[channel*4+party]:1)*
                (source.MonsterBonus.Length>=4*(monsterKind+1)?source.MonsterBonus[channel*4+monsterKind]:1);
            bool equipment=channel==2;
            decimal control=equipment?EquipmentDropControl(snapshot,monster.Level,difficulty,run.PartyMemberCount):1;
            if(!IsHit(row.Values[channel],multiplier*control*LocalStormLaneRules.ItemMultiplier(run)))continue;
            int profile=channel-1;
            var reward=PickSecondaryItem(snapshot,source,run,actor,draw,monster,profile,channel,out bool selected,luck);
            itemSelected|=selected;
            if(!reward.IsDefaultOrEmpty)rewards.AddRange(reward);
        }
        return ApplyControls(rewards.ToImmutable(),monster.Level,run.PartyMemberCount);
    }
    private static ImmutableArray<LocalDungeonDropReward> PickSecondaryItem(Snapshot snapshot,
        LocalDungeonSecondaryDropSource.Snapshot source,LocalDungeonState run,ushort actor,StableDraw draw,
        LocalDungeonMonster monster,int profile,int channel,out bool itemSelected,LuckDraw? luck=null)
    {
        itemSelected=false;
        if(source.RarityThresholds.Length<8*(profile+1))return [];
        uint roll=checked((uint)draw.Next(1_000_000));int rarity=profile*8;
        while(rarity<profile*8+8&&roll>=(luck?.Threshold(source.RarityThresholds,profile,rarity-profile*8,channel)??source.RarityThresholds[rarity]))rarity++;
        if(rarity>=profile*8+8)return [];
        var pool=SecondaryPool(snapshot,source,monster.Level,rarity-profile*8,channel);
        if(pool.IsEmpty)return [];
        ulong total=0;foreach(var candidate in pool)total=checked(total+candidate.CreationWeight);
        ulong value=draw.Next(total);LocalDungeonDropCandidate? selected=null;
        foreach(var candidate in pool)
        {
            if(value<candidate.CreationWeight){selected=candidate;break;}
            value-=candidate.CreationWeight;
        }
        // A valid weighted candidate consumes this source's selection even if
        // its complete local acquisition is unsupported. Do not transfer that
        // weight into a reroll or the ordinary fallback table.
        itemSelected=selected is not null;
        if(selected?.Artifact is {} artifact)
            return [new(0,null,checked((uint)draw.Next(999_999_998)+1),artifact.MaximumDurability){Artifact=artifact}];
        if(selected?.Template is not {} template)return [];
        luck?.Deduct(selected);
        // The older CObjectDrop wrapper inherits the main generated-equipment
        // caller. Extra/hell sources retain their own acquisition policy.
        if(channel==2&&source.Kind==LocalDungeonSecondaryDropSource.SourceKind.Object)
            return [GeneratedEquipment(snapshot,selected,run,actor,monster,draw)];
        if(channel!=2)return [new(0,template){StackCount=1,PvfDungeonReward=template.PvfGiftItem}];
        ushort durability=template.MaximumDurability;
        // The older special-monster caller invokes create_item(type1), but
        // does not invoke the main caller's quality/upgrade functions.
        if(source.Kind==LocalDungeonSecondaryDropSource.SourceKind.MonsterExtra
            &&snapshot.EquipmentGeneration is {DamagedEquipmentRatio:<100} generation&&durability>0)
        {
            var initial=new StableDraw(run.Seed,run.RunId,actor,monster,generation.BindInitialDurability(source.Hash));
            durability=generation.RollInitialDurability(durability,initial.Next);
        }
        return [new(0,template,checked((uint)draw.Next(999_999_998)+1),durability)];
    }
    private static ImmutableArray<LocalDungeonDropCandidate> SecondaryPool(Snapshot snapshot,
        LocalDungeonSecondaryDropSource.Snapshot source,byte level,int rarity,int channel)
        =>snapshot.SecondaryPools.GetValueOrDefault((source.Kind,level,rarity,channel),[]);
    private static LocalDungeonDropReward GeneratedEquipment(Snapshot snapshot,LocalDungeonDropCandidate selected,
        LocalDungeonState run,ushort actor,LocalDungeonMonster monster,StableDraw fallbackDraw)
    {
        var template=selected.Template??throw new InvalidDataException("Generated equipment requires a supported complete template");
        var generation=snapshot.EquipmentGeneration;
        var generatedRandom=generation is null?null:new StableDraw(run.Seed,run.RunId,actor,monster,generation.Hash);
        int gap=monster.Level-selected.Grade;
        // Initial creation is a separate global-RNG owner in the reference.
        // Use a frozen local domain without borrowing quality/upgrade draws.
        ushort durability=template.MaximumDurability;
        if(generation is {DamagedEquipmentRatio:<100}&&durability>0)
        {
            var initialRandom=new StableDraw(run.Seed,run.RunId,actor,monster,generation.InitialDurabilityHash);
            durability=generation.RollInitialDurability(durability,initialRandom.Next);
        }
        // Matching older main/object callers draw quality first, then eligible
        // reinforcement from the same frozen generation stream. This is an
        // authorized reference reconstruction, not a recovered N9 random stream.
        uint quality=generation is not null?generation.RollQuality(gap,generatedRandom!.Next)
            :checked((uint)fallbackDraw.Next(999999998)+1);
        byte upgrade=selected.CanRandomUpgrade&&generation is not null
            ?generation.Roll(selected.Rarity,gap,generatedRandom!.Next):(byte)0;
        return new(0,template,quality,durability){Reinforcement=upgrade};
    }
    private static uint RollGoldAmount(GoldRow gold,decimal multiplier,StableDraw random)
    {
        if(multiplier<=0)return 0;
        // Maximum-likelihood reconstruction from the older server reference:
        // choose a signed integer percentage, truncate its signed base delta,
        // then retain any deferred multiplayer amount factor. Solo difficulty and
        // party bonuses belong to the hit predicate, not the amount. This is
        // not a recovered N9 sampler.
        // Keep the local hit-before-quantity order and one quantity draw per hit.
        long percent=(long)random.Next(checked((ulong)(gold.Variance*2+1)))-gold.Variance;
        long basis=gold.Amount+(long)gold.Amount*percent/100;
        return checked((uint)Math.Max(1,decimal.Floor(basis*multiplier)));
    }
    private static void AppendOrdinaryGold(ImmutableArray<LocalDungeonDropReward>.Builder rewards,
        uint amount,LocalDungeonMonster monster,byte partyMembers,NativeDropAuxiliarySections auxiliary,StableDraw random)
    {
        if(amount==0)return;
        // Taiwan1031 reconstruction: role3 alone calls _getBossGoldDrop.
        // generateNumber's first argument is a stream index, not a lower bound;
        // randInt(range) is inclusive. Preserve that boundary with Next(range+1).
        // Multiplayer distribution is intentionally outside this solo repair.
        if(monster.Type!=3||partyMembers!=1||auxiliary.ConditionRate.IsEmpty)
        {rewards.Add(new(amount));return;}
        int range=auxiliary.ConditionRate[0]+auxiliary.ConditionRate[1];
        int tier=random.Next(checked((ulong)range+1))<(ulong)auxiliary.ConditionRate[1]?1:0;
        int minimum=auxiliary.GoldQuantity[tier*2],maximum=auxiliary.GoldQuantity[tier*2+1];
        int count=minimum+checked((int)random.Next(checked((ulong)(maximum-minimum)+1)));
        // Select the base amount once. Every pile shares that amount and the
        // chosen tier's percentage; do not reroll or split a fixed total.
        uint value=checked((uint)Math.Max(1UL,(ulong)amount*(uint)auxiliary.GoldVolume[tier]/100));
        for(int index=0;index<count;index++)rewards.Add(new(value));
    }
    private ImmutableArray<LocalDungeonDropReward> ApplyControls(ImmutableArray<LocalDungeonDropReward> rewards,byte level,byte partyMembers)
    {
        var control=Current.Secondary?.Sources.FirstOrDefault(row=>row.Control is not null)?.Control;
        if(control is null||rewards.IsEmpty)return rewards;
        // No native market LoadDatabase owner is connected in this Host.
        // The reference constructor leaves all market phases0 (inactive).
        // A level coefficient alone is not a gold percentage or an enable bit.
        // Retain the previously deferred multiplayer model below.
        if(partyMembers==1)return rewards;
        // This PVF section is an explicit level/rate pair.  Apply only that
        // unambiguous native control here; the other vectors remain frozen in
        // the snapshot for their matching native consumers.
        decimal factor=1;
        for(int at=0;at+1<control.GoldLevelRates.Length;at+=2)
            if(control.GoldLevelRates[at]==level){factor=control.GoldLevelRates[at+1]/1000m;break;}
        if(factor==1)return rewards;
        if(factor==0)return rewards.Where(reward=>!reward.IsGold).ToImmutableArray();
        return rewards.Select(reward=>reward.Template is null&&reward.Gold>0
            ?reward with {Gold=checked((uint)Math.Max(1,decimal.Floor(reward.Gold*factor)))}:reward).ToImmutableArray();
    }
    private static decimal EquipmentDropControl(Snapshot snapshot,int level,int difficulty,byte partyMembers)
    {
        // The solo owner has no initialized native economic phase. Do not
        // treat the prepared sensitivity coefficient as a direct multiplier.
        if(partyMembers==1)return 1;
        var control=snapshot.Secondary?.Sources.FirstOrDefault(row=>row.Control is not null)?.Control;
        if(control is null||control.EquipmentLevelControls.IsEmpty)return 1;
        var row=control.EquipmentLevelControls.FirstOrDefault(candidate=>level>=candidate.MinimumLevel&&level<=candidate.MaximumLevel);
        if(row is null||row.Rates.Length<5)return 1;
        return row.Rates[Math.Clamp(difficulty,0,4)]/1000m;
    }
    // The older battle-field caller supplies dungeon standard level to both
    // ordinary probability tables and monster level to their item/gold pools.
    // N9 parses [basis level] independently; its server sampler is unproven.
    // Only legacy/synthetic definitions without a frozen basis retain the old
    // monster-level choice. A present but unmatched basis never falls back.
    private static byte MonsterProbabilityLevel(LocalDungeonDefinition definition,LocalDungeonMonster monster)
        =>definition.BasisLevel!=0?definition.BasisLevel:monster.Level;

    private ImmutableArray<LocalDungeonDropReward> RollOrdinary(LocalDungeonState run,ushort actor,LocalDungeonMonster monster,LuckDraw? luck,uint firstMultiplier)
    {
        var snapshot=Current;
        if(run.RunId==Guid.Empty || run.Definition is not {} definition)
            throw new InvalidDataException("Dungeon drop source is not a prepared run definition");
        var prepared=snapshot.Definitions.FirstOrDefault(row=>row.Id==definition.Id&&row.MazeIndex==definition.MazeIndex&&row.ResourceVariant==definition.ResourceVariant);
        if(prepared is null||definition.DropSource(run.Seed) is not {} source||!prepared.MatchesPreparedVariant(source))
            throw new InvalidDataException("Dungeon drop source is not a prepared run definition");
        var room=run.Room??definition.Start;
        int offset=actor-LocalDungeonNavigation.ActorBase(run);
        if(offset<0 || offset>=room.Monsters.Length || room.Monsters[offset]!=monster || !snapshot.Gold.TryGetValue(monster.Level,out var gold))
            throw new InvalidDataException("Dungeon drop monster does not match the current generated actor");
        // Native Client100NormalRewardDefinition only prepares random rewards
        // for hostile combat actors.  Local generated actors encode the same
        // boundary as a blocking, non-dummy monster without a script index;
        // cleanup, cinematic and friendly actors must never consume a drop roll.
        if(!monster.BlocksRoom||monster.Dummy||monster.AiScriptIndex is not null
            ||monster.HellPhase!=0)return [];
        bool noItems=RestrictsItems(monster),noGold=RestrictsGold(monster);
        if(noItems&&noGold)return [];
        var random=new StableDraw(run.Seed,run.RunId,actor,monster,snapshot.Hash);
        if(snapshot.Native is {} native)
        {
            // Older CMonsterDrop::generateRandomItem runs the extra source
            // before the main source. Any selected extra item sets done;
            // main gold precedes that guard, but its item channels do not.
            bool extraSelected=false;
            var extra=noItems?ImmutableArray<LocalDungeonDropReward>.Empty:RollSecondaryMonster(run,actor,monster,out extraSelected,luck);
            var row=native.ForLevel(MonsterProbabilityLevel(definition,monster));
            if(row is null)return extra;
            int difficulty=Math.Clamp((int)definition.Difficulty,0,4);
            int party=Math.Clamp((int)run.PartyMemberCount,1,4)-1;
            int monsterKind=Math.Clamp((int)monster.Type,0,3);
            var rewards=ImmutableArray.CreateBuilder<LocalDungeonDropReward>(4);
            rewards.AddRange(extra);
            if(!noGold&&random.Next(10_000)<native.GoldChance(row.Per10000[0],native.DifficultyBonus[difficulty],native.MonsterBonus[monsterKind],
                run.PartyMemberCount==1?native.PartyBonus[party]:1))
            {
                // Reconstructed CMonsterDrop uses these bonuses on chance only.
                // Multiplayer distribution remains on its previous local policy.
                uint amount=RollGoldAmount(gold,run.PartyMemberCount==1?1:native.DifficultyBonus[difficulty]*native.PartyBonus[party],random);
                AppendOrdinaryGold(rewards,amount,monster,run.PartyMemberCount,native.Auxiliary,random);
            }
            if(extraSelected||noItems)return ApplyControls(rewards.ToImmutable(),monster.Level,run.PartyMemberCount);
            for(int channel=1;channel<=4;channel++)
            {
                decimal equipmentRateMultiplier=snapshot.IsClient110&&channel==2?LocalClient110EpicDropCatalog.RateMultiplier:1m;
                ulong chance=native.Scale(row.Per10000[channel],native.DifficultyBonus[channel*5+difficulty],
                    native.PartyBonus[channel*4+party],native.MonsterBonus[channel*4+monsterKind],
                    (channel==2?EquipmentDropControl(snapshot,monster.Level,difficulty,run.PartyMemberCount)*equipmentRateMultiplier:1)*LocalStormLaneRules.ItemMultiplier(run),channel==2?firstMultiplier:1);
                if(random.Next(10_000)>=chance)continue;
                uint rarityRoll=checked((uint)random.Next(1_000_000));
                // Older sampler: creature equipment remains in channel2 and
                // also has its own channel4. N9 subtype/containers are verified;
                // sampling order is an explicit older-reference reconstruction.
                int profile=channel-1,profileRarity=profile*8;
                while(profileRarity<profile*8+8&&rarityRoll>=(luck?.Threshold(native.RarityThresholds,profile,profileRarity-profile*8,channel)??native.RarityThresholds[profileRarity]))profileRarity++;
                if(profileRarity>=profile*8+8)continue;
                bool equipment=channel==2;
                if(!snapshot.Pools.TryGetValue((monster.Level,profileRarity-profile*8,channel),out var channelPool)||channelPool.IsEmpty)continue;
                ulong channelTotal=0;foreach(var candidate in channelPool)channelTotal=checked(channelTotal+candidate.CreationWeight);
                ulong channelWeighted=random.Next(channelTotal);LocalDungeonDropCandidate? selected=null;
                foreach(var candidate in channelPool)
                {
                    if(channelWeighted<candidate.CreationWeight){selected=candidate;break;}
                    channelWeighted-=candidate.CreationWeight;
                }
                if(selected?.Artifact is {} artifact)
                {
                    rewards.Add(new(0,null,checked((uint)random.Next(999_999_998)+1),artifact.MaximumDurability){Artifact=artifact});
                    continue; // Native inventory type6 does not consume equipment type1 luck.
                }
                if(selected?.Template is not {} template)continue;
                luck?.Deduct(selected);
                if(!equipment)
                    rewards.Add(new(0,template){StackCount=1,PvfDungeonReward=template.PvfGiftItem});
                else
                    rewards.Add(GeneratedEquipment(snapshot,selected,run,actor,monster,random));
            }
            return ApplyControls(rewards.ToImmutable(),monster.Level,run.PartyMemberCount);
        }
        else
        {
            // Production preparation requires the native parameter sections.
            // The former 35%/8% branch is retained only for synthetic Parse
            // fixtures so old compatibility tests cannot silently re-enable a
            // custom probability policy in a real listener.
            if(!snapshot.LegacyCompatibility)return [];
            ulong trigger=random.Next(100);
            if(trigger<35)
            {
                if(noGold)return [];
                long percent=100+checked((int)random.Next(checked((ulong)(gold.Variance*2+1))))-gold.Variance;
                uint amount=checked((uint)Math.Max(1,(long)gold.Amount*percent/100));
                return [new(amount)];
            }
            if(trigger>=43||noItems)return [];
        }
        uint roll=checked((uint)random.Next(1000000));
        int rarity=0;while(rarity<snapshot.Rarity.Length && roll>=snapshot.Rarity[rarity])rarity++;
        if(rarity>=snapshot.Rarity.Length || !snapshot.Pools.TryGetValue((monster.Level,rarity,2),out var legacyPool) || legacyPool.IsEmpty)return [];
        ulong legacyTotal=0;foreach(var row in legacyPool)legacyTotal=checked(legacyTotal+row.CreationWeight);
        ulong legacyWeighted=random.Next(legacyTotal);
        foreach(var row in legacyPool)
        {
            if(legacyWeighted<row.CreationWeight)
                return row.Template is {} template
                    ?[new(0,template,checked((uint)random.Next(999999998)+1),template.MaximumDurability)]:[];
            legacyWeighted-=row.CreationWeight;
        }
        throw new InvalidDataException("Prepared equipment weights are inconsistent");
    }

    internal sealed class StableDraw
    {
        private readonly byte[] _seed;private uint _counter;
        public StableDraw(uint seed,Guid run,ushort actor,LocalDungeonMonster monster,string hash)
        {
            Span<byte> input=stackalloc byte[60];
            BinaryPrimitives.WriteUInt32LittleEndian(input,seed);run.TryWriteBytes(input[4..20]);
            BinaryPrimitives.WriteUInt16LittleEndian(input[20..],actor);
            BinaryPrimitives.WriteUInt32LittleEndian(input[22..],monster.Code);
            input[26]=monster.Level;input[27]=monster.Type;Convert.FromHexString(hash).CopyTo(input[28..]);
            _seed=SHA256.HashData(input);
        }
        public ulong Next(ulong upper)
        {
            if(upper==0)throw new InvalidDataException("Drop sampling range is empty");
            ulong threshold=unchecked(0UL-upper)%upper;
            Span<byte> input=stackalloc byte[36];_seed.CopyTo(input);
            for(int attempt=0;attempt<16;attempt++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(input[32..],_counter++);
                ulong sample=BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(input));
                if(sample>=threshold)return sample%upper;
            }
            throw new InvalidDataException("Drop sampling exhausted its bounded rejection attempts");
        }
    }
    private static ImmutableArray<LocalDungeonDefinition> Definitions(IEnumerable<LocalDungeonDefinition> definitions)
    {
        var rows=definitions.Take(MaximumDefinitions+1).OrderBy(d=>d.Id).ThenBy(d=>d.MazeIndex).ToImmutableArray();
        if(rows.IsEmpty || rows.Length>MaximumDefinitions || rows.Select(d=>(d.Id,d.MazeIndex,d.ResourceVariant)).Distinct().Count()!=rows.Length)
            throw new InvalidDataException("Drop definition identities or preparation capacity are invalid");
        if(rows.Any(row=>row.ResourceVariant!=0&&row.Id!=LocalWisdomRules.Dungeon&&!LocalRubyCurse.Supported(row.Id)))
            throw new InvalidDataException("Only prepared Wisdom maps use a same-maze resource variant");
        foreach(var row in rows)
            if(!HashValid(row.ResourceHash))throw new InvalidDataException("Drop definition resource identity is absent");
        return rows;
    }
    private static ImmutableArray<byte> Levels(ImmutableArray<LocalDungeonDefinition> definitions,bool isClient110=false)
    {
        var levels=definitions.SelectMany(d=>LocalDungeonNavigation.OrderedRooms(d)).SelectMany(room=>room.Monsters)
            .Select(monster=>monster.Level).Distinct().Order().ToImmutableArray();
        if(isClient110)
        {
            if(levels.IsEmpty || levels.Any(level=>level<MinimumPoolLevel||level>200))
                throw new InvalidDataException("The finite compatibility pool requires explicit expansion for this monster level");
            return levels;
        }
        // Prepared farming dungeons place level135 actors. The resource window is35 down /
        // 3 up and therefore includes grade100 equipment; do not clamp actors
        // to the player's cap or invent a different equipment pool.
        if(levels.IsEmpty || levels.Any(level=>level<MinimumPoolLevel||level>MaximumPoolLevel&&level is not (134 or 135)))
            throw new InvalidDataException("The finite compatibility pool requires explicit expansion for this monster level");
        if(definitions.Any(d=>d.BasisLevel<134&&!LocalFarmingDungeonRules.Supported(d.Id)
            &&!(d.Id==LocalWisdomRules.Dungeon&&d.EntryTicketCount>0&&d.HellDungeon&&d.DisableClearReward)
            &&!LocalRubyCurse.Supported(d.Id)
            &&LocalDungeonNavigation.OrderedRooms(d).Any(r=>r.Monsters.Any(m=>m.Level==135))))
            throw new InvalidDataException("Level135 ground rewards require a prepared farming dungeon");
        if(definitions.Any(d=>d.BasisLevel<134&&!LocalStormLaneRules.Supported(d.Id)&&!LocalRubyCurse.Supported(d.Id)
            &&LocalDungeonNavigation.OrderedRooms(d).Any(r=>r.Monsters.Any(m=>m.Level==134))))
            throw new InvalidDataException("Level134 ground rewards require a prepared Storm Lane dungeon");
        return levels;
    }
    private static bool HashValid(string hash)=>hash is {Length:64} && hash.All(Uri.IsHexDigit);
    private static int[] Integers(string text,string tag)
    {
        string body=LocalGameplayResourceText.Section(text,tag);
        if(string.IsNullOrWhiteSpace(body))throw new InvalidDataException("Drop table declaration is missing: "+tag);
        return LocalGameplayResourceText.Integers(body).ToArray();
    }
    private static int Scalar(string text,string tag)
    {
        int[] values=Integers(text,tag);
        return values.Length==1?values[0]:throw new InvalidDataException("Drop scalar has extra values: "+tag);
    }

    // Level 22 uses grade15..<25, minimum<=24. These 90 grade24 candidates
    // complete that window and retain unsupported-instance weights. Earlier
    // levels keep their existing candidates; all IDs are revalidated at startup.
    private static readonly ImmutableHashSet<uint> Level22EquipmentIds=
    [
        10061,12060,14060,16052,18053,20064,22062,24064,
        27052,27510,27651,27951,28228,29054,29651,29952,
        30227,31053,31351,31650,31951,32250,33027,33327,
        33627,33928,34255,37038,37336,37636,39353,100050626,
        100060505,100070472,100080442,100090316,100100538,100110492,100120465,100130434,
        100140311,100300544,100312238,100322107,101000599,101010756,101020568,101030637,
        101040425,102000454,102010518,102020424,102030428,102040489,104000490,104010476,
        104020474,104030478,104040494,106000381,106010410,106020472,106030505,106040385,
        108000407,108010377,108020359,108030411,108040365,109000414,109010381,109030273,
        109040094,109040252,114000061,114000077,114010047,114010063,114020051,114020081,
        114030049,114030081,116000061,116000086,116010051,116010081,116020051,116020081,
        116030080,116030110,
    ];
    // Level 21 uses the complete ground window grade14..<24, minimum<=23.
    // These 65 additional source IDs retain their original unsupported-instance weights.
    // They enter only level21 and higher: the inherited level3..20
    // compatibility pool keeps its original candidates and probability distribution.
    // Matching list/equipment.lst SHA256: 2FABE43CCE9DB87902C877F1502051D6B5178847E25033BC64F6A3D6BF723BA6.
    private static readonly ImmutableHashSet<uint> Level21EquipmentIds=
    [
        100050231,100060158,100070184,100080167,100090100,100100162,100110147,100120178,
        100130160,100140096,100150151,100160111,100170168,100180148,100190081,100200130,
        100210133,100220161,100230149,100240084,100250136,100260139,100270160,100280134,
        100290091,100310582,100310841,100320650,101000245,101010374,101020304,101030260,
        101040192,102000212,102010267,102020199,102030224,102040174,104000205,104010185,
        104020188,104030190,104040202,106000139,106010173,106020136,106030175,106040147,
        108000149,108010136,108020132,108030130,108040151,109000152,109010142,109030044,
        109040034,114000043,114010028,114020033,114030033,116000045,116010035,116020035,
        116030064,
    ];
    // Explicit local finite compatibility pool, selected from matching source
    // metadata and revalidated against every current candidate definition.
    // C54B5AE9...8348 resource export: grade1..<21, minimum<=20, rarity0..3,
    // creation>0. Only IDs are retained. Every current script is revalidated.
    // This legacy level3..20 policy remains unchanged when higher levels prepare.
    private static readonly uint[] CompatibilityEquipmentIds=
    [
        10058,10059,10400,10401,10402,10403,10405,10407,10411,10412,
        10444,10449,10450,10843,10848,10849,11243,11248,11249,11600,
        11602,12057,12058,12400,12401,12402,12403,12405,12407,12411,
        12412,12444,12449,12450,12843,12848,12849,13243,13248,13249,
        13600,13602,14056,14057,14400,14401,14402,14403,14405,14407,
        14411,14412,14444,14449,14450,14843,14848,14849,15243,15248,
        15249,15600,15602,16044,16049,16050,16400,16401,16402,16403,
        16405,16407,16411,16412,16444,16449,16450,16843,16848,16849,
        17244,17248,17249,17600,17603,18050,18051,18400,18401,18402,
        18403,18405,18407,18411,18412,18444,18450,18451,18843,18849,
        18850,19244,19249,19250,19600,19603,20001,20002,20007,20008,
        20054,20058,20059,20061,20062,22001,22002,22004,22006,22051,
        22056,22057,22059,22060,24001,24002,24006,24007,24051,24053,
        24058,24059,24061,24062,27046,27049,27050,27301,27302,27307,
        27308,27344,27500,27504,27505,27601,27602,27607,27608,27610,
        27611,27648,27649,27800,27945,27948,27949,28200,28226,29047,
        29051,29052,29346,29644,29648,29649,29901,29902,29904,29907,
        29908,29910,29911,29944,29949,29950,30200,30225,31002,31050,
        31051,31302,31303,31307,31308,31310,31311,31344,31348,31349,
        31644,31647,31648,31948,31949,32247,32248,33010,33011,33024,
        33310,33311,33324,33601,33602,33603,33604,33605,33608,33609,
        33610,33611,33624,33911,33912,33925,34200,34201,35002,35003,
        35004,35005,35006,35007,35008,35009,35010,35308,35309,35608,
        35609,35908,35909,36208,36209,37003,37004,37005,37007,37008,
        37010,37011,37013,37014,37037,37311,37312,37335,37611,37612,
        37635,39350,39351,100050243,100050624,100050625,100060156,100060157,100060503,100060504,
        100070196,100070470,100070471,100080179,100080440,100080441,100090112,100100174,100100536,100100537,
        100110145,100110146,100110490,100110491,100120190,100120463,100120464,100130172,100130432,100130433,
        100140108,100150163,100160109,100160110,100170180,100180160,100190093,100200142,100210131,100210132,
        100220173,100230161,100240096,100250148,100260137,100260138,100270172,100280146,100290103,100300542,
        100300543,100310580,100310581,100310839,100310840,100312236,100312237,100320648,100320649,100322105,
        100322106,101000264,101000538,101000597,101000598,101010372,101010373,101010698,101010754,101010755,
        101020323,101020502,101020566,101020567,101030286,101030476,101030479,101030635,101030636,101040160,
        101040161,101040191,101040376,102000231,102000372,102000452,102000453,102010286,102010438,102010516,
        102010517,102020218,102020341,102020422,102020423,102030192,102030193,102030223,102030373,102040172,
        102040173,102040409,102040487,102040488,104000224,104000391,104000488,104000489,104010183,104010184,
        104010373,104010474,104010475,104020207,104020375,104020472,104020473,104030209,104030377,104030476,
        104030477,104040221,104040391,104040492,104040493,106000158,106000329,106000379,106000380,106010192,
        106010357,106010408,106010409,106020134,106020135,106020421,106020470,106020471,106030194,106030454,
        106030504,106040039,106040107,106040108,106040109,106040110,106040111,106040112,106040145,106040146,
        106040337,106040338,108000147,108000148,108000356,108000358,108000405,108000406,108010162,108010326,
        108010375,108010376,108020151,108020306,108020357,108020358,108030156,108030361,108030409,108030410,
        108040170,108040318,108040363,108040364,109000150,109000151,109000305,109000412,109000413,109010168,
        109010292,109010379,109010380,109030063,109030191,109030271,109030272,109040005,109040006,109040019,
        109040020,109040033,109040199,114000002,114000003,114000004,114000005,114000006,114000020,114000023,
        114000025,114000026,114000041,114000042,114000059,114000060,114000075,114000076,114010000,114010014,
        114010045,114010046,114010061,114010062,114010074,114010093,114010094,114020000,114020001,114020016,
        114020017,114020032,114020050,114020080,114030000,114030001,114030016,114030017,114030032,114030048,
        114030080,116000001,116000002,116000003,116000004,116000006,116000008,116000009,116000010,116000012,
        116000013,116000028,116000029,116000044,116000060,116000084,116010002,116010003,116010018,116010019,
        116010034,116010050,116010080,116020002,116020003,116020018,116020019,116020034,116020050,116020080,
        116030000,116030032,116030033,116030048,116030063,116030079,116030109,400050187,400050188,400050189,
        400050190,400050191,400050192,400050193,400050194,400070174,400070175,400070176,400070177,400070178,
        400070179,400070180,400070181,400080184,400080185,400080186,400080187,400080188,400080189,400080190,
        400080191,400090160,400090161,400090162,400090163,400090164,400090165,400090166,400090167,400100179,
        400100180,400100181,400100182,400100183,400100184,400100185,400100186,400120169,400120170,400120171,
        400120172,400120173,400120174,400120175,400120176,400130181,400130182,400130183,400130184,400130185,
        400130186,400130187,400130188,400140158,400140159,400140160,400140161,400140162,400140163,400140164,
        400140165,400150176,400150177,400150178,400150179,400150180,400150181,400150182,400150183,400170168,
        400170169,400170170,400170171,400170172,400170173,400170174,400170175,400180181,400180182,400180183,
        400180184,400180185,400180186,400180187,400180188,400190158,400190159,400190160,400190161,400190162,
        400190163,400190164,400190165,400200176,400200177,400200178,400200179,400200180,400200181,400200182,
        400200183,400220168,400220169,400220170,400220171,400220172,400220173,400220174,400220175,400230179,
        400230180,400230181,400230182,400230183,400230184,400230185,400230186,400240158,400240159,400240160,
        400240161,400240162,400240163,400240164,400240165,400250182,400250183,400250184,400250185,400250186,
        400250187,400250188,400250189,400270172,400270173,400270174,400270175,400270176,400270177,400270178,
        400270179,400280186,400280187,400280188,400280189,400280190,400280191,400280192,400280193,400290164,
        400290165,400290166,400290167,400290168,400290169,400290170,400290171,401000103,401000104,401000105,
        401000107,401000108,401000110,401000111,401020094,401020095,401020096,401020098,401020099,401020101,
        401020102,401030104,401030105,401040092,401040093,401040094,401040096,401040097,402000090,402000091,
        402000092,402000094,402000095,402000097,402000098,402010091,402010092,402010093,402010095,402010096,
        402010098,402010099,402020091,402020092,402020093,402020095,402020096,402020098,402020099,402030088,
        402030089,402030090,402030092,402030093,404000090,404000091,404000093,404000094,404000096,404000097,
        404010090,404020086,404020087,404020088,404020090,404020091,404020093,404020094,404030090,404030091,
        404030092,404030094,404030095,404030097,404030098,404040088,404040089,404040090,404040092,404040093,
        404040095,404040096,406000083,406000084,406000085,406000087,406000088,406000090,406000091,406010081,
        406010082,406010083,406010085,406010086,406010088,406010089,406030092,406030093,406030094,406030096,
        406030097,406030099,406030100,408010086,408010087,408010088,408010090,408010091,408010093,408010094,
        408020082,408020083,408020084,408020086,408020087,408020089,408020090,408030086,408030087,408030088,
        408030090,408030091,408030093,408030094,408040087,408040088,408040089,408040091,408040092,408040094,
        408040095,409010086,409010087,409010088,409010090,409010091,409010093,409010094,409030060,409030061,
        409030062,409030064,409030065,409030067,409030068,409040103,409040104,409040105,409040107,409040108,
        414010091,414010092,414010093,414010095,414010096,414020075,414020076,414020077,414020079,414020080,
        414030065,414030066,414030067,414030069,414030070,416010054,416010055,416010056,416010058,416010059,
        416020054,416020055,416020056,416020058,416020059,416030054,416030055,416030056,416030058,416030059,
    ];
    // The matching full export covers grade1..102/minimum<=102 and all source
    // rarity/creation weights, sufficient for ground levels23..100. Keep the
    // original level3..22 pool membership even where newly exported IDs would
    // otherwise fit a lower-level window. No runtime full-index scan is needed.
    private static readonly ImmutableHashSet<uint> ExtendedEquipmentIds=LocalDungeonPaidCardEquipmentIds.Values
        .Except(CompatibilityEquipmentIds).Except(Level21EquipmentIds).Except(Level22EquipmentIds).ToImmutableHashSet();
}

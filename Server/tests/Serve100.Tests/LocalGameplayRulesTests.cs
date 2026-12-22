using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalGameplayRulesTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Gameplay identical skill settings use a version fence without loading assets and stale versions fall back safely",SkillSettingsReadScope);
        foreach(var test in QuestMaterialCases())yield return test;
        yield return("Gameplay implicit active skill execution metadata preserves priest253 purchase refunds and strict type validation",ImplicitActiveSkill);
        yield return("Gameplay skill batch final prerequisites refunds free grants and explicit unsupported modes",Skills);
        yield return("Gameplay thief122 empty prerequisite placeholder retains both native prerequisites and job guards",RepeatedSkillPrerequisites);
        foreach(var test in TpSkillCases())yield return test;
        foreach(var test in SkillResetCases())yield return test;
        foreach(var test in AutomaticAwakeningCases())yield return test;
        foreach(var test in ClassReplacementSkillCases())yield return test;
        yield return("Gameplay class replacement resource range prices and independent native777 wire",ClassReplacementResource);
        yield return("Gameplay class ticket preserves all awakening stages and independent skill pages",ClassTicketStages);
        yield return("Gameplay advancement skills use native branch stage caps and preserve free grants",AdvancementSkills);
        yield return("Gameplay learned active skill slots move through display trees without changing levels or SP",SkillSlots);
        yield return("Gameplay skill command lock preserves ranks slots resets and independent duel builds",SkillCommandLockRules);
        yield return("Gameplay skill additional data C1904/N2079 validates persists and round-trips 20-byte toggle payload",SkillAdditionalDataRules);
        yield return("Gameplay accumulated EXP awards per-level SP and fatigue UTC8 six oclock boundary",Progression);
        yield return("Gameplay experience event validates rates and preserves zero final rounding and native caps",ExperienceEvent);
        yield return("Gameplay independent skill and quest native wire boundaries and clearflag compression",Wire);
        yield return("Gameplay typed PVF synthetic skill quest EXP potion cores and unsupported resource shapes",Resources);
        yield return("Gameplay authoritative quest evidence deduplicates and client increments never create kills",QuestEvidence);
        yield return("Gameplay NPC range3162 closed bounds current NPC qualification frozen proof and unsupported shapes",QuestNpcRangeRules);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Gameplay automatic awakening MySQL recovery rollback owner fence reconnect and atomic page switch",()=>AutomaticAwakeningStorage(true));
        yield return("Gameplay automatic awakening actual PVF BloodRiven discount automatic ranks contract and reset",AutomaticAwakeningActual);
        foreach(var test in QuestMaterialMySqlCases())yield return test;
        yield return("Gameplay actual PVF implicit active DoomCrush priest253 learns thirteen ranks with contract",ImplicitActiveActual);
        yield return("Gameplay class replacement shared transaction disposal rollback payment retry and replacement owner restore",ClassReplacementTransaction);
        yield return("Gameplay class ticket atomic item debit rollback retry owner and reconnect",ClassTicketTransaction);
        yield return("Gameplay first class change atomic branch grants stats rollback replay and owner fence",ClassChangeTransaction);
        yield return("Gameplay awakening three stages MySQL rollback grants discount cascade replay and reconnect",AwakeningTransaction);
        yield return("Gameplay learned skill slot MySQL disposal SQL rollback and replacement owner restore one set",SkillSlotTransaction);
        yield return("Gameplay dungeon skill slots allow loaded owner and reject loading recovery death training and reset",DungeonSkillSlotGuards);
        yield return("Gameplay skill command lock MySQL rollback repeat unlock cold restore and stale owner",SkillCommandLockTransaction);
        yield return("Gameplay old-character initialize once MySQL reconnect retains level stats and exact SP",Initialization);
        yield return("Gameplay ordinary town selection restores stranded zero HP once for equipment crafting",TownHealthRecovery);
        yield return("Gameplay quest material reward EXP share MySQL commit receipt and bounded awakening rule",()=>QuestTransaction(1));
        yield return("Gameplay tenfold quest EXP keeps rollback and frozen claim replay without rewarding twice",()=>QuestTransaction(10));
        yield return("Gameplay readonly quest callbacks preserve MySQL facts and range completion survives reconnect",QuestReadOnlyCallbacks);
        yield return("Gameplay NPC range3162 early33 then35 saves once leaves reconnects and unlocks3163 after one reward",QuestNpcRangeLifecycle);
        yield return("Gameplay NPC range3162 accept33 and position MySQL disposal prepare and definite commit failures preserve all facts",QuestNpcRangeTransactions);
        yield return("Gameplay NPC range3162 missing NPC forged zero stale hash and invalid scene owner refuse durable changes",QuestNpcRangeRefusals);
    }
    internal sealed class SkillsCatalog : ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==0&&id is 10 or 11 or 12
            ?new(id,true,1,0,[5],[],[],[],[],[10,20],id==11?[new(10,1)]:[],id==12?(byte)1:(byte)0,"HASH",id!=12):null;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[new(12,1,0)];
    }
    internal sealed class ProgressionCatalog(byte maxLevel = LocalProgressionRules.MaximumLevel) : ILocalProgressionCatalog
    {
        public byte EffectiveMaxLevel => maxLevel;
        public long ThresholdForNext(byte level)=>level*100;
        public ushort SkillPointsAtLevel(byte level)=>(ushort)(level==1?13:level*2);
        public LocalCharacterStats Growth(byte job,byte level,byte grow,LocalCharacterStats saved)=>saved with {Values=saved.Values.SetItem("hp_max",1000+level)};
    }
    internal sealed class SlotSkillsCatalog : ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>job!=0?null:id switch
        {
            10 or 11 or 12=>new(id,id!=12,1,0,[5],[],[],[],[],[10],[],0,"SYNTHETIC"),
            282=>new(id,true,15,2,[60],[50,0,0,0,0,50],[5],[],[],[20],[],0,"SYNTHETIC"),
            _=>null
        };
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[new(10,2,8),new(11,1,2),new(12,1,102)];
    }
    private sealed class DefinitionSkillsCatalog(params LocalSkillDefinition[] definitions) : ILocalSkillCatalog
    {
        public LocalSkillDefinition? Get(byte job,ushort id)=>job==0?definitions.SingleOrDefault(d=>d.Id==id):null;
        public ImmutableArray<LocalLearnedSkill> Initial(byte job)=>[];
    }
    internal static void SkillError(ushort code,Action action)
    {
        try{action();}catch(LocalSkillRuleException ex){Check.Equal(code,ex.Code);return;}
        throw new InvalidOperationException("Expected skill error "+code);
    }
    private static LocalGameplayProfile SlotProfile()=>Profile() with {Skills=new SlotSkillsCatalog().Initial(0)};
    private static LocalGameplayProfile Profile(ushort sp=100)=>new([new(12,1,0)],new(0,sp,0,0,156,156,0,100,100),LocalQuestState.Empty,true);
    private static Task Skills()
    {
        var catalog=new SkillsCatalog();var profile=Profile();
        var plan=LocalSkillsRules.Train(0,10,profile,new(0,0,[new(11,1,false),new(10,1,false)]),catalog);
        Check.Equal((ushort)80,plan.Sp);Check.Equal((ushort)100,profile.Progression.Sp);Check.Equal(3,plan.Skills.Length);
        foreach(byte tree in new byte[]{1,255})
        {
            var alias=LocalSkillsRules.Train(0,10,profile,new(tree,0,[new(11,1,false),new(10,1,false)]),catalog);
            Check.True(alias.Skills.SequenceEqual(new LocalLearnedSkill[]{new(10,1,2),new(11,1,1),new(12,1,0)}));
            Check.Equal((ushort)80,alias.Sp);Check.Equal(tree,alias.Tree);
        }
        var learned=profile with {Skills=plan.Skills,Progression=profile.Progression with {Sp=plan.Sp}};
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.Train(0,10,learned,new(0,0,[new(10,1,true)]),catalog));
        var refund=LocalSkillsRules.Train(0,10,learned,new(255,0,[new(10,1,true),new(11,1,true)]),catalog);Check.Equal((ushort)100,refund.Sp);Check.Equal(1,refund.Skills.Length);
        var automatic=LocalSkillsRules.Train(0,10,profile,new(0,1,[new(11,1,false),new(10,1,false)]),catalog);
        Check.Equal((byte)1,automatic.Mode);Check.Equal(plan.Sp,automatic.Sp);Check.True(plan.Skills.SequenceEqual(automatic.Skills));
        foreach(var request in new[]{new LocalSkillTrainingRequest(2,0,[new(10,1,false)]),new(0,3,[new(10,1,false)]),new(0,2,[new(10,1,false)]),new(0,0,[new(12,1,true)]),new(0,0,[new(10,1,false),new(10,1,false)])})
            Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.Train(0,10,profile,request,catalog));
        SkillError(217,()=>LocalSkillsRules.Train(0,10,profile,new(0,0,[new(10,6,false)]),catalog));
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.Train(0,10,Profile(0),new(0,0,[new(10,1,false)]),catalog));
        var swapped=LocalSkillsRules.SwapSlots(0,learned,0,0,5,catalog);Check.Equal((ushort)5,swapped.Single(s=>s.Id==12).Slot);
        return Task.CompletedTask;
    }
    private static Task SkillSlots()
    {
        var catalog=new SlotSkillsCatalog();var profile=SlotProfile();
        foreach(byte tree in new byte[]{0,1,255})
        foreach(byte destination in new byte[]{12,13,14,254})
        {
            var moved=LocalSkillsRules.SwapSlots(0,profile,tree,8,destination,catalog);
            Check.True(moved.SequenceEqual(new LocalLearnedSkill[]{new(10,2,destination),new(11,1,2),new(12,1,102)}));
            var returned=LocalSkillsRules.SwapSlots(0,profile with {Skills=moved},tree,destination,5,catalog);
            Check.True(returned.SequenceEqual(new LocalLearnedSkill[]{new(10,2,5),new(11,1,2),new(12,1,102)}));
        }
        var swapped=LocalSkillsRules.SwapSlots(0,profile,1,8,2,catalog);
        Check.True(swapped.SequenceEqual(new LocalLearnedSkill[]{new(10,2,2),new(11,1,8),new(12,1,102)}));
        // Endpoints describe the current one saved collection. A replay cannot
        // move the skill again after the source became empty.
        var removed=profile with {Skills=LocalSkillsRules.SwapSlots(0,profile,0,8,14,catalog)};
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.SwapSlots(0,removed,0,8,14,catalog));
        foreach(var move in new (byte Tree,byte Source,byte Destination)[]{(2,8,14),(254,8,14),(0,8,8),(0,255,8),(0,8,255),
            (0,3,14),(0,102,3),(0,8,102),(0,102,12),(0,102,13)})
            Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.SwapSlots(0,profile,move.Tree,move.Source,move.Destination,catalog));
        foreach(byte shortcut in new byte[]{12,13})
        {
            var saved=profile with {Skills=profile.Skills.Select(s=>s.Id==10?s with {Slot=shortcut}:s).ToImmutableArray()};
            var exchanged=LocalSkillsRules.SwapSlots(0,saved,0,shortcut,2,catalog);
            Check.True(exchanged.SequenceEqual(new LocalLearnedSkill[]{new(10,2,2),new(11,1,shortcut),new(12,1,102)}));
        }
        foreach(var context in new (int Index,byte Mode)[]{(-2,0),(0,0),(int.MaxValue,0),(-1,1),(-1,2),(-1,255)})
            Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.SwapSlots(0,profile,0,8,14,catalog,context.Index,context.Mode));
        Check.Throws<LocalSkillRuleException>(()=>LocalSkillsRules.SwapSlots(0,profile with {Initialized=false},0,8,14,catalog));
        Check.True(profile.Skills.SequenceEqual(new LocalLearnedSkill[]{new(10,2,8),new(11,1,2),new(12,1,102)}));
        Check.Equal((ushort)100,profile.Progression.Sp);Check.Equal((ushort)0,profile.Progression.Tp);
        return Task.CompletedTask;
    }
    private static Task Progression()
    {
        var stats=new LocalCharacterStats(ImmutableDictionary<string,long>.Empty.Add("hp_max",1000));
        var change=LocalProgressionRules.AddExperience(0,1,stats,Profile().Progression,250,new ProgressionCatalog());
        Check.Equal((byte)3,change.Level);Check.Equal((ushort)110,change.Progression.Sp);Check.Equal(250UL,change.Progression.Experience);Check.Equal(1003L,change.Stats.Get("hp_max"));
        var before=new DateTimeOffset(2026,10,10,21,59,59,TimeSpan.Zero);var after=before.AddSeconds(1);
        Check.Equal(20261010L,LocalProgressionRules.DayKey(before));Check.Equal(20261011L,LocalProgressionRules.DayKey(after));
        var exhausted=Profile().Progression with {Fatigue=0,FatigueDay=20261010};
        Check.Throws<InvalidDataException>(()=>LocalProgressionRules.ChargeFatigue(exhausted,before,true));
        Check.Equal((ushort)155,LocalProgressionRules.ChargeFatigue(exhausted,after,true).Fatigue);
        Check.Equal((ushort)0,LocalProgressionRules.ChargeFatigue(exhausted,before,false).Fatigue);
        Check.True(ReferenceEquals(exhausted,LocalProgressionRules.ChargeFatigue(exhausted,after,true,true)));
        Check.Equal((ushort)148,LocalProgressionRules.ChargeFatigue(exhausted,after,true,cost:8).Fatigue);
        Check.Equal((ushort)0,LocalProgressionRules.ChargeFatigue(exhausted with {Fatigue=1},before,true,cost:8).Fatigue);
        Check.Throws<InvalidDataException>(()=>LocalProgressionRules.ChargeFatigue(exhausted,before,true,cost:8));
        Check.Equal((ushort)0,LocalProgressionRules.ChargeFatigue(exhausted,before,true,cost:0).Fatigue);
        return Task.CompletedTask;
    }
    private static Task ExperienceEvent()
    {
        Check.Equal(1,new LocalExperienceEventPolicy().Multiplier);
        foreach(var row in new (int Rate,uint Base,uint Expected)[]{(1,0,0),(1,uint.MaxValue,uint.MaxValue),
            (10,0,0),(10,1,10),(10,429496729,4294967290),(10,429496730,uint.MaxValue),
            (100,0,0),(100,42949672,4294967200),(100,42949673,uint.MaxValue)})
        {var policy=new LocalExperienceEventPolicy(row.Rate);Check.Equal(row.Rate,policy.Multiplier);Check.Equal(row.Expected,policy.Apply(row.Base));}
        foreach(int rate in new[]{int.MinValue,-1,0,101,int.MaxValue})Check.Throws<ArgumentOutOfRangeException>(()=>new LocalExperienceEventPolicy(rate));
        // Ordinary dungeon rounding happens before the event rate: 229 * 1.999
        // floors to 457, then tenfold becomes 4570, rather than rounding 4577.71.
        var levels=LocalDungeonExperienceCatalog.Parse("1 229");
        Check.Equal(4570U,new LocalExperienceEventPolicy(10).Apply(LocalDungeonExperienceCatalog.Reward(levels,1,1,0,1.999m)));
        var capped=Profile().Progression with {Experience=ulong.MaxValue-5};
        var change=LocalProgressionRules.AddExperience(0,LocalProgressionRules.MaximumLevel,new(ImmutableDictionary<string,long>.Empty),
            capped,10,new ProgressionCatalog());
        Check.Equal(ulong.MaxValue,change.Progression.Experience);Check.Equal(LocalProgressionRules.MaximumLevel,change.Level);
        Check.Equal(capped.Sp,change.Progression.Sp);return Task.CompletedTask;
    }
    private static Task Wire()
    {
        byte[] classChangeRaw=Convert.FromHexString("00112233445566778899AABBCC01");
        var classChange=LocalClassChangePackets.Read(classChangeRaw);Check.Equal((byte)1,classChange.Grow);Check.Bytes(classChangeRaw[..13],classChange.Opaque.ToArray());
        Check.Bytes([1],LocalClassChangePackets.Accepted());Check.Bytes([0,7,0],LocalClassChangePackets.Rejected());
        foreach(byte[] bad in new byte[][]{[],[1],classChangeRaw[..^1],[..classChangeRaw,0]})
            Check.Throws<ProtocolException>(()=>LocalClassChangePackets.Read(bad));
        var reset=LocalSkillsPackets.ReadReset([0,1]);Check.Equal((byte)0,reset.Tree);Check.Equal((byte)1,reset.Action);
        foreach(int length in new[]{0,1,3,6})Check.Throws<ProtocolException>(()=>LocalSkillsPackets.ReadReset(new byte[length]));
        Check.Equal((byte)3,LocalSkillsPackets.ReadReset([255,3]).Action);
        Check.Bytes([1,0,1],LocalSkillsPackets.ResetAccepted(0,true));Check.Bytes([1,1,0],LocalSkillsPackets.ResetAccepted(1,false));
        Check.Throws<ProtocolException>(()=>LocalSkillsPackets.ResetAccepted(255,false));
        var auto=LocalSkillsPackets.ReadTraining(Convert.FromHexString("00010A00000101"));Check.Equal((byte)1,auto.Mode);
        Check.Bytes(Convert.FromHexString("01000300000001010A00010001"),LocalSkillsPackets.TrainingAccepted(0,3,0,[new(1,10,1)],1));
        var parsed=LocalSkillsPackets.ReadTraining(Convert.FromHexString("00010A00000100AABBCCDD"));Check.Equal((ushort)10,parsed.Entries.Single().Id);Check.Equal(4,parsed.Suffix.Length);
        Check.Bytes(Convert.FromHexString("01006400000001000A00010000"),LocalSkillsPackets.TrainingAccepted(0,100,0,[new(0,10,1)]));
        Check.Equal((byte)1,LocalSkillsPackets.ReadTraining(Convert.FromHexString("01010A00000100AABBCCDD")).Tree);
        Check.Bytes(Convert.FromHexString("01016400000001000A00010000"),LocalSkillsPackets.TrainingAccepted(1,100,0,[new(0,10,1)]));
        Check.Bytes(Convert.FromHexString("1E0000000813120C086410001A060800100A1801120C086410001A060800100A1801"),LocalSkillsPackets.Skills(100,0,[new(0,10,1)]));
        Check.Throws<ProtocolException>(()=>LocalSkillsPackets.ReadTraining(Convert.FromHexString("00010A0000010000")));
        var slot=LocalSkillsPackets.ReadSlot(Convert.FromHexString("00080EFFFFFFFF00D4188AE0"));
        Check.Equal((byte)0,slot.Tree);Check.Equal((byte)8,slot.Source);Check.Equal((byte)14,slot.Destination);
        Check.Equal(-1,slot.ContextIndex);Check.Equal((byte)0,slot.Mode);Check.Equal(0xE08A18D4U,slot.Checksum);
        (byte tree,byte source,byte destination)=slot;Check.Equal((byte)0,tree);Check.Equal((byte)8,source);Check.Equal((byte)14,destination);
        foreach(int length in new[]{0,8,11,13})Check.Throws<ProtocolException>(()=>LocalSkillsPackets.ReadSlot(new byte[length]));
        // Complete semantic refusals survive parsing so the owning Game command
        // can return a normal failed ACK instead of closing the connection.
        foreach(string full in new[]{"02080EFFFFFFFF00D4188AE0","00FF0EFFFFFFFF00D4188AE0","000808FFFFFFFF00D4188AE0",
            "00080E0000000000D4188AE0","00080EFFFFFFFF02D4188AE0"})
        {
            byte[] body=Convert.FromHexString(full);var refused=LocalSkillsPackets.ReadSlot(body);
            Check.Equal(body[0],refused.Tree);Check.Equal(body[1],refused.Source);Check.Equal(body[2],refused.Destination);
            Check.Equal(BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(3)),refused.ContextIndex);Check.Equal(body[7],refused.Mode);
        }
        Check.Bytes([1,0,8,14],LocalSkillsPackets.SlotAccepted(0,8,14));
        Check.Bytes([0,7,0],LocalSkillsPackets.Rejected());Check.Bytes([0,217,0],LocalSkillsPackets.Rejected(217));
        Check.Equal((ushort)3145,LocalQuestsPackets.ReadId(Convert.FromHexString("1F00490C"),31));
        Check.Bytes(Convert.FromHexString("01490C0000000000"),LocalQuestsPackets.Accepted(3145,0));
        Check.Bytes(Convert.FromHexString("01490C002A000000000000"),LocalQuestsPackets.Completed(3145,42));
        Check.Throws<ProtocolException>(()=>LocalQuestsPackets.ReadComplete(new byte[9]));
        byte[] clear=Compression.Expand(LocalQuestsPackets.Cleared(ImmutableDictionary<ushort,byte>.Empty.Add(3145,1)));
        Check.Equal(30000U,BinaryPrimitives.ReadUInt32LittleEndian(clear));Check.Equal((byte)1,clear[3145+4]);Check.Equal(30004,clear.Length);
        return Task.CompletedTask;
    }
    private static string OrdinarySkill=>"[type]\n`[active]`\n[required level]\n1\n[maximum level]\n5\n[purchase cost]\n10 20\n[pre required skill]\n10 1\n";
    internal static string MeetNpc=>"[grade]\n`[normal]`\n[type]\n`[meet npc]`\n[sub type]\n-1\n[int data]\n100\n[/int data]\n[level]\n1 90\n[difficulty]\n`10`\n";
    private const string SyntheticPotion="[usable job]\n`[all]`\n[minimum level]\n6\n[stackable type]\n`[waste]` 4\n[item group name]\n`potion`\n[attach type]\n`[free]`\n[hp recovery]\n`+` 180 1000 `myself`\n";
    private static Task Resources()
    {
        var skill=LocalSkillCatalog.Parse(11,OrdinarySkill);Check.Equal(10,skill.Cost(1));Check.Equal(20,skill.Cost(3));Check.Equal((ushort)10,skill.Prerequisites.Single().Id);
        Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(11,OrdinarySkill.Replace("10 1","10 1 2")));
        const string initialPassive="[type]\n`[passive]`\n[maximum level]\n1\n[growtype maximum level]\n1 1 0 0 0 1\n[skill fitness growtype]\n0 1\n[purchase cost]\n0\n";
        Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(33,initialPassive));
        var granted=LocalSkillCatalog.Parse(33,initialPassive,1);Check.Equal(1,granted.RequiredLevel);Check.Equal(1,granted.Cap(1,0));Check.Equal(0,granted.Cost(1));Check.Equal((byte)1,granted.FreeLevel);Check.True(!granted.Active);
        Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(33,initialPassive+"[required level]\n",1));
        Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(33,initialPassive+"[required level]\n0\n",1));
        Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(33,initialPassive+"[required level]\n1 2\n",1));
        Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(33,initialPassive.Replace("[maximum level]\n1\n",""),1));
        Check.Throws<InvalidDataException>(()=>LocalSkillCatalog.Parse(33,initialPassive.Replace("[purchase cost]\n0\n",""),1));
        // Distinct synthetic IDs prove that explicit branch caps control ordinary
        // SP eligibility; neither fitness label acts as a purchase deny-list.
        const string branchSkill="[type]\n`[active]`\n[required level]\n15\n[required level range]\n2\n[maximum level]\n60\n[growtype maximum level]\n50 0 0 0 0 50\n[skill fitness growtype]\n5\n[skill fitness second growtype]\n2\n[purchase cost]\n20\n";
        var allowed=LocalSkillCatalog.Parse(40,branchSkill);
        var excluded=LocalSkillCatalog.Parse(41,branchSkill.Replace("50 0 0 0 0 50","0 0 0 0 0 50"));
        Check.True(allowed.Fitness.SequenceEqual(new[]{5}));Check.True(allowed.SecondFitness.SequenceEqual(new[]{2}));
        foreach(var boundary in new (byte Level,int Cap)[]{(14,0),(15,1),(16,1),(17,2)})Check.Equal(boundary.Cap,allowed.Cap(boundary.Level,0));
        Check.Equal(50,allowed.Cap(255,0));Check.Equal(0,excluded.Cap(90,0));Check.Equal(38,excluded.Cap(90,5));
        Check.Equal(20,allowed.Cost(1));Check.Equal(20,allowed.Cost(2));
        var branchCatalog=new DefinitionSkillsCatalog(allowed,excluded);var purchase=Profile() with {Skills=[]};
        foreach(var boundary in new (byte Level,byte Rank,ushort Sp)[]{(15,1,80),(16,1,80),(17,2,60)})
        {
            var plan=LocalSkillsRules.Train(0,boundary.Level,purchase,new(0,0,[new(40,boundary.Rank,false)]),branchCatalog);
            Check.True(plan.Skills.SequenceEqual(new LocalLearnedSkill[]{new(40,boundary.Rank,0)}));Check.Equal(boundary.Sp,plan.Sp);
        }
        foreach(var denied in new (byte Level,ushort Id,byte Rank)[]{(14,40,1),(16,40,2),(90,41,1)})
            SkillError(217,()=>LocalSkillsRules.Train(0,denied.Level,purchase,new(0,0,[new(denied.Id,denied.Rank,false)]),branchCatalog));
        SkillError(21,()=>LocalSkillsRules.Train(0,90,purchase,new(0,0,[new(42,1,false)]),branchCatalog));
        Check.True(purchase.Skills.IsEmpty);Check.Equal((ushort)100,purchase.Progression.Sp);Check.Equal((ushort)0,purchase.Progression.Tp);
        Check.Equal(13,LocalProgressionCatalog.ParseSkillPoints("[sp table]\n1 13\n2 4\n[/sp table]")[1]);
        Check.Throws<InvalidDataException>(()=>LocalProgressionCatalog.ParseSkillPoints("[sp table]\n1 13\n1 4\n[/sp table]"));
        Check.Equal(LocalQuestKind.MeetNpc,LocalQuestCatalog.Parse(100,MeetNpc).Kind);
        foreach(string invalid in new[]{"3","0 -1","-1 -1","3 0","3 7","3 -1 4"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(100,MeetNpc+"[dungeon info]\n"+invalid+"\n[/dungeon info]\n"));
        Check.Equal((uint)10,LocalQuestCatalog.Parse(100,MeetNpc+"[reward selection int data]\n10 1\n[/reward selection int data]\n").SelectionRewardRows[0].Item.Template);
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(100,MeetNpc.Replace("meet npc","pvp quest")));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(100,MeetNpc+"[account quest]\n"));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(100,MeetNpc+"[event]\n1\n"));
        Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(100,MeetNpc+"[expertjob level]\n1 2\n"));
        Check.True(LocalQuestCatalog.ExperiencePolicy(MeetNpc+"[attribute]\n`[not give exp quest]`\n").NoExperience);
        var q=LocalQuestCatalog.Parse(100,MeetNpc+"[pre required quest]\n1 2\n[/pre required quest]\n[pre required quest]\n3\n[/pre required quest]\n");Check.Equal(2,q.Required.Length);
        const string rewardRows="123 `[job]` 0 0 1 321 `[job]` 1 -1 2 456 3 789 `[job]` 0 1 4 0 0";
        string Reward(string rows)=>MeetNpc+"[reward type]\n`[item]`\n[reward int data]\n"+rows+"\n[/reward int data]\n";
        var jobRewards=LocalQuestCatalog.Parse(101,Reward(rewardRows));
        var character=new LocalCharacter(1,0,"REWARDS",0,1,1,0,new(ImmutableDictionary<string,long>.Empty),38,1,450,234,5,3,"HASH"){Gameplay=Profile()};
        Check.True(LocalQuestsRules.Rewards(character,jobRewards).SequenceEqual(new LocalQuestItemRequirement[]{new(123,1),new(456,3)}));
        var advanced=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {GrowType=0x21}}};
        Check.True(LocalQuestsRules.Rewards(advanced,jobRewards).SequenceEqual(new LocalQuestItemRequirement[]{new(456,3),new(789,4)}));
        Check.True(LocalQuestsRules.Rewards(advanced with {Job=1},jobRewards).SequenceEqual(new LocalQuestItemRequirement[]{new(321,2),new(456,3)}));
        // A bad unselected row cannot disappear through job filtering.
        foreach(string invalid in new[]{"321 `[job]` 16 -1 1","321 `[job]` 1 6 1","321 `[job]` 1 -1","321 `[unknown]` 1 -1 1","321 1 9","321 0","0 2000001","0 `[job]` 1 -1 0"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(101,Reward(invalid)));
        string table="[difficulty]\n`10` 100\n[/difficulty]\n[exp reward table]\n100 -1\n200 -1\n[/exp reward table]\n";
        foreach(string name in new[]{"green","grey","epic green","epic grey"})table+="["+name+" level penalty]\n10 20 50\n";
        var experienceTable=LocalQuestExperienceTable.Parse(table);
        Check.Equal(220U,experienceTable.Calculate(new(1,"10",false,false,false),1));
        Check.Equal(110U,experienceTable.Calculate(new(1,"10",false,false,false),11));
        Check.Equal(220U,experienceTable.Calculate(new(12,"10",false,true,false),1));
        Check.Equal(0U,experienceTable.Calculate(new(2,"10",false,false,true),2));
        Check.Throws<InvalidDataException>(()=>experienceTable.Calculate(new(2,"10",false,false,false),2));
        Check.Throws<InvalidDataException>(()=>experienceTable.Calculate(new(0,"10",false,false,false),1));
        // Ordinary recovery now also admits native subtype1, absent optional
        // group labels, instantaneous recovery and positive fractional amounts.
        foreach(string potion in new[]{SyntheticPotion,SyntheticPotion.Replace("hp recovery","mp recovery"),
            SyntheticPotion+"[mp recovery]\n`+` 150 1000 `myself`\n",
            SyntheticPotion.Replace("[waste]` 4","[waste]` 1"),SyntheticPotion.Replace("[item group name]\n`potion`\n",""),
            SyntheticPotion.Replace("`+` 180 1000","`+` 180 0"),SyntheticPotion.Replace("`+` 180 1000","`+` 1.5 1000")})
        {
            var parsed=LocalPvfItemTemplates.Parse(1107,false,potion,new string('A',64));
            Check.Equal(LocalItemKind.Stackable,parsed.Kind);Check.Equal((ushort)65,parsed.FirstBagSlot);Check.Equal((ushort)120,parsed.LastBagSlot);
            Check.Equal((byte)6,parsed.MinimumLevel);Check.Equal(ushort.MaxValue,parsed.UsableJobs);Check.Equal(uint.MaxValue,parsed.StackLimit);
            Check.Equal(ushort.MaxValue,parsed.WornSlot);Check.Equal((ushort)0,parsed.MaximumDurability);Check.Equal(new string('A',64),parsed.ResourceHash);
        }
        // Existing ordinary subtype-0 storage does not require potion fields.
        var ordinary=LocalPvfItemTemplates.Parse(123,false,"[usable job]\n`[all]`\n[stackable type]\n`[waste]` 0\n",new string('B',64));
        Check.Equal(LocalItemKind.Stackable,ordinary.Kind);Check.Equal((ushort)65,ordinary.FirstBagSlot);Check.Equal((ushort)120,ordinary.LastBagSlot);
        foreach(string invalid in new[]{SyntheticPotion.Replace("[waste]` 4","[material]` 4"),
            SyntheticPotion.Replace("[waste]` 4","[waste]` 5"),
            SyntheticPotion.Replace("`potion`","`scroll`"),
            SyntheticPotion.Replace("[free]","[trade]"),SyntheticPotion.Replace("[attach type]\n`[free]`\n",""),
            SyntheticPotion.Replace("[hp recovery]\n`+` 180 1000 `myself`\n",""),
            SyntheticPotion+"[mp recovery]\n",SyntheticPotion+"[mp recovery]\n`+` 0 1000 `myself`\n",
            SyntheticPotion+"[expiry]\n1\n",SyntheticPotion+"[contract]\n1\n",
            SyntheticPotion+"[required skill]\n1\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(1107,false,invalid,new string('A',64)));
        foreach(string recovery in new[]{"", "`-` 180 1000 `myself`", "`+` 0 1000 `myself`", "`+` -1 1000 `myself`",
            "`+` 180 -1 `myself`", "`+` 180 1000 `enemy`",
            "`+` 180 `myself`", "`+` 180 1000 `myself` 1"})
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(1107,false,
                SyntheticPotion.Replace("`+` 180 1000 `myself`",recovery),new string('A',64)));
        return Task.CompletedTask;
    }
    private static CommandContext Context(LocalAccountSnapshot account,LocalAssetsSnapshot? assets=null,LocalQuestAcceptReplay? replay=null)=>new(account.OwnerGuid,new(true,0,null,
        ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account)
            .SetItem(typeof(LocalAssetsSnapshot),assets??new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,account.Selected.Revision,[]))
            .SetItem(typeof(LocalQuestAcceptReplay),replay??LocalQuestAcceptReplay.Empty)));
    private static LocalGameplayOutcome Commit(CommandEffect effect)
    {
        using var prepared=effect.Prepared;var publication=prepared?.Success??effect;Check.True(prepared?.Commit() is null);return (LocalGameplayOutcome)publication.Outcome!;
    }
    private static async Task Initialization()
    {
        await using var seeded=await Seed("INIT",false);var account=seeded.Account;
        var highLevel=account.Selected! with {Level=80};
        using(var write=await seeded.Store.PrepareSaveAsync(account,account with {Selected=highLevel,Characters=[highLevel]},false,default)){write.Commit();account=write.Proposed;}
        var oldStats=account.Selected!.Stats;var assets=await seeded.Store.ReadAssetsAsync(account,default);
        var executor=new LocalSkillsExecutor(seeded.Store,new SkillsCatalog(),new ProgressionCatalog(),new FoundationExecutor(),()=>new DateTimeOffset(2026,10,11,0,0,0,TimeSpan.Zero));
        var outcome=Commit(await executor.ExecuteAsync(new LocalGameplayInitializeCommand(),Context(account,assets),default));
        Check.Equal(LocalGameplayStatus.Initialized,outcome.Result);Check.Equal((ushort)13,outcome.Account.Selected!.Gameplay.Progression.Sp);Check.Equal(account.Selected.Level,outcome.Account.Selected.Level);
        Check.True(oldStats.Values.All(p=>outcome.Account.Selected.Stats.Values[p.Key]==p.Value));Check.Equal(0UL,outcome.Account.Selected.Gameplay.Progression.Experience);
        long revision=outcome.Account.Selected.Revision;
        var again=await executor.ExecuteAsync(new LocalGameplayInitializeCommand(),Context(outcome.Account,outcome.Assets),default);Check.True(again.Prepared is null);Check.Equal(LocalGameplayStatus.Unchanged,((LocalGameplayOutcome)again.Outcome!).Result);
        await seeded.Store.ReleaseOwnerAsync(account.OwnerGuid,default);LocalAccountSnapshot reconnect;
        using(var write=await seeded.Store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();reconnect=write.Proposed;}
        Check.True(reconnect.Characters.Single().Gameplay.Initialized);Check.Equal((ushort)13,reconnect.Characters.Single().Gameplay.Progression.Sp);Check.Equal(revision,reconnect.Characters.Single().Revision);
    }
    private static async Task TownHealthRecovery()
    {
        var profile=Profile();
        profile=profile with {Progression=profile.Progression with {Hp=0,Mp=1}};
        await using var fixture=await Seed("TOWNHP",true,profile);
        var account=fixture.Account;
        var assets=await fixture.Store.ReadAssetsAsync(account,default);
        var executor=new LocalSkillsExecutor(fixture.Store,new SkillsCatalog(),new ProgressionCatalog(),new FoundationExecutor());
        var context=Context(account,assets);
        foreach(IModuleState blocker in new IModuleState[]{new LocalChannelState(LocalChannelKind.SpecialLobby),
            LocalDungeonState.Empty with {Phase=LocalDungeonPhase.Ready},
            new LocalTownRecovery(account.OwnerGuid,account.Epoch,account.Selected!.Id,Guid.NewGuid()){WeiyangChannel=true}})
        {
            var blocked=context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.Add(blocker.GetType(),blocker)}};
            var unchanged=Commit(await executor.ExecuteAsync(new LocalGameplayInitializeCommand(),blocked,default));
            Check.Equal(0u,unchanged.Account.Selected!.Gameplay.Progression.Hp);
        }
        var result=Commit(await executor.ExecuteAsync(new LocalGameplayInitializeCommand(),context,default));
        Check.Equal(LocalGameplayStatus.Initialized,result.Result);
        var saved=await fixture.Store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var expected=profile.Progression with {Hp=checked((uint)saved.Selected!.Stats.Get("hp_max")),Mp=checked((uint)saved.Selected.Stats.Get("mp_max"))};
        Check.Equal(expected,saved.Selected.Gameplay.Progression);
        Check.Equal(account.Selected!.Revision+1,saved.Selected.Revision);
        var replay=await executor.ExecuteAsync(new LocalGameplayInitializeCommand(),Context(saved,result.Assets),default);
        Check.True(replay.Prepared is null);
        using var admission=await fixture.Store.PrepareSaveAsync(saved,saved with {Phase=LocalEntryPhase.TownReady},false,default);
        admission.Commit();
        LocalEquipmentCraftRules.RequireTown(admission.Proposed);
    }
    private static async Task SkillSlotTransaction()
    {
        await using var seeded=await Seed("SLOTS",true,SlotProfile());var store=seeded.Store;var account=seeded.Account;
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var executor=new LocalSkillsExecutor(store,new SlotSkillsCatalog(),new ProgressionCatalog(),new FoundationExecutor());
        string initial=Facts();
        var abandoned=await executor.ExecuteAsync(new LocalSkillSlotCommand(0,8,12),Context(account,assets),default);
        Check.True(abandoned.Prepared is not null);
        using(abandoned.Prepared!)Check.Equal((ushort)12,((LocalGameplayOutcome)abandoned.Prepared!.Success.Outcome!).Account.Selected!.Gameplay.Skills.Single(s=>s.Id==10).Slot);
        Check.Equal(initial,Facts());Check.Equal((ushort)8,account.Selected!.Gameplay.Skills.Single(s=>s.Id==10).Slot);
        Sql("CREATE TRIGGER synthetic_slot_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW BEGIN IF NOT (NEW.gameplay_json <=> OLD.gameplay_json) THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic skill slot failure'; END IF; END;");
        var failed=await executor.ExecuteAsync(new LocalSkillSlotCommand(0,8,12),Context(account,assets),default);
        Check.True(failed.Prepared is null);var failure=(LocalGameplayOutcome)failed.Outcome!;
        Check.Equal(LocalGameplayStatus.PersistenceFailure,failure.Result);Check.True(failure.StateChanges.IsEmpty);Check.Equal(initial,Facts());
        Sql("DROP TRIGGER synthetic_slot_failure");
        var moved=Commit(await executor.ExecuteAsync(new LocalSkillSlotCommand(0,8,12),Context(account,assets),default));
        Check.Equal(LocalGameplayStatus.Slotted,moved.Result);account=moved.Account;assets=moved.Assets!;
        AssertSaved(12,2);Check.Equal((ushort)100,account.Selected!.Gameplay.Progression.Sp);
        var returned=Commit(await executor.ExecuteAsync(new LocalSkillSlotCommand(1,12,13),Context(account,assets),default));
        account=returned.Account;assets=returned.Assets!;AssertSaved(13,2);
        var stale=account;
        await store.ReleaseOwnerAsync(account.OwnerGuid,default);
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default)){select.Commit();account=select.Proposed;}
        assets=await store.ReadAssetsAsync(account,default);
        Check.True(account.Selected!.Gameplay.Skills.SequenceEqual(new LocalLearnedSkill[]{new(10,2,13),new(11,1,2),new(12,1,102)}));
        Check.Equal((ushort)100,account.Selected.Gameplay.Progression.Sp);Check.Equal((ushort)0,account.Selected.Gameplay.Progression.Tp);
        var swapped=Commit(await executor.ExecuteAsync(new LocalSkillSlotCommand(255,13,2),Context(account,assets),default));
        account=swapped.Account;assets=swapped.Assets!;AssertSaved(2,13);
        string committed=Facts();
        var oldOwner=await executor.ExecuteAsync(new LocalSkillSlotCommand(0,13,14),Context(stale,returned.Assets),default);
        Check.Equal(LocalGameplayStatus.LeaseLost,((LocalGameplayOutcome)oldOwner.Outcome!).Result);Check.True(oldOwner.Prepared is null);Check.Equal(committed,Facts());
        void Sql(string statement)
        {
            using var db=seeded.Open();
            using var command=db.CreateCommand();command.CommandText=statement;command.ExecuteNonQuery();
        }
        string Facts()
        {
            using var db=seeded.Open();
            using var command=db.CreateCommand();command.CommandText="SELECT revision,stats_json,gameplay_json,gold,coin,(SELECT r.receipts_json FROM local_character_receipts r WHERE r.character_id=local_entry_characters.id) FROM local_entry_characters";
            using var reader=command.ExecuteReader();Check.True(reader.Read());var facts=new object[reader.FieldCount];reader.GetValues(facts);return JsonSerializer.Serialize(facts);
        }
        void AssertSaved(ushort active,ushort other)
        {
            using var db=seeded.Open();
            using var command=db.CreateCommand();command.CommandText="SELECT gameplay_json FROM local_entry_characters";
            using var json=JsonDocument.Parse((byte[])command.ExecuteScalar()!);var rows=json.RootElement.GetProperty("Skills").EnumerateArray().ToArray();
            Check.Equal(3,rows.Length);
            foreach(var expected in new (ushort Id,byte Level,ushort Slot)[]{(10,2,active),(11,1,other),(12,1,102)})
            {
                var row=rows.Single(r=>r.GetProperty("Id").GetUInt16()==expected.Id);
                Check.Equal(expected.Level,row.GetProperty("Level").GetByte());Check.Equal(expected.Slot,row.GetProperty("Slot").GetUInt16());
            }
            Check.Equal((ushort)100,json.RootElement.GetProperty("Progression").GetProperty("Sp").GetUInt16());
            Check.Equal((ushort)0,json.RootElement.GetProperty("Progression").GetProperty("Tp").GetUInt16());
        }
    }
    internal sealed class QuestCatalog(params LocalQuestDefinition[] definitions) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id)=>definitions.SingleOrDefault(q=>q.Id==id);
        public ImmutableArray<LocalQuestDefinition> All=>definitions.ToImmutableArray();
        public uint Award {get;init;}=250;
        public uint ExperienceReward(LocalQuestDefinition quest,byte level)=>Award;
    }
    private static async Task QuestTransaction(int experienceMultiplier)
    {
        await using var seeded=await Seed("QUEST",true);var store=seeded.Store;var account=seeded.Account;
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var item=new LocalItemTemplate(123,LocalItemKind.Stackable,65,150,ushort.MaxValue,999,0,1,ushort.MaxValue,new string('A',64));
        var q=LocalQuestCatalog.Parse(100,MeetNpc.Replace("meet npc","seeking").Replace("100\n[/int data]","123 2\n[/int data]")+"[reward type]\n`[item]`\n[reward int data]\n123 `[job]` 0 0 1 321 `[job]` 1 -1 2\n[/reward int data]\n");
        uint expectedAward=experienceMultiplier==10?2500U:250U;byte expectedLevel=experienceMultiplier==10?(byte)26:(byte)3;
        ushort expectedSp=experienceMultiplier==10?(ushort)800:(ushort)110;
        var catalog=new QuestCatalog(q){Award=new LocalExperienceEventPolicy(experienceMultiplier).Apply(250)};var assets=await store.ReadAssetsAsync(account,default);
        var grant=LocalAssetsRules.PlanChange(account,assets,[],[new(item,2,new(0,0))],new());
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,grant,default)){write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        Guid original=assets.Items.Single().InstanceId;
        var executor=new LocalQuestsExecutor(store,catalog,new ProgressionCatalog(),id=>id==123?item:null,new FoundationExecutor());
        var accepted=Commit(await executor.ExecuteAsync(new LocalQuestAcceptCommand(100),Context(account,assets),default));account=accepted.Account;assets=accepted.Assets!;
        Check.Equal(LocalQuestReply.FullProjection,accepted.QuestReply);
        long acceptedRevision=account.Selected!.Revision;
        var acknowledged=Commit(await executor.ExecuteAsync(new LocalQuestAcceptCommand(100),Context(account,assets,accepted.QuestReplay),default));
        Check.Equal(LocalQuestReply.AckOnly,acknowledged.QuestReply);
        var acceptReplay=acknowledged.QuestReplay!;Check.True(acceptReplay.Current(account));Check.True(acceptReplay.SuppressedIds.Contains(100));
        Check.True(acknowledged.StateChanges.OfType<LocalQuestAcceptReplay>().Single().SuppressedIds.Contains(100));
        var suppressed=await executor.ExecuteAsync(new LocalQuestAcceptCommand(100),Context(account,assets,acceptReplay),default);
        Check.True(suppressed.Prepared is null);Check.Equal(LocalQuestReply.Suppressed,((LocalGameplayOutcome)suppressed.Outcome!).QuestReply);
        Check.Equal(acceptedRevision,((LocalGameplayOutcome)suppressed.Outcome!).Account.Selected!.Revision);
        Check.True(LocalItemRules.SameAssets(assets,((LocalGameplayOutcome)suppressed.Outcome!).Assets!));
        var effect=await executor.ExecuteAsync(new LocalQuestCompleteCommand(100),Context(account,assets,acceptReplay),default);Check.True(effect.Prepared is not null);
        using(effect.Prepared!)
        {
            var preview=(LocalGameplayOutcome)effect.Prepared!.Success.Outcome!;Check.Equal(expectedLevel,preview.Account.Selected!.Level);
            Check.Equal(expectedAward,preview.ExperienceAward);
            Check.True(!preview.QuestReplay!.SuppressedIds.Contains(100));
            Check.True(!preview.StateChanges.OfType<LocalQuestAcceptReplay>().Single().SuppressedIds.Contains(100));
        }
        // A discarded prepared completion cannot clear the live immutable replay
        // qualification: the next accept still consumes no reply or durable write.
        var afterDispose=await executor.ExecuteAsync(new LocalQuestAcceptCommand(100),Context(account,assets,acceptReplay),default);
        Check.Equal(LocalQuestReply.Suppressed,((LocalGameplayOutcome)afterDispose.Outcome!).QuestReply);
        var unchanged=await store.ReadAssetsAsync(account,default);Check.Equal(2U,unchanged.Items.Single().Count);Check.True(account.Selected!.Gameplay.Quests.Active.ContainsKey(100));
        using(var db=seeded.Open())
        {
            using var sql=db.CreateCommand();sql.CommandText="CREATE TRIGGER synthetic_quest_failure BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW BEGIN IF NOT (NEW.receipts_json <=> _binary '{}') THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic receipt failure'; END IF; END;";sql.ExecuteNonQuery();
        }
        var failed=await executor.ExecuteAsync(new LocalQuestCompleteCommand(100),Context(account,assets,acceptReplay),default);Check.Equal(LocalGameplayStatus.PersistenceFailure,((LocalGameplayOutcome)failed.Outcome!).Result);
        Check.True(((LocalGameplayOutcome)failed.Outcome!).StateChanges.IsEmpty);
        var afterFailureReplay=await executor.ExecuteAsync(new LocalQuestAcceptCommand(100),Context(account,assets,acceptReplay),default);
        Check.Equal(LocalQuestReply.Suppressed,((LocalGameplayOutcome)afterFailureReplay.Outcome!).QuestReply);
        var afterFailure=await store.ReadAssetsAsync(account,default);Check.Equal(assets.Revision,afterFailure.Revision);Check.Equal(2U,afterFailure.Items.Single().Count);Check.Equal(0,afterFailure.Receipts.Count);
        var savedAfterFailure=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);Check.Equal((byte)1,savedAfterFailure.Selected!.Level);Check.True(savedAfterFailure.Selected.Gameplay.Quests.Active.ContainsKey(100));
        Check.Equal(0UL,savedAfterFailure.Selected.Gameplay.Progression.Experience);
        using(var db=seeded.Open()){using var sql=db.CreateCommand();sql.CommandText="DROP TRIGGER synthetic_quest_failure";sql.ExecuteNonQuery();}
        var complete=Commit(await executor.ExecuteAsync(new LocalQuestCompleteCommand(100),Context(account,assets,acceptReplay),default));Check.Equal(LocalGameplayStatus.Completed,complete.Result);
        Check.True(!complete.QuestReplay!.SuppressedIds.Contains(100));
        Check.True(!complete.StateChanges.OfType<LocalQuestAcceptReplay>().Single().SuppressedIds.Contains(100));
        Check.Equal(expectedLevel,complete.Account.Selected!.Level);Check.Equal(expectedSp,complete.Account.Selected.Gameplay.Progression.Sp);Check.Equal((byte)1,complete.Account.Selected.Gameplay.Quests.Cleared[100]);
        Check.Equal(expectedAward,complete.ExperienceAward);Check.Equal((ulong)expectedAward,complete.Account.Selected.Gameplay.Progression.Experience);
        Check.Equal(1U,complete.Assets!.Items.Single().Count);Check.True(complete.Assets.Items.Single().InstanceId!=Guid.Empty);Check.True(complete.Assets.Items.Single().InstanceId!=original);
        Check.Equal(complete.Account.Selected.Revision,complete.Assets.Receipts["quest:100"].Revision);Check.Equal(1,complete.Assets.Receipts["quest:100"].Grants.Length);
        var replay=await executor.ExecuteAsync(new LocalQuestCompleteCommand(100),Context(complete.Account,complete.Assets),default);Check.True(replay.Prepared is null);Check.Equal(expectedAward,((LocalGameplayOutcome)replay.Outcome!).ExperienceAward);
        var replayed=(LocalGameplayOutcome)replay.Outcome!;Check.Equal(complete.Account.Selected.Revision,replayed.Account.Selected!.Revision);
        Check.Equal((ulong)expectedAward,replayed.Account.Selected.Gameplay.Progression.Experience);Check.True(LocalItemRules.SameAssets(complete.Assets!,replayed.Assets!));
        if(experienceMultiplier==10)
        {
            var ordinaryExecutor=new LocalQuestsExecutor(store,new QuestCatalog(q),new ProgressionCatalog(),id=>id==123?item:null,new FoundationExecutor());
            var afterEvent=await ordinaryExecutor.ExecuteAsync(new LocalQuestCompleteCommand(100),Context(complete.Account,complete.Assets),default);
            Check.True(afterEvent.Prepared is null);Check.Equal(expectedAward,((LocalGameplayOutcome)afterEvent.Outcome!).ExperienceAward);
            Check.Equal(complete.Account.Selected.Revision,((LocalGameplayOutcome)afterEvent.Outcome!).Account.Selected!.Revision);
        }
        var bad=await executor.ExecuteAsync(new LocalQuestCompleteCommand(100,0),Context(complete.Account,complete.Assets),default);Check.Equal(LocalGameplayStatus.Rejected,((LocalGameplayOutcome)bad.Outcome!).Result);
        if(experienceMultiplier!=1)return; // The existing awakening/potion matrix is independent of the event rate.
        string awakening=MeetNpc.Replace("normal","epic").Replace("meet npc","clear map")+"[job]\n`[swordman]`\n[grow type]\n1\n[grow number]\n0\n[job change quest]\n2\n[reward type]\n`[awakening type]`\n[reward int data]\n1\n[/reward int data]\n";
        var award=LocalQuestCatalog.Parse(101,awakening);var character=complete.Account.Selected with {Gameplay=complete.Account.Selected.Gameplay with {Progression=complete.Account.Selected.Gameplay.Progression with {GrowType=1}}};
        Check.Equal((byte)17,LocalQuestsRules.MarkCompleted(character,award).Gameplay.Progression.GrowType);
        // A representative pair of parsed potion cores uses the existing reward
        // transaction and permanent replay, without duplicating its fault matrix.
        var hp=LocalPvfItemTemplates.Parse(1107,false,SyntheticPotion,new string('C',64));
        var mp=LocalPvfItemTemplates.Parse(1113,false,SyntheticPotion.Replace("hp recovery","mp recovery"),new string('D',64));
        var potionQuest=LocalQuestCatalog.Parse(102,MeetNpc+"[reward type]\n`[item]`\n[reward int data]\n1107 5 1113 5\n[/reward int data]\n");
        var potionExecutor=new LocalQuestsExecutor(store,new QuestCatalog(potionQuest),new ProgressionCatalog(),
            id=>id==1107?hp:id==1113?mp:null,new FoundationExecutor());
        var potionAccepted=Commit(await potionExecutor.ExecuteAsync(new LocalQuestAcceptCommand(102),Context(complete.Account,complete.Assets),default));
        var potionReady=Commit(await potionExecutor.ExecuteAsync(new LocalQuestTriggerCommand(102,0,0),Context(potionAccepted.Account,potionAccepted.Assets),default));
        var potionComplete=Commit(await potionExecutor.ExecuteAsync(new LocalQuestCompleteCommand(102),Context(potionReady.Account,potionReady.Assets),default));
        Check.Equal(LocalGameplayStatus.Completed,potionComplete.Result);Check.Equal(250U,potionComplete.ExperienceAward);
        Check.Equal((byte)1,potionComplete.Account.Selected!.Gameplay.Quests.Cleared[102]);
        Check.True(!potionComplete.Account.Selected.Gameplay.Quests.Active.ContainsKey(102));
        var potionAssets=await store.ReadAssetsAsync(potionComplete.Account,default);
        var potionReceipt=potionAssets.Receipts["quest:102"];Check.Equal(potionComplete.Account.Selected.Revision,potionReceipt.Revision);
        Check.Equal(2,potionReceipt.Grants.Length);
        foreach(uint id in new uint[]{1107,1113})
        {
            var row=potionAssets.Items.Single(i=>i.Template.TemplateId==id);var actual=potionReceipt.Grants.Single(g=>g.TemplateId==id);
            Check.Equal(5U,row.Count);Check.Equal((byte)0,row.Location);
            Check.Equal((ushort)(id==1107?3:4),row.Slot);
            Check.True(row.InstanceId!=Guid.Empty);Check.Equal(row.InstanceId,actual.InstanceId);Check.Equal(5U,actual.Granted);
        }
        var potionReplay=await potionExecutor.ExecuteAsync(new LocalQuestCompleteCommand(102),Context(potionComplete.Account,potionAssets),default);
        Check.True(potionReplay.Prepared is null);var potionReplayed=(LocalGameplayOutcome)potionReplay.Outcome!;
        Check.Equal(LocalGameplayStatus.Completed,potionReplayed.Result);Check.Equal(250U,potionReplayed.ExperienceAward);
        Check.Equal(potionComplete.Account.Selected.Revision,potionReplayed.Account.Selected!.Revision);
        Check.True(LocalItemRules.SameAssets(potionAssets,potionReplayed.Assets!));
        Check.True(LocalItemRules.SameAssets(potionAssets,await store.ReadAssetsAsync(potionComplete.Account,default)));
    }
    private static async Task QuestReadOnlyCallbacks()
    {
        // 合成3156保留实际资源的矩形、等级、前置和零物品占位；经验使用本夹具的固定政策。
        var range=LocalQuestCatalog.Parse(3156,MeetNpc.Replace("normal","epic").Replace("meet npc","reach the range")
            .Replace("[sub type]\n-1","[sub type]\n1").Replace("100\n[/int data]","38 3 445 115 400 300\n[/int data]")
            .Replace("1 90","17 10000")+"[pre required quest]\n3155\n[/pre required quest]\n[reward type]\n`[item]`\n[reward int data]\n0 0\n[/reward int data]\n");
        var seeking=LocalQuestCatalog.Parse(100,MeetNpc.Replace("meet npc","seeking").Replace("100\n[/int data]","123 2\n[/int data]"));
        var npc=LocalQuestCatalog.Parse(101,MeetNpc);
        var handIn=LocalQuestCatalog.Parse(102,MeetNpc.Replace("meet npc","seek n meet npc").Replace("100\n[/int data]","123 2 100\n[/int data]"));
        var clear=LocalQuestCatalog.Parse(103,MeetNpc.Replace("meet npc","quest clear").Replace("[sub type]\n-1","[sub type]\n2")
            .Replace("100\n[/int data]","3155\n[/int data]"));
        var catalog=new QuestCatalog(range,seeking,npc,handIn,clear,LocalQuestCatalog.Parse(3155,MeetNpc));
        var profile=Profile() with {Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(3155,1)}};
        await using var seeded=await Seed("CALLBACK",true,profile);var store=seeded.Store;var account=seeded.Account;
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady},false,default)){write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var item=new LocalItemTemplate(123,LocalItemKind.Stackable,65,150,ushort.MaxValue,999,0,1,ushort.MaxValue,new string('A',64));
        var executor=new LocalQuestsExecutor(store,catalog,new ProgressionCatalog(),id=>id==123?item:null,new FoundationExecutor());
        await SaveGameplay(account.Selected! with {Level=20});
        await Position(38,3,176,154);
        await Apply(new LocalQuestAcceptCommand(3156),LocalGameplayStatus.Accepted);
        Check.Equal(1u,LocalQuestsRules.Remaining(account.Selected!,assets,range,catalog));
        var pendingRange=account.Selected!.Gameplay.Quests.Active[3156];
        // Bounds are projected on the still-unarrived profile. A completed
        // arrival deliberately remains complete when coordinates later change.
        foreach(var point in new (ushort Town,ushort Area,ushort X,ushort Y,uint Remaining)[]{
            (38,3,445,115,0),(38,3,844,414,0),(38,3,444,250,1),(38,3,845,250,1),
            (38,3,596,114,1),(38,3,596,415,1),(39,3,596,250,1),(38,0,596,250,1)})
        {
            await Position(point.Town,point.Area,point.X,point.Y);
            Check.Equal(point.Remaining,LocalQuestsRules.Remaining(account.Selected!,assets,range,catalog));
            Check.True(!LocalQuestTownRange.HasArrival(account.Selected!.Gameplay.Quests.Active[3156],range));
            if(point.Remaining!=0){await Confirm(3156,0,1);await Reject(new LocalQuestCompleteCommand(3156));}
        }
        await Position(38,3,596,250);
        await Reject(new LocalQuestTriggerCommand(3156,0,1));await Reject(new LocalQuestTriggerCommand(3156,1,0));
        long beforeArrival=account.Selected!.Revision;
        var arrival=await executor.ExecuteAsync(new LocalQuestTriggerCommand(3156,0,0),Context(account,assets),default);
        Check.True(arrival.Prepared is not null);
        var arrived=Commit(arrival);Check.Equal(LocalGameplayStatus.Progressed,arrived.Result);Check.Equal(LocalQuestReply.AckOnly,arrived.QuestReply);
        account=arrived.Account;assets=arrived.Assets!;
        Check.Equal(beforeArrival+1,account.Selected!.Revision);Check.Equal(0u,arrived.Remaining);
        Check.Equal(0u,account.Selected.Gameplay.Quests.Active[3156].Remaining.Single());
        Check.True(LocalQuestTownRange.HasArrival(account.Selected.Gameplay.Quests.Active[3156],range));
        Check.Equal(1,account.Selected.Gameplay.Quests.Active[3156].Receipts.Count);
        await Confirm(3156,0,0);await Confirm(3156,0,0);
        Check.True(!assets.Receipts.ContainsKey("quest:3156"));Check.Equal(0u,account.Selected.Gameplay.Progression.Experience);
        await Position(38,3,176,154);await Confirm(3156,0,0);
        Check.True(!LocalQuestTownRange.InRange(account.Selected!,range));
        var valid=account.Selected!.Gameplay.Quests.Active[3156];
        foreach(var corrupt in new[]{valid with {ObjectiveHash=new string('B',64)},valid with {Remaining=[]}})
        {
            await SaveGameplay(account.Selected! with {Gameplay=account.Selected.Gameplay with {Quests=account.Selected.Gameplay.Quests with
                {Active=account.Selected.Gameplay.Quests.Active.SetItem(3156,corrupt)}}});
            await Reject(new LocalQuestTriggerCommand(3156,0,0));
        }
        await SaveGameplay(account.Selected! with {Gameplay=account.Selected.Gameplay with {Quests=account.Selected.Gameplay.Quests with
            {Active=account.Selected.Gameplay.Quests.Active.SetItem(3156,pendingRange with {Remaining=[0]})}}});
        Check.True(!LocalQuestTownRange.HasArrival(account.Selected!.Gameplay.Quests.Active[3156],range));
        await Reject(new LocalQuestCompleteCommand(3156));
        await SaveGameplay(account.Selected! with {Gameplay=account.Selected.Gameplay with {Quests=account.Selected.Gameplay.Quests with
            {Active=account.Selected.Gameplay.Quests.Active.SetItem(3156,valid)}}});
        await Confirm(3156,0,0);
        await store.ReleaseOwnerAsync(account.OwnerGuid,default);
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default)){select.Commit();account=select.Proposed;}
        assets=await store.ReadAssetsAsync(account,default);
        Check.True(LocalQuestTownRange.HasArrival(account.Selected!.Gameplay.Quests.Active[3156],range));
        Check.Equal(0u,LocalQuestsRules.Remaining(account.Selected,assets,range,catalog));Check.Equal(0u,account.Selected.Gameplay.Progression.Experience);
        Check.True(!assets.Receipts.ContainsKey("quest:3156"));await Confirm(3156,0,0);
        long beforeClaim=account.Selected!.Revision;
        await Apply(new LocalQuestCompleteCommand(3156),LocalGameplayStatus.Completed);
        Check.Equal(beforeClaim+1,account.Selected!.Revision);Check.Equal(250u,account.Selected.Gameplay.Progression.Experience);
        Check.Equal((byte)1,account.Selected.Gameplay.Quests.Cleared[3156]);Check.True(!account.Selected.Gameplay.Quests.Active.ContainsKey(3156));
        Check.Equal(1,assets.Receipts.Count);Check.True(assets.Receipts["quest:3156"].Grants.IsEmpty);Check.True(LocalItemRules.All(assets).IsEmpty);
        await ReplayClaim();
        await store.ReleaseOwnerAsync(account.OwnerGuid,default);
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default)){select.Commit();account=select.Proposed;}
        assets=await store.ReadAssetsAsync(account,default);
        Check.Equal((byte)1,account.Selected!.Gameplay.Quests.Cleared[3156]);Check.True(!account.Selected.Gameplay.Quests.Active.ContainsKey(3156));
        Check.Equal(250u,account.Selected.Gameplay.Progression.Experience);Check.Equal(1,assets.Receipts.Count);await ReplayClaim();
        await SaveGameplay(account.Selected!,LocalAssetsRules.PlanChange(account,assets,[],[new(item,2,new(0,0))],new()));
        foreach(ushort id in new ushort[]{100,101,102,103})await Apply(new LocalQuestAcceptCommand(id),LocalGameplayStatus.Accepted);
        await Confirm(100,0,0);await Confirm(100,1,0);await Confirm(103,0,0);
        await Apply(new LocalQuestTriggerCommand(101,0,0),LocalGameplayStatus.Progressed);await Confirm(101,0,0);
        await Apply(new LocalQuestTriggerCommand(102,0,0),LocalGameplayStatus.Progressed);await Confirm(102,0,0);await Confirm(102,0x20,0);
        Check.Equal(2u,assets.Items.Single().Count);Check.Equal(1,assets.Receipts.Count);

        async Task SaveGameplay(LocalCharacter character,LocalAssetsSnapshot? plan=null)
        {
            using var write=await store.PrepareGameplayChangeAsync(account,assets,character,plan??assets,default);
            write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;
        }
        async Task Position(ushort town,ushort area,ushort x,ushort y)
        {
            var character=account.Selected! with {Town=town,Area=area,X=x,Y=y,Revision=checked(account.Selected!.Revision+1)};
            using var write=await store.PrepareSaveAsync(account,account with {Selected=character,Characters=[character]},false,default);
            write.Commit();account=write.Proposed;assets=await store.ReadAssetsAsync(account,default);
        }
        async Task Apply(SessionCommand command,LocalGameplayStatus expected)
        {
            var outcome=Commit(await executor.ExecuteAsync(command,Context(account,assets),default));Check.Equal(expected,outcome.Result);
            account=outcome.Account;assets=outcome.Assets!;
        }
        async Task Confirm(ushort id,byte trigger,uint remaining)
        {
            var effect=await executor.ExecuteAsync(new LocalQuestTriggerCommand(id,trigger,0),Context(account,assets),default);
            Check.True(effect.Prepared is null);var outcome=(LocalGameplayOutcome)effect.Outcome!;
            Check.Equal(LocalGameplayStatus.Progressed,outcome.Result);Check.Equal(remaining,outcome.Remaining);Check.True(outcome.Apply);
            Check.True(ReferenceEquals(account,outcome.Account));Check.True(LocalItemRules.SameAssets(assets,outcome.Assets!));await SavedUnchanged();
        }
        async Task Reject(SessionCommand command)
        {
            var effect=await executor.ExecuteAsync(command,Context(account,assets),default);Check.True(effect.Prepared is null);
            var outcome=(LocalGameplayOutcome)effect.Outcome!;Check.Equal(LocalGameplayStatus.Rejected,outcome.Result);
            Check.True(outcome.StateChanges.IsEmpty);await SavedUnchanged();
        }
        async Task ReplayClaim()
        {
            var effect=await executor.ExecuteAsync(new LocalQuestCompleteCommand(3156),Context(account,assets),default);Check.True(effect.Prepared is null);
            var replay=(LocalGameplayOutcome)effect.Outcome!;Check.Equal(LocalGameplayStatus.Completed,replay.Result);Check.Equal(250u,replay.ExperienceAward);
            Check.Equal(account.Selected!.Revision,replay.Account.Selected!.Revision);Check.Equal(250u,replay.Account.Selected.Gameplay.Progression.Experience);
            Check.True(LocalItemRules.SameAssets(assets,replay.Assets!));await SavedUnchanged();
        }
        async Task SavedUnchanged()
        {
            var saved=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
            Check.True(LocalAssetsRules.SameAccountFacts(account,saved));Check.Equal(account.Selected!.Revision,saved.Selected!.Revision);
            Check.True(LocalItemRules.SameAssets(assets,await store.ReadAssetsAsync(account,default)));
        }
    }
    private static Task QuestEvidence()
    {
        string text=MeetNpc.Replace("meet npc","hunt monster").Replace("100\n[/int data]","200 -1 300 2\n[/int data]");var q=LocalQuestCatalog.Parse(100,text);var catalog=new QuestCatalog(q);
        var c=new LocalCharacter(1,0,"RULE",0,1,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"HASH"){Gameplay=Profile()};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);c=LocalQuestsRules.Accept(c,assets,q,catalog);
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(c,assets,q,0,1,catalog));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(c,assets,q,0,0,catalog));
        var one=LocalQuestsRules.AdvanceDungeon(c,assets,new("run:room:actor1",200,LocalQuestDungeonEventKind.MonsterKilled,300),catalog);Check.Equal(1U,LocalQuestsRules.Remaining(one,assets,q,catalog));
        var replay=LocalQuestsRules.AdvanceDungeon(one,assets,new("run:room:actor1",200,LocalQuestDungeonEventKind.MonsterKilled,300),catalog);Check.True(ReferenceEquals(one,replay));
        var complete=LocalQuestsRules.AdvanceDungeon(one,assets,new("run:room:actor2",200,LocalQuestDungeonEventKind.MonsterKilled,300),catalog);Check.Equal(0U,LocalQuestsRules.Remaining(complete,assets,q,catalog));
        var map=LocalQuestCatalog.Parse(101,MeetNpc.Replace("meet npc","clear map").Replace("100\n[/int data]","76126\n[/int data]")+"[dungeon info]\n3 -1\n[/dungeon info]\n");var mapCatalog=new QuestCatalog(map);
        Check.Equal(3,map.DestinationDungeons.Single());
        var pending=LocalQuestsRules.Accept(c with {Gameplay=Profile()},assets,map,mapCatalog);
        foreach(var wrong in new[]{new LocalQuestDungeonEvent("wrong:dungeon",76126,LocalQuestDungeonEventKind.DungeonCleared),new("wrong:map",3,LocalQuestDungeonEventKind.RoomCleared,MapId:76127),new("wrong:destination",7,LocalQuestDungeonEventKind.RoomCleared,MapId:76126)})
            Check.True(ReferenceEquals(pending,LocalQuestsRules.AdvanceDungeon(pending,assets,wrong,mapCatalog)));
        Check.Throws<InvalidDataException>(()=>LocalQuestsRules.Trigger(pending,assets,map,0,0,mapCatalog));
        var cleared=LocalQuestsRules.AdvanceDungeon(pending,assets,new("room:76126",3,LocalQuestDungeonEventKind.RoomCleared,MapId:76126),mapCatalog);
        Check.Equal(0U,LocalQuestsRules.Remaining(cleared,assets,map,mapCatalog));
        Check.True(ReferenceEquals(cleared,LocalQuestsRules.AdvanceDungeon(cleared,assets,new("room:76126",3,LocalQuestDungeonEventKind.RoomCleared,MapId:76126),mapCatalog)));
        return Task.CompletedTask;
    }
    internal static LocalQuestCatalog ActualStarterQuests(PvfResourceProvider resources,LocalCharacterTemplate template)
    {
        var catalog=new LocalQuestCatalog(resources);Check.Equal(5,catalog.Prepare([3145,4873,3146,3147,3148]));
        var start=catalog.Get(3145)!;var successor=catalog.Get(4873)!;
        Check.True(start.UnsupportedReason is null,start.UnsupportedReason??"");Check.Equal(LocalQuestKind.ClearMap,start.Kind);
        Check.Equal(76126,start.Data.Single());Check.True(start.Required.IsEmpty);Check.Equal((byte)1,start.MinimumLevel);
        Check.Equal(3,start.DestinationDungeons.Single());
        Check.True(start.RewardRows.Any(r=>r.Job==15&&r.Grow==4));Check.True(catalog.RewardTemplateIds.Contains(401040095));
        var character=new LocalCharacter(1,0,"STARTER",0,1,1,0,template.Stats,38,1,450,234,5,3,template.SourceHash){Gameplay=Profile()};
        Check.True(LocalQuestsRules.AcceptanceIssue(character,start,catalog) is null);
        Check.Equal("Quest prerequisite is not cleared",LocalQuestsRules.AcceptanceIssue(character,successor,catalog));
        Check.True(LocalQuestsRules.Rewards(character,start).SequenceEqual(new LocalQuestItemRequirement[]{new(10165055,1)}));
        var poison=catalog.Get(3147)!;var frost=catalog.Get(3148)!;
        Check.True(poison.UnsupportedReason is null,poison.UnsupportedReason??"");Check.True(frost.UnsupportedReason is null,frost.UnsupportedReason??"");
        Check.Equal(LocalQuestKind.ClearMap,poison.Kind);Check.Equal(76146,poison.Data.Single());Check.Equal(6,poison.DestinationDungeons.Single());
        Check.Equal((byte)5,poison.MinimumLevel);Check.Equal((ushort)3146,poison.Required.Single().Single());
        Check.Equal(LocalQuestKind.ClearMap,frost.Kind);Check.Equal(76156,frost.Data.Single());Check.Equal(9,frost.DestinationDungeons.Single());
        Check.Equal((byte)8,frost.MinimumLevel);Check.Equal((ushort)3147,frost.Required.Single().Single());
        Check.Equal("9BE960557D0363E4E28F2B95FBB47E9F4AC8C0FC4B36288E5E7F9796B56BDAA1",poison.Hash);
        Check.Equal("D14757EEC28204033F81B3C8289B59BD89BFFB6C0600D26B1919667E16059985",frost.Hash);
        Check.True(LocalQuestsRules.Rewards(character,poison).SequenceEqual(new LocalQuestItemRequirement[]{new(1107,5),new(1113,5)}));
        Check.True(LocalQuestsRules.Rewards(character,frost).IsEmpty);
        Check.True(catalog.RewardTemplateIds.Contains(1107));Check.True(catalog.RewardTemplateIds.Contains(1113));
        var items=new LocalPvfItemTemplates(resources);Check.Equal(3,items.Prepare(LocalQuestsRules.Rewards(character,start).Select(r=>r.Template)
            .Concat(LocalQuestsRules.Rewards(character,poison).Select(r=>r.Template))));
        Check.True(items.Get(10165055) is not null,"Actual starter quest bracelet template must be supported");
        foreach(var (id,path,hash) in new[]{(1107U,"stackable/ptn_hplow.stk","439E61ABA73C02E89505F1180CDEFC3F96C6F0992B5F00251655BD9F29493372"),
            (1113U,"stackable/ptn_mplow.stk","1C349B4B67C611D801AA3FCD5F588194C7620B9BD25CC68F927C0F138AC6FF99")})
        {
            var potion=items.Get(id)??throw new InvalidDataException("Actual main quest potion reward was rejected: "+id);
            Check.Equal(id,potion.TemplateId);Check.Equal(LocalItemKind.Stackable,potion.Kind);
            Check.Equal((ushort)65,potion.FirstBagSlot);Check.Equal((ushort)120,potion.LastBagSlot);Check.Equal((byte)6,potion.MinimumLevel);
            Check.Equal(ushort.MaxValue,potion.WornSlot);Check.Equal((ushort)0,potion.MaximumDurability);
            Check.Equal(ushort.MaxValue,potion.UsableJobs);Check.Equal(uint.MaxValue,potion.StackLimit);Check.Equal(hash,potion.ResourceHash);
            Check.Equal(hash,resources.Probe(path).Sha256);
        }
        Check.Equal(3,items.Prepare([1107,1113]));
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[]);var accepted=LocalQuestsRules.Accept(character,assets,start,catalog);
        Check.Equal(1U,LocalQuestsRules.Remaining(accepted,assets,start,catalog));Check.True(accepted.Gameplay.Quests.Cleared.IsEmpty);
        // Synthetic rule evidence only: production must obtain its own room-clear fact.
        var progressed=LocalQuestsRules.AdvanceDungeon(accepted,assets,new("synthetic:actual-starter-map",3,LocalQuestDungeonEventKind.RoomCleared,MapId:76126),catalog);
        Check.Equal(0U,LocalQuestsRules.Remaining(progressed,assets,start,catalog));
        Check.Equal("Quest prerequisite is not cleared",LocalQuestsRules.AcceptanceIssue(progressed,successor,catalog));
        Check.True(LocalQuestsRules.AcceptanceIssue(LocalQuestsRules.MarkCompleted(progressed,start),successor,catalog) is null);
        var chapterCleared=character with {Level=8};
        Check.Equal("Quest prerequisite is not cleared",LocalQuestsRules.AcceptanceIssue(chapterCleared,poison,catalog));
        chapterCleared=chapterCleared with {Gameplay=chapterCleared.Gameplay with {Quests=chapterCleared.Gameplay.Quests with
            {Cleared=chapterCleared.Gameplay.Quests.Cleared.Add(3146,1)}}};
        Check.True(LocalQuestsRules.AcceptanceIssue(chapterCleared,poison,catalog) is null);
        var poisonAccepted=LocalQuestsRules.Accept(chapterCleared,assets,poison,catalog);Check.Equal(1U,LocalQuestsRules.Remaining(poisonAccepted,assets,poison,catalog));
        Check.Equal("Quest prerequisite is not cleared",LocalQuestsRules.AcceptanceIssue(poisonAccepted,frost,catalog));
        Check.True(ReferenceEquals(poisonAccepted,LocalQuestsRules.AdvanceDungeon(poisonAccepted,assets,
            new("synthetic:wrong-poison-map",6,LocalQuestDungeonEventKind.RoomCleared,MapId:76156),catalog)));
        Check.True(ReferenceEquals(poisonAccepted,LocalQuestsRules.AdvanceDungeon(poisonAccepted,assets,
            new("synthetic:wrong-poison-dungeon",9,LocalQuestDungeonEventKind.RoomCleared,MapId:76146),catalog)));
        var poisonReady=LocalQuestsRules.AdvanceDungeon(poisonAccepted,assets,
            new("synthetic:actual-poison-map",6,LocalQuestDungeonEventKind.RoomCleared,MapId:76146),catalog);
        Check.Equal(0U,LocalQuestsRules.Remaining(poisonReady,assets,poison,catalog));
        Check.Equal("Quest prerequisite is not cleared",LocalQuestsRules.AcceptanceIssue(poisonReady,frost,catalog));
        var poisonCompleted=LocalQuestsRules.MarkCompleted(poisonReady,poison);Check.True(LocalQuestsRules.AcceptanceIssue(poisonCompleted,frost,catalog) is null);
        var frostAccepted=LocalQuestsRules.Accept(poisonCompleted,assets,frost,catalog);Check.Equal(1U,LocalQuestsRules.Remaining(frostAccepted,assets,frost,catalog));
        var frostReady=LocalQuestsRules.AdvanceDungeon(frostAccepted,assets,
            new("synthetic:actual-frost-map",9,LocalQuestDungeonEventKind.RoomCleared,MapId:76156),catalog);
        Check.Equal(0U,LocalQuestsRules.Remaining(frostReady,assets,frost,catalog));
        return catalog;
    }
}

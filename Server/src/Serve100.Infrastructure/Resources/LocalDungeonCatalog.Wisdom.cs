using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    private static bool WisdomGate(Snapshot snapshot,int gate)=>gate==LocalWisdomRules.Gate
        ||gate==LocalWisdomRules.Client110Gate&&snapshot.Client110WisdomGate;
    internal static bool Client110WisdomSelector(string text)
    {
        var rows=ParseSkySelector(text,true).Where(row=>row.Dungeon==LocalWisdomRules.Dungeon).ToArray();
        return rows is [{Quest:12177,InProgress:false,ExplicitClear:true}];
    }
    private bool WisdomAllowed(LocalCharacter character)=>character.Gameplay.Initialized&&character.Level>=96
        &&(IsClient110||character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)12177)!=0);
    internal static ImmutableArray<LocalDungeonDefinition> BuildWisdom(string world,string dungeon,string hell,
        Func<uint,string> readMap,Func<uint,bool> knownMonster,string equipmentHash,string freePasses,
        ImmutableArray<LocalWisdomMaterial> materials=default)
    {
        if(!materials.IsDefault)LocalWisdomMaterialCatalog.Validate(materials);
        var selector=ParseSkySelector(world).Where(row=>row.Dungeon==LocalWisdomRules.Dungeon).ToArray();
        if(selector.Length!=1||selector[0].InProgress||selector[0].Quest!=12177
            ||!Numbers(Section(dungeon,"hell party required item count add")).SequenceEqual(new long[]{-2,18})
            ||!Numbers(Section(dungeon,"difficulty level")).SequenceEqual(new long[]{1,1,0,0,0})
            ||Scalar(dungeon,"minimum required level",0)!=96||Scalar(dungeon,"minimum enter fatigue",0)!=1||!Match(dungeon,@"^\[disable clear reward\]").Success
            ||Scalar(dungeon,"reward card",-1)!=0||Scalar(dungeon,"result board",-1)!=0)
            throw new InvalidDataException("Wisdom qualification, entry cost or result policy differs from its PVF source");
        long[] passRows=Numbers(Section(freePasses,"hell guidance of wisdom freepass item"));
        if(passRows.Length==0||passRows.Length%2!=0||passRows.Length>1024
            ||passRows.Chunk(2).Any(row=>row[0] is <=0 or >=uint.MaxValue||row[1]!=1))
            throw new InvalidDataException("Wisdom free-pass resource is incomplete");
        var passes=passRows.Chunk(2).Select(row=>new LocalWisdomPass((uint)row[0],(uint)row[1])).Distinct().ToImmutableArray();
        var groups=new Dictionary<int,uint[]>();
        foreach(Match block in Matches(hell,@"^\[group index\]\s*(\d+)\s*^\[group\]\s*`A`\s*(.*?)^\[/group\]"))
        {
            int group=int.Parse(block.Groups[1].Value);if(group is <225 or >231)continue;
            long[] values=Numbers(block.Groups[2].Value);
            if(values.Length==0||values.Length%2!=0||values.Where((_,i)=>i%2==1).Any(type=>type!=0))
                throw new InvalidDataException("Wisdom hell party requires complete monster groups");
            groups.Add(group,values.Where((_,i)=>i%2==0).Select(code=>checked((uint)code)).ToArray());
        }
        if(groups.Count!=7||groups.Values.SelectMany(row=>row).Any(code=>!knownMonster(code)))
            throw new InvalidDataException("Wisdom hell party references an unknown group or monster");
        var maps=Numbers(Block(dungeon,"map specification").Split("`boss`",StringSplitOptions.None)[1]);
        if(!maps.SequenceEqual(new long[]{1,0,100000222,100000491,100000492,100000493}))
            throw new InvalidDataException("Wisdom boss variants require their complete native map set");
        var result=ImmutableArray.CreateBuilder<LocalDungeonDefinition>();
        foreach(uint map in maps.Skip(2).Select(value=>checked((uint)value)))
        {
            string script=readMap(map);
            if(!Numbers(Block(script,"special passive object").Split("`[hellparty]`",StringSplitOptions.None)[1].Split('`')[0])
                .SequenceEqual(new long[]{225,50,1,226,50,1,227,50,2,228,50,2,229,100,3,230,0,3,231,100,8}))
                throw new InvalidDataException("Wisdom pillar phases or weights changed");
            string selected=Regex.Replace(dungeon,@"`boss`\s+1\s+0\s+100000222\s+100000491\s+100000492\s+100000493",$"`boss` 1 0 {map}");
            var definition=ParseDefinition(LocalWisdomRules.Dungeon,selected,readMap,knownMonster,mainline:true)
                ??throw new InvalidDataException("Wisdom maze is absent");
            if(definition.EntryFatigueCost!=8||definition.RoomFatigueCost!=0||!definition.HellDungeon||definition.Start.Monsters.Length!=0)
                throw new InvalidDataException("Wisdom entry-only fatigue or start room differs from its source");
            foreach(int phase1 in new[]{225,226})foreach(int phase2 in new[]{227,228})foreach(int phase3 in new[]{229,230})
            {
                var boss=definition.Rooms.Single(room=>room.X==1&&room.Y==0);
                var actors=boss.Monsters.ToBuilder();
                foreach(var (phase,group) in new[]{(1,phase1),(2,phase2),(3,phase3),(8,231)})
                    actors.AddRange(groups[group].Select(code=>new LocalDungeonMonster(code,135,phase==3?(byte)3:(byte)0){HellPhase=(ushort)phase}));
                boss=boss with {Monsters=actors.ToImmutable()};
                var rooms=definition.Rooms.Select(room=>room.X==1&&room.Y==0?boss:room).ToImmutableArray();
                string source=definition.ResourceHash+"\n"+hell+"\n"+equipmentHash+"\n"+freePasses+$"\n{phase1}:{phase2}:{phase3}";
                if(!materials.IsDefault)source+="\nWisdomMaterials/v1\n"+string.Join('\n',materials.Select(row=>$"{row.Item}:{row.ResourceHash}"));
                result.Add(definition with {Rooms=rooms,EntryTicketCount=18,WisdomPasses=passes,SelectableDifficulties=[0,1],ResourceVariant=(uint)result.Count,
                    ResourceHash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))),WisdomMaterials=materials});
            }
        }
        return result.ToImmutable();
    }
}

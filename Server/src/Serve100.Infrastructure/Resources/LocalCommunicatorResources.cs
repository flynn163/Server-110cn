using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal static class LocalCommunicatorResources
{
    private const string ItemHash="89574935CFBDF3891CC9B64B95957A1ED5FDEFDEB5B9B30CBE6C762A4561A6F6";
    private const string TownHash="D48B37FB37ACED3769CC5AC9E9FA002EC0635B13A2A5876FBE9A2ADA087C186C";
    private const string MapHash="20447CEB49BA9C8A80424DC7353DB968F4DBBC241725FCE8318D867406624727";
    private const string NpcHash="3AAFF571CCE8355FA78CA3942AF5855C1119027124549C2E4546258C9086A1FF";
    internal static bool SupportsItem(uint id,string text,string hash,bool isClient110=false)=>id==10312154
        &&(isClient110||hash.Equals(ItemHash,StringComparison.OrdinalIgnoreCase))
        &&CommerceResourceTexts.Section(text,"stackable type").Trim()=="`[unlimited waste]` 0"
        &&CommerceResourceTexts.Section(text,"minimum level").Trim() is "96" or "93"
        &&CommerceResourceTexts.Section(text,"stack limit").Trim()=="1"
        &&CommerceResourceTexts.Section(text,"usable job").Trim()=="`[all]`"
        &&CommerceResourceTexts.Section(text,"attach type").Trim()=="`[trade delete]`"
        &&CommerceResourceTexts.Section(text,"cool time").Trim()=="3000"
        &&CommerceResourceTexts.Section(text,"action type").Trim()=="`[move to airship]`"
        &&CommerceResourceTexts.Section(text,"use action packet").Trim()=="1"
        &&CommerceResourceTexts.Section(text,"action usable place").Trim()=="`[village]`"
        &&CommerceResourceTexts.Section(text,"disable special channel").Trim()=="1";
    internal static void Parse(ushort id,string grade,int subtype,ImmutableArray<int> data,string text,bool useOnly=false)
    {
        if(useOnly)
        {
            if(id!=12122||grade!="epic"||subtype!=1||!data.SequenceEqual(new[]{1,10312154,1})
                ||LocalGameplayResourceText.Scalar(text,"npc index",-1)!=100000301
                ||LocalGameplayResourceText.Scalar(text,"complete npc index",-1)!=100000198
                ||!Regex.IsMatch(LocalGameplayResourceText.Section(text,"go guide").Trim(),@"\A6\s+0\s+59\s+-1\s+`\[bottom\]`\z"))
                throw new InvalidDataException("110CN use-item quest has no confirmed communicator owner");
            return;
        }
        if(id!=12122||grade!="epic"||subtype!=1||!data.SequenceEqual(new[]{1,10312154,1,100000198})
            ||LocalGameplayResourceText.Scalar(text,"npc index",-1)!=100000301
            ||LocalGameplayResourceText.Scalar(text,"complete npc index",-1)!=100000198
            ||!Regex.IsMatch(LocalGameplayResourceText.Section(text,"go guide"),@"\A76\s+0\s+100000198\s+-1\s+`\[bottom\]`\z"))
            throw new InvalidDataException("Use-item-and-meet quest has no confirmed communicator owner");
    }
    internal static LocalQuestDefinition Prepare(PvfResourceProvider resources,LocalQuestDefinition q)
    {
        bool useOnly=LocalCommunicatorRules.Client110UseOnly(q);
        if(q.Required.Length!=1||!q.Required[0].SequenceEqual(new ushort[]{useOnly?(ushort)13595:(ushort)12121})||!q.Materials.IsEmpty
            ||q.Parent!=0||!q.Children.IsEmpty||!q.DestinationDungeons.IsEmpty||q.AwakeningAward is not null)
            throw new InvalidDataException("Communicator quest has unexpected prerequisite or objective dependencies");
        string Indexed(string group,uint id)
        {
            if(!resources.ReadIndex(group,1024*1024).Entries.TryGetValue(id,out string? path))
                throw new InvalidDataException("Communicator indexed resource is absent");
            return LocalGameplayResourceText.Path(path,group);
        }
        void Freeze(string path,string hash)
        {if(!resources.Probe(path).Sha256.Equals(hash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Communicator resource differs from its confirmed native contract: "+path);}
        string item=Indexed("stackable",10312154),town=Indexed("town",76);
        const string map="map/Town/Airship/Airship_rear.map";
        bool isClient110=resources.BudgetPolicy.IsClient110;
        string itemHash,townHash,mapHash;
        if(useOnly)
        {
            itemHash=resources.Probe(item).Sha256;
            if(!SupportsItem(10312154,resources.ReadText(item,1024*1024),itemHash,isClient110:true))
                throw new InvalidDataException("Communicator 110CN item resource differs from contract: "+item);
            string arrivalHash=Hash(resources.Probe(town).Sha256+"\n"+resources.Probe(map).Sha256);
            return q with {CommunicatorTarget=new(itemHash,arrivalHash,new(76,0,1783,300,5))
                {PreviousObjectiveHash=q.Hash},Hash=Hash(q.Hash+"\n"+itemHash+"\n"+arrivalHash)};
        }
        string npc=Indexed("npc",100000198),npcHash;
        if(isClient110)
        {
            itemHash=resources.Probe(item).Sha256;
            townHash=resources.Probe(town).Sha256;
            mapHash=resources.Probe(map).Sha256;
            npcHash=resources.Probe(npc).Sha256;
            if(!SupportsItem(10312154,resources.ReadText(item,1024*1024),itemHash,isClient110:true))
                throw new InvalidDataException("Communicator 110CN item resource differs from contract: "+item);
        }
        else
        {
            Freeze(item,ItemHash);Freeze(town,TownHash);Freeze(map,MapHash);Freeze(npc,NpcHash);
            itemHash=ItemHash;townHash=TownHash;mapHash=MapHash;npcHash=NpcHash;
        }
        // Hidden-NPC defaults are independently checked; no blanket visibility bypass.
        string hidden=resources.ReadText(TownNpcPlacements.HiddenNpcPath,1024*1024);
        TownNpcPlacements.ValidateVisibility(hidden,resources.ReadText(npc,1024*1024),npcHash,100000198,npcHash);
        string scene=Hash(townHash+"\n"+mapHash+"\n"+npcHash+"\n"+resources.Probe(TownNpcPlacements.HiddenNpcPath).Sha256);
        var result=q with {CommunicatorTarget=new(itemHash,scene,new(76,0,1783,300,5)),
            NpcRangeTarget=new(100000198,76,0,1916,292,scene),Hash=Hash(q.Hash+"\n"+itemHash+"\n"+scene)};
        if(!LocalCommunicatorRules.Supported(result))throw new InvalidDataException("Communicator definition is incomplete");
        return result;
    }
    private static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

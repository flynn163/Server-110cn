using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public static class Client110DumplingMissionResources
{
    public const string Path="Live/Event/Chn/2024/0111_ChineseNewYear/VikingPub.evt";
    public static Client110DumplingMissionCatalog Load(PvfResourceProvider resources,ILocalItemTemplates templates)
    {
        if(!resources.BudgetPolicy.IsClient110)throw new InvalidDataException("Restaurant missions require the 110 resource profile");
        string text=resources.ReadText(Path,1048576);
        ValidateFeverRules(text);
        var rows=Parse(text);
        if(!rows.SequenceEqual(Client110DumplingHouseMissions.Original))
            throw new InvalidDataException("Restaurant mission table differs from the reviewed 27 original missions");
        var rewards=ImmutableDictionary.CreateBuilder<uint,LocalItemTemplate>();
        foreach(uint id in rows.Select(row=>row.TemplateId).Distinct())
        {
            var template=templates.Get(id)??throw new InvalidDataException($"Original restaurant reward template {id} is unavailable");
            if(template.Kind!=LocalItemKind.Stackable)throw new InvalidDataException("Restaurant mission reward is not a stackable item");
            rewards.Add(id,template);
        }
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))),rows,rewards.ToImmutable());
    }
    public static void ValidateFeverRules(string text)
    {
        Require("visible fever time count", Client110DumplingHousePlay.VisibleFeverCount);
        Require("visible fever time prob", Client110DumplingHousePlay.VisibleFeverProbability);
        Require("total prob", Client110DumplingHousePlay.TotalProbability);

        void Require(string key, int expected)
        {
            var rows = Regex.Matches(text, @"(?im)^\[" + Regex.Escape(key) + @"\]\s*(\d+)\s*(?=\[|$)",
                RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            if (rows.Count != 1 || !int.TryParse(rows[0].Groups[1].Value, out int value) || value != expected)
                throw new InvalidDataException("Unexpected restaurant setting: " + key);
        }
    }

    public static ImmutableArray<Client110DumplingMission> Parse(string text)
    {
        var matches=Regex.Matches(text,@"(?ims)^\[mission\]\s*(.*?)^\[/mission\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(2));
        if(matches.Count!=27)throw new InvalidDataException("Restaurant requires 27 mission blocks");
        var rows=ImmutableArray.CreateBuilder<Client110DumplingMission>();
        foreach(Match block in matches)
        {
            string s=block.Groups[1].Value;
            int Number(string tag)
            {
                var m=Regex.Matches(s,@"(?m)^\["+Regex.Escape(tag)+@"\]\s*(\d+)\s*(?=\[|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
                return m.Count==1&&int.TryParse(m[0].Groups[1].Value,out int n)?n:throw new InvalidDataException("Invalid restaurant mission "+tag);
            }
            var kind=Regex.Match(s,@"(?m)^\[mission type\]\s*`([^`]+)`",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            var reward=Regex.Match(s,@"(?m)^\[reward info\]\s*(\d+)\s+(\d+)\s*(?=\[|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            if(!kind.Success||!reward.Success)throw new InvalidDataException("Restaurant mission lacks a type or reward");
            var type=kind.Groups[1].Value switch
            {
                "Daily Score"=>Client110DumplingMissionKind.Score,"Make Dumpling"=>Client110DumplingMissionKind.MakeDumpling,
                "Get Very Satis"=>Client110DumplingMissionKind.VerySatisfied,"Serving"=>Client110DumplingMissionKind.Serving,
                "Acc Daily Score"=>Client110DumplingMissionKind.DailyScoreCompletion,"Clean"=>Client110DumplingMissionKind.Clean,
                _=>throw new InvalidDataException("Unknown restaurant mission type")
            };
            int index=Number("index"),reset=Number("reset type"),goal=Number("goal count");
            if(index!=rows.Count||reset is <0 or >2||goal<=0||!uint.TryParse(reward.Groups[1].Value,out uint id)
                ||!uint.TryParse(reward.Groups[2].Value,out uint count)||id==0||count==0)
                throw new InvalidDataException("Invalid restaurant mission identity reset goal or reward");
            rows.Add(new(index,reset,type,goal,id,count));
        }
        return rows.ToImmutable();
    }
}

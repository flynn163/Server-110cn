using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalMidsummer2021Catalog(PvfResourceProvider provider):ILocalMidsummer2021Catalog
{
    public const string ResourcePath="live/event/chn/2021/0708_midsummer/eventmidsummer.evt";
    public const string Client110ResourcePath="live/else/chn/2024/0111_purchasepackage/eventpurchasepackage.evt";
    public const string Stage2023ResourcePath="live/else/chn/2023/0112_purchasepackage/eventpurchasepackage.evt";
    private readonly CommerceResourceTexts _resources=new(provider);
    private LocalMidsummer2021Definition? _definition;
    public LocalMidsummer2021Definition Get()=>_definition??throw new InvalidDataException("Midsummer complete resources have not been prepared");
    public void Prepare(LocalPvfItemTemplates? templates=null)=>PrepareCore(templates,false,null);

    // Pins are supplied by the operator for its reviewed, matching resource pair.
    // No deployment-specific asset or fingerprint is embedded in the project.
    public static (LocalMidsummer2021Catalog Spring,LocalMidsummer2021Catalog Summer)
        PrepareCoexistingPair(PvfResourceProvider provider,string expectedArchiveHash,string expectedSummerHash,
            LocalPvfItemTemplates? templates=null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if(!provider.BudgetPolicy.IsClient110||!ValidHash(expectedArchiveHash)||!ValidHash(expectedSummerHash)
            ||!string.Equals(provider.VerifiedSourceSha256,expectedArchiveHash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Summer dual catalog requires a reviewed matching 110CN resource archive");
        var spring=new LocalMidsummer2021Catalog(provider);
        var summer=new LocalMidsummer2021Catalog(provider);
        spring.PrepareCore(templates,false,null);
        summer.PrepareCore(templates,true,expectedSummerHash);
        if(!spring.Get().IsClient110Event2024||!summer.Get().IsClient110Stage2023)
            throw new InvalidDataException("Both original festival catalogs are required");
        return(spring,summer);
    }

    private static bool ValidHash(string? value)=>value is {Length:64} && value.All(Uri.IsHexDigit);

    private void PrepareCore(LocalPvfItemTemplates? templates,bool stage2023,string? expectedSummerHash)
    {
        if(_definition is not null)return;
        string client110Path=stage2023?Stage2023ResourcePath:Client110ResourcePath;
        if(_resources.BudgetPolicy.IsClient110&&_resources.OptionalText(client110Path) is {} text2024)
        {
            LocalItemTemplate Template110(uint id)
            {
                string path=_resources.Resolve("stackable",id);
                string text=_resources.Text(path);
                string hash=_resources.Hash(path);
                try
                {
                    return LocalPvfGiftItemTemplates.Parse(id,false,text,hash);
                }
                catch(InvalidDataException)
                {
                    bool isCommon=System.Text.RegularExpressions.Regex.IsMatch(text,@"(?im)^\s*\[stack in account common item inventory\]",System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                    string stype=CommerceResourceTexts.Section(text,"stackable type").Trim();
                    bool isMaterial=stype.StartsWith("`[material]`",StringComparison.OrdinalIgnoreCase)||stype.StartsWith("`[etc]`",StringComparison.OrdinalIgnoreCase);
                    ushort first=isMaterial?(ushort)121:(ushort)65;
                    ushort last=isMaterial?(ushort)176:(ushort)120;
                    string rawExp=CommerceResourceTexts.Section(text,"expiration date").Trim().Trim('`');
                    if(rawExp.Length!=0)LocalFixedExpirationPolicy.MarkFixedExpirationTemplate(id);
                    return new LocalItemTemplate(id,LocalItemKind.Stackable,first,last,ushort.MaxValue,1000,0,1,ushort.MaxValue,hash)
                    {
                        PvfGiftItem=true,
                        AccountCommonInventory=isCommon
                    };
                }
            }
            var def2024=ParseClient110Event2024(text2024,_resources.Hash(client110Path),Template110,stage2023,expectedSummerHash);
            var allTemplates=def2024.Rewards.Select(row=>row.Template)
                .Append(def2024.Ticket)
                .Concat(def2024.CompleteRewards.Select(r=>r.Template))
                .Distinct();
            templates?.RegisterGiftTemplates(allTemplates);
            _definition=def2024;
            return;
        }
        if(stage2023)throw new InvalidDataException("2023 summer stage PVF data is missing");
        LocalItemTemplate Template(uint id)
        {
            string path=_resources.Resolve("stackable",id);
            return LocalPvfGiftItemTemplates.Parse(id,false,_resources.Text(path),_resources.Hash(path));
        }
        var definition=Parse(_resources.Text(ResourcePath),_resources.Hash(ResourcePath),Template);
        templates?.RegisterGiftTemplates(definition.Rewards.Select(row=>row.Template).Append(definition.Ticket).Append(definition.CompleteReward).Distinct());
        _definition=definition;
    }

    public static LocalMidsummer2021Definition ParseClient110Event2024(string text,string hash,Func<uint,LocalItemTemplate> template,bool stage2023=false,string? expectedSummerHash=null)
    {
        if(text.Length>65536)throw new InvalidDataException("Client110 2024 festival lottery resource exceeds size bound");
        if(stage2023&&(!ValidHash(expectedSummerHash)||!string.Equals(hash,expectedSummerHash,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("2023 summer stage reward table fingerprint differs");
        var script=new GiftResourceScript(text);
        if(stage2023&&(!GiftResourceScript.Integers(script.Section("game reset limit")).SequenceEqual(new uint[]{0})
            ||!GiftResourceScript.Integers(script.Section("complete reward method")).SequenceEqual(new uint[]{0})))
            throw new InvalidDataException("2023 summer stage reset or completion method differs");
        uint[] ticket=GiftResourceScript.Integers(script.Section("ticket index"));
        uint[] rewardTypes=GiftResourceScript.Integers(script.Section("reward type"));
        uint[] gainPoints=GiftResourceScript.Integers(script.Section("get chance point type"));
        uint[] chanceType=GiftResourceScript.Integers(script.Section("chance point type"));
        uint[] chanceLimit=GiftResourceScript.Integers(script.Section("chance point limit"));
        uint[] rewards=GiftResourceScript.Integers(script.Section("reward"));
        string completeSection=script.Section("complete reward");
        string resetSection=script.Section("game reset limit");

        if(ticket.Length!=2||rewardTypes.Length<2||rewardTypes.Length%2!=0
            ||gainPoints.Length<2||gainPoints.Length%2!=0||chanceType.Length!=1||chanceLimit.Length!=1
            ||rewards.Length<3||rewards.Length%3!=0)
            throw new InvalidDataException("Client110 2024 festival lottery numeric sections are incomplete");

        var categoryWeights=ImmutableDictionary.CreateBuilder<byte,uint>();
        for(int i=0;i<rewardTypes.Length;i+=2)
            categoryWeights[checked((byte)rewardTypes[i])]=rewardTypes[i+1];

        var chanceGains=ImmutableDictionary.CreateBuilder<byte,byte>();
        for(int i=0;i<gainPoints.Length;i+=2)
            chanceGains[checked((byte)gainPoints[i])]=checked((byte)gainPoints[i+1]);

        var entries=ImmutableArray.CreateBuilder<LocalMidsummer2021Reward>(rewards.Length/3);
        for(int at=0;at<rewards.Length;at+=3)
            entries.Add(new(checked((byte)(at/3+1)),checked((byte)rewards[at]),template(rewards[at+1]),rewards[at+2]));

        // [complete reward] contains pairs of (`title` `desc` itemId count) repeated per round.
        string strippedComplete=System.Text.RegularExpressions.Regex.Replace(completeSection,@"`[^`]*`"," ").Trim();
        uint[] completeNums=GiftResourceScript.Integers(strippedComplete);
        if(completeNums.Length<2||completeNums.Length%2!=0)
            throw new InvalidDataException("Client110 2024 festival lottery complete reward section is incomplete");
        var completes=ImmutableArray.CreateBuilder<LocalMidsummer2021CompleteReward>(completeNums.Length/2);
        for(int i=0;i<completeNums.Length;i+=2)
            completes.Add(new(template(completeNums[i]),completeNums[i+1]));

        byte resetLimit=0;
        if(resetSection.Length>0)
        {
            uint[] resets=GiftResourceScript.Integers(resetSection);
            if(resets.Length==1&&resets[0]<=byte.MaxValue)resetLimit=(byte)resets[0];
        }

        var ticketTemplate=template(ticket[0]);
        if(!stage2023&&!ticketTemplate.AccountCommonInventory)
            ticketTemplate=ticketTemplate with {AccountCommonInventory=true};

        uint ordW=categoryWeights.GetValueOrDefault((byte)0,0u);
        uint spW=categoryWeights.GetValueOrDefault(checked((byte)chanceType[0]),0u);
        var def=new LocalMidsummer2021Definition(
            hash,ticketTemplate,ticket[1],ordW,spW,0,checked((byte)chanceType[0]),checked((byte)chanceLimit[0]),
            entries.ToImmutable(),completes[0].Template,completes[0].Count)
        {
            IsClient110Event2024=!stage2023,
            IsClient110Stage2023=stage2023,
            CategoryWeights=categoryWeights.ToImmutable(),
            ChancePointGains=chanceGains.ToImmutable(),
            CompleteRewards=completes.ToImmutable(),
            ResetLimit=resetLimit
        };
        LocalMidsummer2021Rules.ValidateDefinition(def);
        return def;
    }
    public static LocalMidsummer2021Definition Parse(string text,string hash,Func<uint,LocalItemTemplate> template)
    {
        if(text.Length>65536)throw new InvalidDataException("Midsummer resource exceeds its bounded definition size");
        var script=new GiftResourceScript(text);
        string[] fields=["ticket index","reward type","/reward type","get chance point type","/get chance point type",
            "chance point type","chance point limit","reward","/reward","postal","/postal","complete reward","/complete reward"];
        if(script.Fields.Count!=fields.Length||script.Fields.Any(field=>!fields.Contains(field.Name,StringComparer.Ordinal))
            ||script.Fields.GroupBy(field=>field.Name).Any(group=>group.Count()!=1))
            throw new InvalidDataException("Midsummer resource has unknown duplicate or incomplete fields");
        foreach(string name in new[]{"reward type","get chance point type","reward","postal","complete reward"})
        {
            var field=script.Fields.Single(field=>field.Name==name);
            if(!script.Fields.Any(end=>end.Name=="/"+name&&end.Start==field.End&&end.Value.Length==0))
                throw new InvalidDataException("Midsummer resource block is not closed: "+name);
        }
        uint[] Numbers(string name,int count)
        {var values=GiftResourceScript.Integers(script.Section(name));if(values.Length!=count)throw new InvalidDataException("Midsummer resource field width differs: "+name);return values;}
        var ticket=Numbers("ticket index",2);var weights=Numbers("reward type",4);
        var gain=Numbers("get chance point type",1);var chance=Numbers("chance point type",1);var limit=Numbers("chance point limit",1);
        var rewards=Numbers("reward",48);var complete=Numbers("complete reward",4);var postal=Numbers("postal",6);
        if(weights[0]!=0||weights[2]!=1||postal[0]!=0||postal[3]!=1||gain[0]>byte.MaxValue||chance[0]>byte.MaxValue||limit[0]>byte.MaxValue)
            throw new InvalidDataException("Midsummer reward categories or chance metadata are unsupported");
        var entries=ImmutableArray.CreateBuilder<LocalMidsummer2021Reward>(16);
        for(int at=0;at<rewards.Length;at+=3)
        {
            if(rewards[at]>1)throw new InvalidDataException("Midsummer reward category is unsupported");
            entries.Add(new(checked((byte)(at/3+1)),(byte)rewards[at],template(rewards[at+1]),rewards[at+2]));
        }
        var definition=new LocalMidsummer2021Definition(hash,template(ticket[0]),ticket[1],weights[1],weights[3],
            (byte)gain[0],(byte)chance[0],(byte)limit[0],entries.ToImmutable(),template(complete[2]),complete[3]);
        LocalMidsummer2021Rules.ValidateDefinition(definition);return definition;
    }
}

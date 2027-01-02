using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record LocalChannelCatalogEntry(ushort Id,byte Type,string Name);

public sealed record Client110TownChannel(ushort Id,byte Type,string Name,string CategoryTag)
{
    public int Port=>Id==LocalChannelCatalog.TownId?0:10000+Id;
}

/// <summary>Readonly local channel identities from the matching external script; no session state.</summary>
public sealed class LocalChannelCatalog
{
    public const ushort TownId=19,FreeDuelId=251,RankedDuelId=252,OculusId=63,AntonId=23,LukeId=32,FiendwarId=45,PreyId=50,EvildomWarId=54,SirocoId=67,SirocoGuideId=68,BlackPurgatoryId=73,OzmaId=76,OzmaGuideId=78;
    public const ushort BelMyreId=11,PennesId=12,ZibenId=13,EvildomWorldId=14,DeLosEmpireId=15,WahrheitId=16,HigherSeonId=17,AuctionTradeId=36,WulingId=52,WeiyangId=69,ExileId=72;
    public const ushort NoblesseCodeId=80,IspinsId=81,BakalRaidId=82,PreBakalId=83,DimensionCloisterId=84,UnknownForestId=87,CodeNameGaeBolgId=88,DuskyIslandId=91;
    private static readonly LocalChannelCatalogEntry[] Required=
        [new(TownId,22,"普通频道"),new(FreeDuelId,13,"自由决斗场"),new(RankedDuelId,8,"排位决斗场")];
    /// <summary>110CN 国服频道面板中的 8 个地区频道 + 交易-拍卖行频道（均复用普通城镇逻辑，每类仅发布 1 个频道）。</summary>
    public static IReadOnlyList<Client110TownChannel> Client110TownChannels { get; } =
    [
        new(BelMyreId,22,"贝尔玛尔公国","[bel_myre_duchy]"),
        new(PennesId,22,"凡内斯王国","[pennes_kingdom]"),
        new(ZibenId,22,"第七帝国","[ziben_kingdom]"),
        new(EvildomWorldId,22,"魔界","[evildom_world]"),
        new(DeLosEmpireId,22,"德洛斯帝国","[empire_de_los]"),
        new(WahrheitId,22,"瓦哈伊特","[wahrheit]"),
        new(TownId,22,"神界","[seon]"),
        new(HigherSeonId,22,"神界 (高级地下城)","[higher_seon]"),
        new(AuctionTradeId,36,"交易 - 拍卖行","[none]")
    ];
    public static bool IsTownChannel(int id)=>id==TownId||Client110TownChannels.Any(channel=>channel.Id==id);
    private readonly byte[] _channelScript;
    private readonly byte[] _channelScript110;
    private readonly LocalChannelCatalogEntry[] _entries100;
    private readonly LocalChannelCatalogEntry[] _entries110;
    private LocalChannelCatalog(byte[] channelScript,byte[] channelScript110,LocalChannelCatalogEntry[] entries100,LocalChannelCatalogEntry[] entries110,bool includeClient110)
    {
        _channelScript=channelScript;
        _channelScript110=channelScript110;
        _entries100=entries100;
        _entries110=entries110;
        Entries=Array.AsReadOnly(includeClient110?entries110:entries100);
    }
    public IReadOnlyList<LocalChannelCatalogEntry> Entries { get; }
    public byte[] ChannelScript=>_channelScript.ToArray();
    public byte[] ChannelScriptFor(bool client110Bridge)=>(client110Bridge?_channelScript110:_channelScript).ToArray();

    // Guide menus select dedicated channel types. Only publish its listener when the raid owner is active.
    internal static IEnumerable<LocalSpecialChannel> PublishedLobbies(bool includeSpecialLobbies,bool includeRaids,bool includeClient110=false,LocalContentPhase contentPhase=LocalContentPhase.Cap110Full)
    {
        if(includeClient110)
        {
            // 110CN 桥接模式发布：魔界大战(54)、云上长安(69)、流放者山脉(72)、黑鸦之境(73)，在开启团本大厅时补齐 100 级六大团本及引导频道（23/32/45/50/67/68/76/78），以及 110CN 专属频道；
            // 所有频道均受当前 contentPhase 过滤，满编省略与神界(19)重复的神界高级地区(17)，严守频道目录上限 <= 32。
            foreach(var channel in LocalSpecialChannelRules.Channels)
            {
                if((channel.Id is EvildomWarId or WeiyangId or ExileId or BlackPurgatoryId
                        || includeRaids && channel.Id is (AntonId or LukeId or FiendwarId or PreyId or SirocoId or OzmaId))
                    && LocalContentPhaseRules.IsChannelAllowed(contentPhase,channel.Id))
                    yield return channel;
            }
            if(includeRaids)
            {
                if(LocalContentPhaseRules.IsChannelAllowed(contentPhase,LocalSpecialChannelRules.SirocoGuideChannel.Id))
                    yield return LocalSpecialChannelRules.SirocoGuideChannel;
                if(LocalContentPhaseRules.IsChannelAllowed(contentPhase,LocalSpecialChannelRules.OzmaGuideChannel.Id))
                    yield return LocalSpecialChannelRules.OzmaGuideChannel;
            }
            foreach(var channel in LocalSpecialChannelRules.Client110Channels)
                if(LocalContentPhaseRules.IsChannelAllowed(contentPhase,channel.Id))
                    yield return channel;
            yield break;
        }
        foreach(var channel in LocalSpecialChannelRules.Channels)
            if(includeSpecialLobbies||includeRaids&&channel.Id is (AntonId or LukeId or FiendwarId or PreyId or SirocoId or OzmaId))
                yield return channel;
        if(includeRaids)
        {
            yield return LocalSpecialChannelRules.SirocoGuideChannel;
            yield return LocalSpecialChannelRules.OzmaGuideChannel;
        }
    }

    public static LocalChannelCatalog Read(string path,bool includeOculus=false,bool includeSpecialLobbies=false,bool includeRaids=false,bool includeClient110=false,LocalContentPhase contentPhase=LocalContentPhase.Cap110Full)
    {
        var file=new FileInfo(path);
        if(!file.Exists)throw new FileNotFoundException("External matching channel script is required",path);
        if(file.Length is <=0 or >65536)throw new InvalidDataException("Channel script exceeds bounded input size");
        return Parse(File.ReadAllText(path,new UTF8Encoding(false,true)),includeOculus,includeSpecialLobbies,includeRaids,includeClient110,contentPhase);
    }

    public static LocalChannelCatalog Parse(string text,bool includeOculus=false,bool includeSpecialLobbies=false,bool includeRaids=false,bool includeClient110=false,LocalContentPhase contentPhase=LocalContentPhase.Cap110Full)
    {
        if(Encoding.UTF8.GetByteCount(text) is <=0 or >65536)
            throw new InvalidDataException("Channel script exceeds bounded input size");
        var sections=Regex.Matches(text,@"(?im)^\s*\[server\]");
        if(sections.Count!=1)throw new InvalidDataException("Channel script must have one local server section");
        int start=sections[0].Index,bodyStart=sections[0].Index+sections[0].Length;
        int end=text.IndexOf("[/server]",bodyStart,StringComparison.OrdinalIgnoreCase);
        if(end<0)throw new InvalidDataException("Channel script has an unterminated server section");
        string body=text[bodyStart..end];
        var rows=new Dictionary<ushort,(byte Type,string Text)>();
        string identities=includeOculus?@"(?m)^[\t ]*(19|501|251|252|63)(?=\s|$)[^\r\n]*":@"(?m)^[\t ]*(19|501|251|252)(?=\s|$)[^\r\n]*";
        foreach(Match candidate in Regex.Matches(body,identities))
        {
            ushort id=ushort.Parse(candidate.Groups[1].Value,CultureInfo.InvariantCulture);
            var row=Regex.Match(candidate.Value.Trim(),@"^\d+\s+`[^`\r\n]*`\s+(\d+)\s+`[^`\r\n]*`[^\r\n]*$");
            if(!row.Success)throw new InvalidDataException("Malformed local channel row "+id);
            if(!byte.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out byte type))
                throw new InvalidDataException("Invalid channel type");
            // Original251 is an unrelated source row. A previously published251/type13
            // is accepted for idempotent parsing; duplicate501/251 free rows are rejected.
            if(id==FreeDuelId && type!=13)continue;
            if(id==501)id=FreeDuelId;
            if(!rows.TryAdd(id,(type,row.Value.Trim())))
                throw new InvalidDataException("Invalid or duplicate local channel identity "+id);
        }
        foreach(var required in Required)
        {
            if(!rows.TryGetValue(required.Id,out var row))
                throw new InvalidDataException("Required channel is absent from the matching external script: "+required.Id);
            bool typeMatches=required.Id==TownId?row.Type is 1 or 22:row.Type==required.Type;
            if(!typeMatches)throw new InvalidDataException("Unexpected type for local channel "+required.Id);
        }
        var entries100=includeOculus?Required.Append(new LocalChannelCatalogEntry(OculusId,63,"洞察之眼")).ToArray():Required;
        var published=Required.Select(channel=>PublishRow(rows[channel.Id].Text,channel)).ToList();
        var published110=new List<string>();
        var entries110List=new List<LocalChannelCatalogEntry>();
        if(includeOculus)
        {
            if(rows.TryGetValue(OculusId,out var existing)&&existing.Type!=63)
                throw new InvalidDataException("Unexpected type for local Oculus channel 63");
            // ID63 and its endpoint are local server policy. This row derives
            // from the verified town row; unknown trailing columns stay intact.
            // An existing source63 can supply its own raw columns only with the
            // independently verified native type63 identity.
            string oculusSource=existing.Text??rows[TownId].Text;
            published.Add(PublishOculusRow(oculusSource));
        }
        if(includeSpecialLobbies||includeRaids)
        {
            var additions100=PublishedLobbies(includeSpecialLobbies,includeRaids,includeClient110:false).ToArray();
            entries100=entries100.Concat(additions100.Select(c=>new LocalChannelCatalogEntry(c.Id,c.Type,c.Name))).ToArray();
            foreach(var channel in additions100)
            {
                var baseRow=PublishRow(rows[TownId].Text,new(channel.Id,channel.Type,channel.Name));
                var row=Regex.Replace(baseRow,@"^(\d+\s+`[^`]*`\s+\d+\s+`[^`]*`(?:\s+-?\d+){5}\s+)-?\d+(\s+)-?\d+(?=\s|$)",
                    match=>match.Groups[1].Value+channel.MinimumLevel+match.Groups[2].Value+LocalProgressionRules.MaximumLevel);
                published.Add(row);
            }
        }
        if(includeClient110)
        {
            // 110CN 桥接模式：按 contentPhase 裁剪普通地区 + 交易-拍卖行 + 2 决斗 + 洞察(63) + 魔界大战(54)/云上(69)/流放(72)/黑鸦(73) + 团本 + 110CN 专属；
            // 为全阶段常驻保留魔界大战(54)且严守目录上限 <= 32，省略与神界(19)重复的地区频道 17。
            int phaseMaxLevel=LocalContentPhaseRules.MaxLevel(contentPhase);
            string phaseMaxLevelText=phaseMaxLevel.ToString(CultureInfo.InvariantCulture);
            foreach(var town in Client110TownChannels)
            {
                if(town.Id==HigherSeonId||!LocalContentPhaseRules.IsChannelAllowed(contentPhase,town.Id))continue;
                var effectiveTown=town.Id==TownId && contentPhase<LocalContentPhase.Cap110Full
                    ? town with { Name="艾尔文防线", CategoryTag="[elven_guard]" }
                    : town;
                entries110List.Add(new(effectiveTown.Id,effectiveTown.Type,effectiveTown.Name));
                published110.Add(PublishClient110TownRow(rows[TownId].Text,effectiveTown,phaseMaxLevelText));
            }
            foreach(var duel in Required.Where(c=>c.Id is FreeDuelId or RankedDuelId))
            {
                entries110List.Add(duel);
                published110.Add(PublishRow(rows[duel.Id].Text,duel,client110:true,client110MaxLevel:phaseMaxLevel));
            }
            if(includeOculus&&LocalContentPhaseRules.IsChannelAllowed(contentPhase,OculusId))
            {
                string oculusSource110=rows.TryGetValue(OculusId,out var existing110)?existing110.Text:rows[TownId].Text;
                entries110List.Add(new(OculusId,63,"洞察之眼"));
                published110.Add(PublishOculusRow(oculusSource110,client110:true,client110MaxLevel:phaseMaxLevel));
            }
            foreach(var channel in PublishedLobbies(includeSpecialLobbies,includeRaids,includeClient110:true,contentPhase:contentPhase))
            {
                string displayName=channel.Id==WeiyangId?"云上长安":channel.Name;
                entries110List.Add(new(channel.Id,channel.Type,displayName));
                var baseRow=PublishRow(rows[TownId].Text,new(channel.Id,channel.Type,displayName));
                baseRow=ReplaceCategoryTag(baseRow,Client110SpecialCategoryTag(channel.Id));
                var row110=Regex.Replace(baseRow,@"^(\d+\s+`[^`]*`\s+\d+\s+`[^`]*`(?:\s+-?\d+){5}\s+)-?\d+(\s+)-?\d+(?=\s|$)",
                    match=>match.Groups[1].Value+"1"+match.Groups[2].Value+phaseMaxLevelText);
                published110.Add(row110);
            }
        }
        else
        {
            entries110List.AddRange(entries100);
            published110.AddRange(published);
        }
        string prefix=text[..start];
        string bodyRows=string.Join("\n",published);
        string bodyRows110=string.Join("\n",published110);
        return new(EncodeScript(prefix+"[server]\n0\n"+bodyRows+"\n[/server]\n"),
            EncodeScript(prefix+"[server]\n"+Client110ChannelDirectoryPackets.DefaultServerGroup+"\n"+bodyRows110+"\n[/server]\n"),
            entries100,entries110List.ToArray(),includeClient110);
    }

    private static string PublishClient110TownRow(string source,Client110TownChannel channel,string maxLevelText="110")
    {
        var row=PublishRow(source,new(channel.Id,channel.Type,channel.Name));
        row=ReplaceCategoryTag(row,channel.CategoryTag);
        return Regex.Replace(row,@"^(\d+\s+`[^`]*`\s+\d+\s+`[^`]*`(?:\s+-?\d+){5}\s+)-?\d+(\s+)-?\d+(?=\s|$)",
            match=>match.Groups[1].Value+"1"+match.Groups[2].Value+maxLevelText);
    }

    // 110CN DNF.exe 0x3a95c37 -> 0x3aa4b10 classifies special-section channels by exact CategoryTag whitelist
    // (or clientChannelInfo.etc [isSpecialRegionChannel]=1 for 87/88); non-region rows must never inherit [elven_guard].
    private static string Client110SpecialCategoryTag(ushort id)=>id switch
    {
        WulingId=>"[xian_village]",
        OculusId=>"[oculus]",
        WeiyangId=>"[miang]",
        ExileId=>"[MTRangeOfExile]",
        BlackPurgatoryId=>"[black_purgatory]",
        NoblesseCodeId=>"[noblesse_code]",
        _=>"[none]"
    };

    private static string ReplaceCategoryTag(string row,string categoryTag)=>
        Regex.Replace(row,@"^(\d+\s+`[^`]*`\s+\d+\s+)`[^`]*`",
            match=>match.Groups[1].Value+$"`{categoryTag}`");

    // Source files remain UTF-8; the native channel-script parser consumes CN bytes.
    internal static byte[] EncodeScript(string text)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(54936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback).GetBytes(text);
    }

    private static string PublishOculusRow(string source,bool client110=false,int client110MaxLevel=110)
    {
        var row=Regex.Match(source,@"^\d+\s+`[^`]*`\s+\d+\s+`[^`]*`(?<tail>[^\r\n]*)$");
        if(!row.Success)throw new InvalidDataException("Oculus source row is malformed");
        var limits=Regex.Match(row.Groups["tail"].Value,@"^(?<prefix>(?:\s+-?\d+){5}\s+)-?\d+(?<separator>\s+)-?\d+(?=\s|$)(?<tail>.*)$");
        if(!limits.Success)throw new InvalidDataException("Oculus source level limits are missing or malformed");
        int minLevel=client110?1:LocalOculusLobbyRules.MinimumLevel;
        int maxLevel=client110?client110MaxLevel:LocalOculusLobbyRules.MinimumLevel;
        string categoryTag=client110?Client110SpecialCategoryTag(OculusId):"[the_oculus]";
        return $"63 `洞察之眼` 63 `{categoryTag}`"+limits.Groups["prefix"].Value
            +minLevel.ToString(CultureInfo.InvariantCulture)+limits.Groups["separator"].Value
            +maxLevel.ToString(CultureInfo.InvariantCulture)+limits.Groups["tail"].Value;
    }

    private static string PublishRow(string row,LocalChannelCatalogEntry channel,bool client110=false,int client110MaxLevel=110)
    {
        // The native caption reads this script label. Channel18 independently
        // retains #ch.ID: its consumer extracts the numeric ID before lookup.
        row=Regex.Replace(row,@"^\d+\s+`[^`]*`",_=>$"{channel.Id} `{channel.Name}`");
        row=Regex.Replace(row,@"^(\d+\s+`[^`]*`\s+)\d+",
            match=>match.Groups[1].Value+channel.Type.ToString(CultureInfo.InvariantCulture));
        if(channel.Id!=RankedDuelId)return row;
        // Native auto-select checks the sixth/seventh integers after the category
        // against the character level. The matching source still advertises 50..90.
        // Publish this server's supported range without modifying the resource.
        var limits=Regex.Match(row,@"^(\d+\s+`[^`]*`\s+\d+\s+`[^`]*`(?:\s+-?\d+){5}\s+)-?\d+(\s+)-?\d+(?=\s|$)(.*)$");
        if(!limits.Success)throw new InvalidDataException("Ranked channel level limits are missing or malformed");
        int maxLevel=client110?client110MaxLevel:LocalProgressionRules.MaximumLevel;
        return limits.Groups[1].Value+LocalDuelEntryRules.MinimumLevel.ToString(CultureInfo.InvariantCulture)
            +limits.Groups[2].Value+maxLevel.ToString(CultureInfo.InvariantCulture)+limits.Groups[3].Value;
    }

    public byte[] Directory(Func<ushort,int> actualPort,string advertisedAddress="127.0.0.1",bool client110Bridge=false)
    {
        ArgumentNullException.ThrowIfNull(actualPort);
        var source=client110Bridge?_entries110:_entries100;
        var channels=source.Select(channel=>new ChannelDirectoryView(channel.Id,checked((uint)actualPort(channel.Id)))).ToArray();
        return client110Bridge
            ? Client110ChannelDirectoryPackets.Directory(channels,advertisedAddress,Client110ChannelDirectoryPackets.DefaultServerGroup)
            : ChannelDirectoryPackets.Directory(channels,advertisedAddress);
    }
}

using System.Net;
using Serve100.Protocol;
using Serve100.Game;

namespace Serve100.Host;

public enum LocalPartyDirectPolicy
{
    AnyPublic,
    SameOperator,
    RelayOnly
}

public sealed class ServerOptions
{
    public string Address { get; set; } = "127.0.0.1";
    public bool CloudDirectEnabled {get;set;}
    public bool Client110BridgeEnabled { get; set; }
    public bool Client110StrictEndgameGates { get; set; }
    /// <summary>独立启用 110 军团本（伊斯/回廊/幽暗岛）、巴卡妮与巴卡尔团本的每周入场与奖励次数限制，而不强制 4 人开团或前置任务。</summary>
    public bool Client110EnforceEndgameQuotas { get; set; }
    public bool Client110BakalTestCardCompletionEnabled { get; set; }
    /// <summary>Compatibility switch for the native, server-timed Bakal ending; no client completion patch is required.</summary>
    public bool Client110BakalEventDrivenEndingEnabled { get; set; }
    public uint Client110BakalEndingMovieSeconds { get; set; } = 50;
    public uint Client110BakalEndingCardsSeconds { get; set; } = 20;
    internal bool UseClient110BakalEventDrivenEnding()
        => Client110BridgeEnabled && CloudDirectEnabled || Client110BakalEventDrivenEndingEnabled || Client110BakalTestCardCompletionEnabled;
    public bool Client110AutoResumeOrdinaryDungeon { get; set; }
    public uint? Client110StormCastleAdventureFame { get; set; }
    /// <summary>Optional plaintext byte threshold for 110CN S2C zlib compression (0 = disabled until verified on target client).</summary>
    public int Client110CompressThresholdBytes { get; set; }
    public string AdvertisedAddress {get;set;}="127.0.0.1";
    public int ChannelPort { get; set; } = 7001;
    public int GamePort { get; set; } = 10019;
    public Dictionary<int,int> AdditionalGameChannels { get; set; } = [];
    public int MaximumConnections { get; set; } = 16;
    public int ReceiveChunkBytes { get; set; } = 8192;
    public int MaximumFrameBytes { get; set; } = WireRules.MaximumFrameBytes;
    public int ReceiveQueueCapacity { get; set; } = 16;
    public int SendQueueCapacity { get; set; } = 256;
    public int MaxOutboundPendingBytes { get; set; } = 2 * 1024 * 1024;
    public int SendWriteTimeoutMilliseconds { get; set; } = 30000;
    public int SessionQueueCapacity { get; set; } = 16;
    public string NativeP2pAddress {get;set;}="127.0.0.1";
    public bool NativeP2pEnabled {get;set;}
    public string NativeP2pAdvertisedAddress {get;set;}="127.0.0.1";
    public int NativeP2pPrimaryPort {get;set;}
    public int NativeP2pSecondaryPort {get;set;}
    public bool NativePartyRelayEnabled {get;set;}=true;
    public bool NativePartyDirectEnabled {get;set;}=true;
    public LocalPartyDirectPolicy NativePartyDirectPolicy {get;set;}=LocalPartyDirectPolicy.SameOperator;
    public int NativePartyTcpRelayPort {get;set;}
    public int NativePartyUdpRelayFirstPort {get;set;}
    public int NativePartyUdpRelayPortCount {get;set;}=256;
    public void ConfigureLocalGameChannels()=>ConfigureLocalGameChannels(false);
    public void ConfigureLocalGameChannels(bool includeSpecialLobbies,bool includeRaids=false)
    {
        // Old local.json files use the source-script identity. Preserve their
        // configured port while publishing the byte-sized native identity.
        if(AdditionalGameChannels.TryGetValue(501,out int legacyFreePort))
        {
            if(AdditionalGameChannels.ContainsKey(LocalChannelCatalog.FreeDuelId))
                throw new InvalidOperationException("Configure only one free-duel endpoint: remove legacy channel 501 when channel 251 is present");
            AdditionalGameChannels.Remove(501);
            AdditionalGameChannels.Add(LocalChannelCatalog.FreeDuelId,legacyFreePort);
        }
        AdditionalGameChannels.TryAdd(LocalChannelCatalog.FreeDuelId,GamePort==0?0:10501);
        AdditionalGameChannels.TryAdd(LocalChannelCatalog.RankedDuelId,GamePort==0?0:10252);
        AdditionalGameChannels.TryAdd(LocalChannelCatalog.OculusId,GamePort==0?0:10063);
        if(Client110BridgeEnabled)
        {
            foreach(var town in LocalChannelCatalog.Client110TownChannels)
                if(town.Id!=LocalChannelCatalog.TownId&&town.Id!=LocalChannelCatalog.HigherSeonId)
                    AdditionalGameChannels.TryAdd(town.Id,GamePort==0?0:town.Port);
        }
        foreach(var channel in LocalChannelCatalog.PublishedLobbies(includeSpecialLobbies,includeRaids,includeClient110:Client110BridgeEnabled))
            AdditionalGameChannels.TryAdd(channel.Id,GamePort==0?0:channel.Port);
        Validate();
    }
    public void Validate()
    {
        if(Client110StormCastleAdventureFame is 0 or >=999999)
            throw new InvalidOperationException("Storm-Called Castle Adventure fame must be between 1 and 999998.");
        if(!IPAddress.TryParse(NativeP2pAddress,out var udpBind)||udpBind.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork
            ||!IPAddress.TryParse(NativeP2pAdvertisedAddress,out var udpPublished)||udpPublished.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork
            ||udpPublished.Equals(IPAddress.Any)||udpPublished.Equals(IPAddress.Broadcast)||udpPublished.GetAddressBytes()[0]>=224
            ||NativeP2pPrimaryPort is <0 or >65535||NativeP2pSecondaryPort is <0 or >65535
            ||NativeP2pPrimaryPort!=0&&NativeP2pPrimaryPort==NativeP2pSecondaryPort)
            throw new InvalidOperationException("Invalid native P2P identify endpoint configuration");
        if(NativePartyTcpRelayPort is <0 or >65535||NativePartyUdpRelayFirstPort is <0 or >65535
            ||NativePartyUdpRelayPortCount is <2 or >1024||NativePartyUdpRelayFirstPort+NativePartyUdpRelayPortCount-1>65535)
            throw new InvalidOperationException("Invalid native party relay port range");
        if(NativePartyRelayEnabled&&NativePartyUdpRelayFirstPort>0
            &&new[]{NativeP2pPrimaryPort,NativeP2pSecondaryPort}.Any(p=>p>=NativePartyUdpRelayFirstPort&&p<NativePartyUdpRelayFirstPort+NativePartyUdpRelayPortCount))
            throw new InvalidOperationException("UDP identify ports overlap the party relay range");
        if(!IPAddress.TryParse(Address,out var ip))throw new InvalidOperationException("Invalid listener address");
        if(Client110BakalTestCardCompletionEnabled&&(!Client110BridgeEnabled||CloudDirectEnabled||!IPAddress.IsLoopback(ip)))
            throw new InvalidOperationException("Bakal card completion testing requires the local 110CN bridge");
        if(Client110BakalEventDrivenEndingEnabled&&(!Client110BridgeEnabled||!CloudDirectEnabled))
            throw new InvalidOperationException("The production Bakal ending requires direct 110CN cloud entry.");
        if (Client110BakalEndingMovieSeconds is 0 or > 600 || Client110BakalEndingCardsSeconds is 0 or > 600)
            throw new InvalidOperationException("Bakal ending movie and card deadlines must be between 1 and 600 seconds.");
        if(CloudDirectEnabled)
        {
            if(Client110BridgeEnabled)
            {
                if(ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||ip.Equals(IPAddress.Broadcast)||ip.GetAddressBytes()[0]>=224
                    ||!IPAddress.TryParse(AdvertisedAddress,out var published)||published.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork
                    ||published.ToString()!=AdvertisedAddress||published.Equals(IPAddress.Any)
                    ||published.Equals(IPAddress.Broadcast)||published.GetAddressBytes()[0] is 0 or >=224)
                    throw new InvalidOperationException("110CN direct cloud entry requires IPv4 listeners and an advertised IPv4 address other than 127.0.0.1");
            }
            else if(ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork||ip.Equals(IPAddress.Broadcast)||ip.GetAddressBytes()[0]>=224
                ||!IPAddress.TryParse(AdvertisedAddress,out var published)||published.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork
                ||published.ToString()!=AdvertisedAddress||IPAddress.IsLoopback(published)||published.Equals(IPAddress.Any)
                ||published.Equals(IPAddress.Broadcast)||published.GetAddressBytes()[0] is 0 or >=224)
                throw new InvalidOperationException("Direct cloud entry requires IPv4 listeners and an advertised non-loopback IPv4 address");
        }
        else if(Client110BridgeEnabled)
        {
            if(!IPAddress.IsLoopback(ip)
                ||!IPAddress.TryParse(AdvertisedAddress,out var published)||published.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork
                ||published.ToString()!=AdvertisedAddress||!IPAddress.IsLoopback(published))
                throw new InvalidOperationException("110CN bridge binds and advertises loopback IPv4 addresses only");
        }
        else if(!IPAddress.IsLoopback(ip)||AdvertisedAddress!="127.0.0.1")
            throw new InvalidOperationException("Local entry binds and advertises loopback only");
        if (ChannelPort is < 0 or > 65535 || GamePort is < 0 or > 65535
            || (ChannelPort == GamePort && ChannelPort != 0)) throw new InvalidOperationException("Use distinct channel/game ports");
        if(AdditionalGameChannels.Count>31 || AdditionalGameChannels.Any(c=>c.Key is <=0 or >65535 or 19 || c.Value is <0 or >65535))
            throw new InvalidOperationException("Invalid additional game channel endpoints");
        var ports=AdditionalGameChannels.Values.Append(ChannelPort).Append(GamePort).Where(p=>p!=0).ToArray();
        if(ports.Distinct().Count()!=ports.Length||NativePartyRelayEnabled&&ports.Contains(NativePartyTcpRelayPort))throw new InvalidOperationException("Each channel needs a distinct endpoint");
        if (MaximumConnections is < 1 or > 128 || ReceiveChunkBytes is < 1 or > 65536
            || MaximumFrameBytes is < 16 or > WireRules.MaximumFrameBytes
            || Client110CompressThresholdBytes is < 0 or > WireRules.MaximumFrameBytes
            || ReceiveQueueCapacity is < 1 or > 1024 || SendQueueCapacity is < 1 or > 1024 || SessionQueueCapacity is < 1 or > 1024
            || MaxOutboundPendingBytes is < 1024 or > 64 * 1024 * 1024
            || SendWriteTimeoutMilliseconds is < 0 or > 60000)
            throw new InvalidOperationException("Invalid bounded transport capacity");
    }
}

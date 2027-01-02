namespace Serve100.Host;

/// <summary>Explicit local account scope; isolated foundation tests omit this section.</summary>
public sealed class LocalEntryOptions
{
    public bool LocalAccountEnabled { get; set; }
    public bool RaidLobbiesEnabled {get;set;}
    public bool UnlimitedRaidChallenges {get;set;}=true;
    public bool GuaranteedGoldRaidCards {get;set;}=true;
    public uint RaidMaterialMultiplier {get;set;}=10;
    public string? RaidBiddingDividendPolicy {get;set;}
    public Serve100.Game.LocalRaidBiddingDividendPolicy? RaidBiddingPolicy()=>RaidBiddingDividendPolicy switch
    {
        null or ""=>null,
        "ExcludeBuyer"=>Serve100.Game.LocalRaidBiddingDividendPolicy.ExcludeBuyer,
        "IncludeBuyer"=>Serve100.Game.LocalRaidBiddingDividendPolicy.IncludeBuyer,
        _=>throw new InvalidOperationException("Gameplay:RaidBiddingDividendPolicy must be an explicit ExcludeBuyer or IncludeBuyer choice")
    };
    public bool ClientDelegatedCombatEnabled { get; set; }
    public int ExperienceMultiplier { get; set; } = 1;
    public string ContentPhase { get; set; } = "Cap110Full";
    public int MaxLevelCap { get; set; }
    public Serve100.Game.LocalContentPhase ResolvedContentPhase() => Serve100.Game.LocalContentPhaseRules.Parse(ContentPhase);
    public int? ResolvedMaxLevelCap(bool client110Bridge)
    {
        if (MaxLevelCap > 0)
            return MaxLevelCap;
        if (!client110Bridge)
            return null;
        var phase = ResolvedContentPhase();
        return phase == Serve100.Game.LocalContentPhase.Cap110Full ? null : Serve100.Game.LocalContentPhaseRules.MaxLevel(phase);
    }
    public string ChannelScript { get; set; } = "";
    public string ClientDirectory { get; set; } = "";
    public string Launcher { get; set; } = "";
    public bool NativeTownProfile140 {get;set;}
    public bool LinkedMegaphonesEnabled {get;set;}
    private bool? _nativePartyNotices;
    public bool NativePartyNotices { get=>_nativePartyNotices??LocalAccountEnabled; set=>_nativePartyNotices=value; }
    public string[] GmAccounts { get; set; } = [];
    public bool OperatorGmEnabled { get; set; }
    public bool BattlePassAlwaysOpen {get;set;}
    public bool DisableFixedExpirations {get;set;}
    public DateTimeOffset? BattlePassStartsAt {get;set;}
    public DateTimeOffset? BattlePassEndsAt {get;set;}
    public Serve100.Game.LocalBattlePassSchedule BattlePassSchedule()
    {
        if(BattlePassAlwaysOpen)
        {
            if(BattlePassStartsAt is not null||BattlePassEndsAt is not null)
                throw new InvalidOperationException("Permanent Battle Pass requires both date overrides to be absent");
            return Serve100.Game.LocalBattlePassSchedule.Permanent;
        }
        if(BattlePassStartsAt is null&&BattlePassEndsAt is null)return Serve100.Game.LocalBattlePassSchedule.Disabled;
        if(BattlePassStartsAt is null||BattlePassEndsAt is null)throw new InvalidOperationException("Both Battle Pass dates are required");
        var schedule=new Serve100.Game.LocalBattlePassSchedule(BattlePassStartsAt.Value.ToUnixTimeSeconds(),BattlePassEndsAt.Value.ToUnixTimeSeconds());
        schedule.Validate();return schedule;
    }
    public void Validate(bool testModulesEnabled,ServerOptions server)
    {
        _=BattlePassSchedule();
        _=ResolvedContentPhase();
        int maxAllowedCap=server.Client110BridgeEnabled?110:Serve100.Game.LocalProgressionRules.MaximumLevel;
        if(MaxLevelCap!=0&&(MaxLevelCap<Serve100.Game.LocalContentPhaseRules.MinimumSupportedLevelCap||MaxLevelCap>maxAllowedCap))
            throw new InvalidOperationException($"Gameplay:MaxLevelCap must be 0 or an integer from {Serve100.Game.LocalContentPhaseRules.MinimumSupportedLevelCap} to {maxAllowedCap}");
        if(RaidBiddingPolicy() is not null&&!RaidLobbiesEnabled)
            throw new InvalidOperationException("Configured raid bidding requires Gameplay:RaidLobbiesEnabled");
        if(RaidLobbiesEnabled&&(!LocalAccountEnabled||(!NativeTownProfile140&&!server.Client110BridgeEnabled)))
            throw new InvalidOperationException("Raid lobbies require formal account entry and the matching native140 or 110CN client profile");
        if(NativePartyNotices&&!LocalAccountEnabled)
            throw new InvalidOperationException("Native party notices require the formal local account mode");
        if(LocalAccountEnabled&&!NativePartyNotices)
            throw new InvalidOperationException("Formal local entry requires native party notices and the matching current client tools");
        if(GmAccounts is null || GmAccounts.Any(a=>!Serve100.Game.LocalAccountIdentity.IsValid(a)))
            throw new InvalidOperationException("Gameplay:GmAccounts must contain valid account identities");
        if(ExperienceMultiplier is <1 or >100)
            throw new InvalidOperationException("Gameplay:ExperienceMultiplier must be an integer from 1 to 100");
        if(RaidMaterialMultiplier is <1 or >100)
            throw new InvalidOperationException("Gameplay:RaidMaterialMultiplier must be an integer from 1 to 100");
        if(ClientDelegatedCombatEnabled && !LocalAccountEnabled)
            throw new InvalidOperationException("Client delegated combat requires the isolated local account mode");
        if (LocalAccountEnabled && testModulesEnabled)
            throw new InvalidOperationException("Formal local entry and synthetic test modules require separate processes/databases");
        if (LocalAccountEnabled && string.IsNullOrWhiteSpace(ChannelScript))
            throw new InvalidOperationException("Gameplay:ChannelScript must name the external readonly matching channel script");
        if(LocalAccountEnabled && !server.CloudDirectEnabled && !System.Net.IPAddress.Loopback.Equals(System.Net.IPAddress.Parse(server.Address)))
            throw new InvalidOperationException("The matched local launcher, login and channel directory require Server:Address=127.0.0.1");
    }
}

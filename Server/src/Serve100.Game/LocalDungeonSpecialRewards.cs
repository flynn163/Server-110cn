using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalDungeonSpecialItemReward(LocalItemTemplate Template,uint Count,LocalItemAttributes Attributes,
    ImmutableArray<byte> Raw119,ImmutableArray<byte> Detail);
public sealed record LocalDungeonSpecialRewardPlan(string Policy,string ResourceHash,long Day,byte Limit,byte Ordinal,
    uint Container,ImmutableArray<LocalDungeonSpecialItemReward> Items)
{
    // Zero retains the exact persisted Ghent/v1 JSON identity.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public uint DungeonId {get;init;}
}
public sealed record LocalDungeonSpecialRewardLimit(uint Dungeon,byte Limit);
public interface ILocalDungeonSpecialRewardCatalog
{
    byte GhentDailyLimit { get; }
    ImmutableArray<LocalDungeonSpecialRewardLimit> DailyLimits=>GhentDailyLimit==0?[]:[new(LocalDungeonSpecialRewardRules.Ghent,GhentDailyLimit)];
    byte DailyLimit(uint dungeon)=>DailyLimits.FirstOrDefault(row=>row.Dungeon==dungeon)?.Limit??0;
    LocalDungeonSpecialRewardPlan? Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalDungeonState run,DateTimeOffset now);
}
/// <summary>Each granted special card owns one immutable daily ordinal and the same
/// transaction/actual grant identities as its free-card receipt. No mutable second wallet.</summary>
public static class LocalDungeonSpecialRewardRules
{
    public const uint Ghent=100000002;
    public const uint MineOfAbyss=100000176;
    public const uint MemoryLand=100000177;
    public const uint CryptOfPain=100000178;
    public const uint DarkTemple=100000179;
    public const int MaximumCounterDungeons=5;
    public const string Policy="LocalGhentResourceSpecial/v1";
    public const string MemoryLandPolicy="LocalMemoryLandResourceSpecial/v1";
    public const string MineOfAbyssPolicy="LocalMineOfAbyssResourceSpecial/v1";
    public const string CryptOfPainPolicy="LocalCryptOfPainResourceSpecial/v1";
    public const string DarkTemplePolicy="LocalDarkTempleResourceSpecial/v1";
    public const string FreeVersion="local100-free-special/v1";
    public static bool Supported(uint dungeon)=>dungeon is Ghent or MineOfAbyss or MemoryLand or CryptOfPain or DarkTemple or 100000180 or 100000181;
    // Resource aliases share one entitlement. The frozen plan still retains the
    // actual dungeon identity, so settlement cannot be replayed in another run.
    public static uint CounterDungeon(uint dungeon)=>dungeon switch
    {
        100000180 or 100000181=>DarkTemple,
        Ghent or MineOfAbyss or MemoryLand or CryptOfPain or DarkTemple=>dungeon,
        _=>throw new InvalidDataException("Unsupported daily reward dungeon")
    };
    public static uint Dungeon(LocalDungeonSpecialRewardPlan plan)=>plan.DungeonId==0?Ghent:plan.DungeonId;
    public static string PolicyFor(uint dungeon)=>CounterDungeon(dungeon) switch
    {
        Ghent=>Policy,MineOfAbyss=>MineOfAbyssPolicy,MemoryLand=>MemoryLandPolicy,
        CryptOfPain=>CryptOfPainPolicy,DarkTemple=>DarkTemplePolicy,
        _=>throw new InvalidDataException("Unsupported daily reward dungeon")
    };
    public static string Key(long day,byte ordinal,uint dungeon=Ghent)=>$"dungeon-special:{CounterDungeon(dungeon)}:{day}:{ordinal}";

    public static void Validate(LocalDungeonSpecialRewardPlan plan)
    {
        if(!Supported(Dungeon(plan))||plan.Policy!=PolicyFor(Dungeon(plan))||plan.ResourceHash is not {Length:64}||plan.ResourceHash.Any(c=>!Uri.IsHexDigit(c))
            ||plan.Day<20000101||plan.Limit is 0 or >32||plan.Ordinal>plan.Limit||plan.Items.IsDefault
            ||plan.Items.Length>16||plan.Ordinal==0&&(plan.Container!=0||!plan.Items.IsEmpty)
            ||plan.Ordinal!=0&&(plan.Container==0||plan.Items.IsEmpty))
            throw new InvalidDataException("Special card lacks its bounded frozen resource/day qualification");
        foreach(var item in plan.Items)
        {
            if(item is null||item.Template is null||!LocalItemRules.ValidTemplate(item.Template)||item.Count is 0 or >1000000
                ||item.Template.FateCollection||item.Template.AccountCommonInventory
                ||item.Raw119.IsDefault||item.Detail.IsDefault
                ||!LocalItemRules.SupportedNew(new(Guid.Empty,item.Template,item.Count,0,item.Template.FirstBagSlot,
                    item.Attributes,item.Raw119,item.Detail)))
                throw new InvalidDataException("Special card contains an unsupported complete item instance");
        }
    }

    public static void ValidateGrants(LocalDungeonSpecialRewardPlan? plan,ImmutableArray<LocalAssetGrantResult> grants)
    {
        if(grants.IsDefault)throw new InvalidDataException("Special-card actual grants are absent");
        if(plan is null)
        {
            if(!grants.IsEmpty)throw new InvalidDataException("Legacy gold-only card acquired unexpected items");
            return;
        }
        Validate(plan);
        var expected=plan.Items.GroupBy(row=>row.Template.TemplateId)
            .ToDictionary(group=>group.Key,group=>group.Sum(row=>(long)row.Count));
        if(grants.Any(grant=>grant.InstanceId==Guid.Empty||grant.Location!=0||grant.Granted==0
                ||!expected.ContainsKey(grant.TemplateId)
                ||!LocalSharedMaterialRules.GrantSlot(plan.Items.First(row=>row.Template.TemplateId==grant.TemplateId).Template,grant.Slot))
            ||grants.Select(grant=>grant.InstanceId).Distinct().Count()!=grants.Length
            ||grants.GroupBy(grant=>grant.TemplateId).Count()!=expected.Count
            ||grants.GroupBy(grant=>grant.TemplateId).Any(group=>group.Sum(grant=>(long)grant.Granted)!=expected[group.Key]))
            throw new InvalidDataException("Special card differs from the transaction's complete actual grants");
    }

    public static byte Used(LocalAssetsSnapshot assets,long day,uint dungeon=Ghent)
    {
        dungeon=CounterDungeon(dungeon);
        int used=0;bool gap=false;
        for(int ordinal=1;ordinal<=byte.MaxValue;ordinal++)
        {
            string key=Key(day,(byte)ordinal,dungeon);
            if(!assets.Receipts.TryGetValue(key,out var counter)){gap=true;continue;}
            if(gap)throw new InvalidDataException("Special-card daily ordinals have a gap");
            LocalDungeonFreeCardReceiptInput input;
            try{input=JsonSerializer.Deserialize<LocalDungeonFreeCardReceiptInput>(counter.Input)
                ??throw new InvalidDataException("Special-card counter input is absent");}
            catch(JsonException error){throw new InvalidDataException("Special-card counter input is malformed",error);}
            if(input.CharacterId!=assets.CharacterId||input.RunId==Guid.Empty
                ||input.Owner==Guid.Empty||input.Epoch<=0||input.Member!=0||input.Reward is null
                ||input.SpecialReward is not {} plan||CounterDungeon(Dungeon(plan))!=dungeon||plan.Day!=day||plan.Ordinal!=ordinal
                ||counter.Key!=key||counter.Revision<=0||counter.Revision>assets.Revision)
                throw new InvalidDataException("Special-card daily counter conflicts with its source");
            var source=LocalDungeonState.Empty with {Owner=input.Owner,Epoch=input.Epoch,CharacterId=input.CharacterId,RunId=input.RunId};
            string freeKey=LocalDungeonSettlementRules.FreeCardKey(source);
            if(input.ResultKey!=LocalDungeonSettlementRules.ResultKey(source)
                ||!LocalDungeonSettlementRules.MatchesCardJson(
                    LocalDungeonSettlementRules.FreeCardInput(source,input.Reward,plan,input.CompletionReward),counter.Input))
                throw new InvalidDataException("Special-card daily counter refers to a different settlement");
            if(!assets.Receipts.TryGetValue(freeKey,out var free)
                ||!LocalItemRules.SameReceipt(counter with {Key=freeKey},free))
                throw new InvalidDataException("Special-card daily counter lacks its jointly committed free card");
            LocalDungeonSettlementRules.ValidateFreeDelivery(source,input,free);
            used++;
        }
        return checked((byte)used);
    }

    public static ImmutableArray<LocalAssetGrant> Grants(LocalDungeonSpecialRewardPlan? plan)
    {
        if(plan is null)return [];
        Validate(plan);
        return plan.Items.Select(item=>new LocalAssetGrant(item.Template,item.Count,item.Attributes,item.Raw119,item.Detail)).ToImmutableArray();
    }
}

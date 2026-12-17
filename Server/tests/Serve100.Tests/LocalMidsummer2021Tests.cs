using Serve100.Game;
using Serve100.Protocol;
using System.Collections.Immutable;
using System.Buffers.Binary;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalMidsummer2021Tests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("110CN dual festival summer replies cannot stand in for the weather panel", DualFestivalReplyIsolation);
        string? pvf=Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        string? profile=Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        string? archiveHash=Environment.GetEnvironmentVariable("DNF110_TEST_DUAL_ARCHIVE_SHA256");
        string? summerHash=Environment.GetEnvironmentVariable("DNF110_TEST_DUAL_SUMMER_SHA256");
        if(!string.IsNullOrWhiteSpace(pvf)&&!string.IsNullOrWhiteSpace(profile)&&archiveHash is {Length:64}&&summerHash is {Length:64})
            yield return("110CN dual festival original 16 and 20 slot catalogs from matched PVF",
                ()=>DualFestivalMatchedPvf(pvf,profile,archiveHash,summerHash));
        yield return("Midsummer native collection requires a typed shared account state and exact protocol owner",Contracts);
        yield return("Midsummer C1910 preserves opaque prefix independence and ACK1910 N2090 exact independent vectors",Protocol);
        yield return("Midsummer draw freezes a nonreplacement slot and chance proof; full collection requires an explicit one-time claim",DrawAndClaim);
        yield return("Midsummer refuses missing locked expired tickets bad state and full inventory without consuming anything",Failures);
        yield return("Midsummer resource preserves all sixteen typed reward slots and rejects incomplete chance and completion metadata",Resources);
        yield return("Midsummer completion skin token preserves the exact repeated place metadata without executing its permanent unlock",SkinStorageSource);
    }
    private static Task Contracts()
    {
        Check.True(typeof(LocalAssetsSnapshot).GetProperty("Summer2021") is not null,"Midsummer account collection state is missing from the asset owner");
        Check.True(typeof(LocalAccountSnapshot).GetProperty("Summer2021") is not null,"Midsummer account collection state is missing from the account owner");
        Check.True(typeof(PacketWriter).Assembly.GetType("Serve100.Protocol.LocalMidsummer2021Packets") is not null,"Midsummer native packet owner is missing");
        return Task.CompletedTask;
    }
    private static Task Protocol()
    {
        var request=Enumerable.Range(1,17).Select(value=>(byte)value).ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(13),0);Check.Equal(0,LocalMidsummer2021Packets.Read(request).Action);
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(13),1);Check.Equal(1,LocalMidsummer2021Packets.Read(request).Action);
        Check.Bytes([1],LocalMidsummer2021Packets.Accepted());
        Check.Bytes(Convert.FromHexString("00040004000000"),LocalMidsummer2021Packets.Rejected());
        Check.Bytes(Convert.FromHexString("05000000032200000000"),LocalMidsummer2021Packets.Snapshot(5,3,34,false));
        Check.Bytes(Convert.FromHexString("FFFFFFFF04FEFF010001"),LocalMidsummer2021Packets.Snapshot(-1,4,0x1FFFE,true));
        foreach(int length in Enumerable.Range(0,21).Where(length=>length!=17))Check.Throws<ProtocolException>(()=>LocalMidsummer2021Packets.Read(new byte[length]));
        BinaryPrimitives.WriteInt32LittleEndian(request.AsSpan(13),2);Check.Throws<ProtocolException>(()=>LocalMidsummer2021Packets.Read(request));
        Check.Throws<ProtocolException>(()=>LocalMidsummer2021Packets.Snapshot(0,0,0,false));
        Check.Throws<ProtocolException>(()=>LocalMidsummer2021Packets.Snapshot(-1,5,0,false));
        Check.Throws<ProtocolException>(()=>LocalMidsummer2021Packets.Snapshot(-1,0,1,false));
        return Task.CompletedTask;
    }
    internal sealed class Catalog:ILocalMidsummer2021Catalog
    {
        public LocalMidsummer2021Definition Definition {get;set;}
        public Catalog()
        {
            byte[] kinds=[0,0,1,0,0,1,0,1,0,0,1,0,1,0,0,1];
            Definition=new(new string('A',64),Template(LocalMidsummer2021Rules.TicketId,true),1,9000,1000,0,1,4,
                Enumerable.Range(1,16).Select(index=>new LocalMidsummer2021Reward((byte)index,kinds[index-1],Template((uint)(490800000+index)),index==1?2u:1u)).ToImmutableArray(),
                Template(LocalMidsummer2021Rules.CompleteRewardId),1);
        }
        public LocalMidsummer2021Definition Get()=>Definition;
    }
    internal static LocalItemTemplate Template(uint id,bool common=false)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,new string('B',64))
        {PvfGiftItem=true,AccountCommonInventory=common,ResourceExpiration=2000000000};
    internal static (LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,Catalog Catalog) Seed()
    {
        var c=new LocalCharacter(1,0,"SUMMER",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),30,1,433,311,0,0,new string('C',64))
            {Gameplay=new LocalGameplayProfile([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]);
        var catalog=new Catalog();var next=LocalAssetsRules.PlanGrant(account,before,LocalGiftBoxRules.Grant(catalog.Get().Ticket,20,DateTimeOffset.UtcNow));
        return(account,Materialize(next),catalog);
    }
    internal static LocalAssetsSnapshot Materialize(LocalAssetsSnapshot assets)=>LocalItemRules.WithItems(assets,
        LocalItemRules.All(assets).Select(row=>row.InstanceId==Guid.Empty?row with {InstanceId=Guid.NewGuid()}:row));
    private static Task DrawAndClaim()
    {
        var(account,before,catalog)=Seed();long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var original=before;var seen=new HashSet<int>();
        Check.Throws<InvalidDataException>(()=>LocalMidsummer2021Rules.Plan(account,before,new(1,1),catalog,now));
        for(ushort step=1;step<=16;step++)
        {
            int calls=0;var plan=LocalMidsummer2021Rules.Plan(account,before,new(step,0),catalog,now,_=>{calls++;return 0;});
            Check.Equal(2,calls);Check.True(seen.Add(plan.ResultIndex));
            Check.Equal(before.Summer2021.ClaimedMask|(1u<<plan.ResultIndex),plan.Assets.Summer2021.ClaimedMask);
            Check.Equal((uint)(20-step),LocalItemRules.All(plan.Assets).Single(row=>row.Template.TemplateId==LocalMidsummer2021Rules.TicketId).Count);
            if(before.Summer2021.Chance==4&&catalog.Get().Rewards.Any(row=>row.Type==1&&(before.Summer2021.ClaimedMask&(1u<<row.Index))==0))
                Check.Equal((byte)1,catalog.Get().Rewards.Single(row=>row.Index==plan.ResultIndex).Type);
            LocalMidsummer2021Rules.ValidatePlan(account,before,plan);
            Check.Equal(2,calls); // Validation uses the frozen proof, never the original RNG.
            Check.Throws<InvalidDataException>(()=>LocalMidsummer2021Rules.ValidatePlan(account,before,plan with {ResultIndex=plan.ResultIndex==1?2:1}));
            before=Materialize(plan.Assets);account=account with {Summer2021=before.Summer2021};
        }
        Check.Equal(LocalMidsummer2021Rules.FullMask,before.Summer2021.ClaimedMask);Check.True(!before.Summer2021.CompleteClaimed);
        Check.Throws<InvalidDataException>(()=>LocalMidsummer2021Rules.Plan(account,before,new(100,0),catalog,now));
        var claim=LocalMidsummer2021Rules.Plan(account,before,new(101,1),catalog,now);
        LocalMidsummer2021Rules.ValidatePlan(account,before,claim);Check.Equal(-1,claim.ResultIndex);Check.True(claim.Assets.Summer2021.CompleteClaimed);
        Check.Equal(4u,LocalItemRules.All(claim.Assets).Single(row=>row.Template.TemplateId==LocalMidsummer2021Rules.TicketId).Count);
        Check.Equal(1u,LocalItemRules.All(claim.Assets).Single(row=>row.Template.TemplateId==LocalMidsummer2021Rules.CompleteRewardId).Count);
        var claimed=Materialize(claim.Assets);var done=account with {Summer2021=claimed.Summer2021};
        Check.Throws<InvalidDataException>(()=>LocalMidsummer2021Rules.Plan(done,claimed,new(102,1),catalog,now));
        Check.Equal(20u,LocalItemRules.All(original).Single().Count);Check.Equal(LocalMidsummer2021State.Empty,original.Summer2021);
        return Task.CompletedTask;
    }
    private static Task Failures()
    {
        var(account,before,catalog)=Seed();long now=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();var ticket=before.Items.Single();
        foreach(var invalid in new[]{new LocalMidsummer2021State(1),new(0,5),new(2,0,true)})Check.Throws<InvalidDataException>(()=>LocalMidsummer2021Rules.ValidateState(invalid));
        Check.Throws<InvalidDataException>(()=>LocalMidsummer2021Rules.Plan(account,before with {Items=[]},new(1,0),catalog,now));
        foreach(var changed in new[]{ticket with {Attributes=ticket.Attributes with {Locked=true}},ticket with {Attributes=ticket.Attributes with {ExpiresAt=now/1000-1}}})
            Check.Throws<InvalidDataException>(()=>LocalMidsummer2021Rules.Plan(account,before with {Items=[changed]},new(1,0),catalog,now));
        var fill=Template(499999999);var grant=LocalGiftBoxRules.Grant(fill,1000,DateTimeOffset.UtcNow);
        var rows=LocalItemQuickSlots.AcquisitionSlots(fill,before).Select(slot=>new LocalItemAsset(Guid.NewGuid(),fill,1000,0,(ushort)slot,grant.Attributes,grant.Raw119,[]));
        var full=before with {Items=before.Items.AddRange(rows)};
        Check.Throws<InvalidDataException>(()=>LocalMidsummer2021Rules.Plan(account,full,new(1,0),catalog,now,_=>0));
        Check.Equal(20u,ticket.Count);Check.Equal(LocalMidsummer2021State.Empty,before.Summer2021);
        var plan=LocalMidsummer2021Rules.Plan(account,before,new(1,0),catalog,now,_=>0);
        Check.Throws<InvalidDataException>(()=>LocalMidsummer2021Rules.ValidatePlan(account,before,plan with {Assets=plan.Assets with {Gold=1}}));
        Check.Throws<InvalidDataException>(()=>LocalMidsummer2021Rules.ValidatePlan(account,before,plan with {Assets=plan.Assets with {Summer2021=new(4)}}));
        return Task.CompletedTask;
    }
    internal const string ResourceText="""
        [ticket index]
        490709161 1
        [reward type]
        0 9000 1 1000
        [/reward type]
        [get chance point type]
        0
        [/get chance point type]
        [chance point type]
        1
        [chance point limit]
        4
        [reward]
        0 490709159 2 0 490709325 1 1 490709226 1 0 490709176 1 0 490709169 1 1 490709227 1 0 490709220 1 1 490709229 1 0 490709221 1 0 490709222 1 1 490709228 1 0 490709223 1 1 490709230 1 0 490709224 1 0 490709225 1 1 490709231 1
        [/reward]
        [postal]
        0 1967 1968 1 1967 1969
        [/postal]
        [complete reward]
        1967 1970 490709232 1
        [/complete reward]
        """;
    private static Task Resources()
    {
        LocalItemTemplate Get(uint id)=>Template(id,id==LocalMidsummer2021Rules.TicketId);
        var d=LocalMidsummer2021Catalog.Parse(ResourceText,new string('D',64),Get);
        Check.Equal(16,d.Rewards.Length);Check.Equal((byte)1,d.Rewards[0].Index);Check.Equal(490709159u,d.Rewards[0].Template.TemplateId);Check.Equal(2u,d.Rewards[0].Count);
        Check.Equal((byte)16,d.Rewards[^1].Index);Check.Equal(490709231u,d.Rewards[^1].Template.TemplateId);Check.Equal(6,d.Rewards.Count(row=>row.Type==1));
        Check.Equal(9000u,d.OrdinaryWeight);Check.Equal(1000u,d.SpecialWeight);Check.Equal(490709232u,d.CompleteReward.TemplateId);
        foreach(string invalid in new[]{ResourceText.Replace("0 9000 1 1000","0 9999 1 1"),ResourceText.Replace("1 490709231 1",""),
            ResourceText.Replace("[/reward]",""),ResourceText.Replace("[chance point limit]\n4","[chance point limit]\n3"),
            ResourceText+"\n[ticket index]\n490709161 1",ResourceText+"\n[unknown reward control]\n1"})
            Check.Throws<InvalidDataException>(()=>LocalMidsummer2021Catalog.Parse(invalid,new string('D',64),Get));
        return Task.CompletedTask;
    }
    private static Task SkinStorageSource()
    {
        const string text="[name]\n`Summer completion`\n[grade]\n1\n[rarity]\n3\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[account]`\n[minimum level]\n1\n[weight]\n1\n[stackable type]\n`[waste]` 0\n[expiration date]\n`2030-09-02 06:00:00`\n[action type]\n`[add skin storage]` 400000038\n[/action type]\n[action target]\n`[character]`\n[action usable place]\n`[village]`\n[/action usable place]\n[action expiration info]\n`[unlimit]`\n[action usable place]\n`[seria room]` `[village]` `[dont use assult]`\n[/action usable place]\n";
        var source=LocalPvfGiftItemTemplates.Parse(490709232,false,text,new string('E',64));
        Check.Equal(490709232u,source.TemplateId);Check.Equal(LocalItemKind.Stackable,source.Kind);Check.True(source.ResourceExpiration>0);
        foreach(string invalid in new[]{text.Replace("400000038","400000099"),text.Replace("`[seria room]` `[village]` `[dont use assult]`","`[dungeon]`"),text+"[minimum level]\n1\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(490709232,false,invalid,new string('E',64)));
        return Task.CompletedTask;
    }
    internal static Task Actual(string pvf,string profile)
    {
        using var provider=new PvfResourceProvider(pvf,profile);
        var templates=new LocalPvfItemTemplates(provider);var catalog=new LocalMidsummer2021Catalog(provider);catalog.Prepare(templates);var d=catalog.Get();
        Check.Equal(16,d.Rewards.Length);Check.Equal(6,d.Rewards.Count(row=>row.Type==1));Check.True(d.Ticket.AccountCommonInventory);
        Check.True(d.Rewards.All(row=>row.Template.ResourceExpiration is null||row.Template.ResourceExpiration>DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{Resource=d.ResourceHash,Ticket=d.Ticket.TemplateId,Complete=d.CompleteReward.TemplateId,
            Slots=d.Rewards.Select(row=>new{row.Index,row.Type,Id=row.Template.TemplateId,row.Count,row.Template.AccountCommonInventory,row.Template.ResourceExpiration})}));
        return Task.CompletedTask;
    }
}

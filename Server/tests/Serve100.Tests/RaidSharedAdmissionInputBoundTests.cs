using System.Text;
using System.Security.Cryptography;
using System.Reflection;
using System.Text.Json;
using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class RaidSharedAdmissionInputBoundTests
{
    internal static Task<(int Members,int Bytes)> MeasureActual(LocalRaidLobbyDefinition lobby,StageProgram program,int count)
        =>LocalRaidSharedPartyTests.MeasureActualAdmission(lobby,program,count);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("110CN B114 raid closed ticket does not qualify the member for joint admission",
            ()=>LocalRaidSharedPartyTests.AdmissionStockSource(104,false));
        yield return ("110CN B114 raid opaque ticket does not displace a spendable stack",
            ()=>LocalRaidSharedPartyTests.AdmissionStockSource(57,true));
        yield return ("110CN B114 raid a valid quick slot ticket still pays exactly once",
            ()=>LocalRaidSharedPartyTests.AdmissionStockSource(3,false));
        yield return ("Shared admission selects the earliest usable split ticket and preserves all other stacks",LocalRaidSharedPartyTests.AdmissionSplitTickets);
        yield return ("Shared admission checks timed tickets at the frozen start including the expiry boundary",LocalRaidSharedPartyTests.AdmissionTimedTicket);
        yield return ("Shared admission retains all sixteen members above the former 64KiB input limit",LocalRaidSharedPartyTests.AdmissionSixteenInput);
        yield return ("Shared admission input has an exact-key UTF8 bound and rejects oversize before decoding",LocalRaidSharedPartyTests.AdmissionInputBoundary);
    }
}

internal static partial class LocalRaidSharedPartyTests
{
    // Actual immutable source declarations with synthetic accounts/items only;
    // no store, listener or game actor participates in this capacity proof.
    internal static async Task<(int Members,int Bytes)> MeasureActualAdmission(LocalRaidLobbyDefinition lobby,StageProgram program,int count)
    {
        Check.True(count>=lobby.MinimumMembers&&count<=lobby.MaximumMembers&&count<=lobby.MaximumParties*4);
        var setup=await RuntimeSetup(count);await using var fixture=setup.F;
        var reserved=await fixture.Raids.ReserveRuntimeAsync(setup.P[0],Guid.NewGuid());
        Check.Equal(LocalRaidSharedRuntimeStatus.Reserved,reserved.Result);
        var original=RuntimeRequest(reserved.Reservation!);
        var identities=original.Members.ToDictionary(m=>m.Identity,m=>m.Identity with {ChannelId=lobby.ChannelType,ChannelType=lobby.ChannelType});
        var kind=lobby.RaidType==3?LocalChannelKind.Prey:lobby.RaidType==6?LocalChannelKind.Siroco:LocalChannelKind.Ozma;
        var fee=lobby.NormalEntryCosts[0];
        var members=original.Members.Select(member=>
        {
            var identity=identities[member.Identity];var actor=member.ExpectedAccount.Selected!;
            actor=actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=actor.Gameplay.Quests.Cleared.SetItem(lobby.RequiredQuest,1)}}};
            var account=member.ExpectedAccount with {Selected=actor,Characters=[actor]};
            var ticket=member.BeforeAssets.Items[0];
            ticket=ticket with {Template=ticket.Template with {TemplateId=fee.Item,StackLimit=65535},Count=fee.Count+2};
            return member with {Identity=identity,ExpectedAccount=account,BeforeAssets=member.BeforeAssets with {Items=[ticket]},
                Channel=new(kind,true,lobby.WaitingPoint){SelectionGeneration=identity.SelectionGeneration}};
        }).ToImmutableArray();
        var raid=original.Raid with {ChannelId=lobby.ChannelType,ChannelType=lobby.ChannelType,RaidType=lobby.RaidType,SourceHash=lobby.SourceHash,
            Leader=identities[original.Raid.Leader],Members=original.Raid.Members.Select((member,index)=>member with {Identity=identities[member.Identity],
                PreySlotCode=lobby.RaidType==3?checked((byte)(member.GroupNumber*10+index%4+1)):(byte)0}).ToImmutableArray()};
        var parties=original.Parties.Select(party=>party with {ChannelId=lobby.ChannelType,SourceHash=lobby.SourceHash,Leader=identities[party.Leader],
            Members=party.Members.Select(member=>member with {Identity=identities[member.Identity]}).ToImmutableArray()}).ToImmutableArray();
        var old=original.InitializationImage;
        var scope=old.Scope with {RaidType=lobby.RaidType,SourceIdentity=StageRuntimeKernel.SourceIdentity(program)};
        var image=LocalRaidInitialization.Prepare(program,scope,members.Select(m=>m.Identity.Uid).ToImmutableArray(),old.EvidenceId,old.ClockTick,
            old.ActivatedAtUtc,old.TimestampFrequency,old.OwnerSeed).Image;
        var plan=LocalRaidSharedAdmissionRules.Plan(new(raid,lobby.RaidType==3?[]:parties,lobby,program,image,members));
        Check.Equal(count,plan.Receipt.Members.Length);Check.Equal(count,plan.Debits.Length);
        Check.Equal(plan.Receipt.IntentIdentity,LocalRaidSharedAdmissionRules.DecodeDurableReceipt(plan.ReceiptInput).Receipt.IntentIdentity);
        foreach(var debit in plan.Debits)
        {
            Check.Equal(2u,debit.Assets.Items.Single().Count);
            LocalAssetsRules.ValidateGameplayPlan(debit.Member.ExpectedAccount,debit.Member.BeforeAssets,debit.Member.ExpectedAccount.Selected!,debit.Assets);
        }
        int bytes=Encoding.UTF8.GetByteCount(plan.ReceiptInput);
        Check.True(bytes<=LocalRaidSharedAdmissionRules.MaximumReceiptInputBytes);
        return(count,bytes);
    }
    internal static async Task AdmissionStockSource(ushort slot,bool opaque)
    {
        var setup=await RuntimeSetup();await using var fixture=setup.F;
        var reserved=await fixture.Raids.ReserveRuntimeAsync(setup.P[0],Guid.NewGuid());
        var original=RuntimeRequest(reserved.Reservation!);
        var member=original.Members[0];
        var source=member.BeforeAssets.Items.Single() with {Slot=slot};
        if(opaque)source=source with {Raw119=source.Raw119.SetItem(41,1)};
        var usable=source with {Slot=58,InstanceId=Guid.NewGuid(),Raw119=new byte[119].ToImmutableArray(),Count=1};
        var before=member.BeforeAssets with {BagExpansion=0,Items=opaque?[source,usable]:[source]};
        var request=original with {Members=original.Members.SetItem(0,member with {BeforeAssets=before})};
        var fees=LocalRaidSharedCosts.Select(request.Lobby.NormalEntryCosts,before,
            request.InitializationImage.ActivatedAtUtc.ToUnixTimeSeconds());
        if(slot==104)
        {
            Check.Equal(0UL,fees.Available);
            Check.Equal(LocalRaidSharedAdmissionRules.MissingTicket,fees.Refusal);
            Check.Throws<InvalidDataException>(()=>LocalRaidSharedAdmissionRules.Plan(request));
            return;
        }
        Check.Equal(opaque?1UL:3UL,fees.Available);
        Check.True(fees.Refusal is null);
        var paid=opaque?usable:source;
        Check.Equal(paid.InstanceId,fees.Chosen!.Stack!.InstanceId);
        var plan=LocalRaidSharedAdmissionRules.Plan(request);
        Check.Equal(paid.InstanceId,plan.Receipt.Members[0].TicketBefore.InstanceId);
        var left=plan.Debits[0].Assets.Items.Single();
        Check.True(LocalItemRules.Same(opaque?source:(source with {Count=2}),left));
        var decoded=LocalRaidSharedAdmissionRules.DecodeDurableReceipt(plan.ReceiptInput);
        LocalRaidSharedAdmissionRules.ValidateReceipt(request,decoded.Receipt);
    }

    internal static async Task AdmissionSplitTickets()
    {
        var setup=await RuntimeSetup();await using var fixture=setup.F;
        var reserved=await fixture.Raids.ReserveRuntimeAsync(setup.P[0],Guid.NewGuid());
        var original=RuntimeRequest(reserved.Reservation!);
        var started=original.InitializationImage.ActivatedAtUtc;
        var member=original.Members[0];var basis=member.BeforeAssets.Items.Single();
        LocalItemAsset Stack(ushort slot,int seconds,bool locked=false)
        {
            var grant=LocalGiftBoxRules.Grant(basis.Template with {PvfGiftItem=true,RelativeLifetimeSeconds=300},1,started.AddSeconds(seconds-300));
            return basis with {InstanceId=Guid.NewGuid(),Slot=slot,Count=1,Template=grant.Template,
                Attributes=grant.Attributes with {Locked=locked},Raw119=grant.Raw119};
        }
        var expired=Stack(57,0);var locked=Stack(58,25,true);
        var later=Stack(59,100);var chosen=Stack(60,50);var sameExpiry=Stack(61,50);
        var items=ImmutableArray.Create(sameExpiry,expired,later,locked,chosen);
        LocalRaidSharedAdmissionRequest Request(ImmutableArray<LocalItemAsset> rows)=>original with {
            Members=original.Members.SetItem(0,member with {BeforeAssets=member.BeforeAssets with {Items=rows}})};
        var request=Request(items);
        var plan=LocalRaidSharedAdmissionRules.Plan(request);
        // The durable manifest hashes asset state without serializing unbounded
        // receipt history, and binds the stage program via StageRuntimeKernel.SourceIdentity.
        var history=new LocalRewardReceipt("history:雪", "旧输入\n\"\\😀", "未改变");
        var historic=request.Members[0] with {BeforeAssets=request.Members[0].BeforeAssets with {Receipts=request.Members[0].BeforeAssets.Receipts.Add(history.Key,history)}};
        var historicRequest=request with {Members=request.Members.SetItem(0,historic)};
        var historicPlan=LocalRaidSharedAdmissionRules.Plan(historicRequest);
        string LegacyHash<T>(T value)
        {
            string frozen=(string)typeof(LocalRaidSharedAdmissionRules).GetMethod("Freeze",BindingFlags.Static|BindingFlags.NonPublic)!
                .MakeGenericMethod(typeof(T)).Invoke(null,[value])!;
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(frozen)));
        }
        Check.Equal(plan.Receipt.Members[0].BeforeAssetsSha256,historicPlan.Receipt.Members[0].BeforeAssetsSha256);
        Check.Equal(plan.Receipt.IntentIdentity,historicPlan.Receipt.IntentIdentity);
        using(var manifest=JsonDocument.Parse(historicPlan.Receipt.Manifest))
        {
            Check.Equal(LegacyHash(historic.BeforeAssets with {Receipts=ImmutableDictionary<string,LocalRewardReceipt>.Empty}),historicPlan.Receipt.Members[0].BeforeAssetsSha256);
            Check.Equal(LegacyHash(historic.ExpectedAccount),manifest.RootElement.GetProperty("Members")[0].GetProperty("AccountSha256").GetString()!);
            Check.Equal(StageRuntimeKernel.SourceIdentity(historicRequest.Program),manifest.RootElement.GetProperty("ProgramSha256").GetString()!);
        }
        var decodedHistoric=LocalRaidSharedAdmissionRules.DecodeDurableReceipt(historicPlan.ReceiptInput);
        LocalRaidSharedAdmissionRules.ValidateReceipt(historicRequest,decodedHistoric.Receipt);
        Check.Equal(chosen.InstanceId,plan.Receipt.Members[0].TicketBefore.InstanceId);
        var remaining=plan.Debits[0].Assets.Items;
        Check.Equal(4,remaining.Length);
        foreach(var item in items.Where(row=>row.InstanceId!=chosen.InstanceId))
            Check.True(remaining.Any(row=>LocalItemRules.Same(row,item)));
        var decoded=LocalRaidSharedAdmissionRules.DecodeDurableReceipt(plan.ReceiptInput);
        LocalRaidSharedAdmissionRules.ValidateReceipt(request,decoded.Receipt);
        Check.Throws<InvalidDataException>(()=>LocalRaidSharedAdmissionRules.Plan(Request([locked,expired])));
    }
    internal static async Task AdmissionTimedTicket()
    {
        var setup=await RuntimeSetup();await using var fixture=setup.F;
        var reserved=await fixture.Raids.ReserveRuntimeAsync(setup.P[0],Guid.NewGuid());
        var original=RuntimeRequest(reserved.Reservation!);
        var started=original.InitializationImage.ActivatedAtUtc;
        LocalRaidSharedAdmissionRequest WithLifetime(int seconds)
        {
            var member=original.Members[0];var row=member.BeforeAssets.Items.Single();
            var grant=LocalGiftBoxRules.Grant(row.Template with {PvfGiftItem=true,RelativeLifetimeSeconds=60},row.Count,started.AddSeconds(seconds-60));
            var timed=row with {Template=grant.Template,Attributes=grant.Attributes,Raw119=grant.Raw119};
            return original with {Members=original.Members.SetItem(0,member with {BeforeAssets=member.BeforeAssets with {Items=[timed]}})};
        }
        var request=WithLifetime(1);
        var plan=LocalRaidSharedAdmissionRules.Plan(request);
        Check.Equal(2u,plan.Debits[0].Assets.Items.Single().Count);
        var decoded=LocalRaidSharedAdmissionRules.DecodeDurableReceipt(plan.ReceiptInput);
        LocalRaidSharedAdmissionRules.ValidateReceipt(request,decoded.Receipt);
        Check.Throws<InvalidDataException>(()=>LocalRaidSharedAdmissionRules.Plan(WithLifetime(0)));
        Check.Throws<InvalidDataException>(()=>LocalRaidSharedAdmissionRules.Plan(WithLifetime(-1)));
    }
    internal static async Task AdmissionSixteenInput()
    {
        var setup=await RuntimeSetup(16);await using var fixture=setup.F;
        var reservation=await fixture.Raids.ReserveRuntimeAsync(setup.P[0],Guid.NewGuid());
        Check.Equal(LocalRaidSharedRuntimeStatus.Reserved,reservation.Result);
        var request=RuntimeRequest(reservation.Reservation!);var plan=LocalRaidSharedAdmissionRules.Plan(request);
        Check.True(Encoding.UTF8.GetByteCount(plan.ReceiptInput)>65536,"The complete sixteen-person proof must exercise the former limit");
        Check.Equal(16,plan.Receipt.Members.Length);Check.Equal(16,plan.Debits.Length);
        var decoded=LocalRaidSharedAdmissionRules.DecodeDurableReceipt(plan.ReceiptInput);
        Check.Equal(plan.Receipt.IntentIdentity,decoded.Receipt.IntentIdentity);
        for(int index=0;index<16;index++)
        {
            var member=request.Members[index];var next=plan.Debits[index].Assets;
            Check.Equal(2u,next.Items.Single().Count);
            LocalAssetsRules.ValidateGameplayPlan(member.ExpectedAccount,member.BeforeAssets,member.ExpectedAccount.Selected!,next);
        }
    }
    internal static async Task AdmissionInputBoundary()
    {
        var setup=await RuntimeSetup();await using var fixture=setup.F;
        var reservation=await fixture.Raids.ReserveRuntimeAsync(setup.P[0],Guid.NewGuid());
        var request=RuntimeRequest(reservation.Reservation!);var member=request.Members[0];
        var key=LocalRaidSharedAdmissionRules.Key(request.InitializationImage.Scope);
        LocalAssetsSnapshot Apply(string receiptKey,string input)=>LocalAssetMutations.PlanChange(member.ExpectedAccount,member.BeforeAssets,[],[],new(),new(receiptKey,input,"bound-test"));
        var exact=Apply(key,new('A',1024*1024));
        LocalAssetsRules.ValidateGameplayPlan(member.ExpectedAccount,member.BeforeAssets,member.ExpectedAccount.Selected!,exact);
        foreach(var otherKey in new[]{"ordinary-reward",key+"x","raid-shared-entry:v1:"+Guid.Empty.ToString("N"),key.ToUpperInvariant()})
        {
            Check.Throws<InvalidDataException>(()=>Apply(otherKey,new('A',65537)));
            var small=Apply(otherKey,new('A',65536));
            LocalAssetsRules.ValidateGameplayPlan(member.ExpectedAccount,member.BeforeAssets,member.ExpectedAccount.Selected!,small);
        }
        Check.Throws<InvalidDataException>(()=>Apply(key,new('A',1024*1024+1)));
        Check.Throws<InvalidDataException>(()=>Apply(key,new('中',349526)));
        Check.Throws<InvalidDataException>(()=>LocalRaidSharedAdmissionRules.DecodeDurableReceipt(new('A',1024*1024+1)));
        Check.Throws<InvalidDataException>(()=>LocalRaidSharedAdmissionRules.DecodeDurableReceipt(new('中',349526)));
    }
}

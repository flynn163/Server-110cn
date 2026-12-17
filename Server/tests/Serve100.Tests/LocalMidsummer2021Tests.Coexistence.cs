using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalMidsummer2021Tests
{
    private static Task DualFestivalReplyIsolation()
    {
        var request=new Client110SummerStageRequest(Client110SummerStageAction.Draw,Guid.NewGuid());
        var reply=new Client110SummerStageReply(request,Client110SummerStageStatus.Accepted,16,4,false,1u<<16,2);
        var wire=Client110SummerStageV1.WriteReply(reply);
        Check.Equal(reply,Client110SummerStageV1.ReadReply(wire,request));
        Check.Throws<ProtocolException>(()=>Client110SummerStageV1.ReadReply(wire,request with { OperationId=Guid.NewGuid() }));
        Check.Throws<ProtocolException>(()=>Client110SummerStageV1.WriteReply(reply with { Slot=20 }));
        Check.Throws<ProtocolException>(()=>Client110SummerStageV1.WriteReply(reply with { CompleteClaimed=true }));
        Check.True(LocalMidsummer2021Rules.Stage2023ReceiptPrefix!=LocalMidsummer2021Rules.Event2024ReceiptPrefix);
        return Task.CompletedTask;
    }

    private static Task DualFestivalMatchedPvf(string pvf,string profile,string archiveHash,string summerHash)
    {
        using var provider=new PvfResourceProvider(pvf,profile,sourceSha256:archiveHash,
            stableSource:true,budgetPolicy:ResourceBudgetPolicy.Client110);
        Check.Throws<InvalidDataException>(()=>LocalMidsummer2021Catalog.PrepareCoexistingPair(provider,new string('0',64),summerHash));
        Check.Throws<InvalidDataException>(()=>LocalMidsummer2021Catalog.PrepareCoexistingPair(provider,archiveHash,new string('0',64)));
        var (spring,summer)=LocalMidsummer2021Catalog.PrepareCoexistingPair(provider,archiveHash,summerHash);
        Check.True(spring.Get().IsClient110Event2024 && !spring.Get().IsClient110Stage2023);
        Check.True(summer.Get().IsClient110Stage2023 && !summer.Get().IsClient110Event2024);
        Check.Equal(20,spring.Get().Rewards.Length);
        Check.Equal(16,summer.Get().Rewards.Length);
        Check.True(spring.Get().Ticket.TemplateId!=summer.Get().Ticket.TemplateId);
        Check.Equal(LocalMidsummer2021Rules.Stage2023Complete,summer.Get().CompleteReward.TemplateId);
        return Task.CompletedTask;
    }
}

using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Unmounted adapter for a negotiated summer-stage session. No legacy fallback and no standalone listener.</summary>
internal static class Client110SummerStageIsolated
{
    internal static async ValueTask<byte[]> HandleAsync(
        byte negotiatedVersion, ReadOnlyMemory<byte> body, ushort sequence,
        Guid owner, Func<(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets)> snapshot,
        Func<LocalMidsummer2021Command,CancellationToken,ValueTask<LocalMidsummer2021Outcome>> submitStageOnly,
        CancellationToken token)
    {
        if(negotiatedVersion!=Client110SummerStageV1.Version||owner==Guid.Empty)
            throw new ProtocolException("Summer stage was not negotiated for the current owner");
        var request=Client110SummerStageV1.ReadRequest(body.Span);
        token.ThrowIfCancellationRequested();
        var (account,assets)=snapshot();
        ValidateOwner(owner,account,assets);
        var status=Client110SummerStageStatus.Accepted;
        byte slot=0;
        if(request.Action!=Client110SummerStageAction.Snapshot)
        {
            var command=new LocalMidsummer2021Command(sequence,request.Action==Client110SummerStageAction.Draw?0:1)
                {StageOperationId=request.OperationId};
            var result=await submitStageOnly(command,token);
            if(result.Assets is null || result.Result is LocalMidsummer2021Status.LeaseLost or LocalMidsummer2021Status.PersistenceFailure)
                throw new ProtocolException("Summer stage commit not confirmed");
            account=result.Account;
            assets=result.Assets;
            ValidateOwner(owner,account,assets);
            status=result.Result switch
            {
                LocalMidsummer2021Status.Drawn when request.Action==Client110SummerStageAction.Draw
                    =>Client110SummerStageStatus.Accepted,
                LocalMidsummer2021Status.Claimed when request.Action==Client110SummerStageAction.Claim
                    =>Client110SummerStageStatus.Accepted,
                LocalMidsummer2021Status.Replay=>Client110SummerStageStatus.Replay,
                LocalMidsummer2021Status.Rejected=>Client110SummerStageStatus.Rejected,
                _=>throw new ProtocolException("Invalid summer stage executor result")
            };
            if(status!=Client110SummerStageStatus.Rejected
                &&(!LocalMidsummer2021Rules.TryReadStage2023Replay(assets,account,command,out int committedIndex)
                    ||committedIndex!=result.ResultIndex))
                throw new ProtocolException("Summer stage commit receipt does not match the request");
            if(request.Action==Client110SummerStageAction.Draw && status!=Client110SummerStageStatus.Rejected)
            {
                if(result.ResultIndex is <1 or >16)throw new ProtocolException("Invalid summer stage draw result");
                slot=checked((byte)result.ResultIndex);
            }
        }
        var state=LocalMidsummer2021Rules.ReadClient110State(assets,account,true);
        uint tickets=0;
        foreach(var item in LocalItemRules.All(assets))
            if(item.Location==LocalItemRules.CommonInventoryLocation
                &&item.Template.TemplateId==LocalMidsummer2021Rules.Stage2023Ticket)
                tickets=checked(tickets+item.Count);
        return Client110SummerStageV1.WriteReply(new(request,status,slot,state.Chance,
            state.CompleteClaimed,state.ClaimedMask,tickets));
    }

    private static void ValidateOwner(Guid owner,LocalAccountSnapshot account,LocalAssetsSnapshot assets)
    {
        if(account.OwnerGuid!=owner || account.Phase!=LocalEntryPhase.TownReady || account.Selected is null)
            throw new ProtocolException("Summer stage requires the authenticated owner in town");
        LocalAssetsRules.Validate(assets,account);
    }
}

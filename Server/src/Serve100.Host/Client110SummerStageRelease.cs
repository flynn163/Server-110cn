using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;
namespace Serve100.Host;
internal sealed record Client110SummerStageRelease(LocalMidsummer2021Catalog Summer)
{
    internal const string EnableVariable="DNF110_STAGE_DUAL_RELEASE";

    // Cloud admission has already authenticated the connection. A body cannot choose an account.
    // Bind the new operation to that admission AND its existing TownReady session owner.
    internal bool Allows(RouteContext context)
    {
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        return context.Client110Bridge
            &&CloudTunnelTicket.ValidAccount(context.AuthenticatedAccount)
            &&account is {Phase:LocalEntryPhase.TownReady, Selected:not null}
            &&string.Equals(account.Account,context.AuthenticatedAccount,StringComparison.Ordinal)
            &&LocalEntryRules.Owns(account,context.Session.Id);
    }

    internal sealed class Executor(ILocalAssetsStore store,LocalMidsummer2021Catalog summer,ICommandExecutor inner):ICommandExecutor
    {
        private readonly LocalMidsummer2021Executor stage=new(store,summer);
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is LocalMidsummer2021Command {StageOperationId:not null}
                ?stage.ExecuteAsync(command,context,token):inner.ExecuteAsync(command,context,token);
    }
}
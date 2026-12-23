using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalRaidSharedCostCommand(byte Kind):SessionCommand;

internal static class LocalRaidSharedCosts
{
    internal sealed record Selection(ImmutableArray<LocalRaidAdmissionStock> Stocks,LocalRaidAdmissionStock? Chosen,
        ulong Available,string? Refusal);

    // Both the stock query and the frozen debit must choose the same instance from an ordinary bag.
    internal static Selection Select(ImmutableArray<LocalRaidEntryCost> costs,LocalAssetsSnapshot assets,long when)
    {
        var inventory=assets.Items.Where(row=>row.Location==0).ToLookup(row=>row.Template.TemplateId);
        var stocks=ImmutableArray.CreateBuilder<LocalRaidAdmissionStock>(costs.Length);
        LocalRaidAdmissionStock? chosen=null;
        ulong available=0;
        foreach(var cost in costs)
        {
            var candidates=inventory[cost.Item];
            if(candidates.Any(row=>row.Template.Kind!=LocalItemKind.Stackable))
                throw new InvalidDataException("Admission fees require ordinary stackable items");
            // Keep locked tickets for the specific refusal. Neither a closed legacy slot nor an
            // unrecognized item core may contribute to stock or displace a usable instance.
            var rows=candidates.Where(row=>LocalItemQuickSlots.OpenInventory(row,assets)
                &&(row.Attributes.Locked||LocalItemRules.OrdinaryUsable(row))).ToArray();
            // Preserve source fee order. Within a fee prefer a usable sufficient stack, then the earliest expiry.
            var ticket=rows.OrderByDescending(row=>row.Count>=cost.Count)
                .ThenByDescending(Usable).ThenBy(row=>row.Attributes.ExpiresAt??long.MaxValue)
                .ThenBy(row=>row.Slot).FirstOrDefault();
            var stock=new LocalRaidAdmissionStock(stocks.Count,cost.Item,cost.Count,ticket);
            stocks.Add(stock);
            if(chosen is not null)continue;
            available=rows.Where(Usable).Aggregate(0UL,(total,row)=>total+row.Count);
            if(ticket is not null&&ticket.Count>=cost.Count)chosen=stock;
        }
        string? refusal=chosen?.Stack is not {} selected?LocalRaidSharedAdmissionRules.MissingTicket
            :selected.Attributes.Locked?LocalRaidSharedAdmissionRules.LockedTicket
            :selected.Attributes.ExpiresAt<=when?LocalRaidSharedAdmissionRules.ExpiredTicket:null;
        return new(stocks.MoveToImmutable(),chosen,available,refusal);

        bool Usable(LocalItemAsset row)=>!row.Attributes.Locked&&!(row.Attributes.ExpiresAt<=when);
    }

    public static async ValueTask<CommandEffect> ReadAsync(LocalRaidSharedCostCommand command,CommandContext context,
        LocalRaidRecruiting recruiting,ILocalEntryStore entries,ILocalAssetsStore assets,ILocalRaidLobbyCatalog? catalog,CancellationToken token)
    {
        var caller=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var projection=context.Snapshot.Get<LocalRaidState>();
        CommandEffect Rejected(string reason)=>new("LocalRaid",new LocalRaidOutcome(LocalRaidStatus.Rejected,caller,projection,Reason:reason));
        if(command.Kind is not (0 or 1)||catalog is null||!recruiting.TryGetIdentity(context.SessionId,out var identity))
            return Rejected("A current real raid member and supported stock query are required");
        var state=recruiting.Snapshot;
        if(!state.Memberships.TryGetValue(identity.Account,out var membership)||membership.Identity!=identity
            ||!state.Raids.TryGetValue(membership.RaidId,out var raid)||LocalRaidLobbyRules.ForChannel(catalog,raid.RaidType,raid.ChannelType) is not {} rules
            ||!LocalRaidLobbyRules.Valid(rules)||rules.SourceHash!=raid.SourceHash||rules.NormalEntryCosts.IsDefaultOrEmpty
            ||rules.NormalEntryCosts.Any(cost=>cost.Item==0||cost.Count is 0 or >32767))return Rejected("The current complete raid stock source is unavailable");
        try
        {
            rules=LocalRaidModeRules.Lobby(rules,raid.Mode);
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            bool running=state.Runtimes.TryGetValue(raid.RaidId,out var runtime)
                &&runtime.Phase==LocalRaidSharedRuntimePhase.Running;
            var queried=running
                ?raid.Members.Where(member=>!runtime!.DisconnectedMembers.ContainsKey(member.Identity.Account)
                    &&!runtime.RetiredBindings.Contains(member.Identity)).ToArray()
                :raid.Members.ToArray();
            var tasks=new Task<LocalRaidMemberCost>[queried.Length];
            for(int i=0;i<queried.Length;i++)
            {
                var member=queried[i];
                tasks[i]=ReadMemberCostAsync(member.Identity,rules.NormalEntryCosts,now,recruiting,entries,assets,token);
            }
            var rows=await Task.WhenAll(tasks);
            if(!ReferenceEquals(recruiting.Snapshot.Raids,state.Raids)||queried.Any(member=>
                !recruiting.TryGetIdentity(member.Identity.Session.Id,out var actual)||actual!=member.Identity))
                return Rejected("The complete stock roster changed during its read");
            return new("LocalRaid",new LocalRaidOutcome(LocalRaidStatus.Costs,caller,projection){Costs=[..rows]});
        }
        catch(InvalidDataException error){return Rejected(error.Message);}
        catch(LocalEntryLeaseException){return Rejected("A queried member's actual durable lease changed");}
    }

    private static async Task<LocalRaidMemberCost> ReadMemberCostAsync(LocalPlayerIdentity player,
        ImmutableArray<LocalRaidEntryCost> costs,long now,LocalRaidRecruiting recruiting,
        ILocalEntryStore entries,ILocalAssetsStore assets,CancellationToken token)
    {
        if(!recruiting.TryGetIdentity(player.Session.Id,out var actual)||actual!=player)
            throw new LocalEntryLeaseException();
        var memberSnapshot=player.Session.Snapshot;
        var cachedAccount=memberSnapshot.Get<LocalAccountSnapshot>();
        if(cachedAccount is null||!LocalEntryRules.Owns(cachedAccount,player.OwnerGuid)||cachedAccount.Account!=player.Account
            ||cachedAccount.Epoch!=player.Epoch||cachedAccount.Selected?.Id!=player.Uid||cachedAccount.Phase!=LocalEntryPhase.TownReady)
            throw new LocalEntryLeaseException();
        var account=await entries.IsLocalEntryCurrentAsync(cachedAccount,token)
            ?cachedAccount
            :await entries.ReadLocalEntryAsync(player.OwnerGuid,player.Epoch,token);
        if(!LocalEntryRules.Owns(account,player.OwnerGuid)||account.Account!=player.Account
            ||account.Epoch!=player.Epoch||account.Selected?.Id!=player.Uid||account.Phase!=LocalEntryPhase.TownReady)
            throw new LocalEntryLeaseException();
        var cached=memberSnapshot.Get<LocalAssetsSnapshot>();
        LocalAssetsSnapshot stock;
        if(ReferenceEquals(account,cachedAccount)&&cached is not null&&cached.Current(account))
        {
            LocalAssetsRules.Validate(cached,account);
            stock=cached;
        }
        else
        {
            stock=await assets.ReadAssetsAsync(account,cached?.BelongsTo(account)==true?cached:null,token);
            LocalAssetsRules.Validate(stock,account);
        }
        var fees=Select(costs,stock,now);
        return new(player.Uid,fees.Refusal is null,fees.Available);
    }
}

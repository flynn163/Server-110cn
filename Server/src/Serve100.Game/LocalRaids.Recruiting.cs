namespace Serve100.Game;

public sealed partial class LocalRaidExecutor
{
    private async ValueTask<CommandEffect> Recruit(SessionCommand command,CommandContext context,LocalAccountSnapshot account,
        LocalChannelState channel,LocalRaidState? old,LocalRaidLobbyDefinition rules,CancellationToken token)
    {
        CommandEffect Reject(string reason)=>command is LocalPartyLeaveCommand
            ?new("LocalPartyLeave",new LocalPartyLeaveOutcome(false,account,Reason:reason))
            :new("LocalRaid",new LocalRaidOutcome(LocalRaidStatus.Rejected,account,old,Reason:reason));
        if(!recruiting!.TryGetIdentity(context.SessionId,out var player))return Reject("A current real game connection is required for recruiting");
        if(command is LocalRaidLeaveCommand {Member:0})return Reject("Only a real current member may leave or be removed");
        var shared=command switch
        {
            LocalRaidCreateCommand create=>await recruiting.CreateAsync(player,create,token),
            LocalRaidModifyCommand modify=>await recruiting.ModifyAsync(player,modify,token),
            LocalRaidRefreshCommand=>await recruiting.ListAsync(player,token),
            LocalRaidApplyCommand apply=>await recruiting.ApplyAsync(player,apply.TargetLeaderUid,apply.SummaryRaw,apply.AuxiliaryRaw,token),
            LocalRaidApproveCommand approve=>await recruiting.ApproveAsync(player,approve.ApplicantUid,token),
            LocalRaidLeaveCommand leave=>await recruiting.LeaveAsync(player,leave.Member,token),
            LocalRaidManageCommand manage=>await recruiting.ManageAsync(player,manage,token),
            LocalRaidPartyCreateCommand create=>await recruiting.CreatePartyAsync(player,create,token),
            LocalRaidPartyAutoConfirmCommand confirm=>await recruiting.AutoConfirmAsync(player,confirm,token),
            LocalPartyLeaveCommand leaveParty=>await recruiting.LeavePartyAsync(player,leaveParty,token),
            _=>throw new InvalidOperationException("Unregistered shared raid command")
        };
        // The shared publication is already committed. Cancellation or a later
        // transport failure cannot roll it back or repeat the membership change.
        if(shared.Raid?.Phase==LocalRaidPhase.Running&&shared.Status is LocalRaidRecruitStatus.PartyConfirmed or LocalRaidRecruitStatus.PartyReplay)
            return new("LocalRaid",new LocalRaidOutcome(LocalRaidStatus.PartyReplay,account,old){Recruiting=shared});
        if(shared.Raid?.Phase==LocalRaidPhase.Running&&shared.Status is LocalRaidRecruitStatus.GroupChanged or LocalRaidRecruitStatus.GroupReplay)
            return new("LocalRaid",new LocalRaidOutcome(shared.Status==LocalRaidRecruitStatus.GroupChanged
                ?LocalRaidStatus.GroupChanged:LocalRaidStatus.GroupReplay,account,old){Recruiting=shared});
        var projected=recruiting.Project(player,shared);
        var party=recruiting.ProjectParty(player,shared);
        var previousParty=context.Snapshot.Get<LocalRaidSubpartyState>();
        if(command is LocalPartyLeaveCommand)
        {
            bool accepted=shared.Status!=LocalRaidRecruitStatus.Rejected;
            var removed=shared.PreviousParties.SingleOrDefault(previous=>previous.Members.Any(member=>member.Identity==player));
            return new("LocalPartyLeave",new LocalPartyLeaveOutcome(accepted,account,accepted?removed?.Index:null,
                Reason:shared.Reason,RaidParty:accepted&&previousParty is {Active:true}?previousParty with {Active=false}:null)
                {Recruiting=shared,Raid=accepted?projected:null});
        }
        LocalRaidStatus status=shared.Status switch
        {
            LocalRaidRecruitStatus.Created=>LocalRaidStatus.Created,LocalRaidRecruitStatus.CreateReplay=>LocalRaidStatus.CreateReplay,
            LocalRaidRecruitStatus.Modified=>LocalRaidStatus.Modified,LocalRaidRecruitStatus.ModifyReplay=>LocalRaidStatus.ModifyReplay,
            LocalRaidRecruitStatus.List=>LocalRaidStatus.List,LocalRaidRecruitStatus.Applied=>LocalRaidStatus.Applied,
            LocalRaidRecruitStatus.ApplyReplay=>LocalRaidStatus.ApplyReplay,LocalRaidRecruitStatus.Approved=>LocalRaidStatus.Approved,
            LocalRaidRecruitStatus.ApprovalReplay=>LocalRaidStatus.ApprovalReplay,LocalRaidRecruitStatus.Left=>LocalRaidStatus.Left,
            LocalRaidRecruitStatus.LeaveReplay=>LocalRaidStatus.LeaveReplay,
            LocalRaidRecruitStatus.GroupChanged=>LocalRaidStatus.GroupChanged,LocalRaidRecruitStatus.GroupReplay=>LocalRaidStatus.GroupReplay,
            LocalRaidRecruitStatus.PartyCreated=>LocalRaidStatus.PartyCreated,
            LocalRaidRecruitStatus.PartyReplay or LocalRaidRecruitStatus.PartyConfirmed=>LocalRaidStatus.PartyReplay,_=>LocalRaidStatus.Rejected
        };
        // The central owner has removed the member, while normal recruiting
        // projection still sees the previous running state on this session.
        if(status==LocalRaidStatus.Left&&projected is null
            &&command is LocalRaidLeaveCommand leaveSelf&&leaveSelf.Member==player.Uid
            &&old is {Phase:LocalRaidPhase.Running}
            &&old.Current(account,channel)&&shared.PreviousRaid?.RaidId==old.RaidId)
            projected=old with {Phase=LocalRaidPhase.None,Members=[],GroupNumber=0,PreySlotCode=0,SharedVersion=shared.Version};
        // A leader's departure or member kick can retire a different player's membership.
        // The qualified player's own queue releases its transient waiting point;
        // no persistent town coordinates or another player's state are written.
        bool returnLobby=status==LocalRaidStatus.Left&&projected is {Phase:LocalRaidPhase.None}
            ||status!=LocalRaidStatus.Rejected&&projected is {Phase:LocalRaidPhase.None}&&LocalRaidLobbyRules.IsWaitingPoint(channel.Position,rules);
        var outcome=new LocalRaidOutcome(status,account,projected??old,status!=LocalRaidStatus.Rejected&&projected is not null,
            shared.Reason,returnLobby?channel with {Position=rules.RecruitingPoint,LastTransition=null}:null)
            {Recruiting=shared,Party=party,ApplyParty=status!=LocalRaidStatus.Rejected&&party is not null};
        if(status!=LocalRaidStatus.Rejected&&party is null)
            outcome=RetireSubparty(outcome,context.Snapshot.Get<LocalRaidSubpartyState>(),account);
        return new("LocalRaid",outcome);
    }
}

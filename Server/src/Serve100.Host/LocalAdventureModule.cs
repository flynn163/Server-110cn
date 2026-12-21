using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static class LocalAdventureModule
{
    public static async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,
        LocalAdventureDirectory directory,CancellationToken token)
    {
        LocalAdventureRequest command;
        uint profileMode = 0;
        try
        {
            switch(packet.Opcode)
            {
                case LocalAdventurePackets.CheckName:
                case LocalAdventurePackets.CreateName:
                    command=new(packet.Opcode==LocalAdventurePackets.CheckName?LocalAdventureOperation.CheckName:LocalAdventureOperation.CreateName,
                        directory,Name:LocalAdventurePackets.ReadName(packet.Opcode,packet.Body));
                    break;
                case LocalAdventurePackets.ProfileRequest:
                    if (context.Client110Bridge && (packet.Body.Length < 2
                        || System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet.Body) == 0))
                    {
                        await Send(context, 1, packet.Opcode, packet.Sequence, LocalAdventurePackets.Rejected(3), token);
                        return new("Client110AdventureProfileTargetZeroIgnored");
                    }
                    var profileRequest=LocalAdventurePackets.ReadProfileRequest(packet.Body,context.Client110Bridge);
                    profileMode=profileRequest.Mode;
                    command=new(LocalAdventureOperation.Profile,directory,Target:profileRequest.Target);
                    if(command.Target!=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id)
                        return await LocalCharacterInfoModule.ProjectAsync(context,command.Target,directory,packet.Sequence,token,profileMode);
                    break;
                case LocalAdventurePackets.SelectChallenge:
                    command=new(LocalAdventureOperation.SelectChallenge,directory,Target:LocalAdventurePackets.ReadChallengeCategory(packet.Body));
                    break;
                case LocalAdventurePackets.Remove:
                case LocalAdventurePackets.Candidates:
                    var profession=LocalAdventurePackets.ReadProfession(packet.Body);
                    command=new(packet.Opcode==LocalAdventurePackets.Remove?LocalAdventureOperation.Remove:LocalAdventureOperation.Candidates,directory,Job:profession.Job,Packed:profession.Packed);
                    break;
                default:
                    var request=LocalAdventurePackets.ReadRegistration(packet.Body);
                    command=new(LocalAdventureOperation.Register,directory,Job:request.Job,Packed:request.Packed,GroupTag:request.Tag,Token:request.Token);
                    break;
            }
        }
        catch(ProtocolException ex) when (context.Client110Bridge)
        {
            await Send(context,1,packet.Opcode,packet.Sequence,LocalAdventurePackets.Rejected(3),token);
            return new("LocalAdventureInvalidRequest",ex.Message);
        }
        SessionResult effect;
        try
        {
            effect=await context.Session.SubmitAsync(command,token);
        }
        catch(LocalEntryLeaseException)
        {
            throw new ProtocolException("Adventure owner LeaseLost");
        }
        var result=(LocalAdventureOutcome)effect.Outcome!;
        var account=result.Account;
        byte[] body;
        if(context.Client110Bridge && command.Operation==LocalAdventureOperation.Profile)
        {
            if(result.Error!=0)
            {
                body=LocalAdventurePackets.Rejected(result.Error);
            }
            else if(profileMode==2)
            {
                byte[] achievementTail=await Client110AchievementModule.TryBuildNoticeBodyAsync(context,token)
                    ?? Client110AchievementPackets.Notice([],[]);
                body=Client110AccountFlagModule.BuildCollection110(account,directory,ack:true,trailingData:achievementTail);
            }
            else
            {
                if(account.Selected!=null)
                    await Send(context,0,LocalAdventurePackets.ProfileNotice,packet.Sequence,
                        Client110AccountFlagModule.BuildCollection110(account,directory,ack:false),token);
                body=Client110AccountFlagModule.BuildProfile110(account,ack:true,mode:1);
            }
        }
        else if(result.Error!=0)body=!context.Client110Bridge && command.Operation is LocalAdventureOperation.Profile or LocalAdventureOperation.SelectChallenge?[0]:LocalAdventurePackets.Rejected(result.Error);
        else switch(command.Operation)
        {
            case LocalAdventureOperation.CheckName:
            case LocalAdventureOperation.CreateName:body=LocalAdventurePackets.NameAccepted(command.Name!);break;
            case LocalAdventureOperation.Remove:body=[1];break;
            case LocalAdventureOperation.SelectChallenge:body=new PacketWriter().U8(1).U16(command.Target).Bytes();break;
            case LocalAdventureOperation.Profile:body=Profile(account,directory,true);break;
            case LocalAdventureOperation.Candidates:
                var rows=result.Selection!.Rows.Select(row=>new LocalAdventureMemberView(command.Job,
                    (byte)(result.Profession!.Value&255),row.Level,(byte)(row.Packed>>4),row.Mastery,row.Name,row.Token)).ToArray();
                body=LocalAdventurePackets.CandidateList(LocalAdventureRules.CandidateGroup,rows);break;
            default:
                var key=result.Profession!.Value;
                var member=account.Characters.Single(c=>c.Id==account.Adventure.Representatives[key]);
                body=context.Client110Bridge
                    ?LocalAdventurePackets.Registered110(LocalAdventureRules.CandidateGroup,Member(directory,key,member))
                    :LocalAdventurePackets.Registered(LocalAdventureRules.CandidateGroup,Group(account,directory,directory.Groups[key]),Member(directory,key,member));
                break;
        }
        await Send(context,1,packet.Opcode,packet.Sequence,body,token);
        if(result.Error==0)
        {
            if(context.Client110Bridge)
            {
                if(command.Operation==LocalAdventureOperation.CreateName)
                {
                    await Send(context,0,LocalAdventurePackets.NameNotice,packet.Sequence,
                        LocalAdventurePackets.AccountName110(account.Adventure.Name),token);
                    await Client110AccountFlagModule.SynchronizeTown110Async(context,account,packet.Sequence,token,directory:directory);
                }
                else if(command.Operation==LocalAdventureOperation.SelectChallenge)
                    await SendChallengeList(context,account,directory,packet.Sequence,token);
                else if(command.Operation is LocalAdventureOperation.Register or LocalAdventureOperation.Remove && account.Selected!=null)
                {
                    await Send(context,0,LocalAdventurePackets.ProfileNotice,packet.Sequence,
                        Client110AccountFlagModule.BuildCollection110(account,directory,ack:false),token);
                }
            }
            else if(account.Selected!=null)
            {
                if(command.Operation==LocalAdventureOperation.CreateName)
                    await SynchronizeAsync(context,account,directory,packet.Sequence,token);
                else if(command.Operation==LocalAdventureOperation.SelectChallenge)
                    await SendChallengeList(context,account,directory,packet.Sequence,token);
                else if(command.Operation is LocalAdventureOperation.Register or LocalAdventureOperation.Remove)
                    await Send(context,0,LocalAdventurePackets.ProfileNotice,packet.Sequence,Profile(account,directory,false),token);
            }
        }
        return new("LocalAdventure"+command.Operation,result.Status);
    }

    public static async ValueTask SynchronizeAsync(RouteContext context,LocalAccountSnapshot account,LocalAdventureDirectory directory,ushort seq,CancellationToken token,byte[]? aradConquestEntry=null)
    {
        var state=account.Adventure;
        if(state.Name!=null&&account.Selected!=null)
            await Send(context,0,LocalAdventurePackets.ProfileNotice,seq,Profile(account,directory,false),token);
        await LocalAdventureEconomyModule.SendProgressAsync(context,account,seq,token);
        await Send(context,0,LocalAdventurePackets.NameNotice,seq,LocalAdventurePackets.AccountName(state.Name),token);
        if(state.Name!=null&&account.Phase==LocalEntryPhase.TownReady&&!directory.Challenges.IsEmpty)
            await SendChallengeList(context,account,directory,seq,token);
        if(account.Phase==LocalEntryPhase.TownReady&&account.Selected is {} selected&&!LocalTutorialRules.Pending(selected)
            &&(state.Name!=null||aradConquestEntry!=null)&&directory.DailyAradTokens!=0)
        {
            await Send(context,0,LocalAradDailyModule.AccountNotice,seq,LocalAradDailyModule.AccountBody(state.Arad,DateTimeOffset.UtcNow),token);
            if(aradConquestEntry!=null)await Send(context,0,1969,seq,aradConquestEntry,token);
        }
    }

    private static LocalAdventureChallengeView Challenge(LocalAdventureChallenge row,int level,int maxLevelCharacters)
        =>new(row.Type,row.Id,row.Progress(level,maxLevelCharacters),row.Complete(level,maxLevelCharacters));

    internal static ValueTask SendChallengeList(RouteContext context,LocalAccountSnapshot account,LocalAdventureDirectory directory,
        ushort seq,CancellationToken token)
    {
        var state=account.Adventure;
        int maxLevelCharacters=account.MaxLevelCharacterCount;
        var unlocked=directory.UnlockedCategories(state.Level,maxLevelCharacters);
        ushort selected=unlocked.Contains(state.SelectedChallengeCategory)?state.SelectedChallengeCategory:(ushort)0;
        var rows=directory.Challenges.Select(row=>Challenge(row,state.Level,maxLevelCharacters)).ToArray();
        return Send(context,0,LocalAdventurePackets.ChallengeListNotice,seq,LocalAdventurePackets.ChallengeList(rows,unlocked,selected),token);
    }

    public static async ValueTask SendChallengeLevelChangesAsync(RouteContext context,LocalAccountSnapshot before,LocalAccountSnapshot after,
        LocalAdventureDirectory directory,ushort sequence,CancellationToken token)
    {
        if(after.Adventure.Name==null||after.Selected==null||directory.Challenges.IsEmpty)return;
        int oldLevel=before.Adventure.Level,newLevel=after.Adventure.Level;
        if(oldLevel==newLevel&&before.Characters==after.Characters)return;
        int oldCount=before.MaxLevelCharacterCount,newCount=after.MaxLevelCharacterCount;
        if(oldLevel==newLevel&&oldCount==newCount)return;
        var unlocked=directory.UnlockedCategories(newLevel,newCount);
        foreach(var row in directory.Challenges.Where(row=>row.Progress(oldLevel,oldCount)!=row.Progress(newLevel,newCount)))
            await Send(context,0,LocalAdventurePackets.ChallengeDeltaNotice,sequence,
                LocalAdventurePackets.ChallengeDelta(Challenge(row,newLevel,newCount),unlocked),token);
    }

    internal static (LocalAdventureMemberView[] Members,LocalAdventureGroupView[] Groups) CollectMembersAndGroups(
        LocalAccountSnapshot account,LocalAdventureDirectory directory)
    {
        var state=account.Adventure;
        var rows=account.Characters.Select(c=>(Character:c,Key:directory.Profession(c))).Where(row=>row.Key!=null)
            .GroupBy(row=>row.Key!.Value).OrderBy(group=>group.Key).Select(group=>
            {
                var member=state.Representatives.TryGetValue(group.Key,out ushort id)?group.FirstOrDefault(row=>row.Character.Id==id).Character:null;
                return Member(directory,group.Key,member);
            }).ToArray();
        var groups=directory.Groups.Values.Distinct().Select(group=>Group(account,directory,group)).ToArray();
        return (rows,groups);
    }

    public static byte[] Profile(LocalAccountSnapshot account,LocalAdventureDirectory directory,bool ack,bool publicView=false)
    {
        var state=account.AdventureEconomy?.ForMonth(account.Adventure,DateTimeOffset.UtcNow)??account.Adventure;
        if(publicView)state=state with {Points0=0,Points1=0,Points2=0,Points3=0,Points4=0,CapsuleCharge=0,Purchases=System.Collections.Immutable.ImmutableDictionary<uint,uint>.Empty};
        var (rows,groups)=CollectMembersAndGroups(account,directory);
        return LocalAdventurePackets.Profile(account.Selected!.Id,state.Name!,state.CreatedDate,state.Level,state.LevelExperience,state.CapsuleCharge,
            account.AdventureEconomy?.CapsulePreview(state.CapsuleCharge)??0,[state.Points0,state.Points1,state.Points2,state.Points3,state.Points4],
            state.Purchases,LocalAdventureRules.CandidateGroup,rows,groups,ack);
    }

    private static LocalAdventureMemberView Member(LocalAdventureDirectory directory,ushort key,LocalCharacter? character)
        =>new((byte)(key>>8),(byte)(key&255),character?.Level??0,(byte)((character?.Gameplay.Progression.GrowType??0)>>4),
            character is null?0:directory.MasteryLevel(character),character?.Name??"");
    private static LocalAdventureGroupView Group(LocalAccountSnapshot account,LocalAdventureDirectory catalog,byte group)
    {
        int count=account.Adventure.Representatives.Count(pair=>catalog.Groups.GetValueOrDefault(pair.Key,byte.MaxValue)==group&&
            account.Characters.Any(c=>c.Id==pair.Value&&catalog.Profession(c)==pair.Key));
        return new(group,checked((byte)count),count==catalog.GroupSize(group));
    }
    private static ValueTask Send(RouteContext context,byte kind,ushort op,ushort seq,byte[] body,CancellationToken token)=>
        context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,kind,op,seq,body),token);
}

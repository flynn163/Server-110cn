using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAradRuntimeRequest(ushort Opcode,uint Value=0,int Region=0,int Dungeon=0,int Mode=0,int Difficulty=0,
    int LimitedGrade=0,ImmutableArray<LocalAradMember> Members=default);
public sealed record LocalAradRuntimeCommand(LocalAradRuntimeRequest Request,long Position,bool IsNew,DateTimeOffset? OnlineSince):SessionCommand;
public sealed record LocalAradResult(LocalAdventureState Adventure,LocalAradBattleEnd? End=null);
public sealed class LocalAradRefusal(ushort code):Exception
{
    public ushort Code {get;}=code;
}

public static class LocalAradCombat
{
    public static LocalAradResult Apply(LocalAccountSnapshot account,LocalAdventureState adventure,LocalAradRuntimeRequest request,
        LocalAradRoster roster,LocalAradRuntimeCatalog catalog,LocalAradEconomyCatalog economy,DateTimeOffset now)
    {
        var state=adventure.Arad;
        ushort selected=account.Selected!.Id;
        switch(request.Opcode)
        {
            case 1800:
                if(request.Value!=0&&request.Value!=LocalAdventureRules.CandidateGroup)throw new LocalAradRefusal(195);
                return new(adventure with {Arad=LocalAradEconomyRules.ConfirmTutorial(state)});
            case 1876:
                if(request.Value!=0&&(state.Battle is not {} observed||observed.Dungeon!=request.Value))
                    throw new LocalAradRefusal(19);
                return new(adventure);
            case 1793:
                return new(adventure with {Arad=Start(account,state,request,roster,catalog,now)});
            case 1794:
                return Finish(selected,adventure,request.Value,roster,catalog,economy,now);
            default:
                throw new InvalidDataException("Unknown Arad runtime operation");
        }
    }

    private static LocalAradAccountState Start(LocalAccountSnapshot account,LocalAradAccountState state,LocalAradRuntimeRequest request,
        LocalAradRoster roster,LocalAradRuntimeCatalog catalog,DateTimeOffset now)
    {
        if(!state.TutorialCompleted||request.Mode is <0 or >2||!catalog.Regions.TryGetValue(request.Region,out var region)
            ||!catalog.Unlocked(state,region,request.Difficulty))throw new LocalAradRefusal(275);
        var (first,last)=region.Range(request.Difficulty);
        if(request.Dungeon<first||request.Dungeon>last||!catalog.DungeonExperience.ContainsKey(request.Dungeon))throw new LocalAradRefusal(275);
        if(request.Difficulty==2)
        {
            if(state.Regions.LimitedRegion!=region.Id||request.LimitedGrade<0||request.LimitedGrade!=region.LimitedIndex(request.Dungeon)
                ||state.Regions.LimitedClears>=catalog.DailyLimitedClears)throw new LocalAradRefusal(275);
        }
        else
        {
            var saved=state.Regions.Progress.GetValueOrDefault(region.Id);
            int cleared=saved is null?0:region.SanitizeProgress(request.Difficulty,
                request.Difficulty switch {0=>saved.Normal,3=>saved.King,_=>saved.Hard});
            if(request.Dungeon>Math.Max(first,cleared+1))throw new LocalAradRefusal(275);
        }
        if(request.Members.IsDefault||request.Members.Length!=4||request.Members.All(row=>row==default))throw new LocalAradRefusal(18);
        try {roster.ValidateMembers(request.Members);}
        catch(InvalidDataException){throw new LocalAradRefusal(18);}
        var members=request.Members.Where(row=>row!=default).ToArray();
        if(members.Any(member=>LocalAradConquestRules.Busy(state,member)))throw new LocalAradRefusal(18);
        if(state.Battle is {} active&&active.Session==account.OwnerGuid)throw new LocalAradRefusal(275);
        LocalAradBattle? previous=null;
        if(request.Mode==2)
        {
            var end=state.LastBattle;
            if(request.Difficulty==2||end is not {Reason:1}||end.Battle.Region!=region.Id
                ||end.Battle.Difficulty!=request.Difficulty||!end.Battle.Members.SequenceEqual(request.Members)
                ||request.Dungeon!=(end.Battle.Dungeon==last?first:end.Battle.Dungeon+1))throw new LocalAradRefusal(275);
            previous=end.Battle;
        }
        int matching=0;
        foreach(var member in members)
        {
            var unit=roster.Require(member);
            if(!catalog.CharacterAttributes.TryGetValue((unit.Job,unit.Grow),out var attributes))throw new InvalidDataException("Missing Arad profession attributes");
            matching+=attributes.Intersect(state.Regions.Attributes[region.Id]).Count();
        }
        return state with {Battle=new(account.OwnerGuid,account.Selected!.Id,region.Id,request.Dungeon,request.Difficulty,
            request.Difficulty==2?request.LimitedGrade:0,now,previous?.TourStarted??now,request.Members,matching,previous?.TourTokens??0,previous?.TourBonus??0,
            previous?.TokenRemainder??0,previous?.BonusRemainder??0),LastBattle=null};
    }

    private static LocalAradResult Finish(ushort selected,LocalAdventureState adventure,uint reason,LocalAradRoster roster,
        LocalAradRuntimeCatalog catalog,LocalAradEconomyCatalog economy,DateTimeOffset now)
    {
        if(reason>2)throw new LocalAradRefusal(19);
        var state=adventure.Arad;
        if(state.Battle is not {} battle)
        {
            if(state.LastBattle is {} old&&old.Reason==reason)return new(adventure,old);
            throw new LocalAradRefusal(19);
        }
        if(now<battle.Started||now<battle.TourStarted)throw new LocalAradRefusal(19);
        bool newRecord=false;
        uint balance=adventure.Points3;
        if(reason==1)
        {
            roster.ValidateMembers(battle.Members);
            int tokens,bonus=0;
            var regions=state.Regions;
            if(battle.Difficulty==2)
            {
                if(regions.LimitedClears>=catalog.DailyLimitedClears)throw new LocalAradRefusal(19);
                tokens=catalog.LimitedTokens[battle.LimitedGrade];
                uint quantity=checked(state.Items.GetValueOrDefault(catalog.LimitedRewardItem)+(uint)catalog.LimitedItems[battle.LimitedGrade]);
                if(quantity>int.MaxValue)throw new LocalAradRefusal(19);
                state=state with {Regions=regions with {LimitedClears=regions.LimitedClears+1},
                    Items=state.Items.SetItem(catalog.LimitedRewardItem,quantity)};
            }
            else
            {
                var region=catalog.Regions[battle.Region];
                var existing=regions.Progress.GetValueOrDefault(region.Id);
                var progress=existing is null
                    ?new LocalAradRegionProgress(0,0)
                    :new LocalAradRegionProgress(region.SanitizeProgress(0,existing.Normal),region.SanitizeProgress(1,existing.Hard))
                    {
                        King=region.SanitizeProgress(3,existing.King)
                    };
                int last=battle.Difficulty switch {0=>progress.Normal,3=>progress.King,_=>progress.Hard};
                newRecord=battle.Dungeon>last;
                if(newRecord)progress=battle.Difficulty switch
                {
                    0=>progress with {Normal=battle.Dungeon},
                    3=>progress with {King=battle.Dungeon},
                    _=>progress with {Hard=battle.Dungeon}
                };
                state=state with {Regions=regions with {Progress=regions.Progress.SetItem(battle.Region,progress)}};
                var reward=catalog.Reward(battle);
                tokens=reward.Total;bonus=reward.Bonus;
                battle=battle with {TokenRemainder=reward.Remainder,BonusRemainder=reward.BonusRemainder};
            }
            battle=battle with {TourTokens=checked(battle.TourTokens+(uint)tokens),TourBonus=checked(battle.TourBonus+(uint)bonus)};
            balance=checked(balance+(uint)tokens);
            foreach(var member in battle.Members.Where(row=>row!=default))
            {
                state=LocalAradEconomyRules.AddExperience(state,member.Character,member.Mercenary,(uint)catalog.DungeonExperience[battle.Dungeon],economy);
                var rewards=LocalAradEconomyRules.ApplyLevelRewards(state,member.Character,member.Mercenary,economy);
                state=rewards.State;balance=checked(balance+rewards.Tokens);
            }
        }
        if(balance>int.MaxValue)throw new LocalAradRefusal(19);
        var result=new LocalAradBattleEnd(battle,reason,(uint)Math.Min(uint.MaxValue,(now-battle.TourStarted).TotalSeconds),balance,newRecord);
        return new(adventure with {Points3=balance,Arad=state with {Battle=null,LastBattle=result}},result);
    }
}

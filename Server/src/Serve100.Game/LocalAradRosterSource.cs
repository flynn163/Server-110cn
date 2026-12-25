using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalAradRosterProvider
{
    LocalAradRosterSource Freeze(LocalAccountSnapshot account);
}

// Resource lookups take place before opening the account writer. Build can then
// repeat the roster calculation from the locked characters and their actual gear.
public sealed class LocalAradRosterSource(LocalAdventureDirectory directory,LocalAradRuntimeCatalog runtime,
    LocalAradEconomyCatalog economy,ImmutableDictionary<uint,int> equipmentPower,
    ImmutableDictionary<ushort,int>? characterBasePower=null)
{
    public static IEnumerable<uint> Equipment(LocalCharacter character)
    {
        if(character.Weapon is {} weapon)yield return weapon.TemplateId;
        foreach(var item in character.Worn)
            if(item.Template.Kind==LocalItemKind.Equipment)yield return item.Template.TemplateId;
    }

    public LocalAradRoster Build(LocalAccountSnapshot account,LocalAradAccountState state)
    {
        const byte group=LocalAdventureRules.CandidateGroup;
        var characters=ImmutableArray.CreateBuilder<LocalAradUnit>();
        foreach(var character in account.Characters.OrderBy(row=>row.Id))
        {
            if(directory.Profession(character) is not {} profession)continue;
            byte grow=(byte)(profession&255);
            if(!economy.HasNormalProfession(character.Job,grow))continue;
            uint exp=state.CharacterExperience.GetValueOrDefault(character.Id);
            uint level=economy.Level(exp);
            var member=new LocalAradMember(group,character.Id,0);
            int power=checked(((int)level-1)*runtime.LevelPower);
            if(characterBasePower is not null)
            {
                if(!characterBasePower.TryGetValue(character.Id,out int basePower))
                    throw new InvalidDataException("Arad character changed after preparation");
                power=checked(power+basePower);
            }
            else
            {
                foreach(uint id in Equipment(character))
                    power=checked(power+(equipmentPower.TryGetValue(id,out int value)?value:
                        throw new InvalidDataException("Arad equipped item changed after preparation")));
            }
            if(character.Gameplay.SpecialAssets.Items.Any(row=>row.Location==3&&row.Template.Kind==LocalSpecialItemKind.Avatar))
                power=checked(power+runtime.AvatarPower);
            characters.Add(new(member,character.Name,economy.CharacterGrade,character.Job,grow,level,exp,(uint)power,
                state.CharacterRewardLevel.GetValueOrDefault(character.Id),LocalAradConquestRules.ReadyAt(state,member)));
        }
        var mercenaries=state.Mercenaries.Values.OrderBy(row=>row.Id).Select(row=>
        {
            if(row.Grade>=runtime.GradePower.Length)throw new InvalidDataException("Unsupported stored Arad mercenary grade");
            var member=new LocalAradMember(group,0,row.Id);
            uint power=checked((uint)runtime.GradePower[row.Grade]+(row.Level-1)*(uint)runtime.LevelPower);
            return new LocalAradUnit(member,"",row.Grade,row.Job,row.Grow,row.Level,row.Experience,power,row.RewardLevel,
                LocalAradConquestRules.ReadyAt(state,member));
        }).ToImmutableArray();
        return new(characters.ToImmutable(),mercenaries);
    }
}

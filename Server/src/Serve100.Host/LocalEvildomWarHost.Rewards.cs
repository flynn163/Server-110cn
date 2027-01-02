using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalEvildomWarHost
{
    private static void ProjectReward(LocalEvildomWarRewardOutcome reward,LocalEvildomWarResult result,ushort sequence,List<byte[]> frames,bool client110Bridge,ILocalPetNameCatalog? petNames=null)
    {
        LocalAssetsRules.Validate(reward.Assets,reward.Account);
        if(client110Bridge)
        {
            frames.Add(Frame(0,13,sequence,Client110DungeonModule.BuildBagN13(reward.Assets)));
            if(!reward.Bundle.Specials.IsEmpty)
                foreach(var packet in Client110AssetsSkillsModule.BuildWornRestoreAfterMode1(reward.Account.Selected!,reward.Assets,includeAvatars:false,includePet:false,petNames:petNames))
                    frames.Add(Frame(0,packet.Opcode,sequence,packet.Body));
        }
        else
        {
            frames.Add(Frame(0,13,sequence,LocalAssetsModule.BagPacket(reward.Assets)));
            if(!reward.Bundle.Specials.IsEmpty)
                foreach(var packet in LocalSpecialAssetsModule.BuildProjection(reward.Account.Selected!,reward.Assets))
                    frames.Add(Frame(0,packet.Opcode,sequence,packet.Body));
        }
        var roster=result.Roster??throw new InvalidDataException("Evildom complete rewards lost their actual roster");
        var members=result.Members.Select(member=>
        {
            var actual=member.Outcome as LocalEvildomWarRewardOutcome??throw new InvalidDataException("Evildom complete reward cohort contains an unrelated projection");
            byte slot=roster.Members.Single(row=>row.Identity==member.Identity).Slot;
            var items=actual.Bundle.Cards.SelectMany(card=>card.Items)
                .Select(item=>new LocalEvildomWarItemRewardView(item.Card,item.ItemId,item.Count,0)).ToArray();
            return new LocalEvildomWarMemberRewardView(slot,items);
        }).ToArray();
        frames.Add(Frame(0,1661,sequence,client110Bridge
            ?LocalEvildomWarPackets.Rewards110(reward.ElapsedMilliseconds,members)
            :LocalEvildomWarPackets.Rewards(reward.ElapsedMilliseconds,members)));
    }
}

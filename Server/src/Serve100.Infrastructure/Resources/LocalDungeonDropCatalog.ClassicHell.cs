using System.Collections.Immutable;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
public sealed partial class LocalDungeonDropCatalog
{
    public int ClassicHellPoolCount(byte level,int rarity)
        =>Current.SecondaryPools.GetValueOrDefault((LocalDungeonSecondaryDropSource.SourceKind.MonsterHell,level,rarity,2),[]).Length;

    private ImmutableArray<LocalDungeonDropReward> RollClassicHell(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
    {
        var snapshot=Current;
        var definition=run.Definition!;
        if(definition.DisableDrops||!monster.BlocksRoom||monster.Dummy||monster.AiScriptIndex is not null||RestrictsItems(monster))return [];
        var prepared=snapshot.Definitions.FirstOrDefault(row=>row.Id==definition.Id&&row.MazeIndex==definition.MazeIndex&&row.ResourceVariant==definition.ResourceVariant);
        var room=run.Room??definition.Start;
        int offset=actor-LocalDungeonNavigation.ActorBase(run);
        if(run.RunId==Guid.Empty||prepared is null||!prepared.MatchesPreparedVariant(definition)
            ||offset<0||offset>=room.Monsters.Length||room.Monsters[offset]!=monster)
            throw new InvalidDataException("Classic hell drop source does not match the admitted run actor");
        var source=snapshot.Secondary?.Sources.SingleOrDefault(row=>row.Kind==LocalDungeonSecondaryDropSource.SourceKind.MonsterHell);
        if(source is null)return [];
        if(!definition.ClassicHellActive)
            return RollSecondaryChannels(run,actor,monster,source,false,out _); // Inferno/Harlem retain their distinct source owner.
        // Historical reference uses a group-final trigger and a denominator of
        // 1001, NOT the ordinary secondary channels' per-monster 10000. An
        // A/B-tagged final wave owns its native count and rarity row, once;
        // C/D have no established rarity profile here, so never invent one.
        if(!LocalClassicHellRules.OwnsFinalReward(run,room,actor,monster)
            ||definition.ClassicHell?.FinalReward is not {} final || final.Rolls>LocalDungeonDropRules.MaximumDropsPerDeath)
            return [];
        var row=source.ProbabilityRows.FirstOrDefault(candidate=>monster.Level>=candidate.MinimumLevel&&monster.Level<=candidate.MaximumLevel);
        if(row is null||row.Values.Length<5||source.RarityThresholds.Length<8*(final.Profile+1))return [];
        int difficulty=Math.Clamp((int)definition.Difficulty,0,4);
        uint chance=row.Values[difficulty];
        if(chance==0)return [];
        var draw=new StableDraw(run.Seed,run.RunId,actor,monster,source.Hash);
        var rewards=ImmutableArray.CreateBuilder<LocalDungeonDropReward>(final.Rolls);
        for(int roll=0;roll<final.Rolls;roll++)
        {
            if(draw.Next(1001)>chance)continue;
            // Consume one independent selection even if its rarity/grade pool
            // is empty or its native instance is unsupported. No rerolls.
            rewards.AddRange(PickSecondaryItem(snapshot,source,run,actor,draw,monster,final.Profile,channel:2,out _));
        }
        return ApplyControls(rewards.ToImmutable(),monster.Level,run.PartyMemberCount);
    }
}

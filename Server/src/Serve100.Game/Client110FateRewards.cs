using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>Additional 110CN mail attachments. The five original boxes still own the native result packet.</summary>
public sealed record Client110FateRewards(ImmutableArray<LocalFatePhaseReward> Stages,
    LocalFatePhaseReward Challenge,LocalFatePhaseReward Extreme)
{
    internal void Validate()
    {
        if(Stages.IsDefault || Stages.Length!=5 || Stages.Any(Invalid) || Invalid(Challenge) || Invalid(Extreme))
            throw new InvalidDataException("Invalid 110CN activity material plan");

        static bool Invalid(LocalFatePhaseReward reward)=>reward is not {Template:{Kind:LocalItemKind.Stackable,
            FateCollection:false,AccountCommonInventory:false,AccountMaterialInventory:false,
            ResourceExpiration:null,RelativeLifetimeSeconds:0,DailyDeletion:false,WeeklyDeletionDay:null},Count:>0}
            || reward.Template is not ({FirstBagSlot:121,LastBagSlot:176}
                or {TemplateId:10336286,FirstBagSlot:65,LastBagSlot:120,PvfGiftItem:true})
            || !LocalItemRules.ValidTemplate(reward.Template) || reward.Count>LocalItemRules.StackCapacity(reward.Template);
    }

    // Called once after the authoritative transition to Settled, before the shared gameplay write.
    // A previous run may have been started on an older build, even by a level 110 character.
    internal static LocalMailboxState Deliver(ushort character,LocalMailboxState mailbox,LocalFateProfile before,
        LocalFateDefinition definition,DateTimeOffset now)
    {
        if(before.Run is not {Settled:false} run || run.CompletedPhases.IsEmpty)return mailbox;
        var plan=run.Client110Tier==0?null:definition.Client110Rewards
            ??throw new InvalidDataException("Missing 110CN activity material plan");
        string day=LocalFateRules.DayKey(now);
        uint stamp=checked((uint)now.ToUnixTimeSeconds());
        static LocalAssetGrant Grant(LocalFatePhaseReward reward)=>new(reward.Template,reward.Count,new(0,0));
        foreach(int phase in run.CompletedPhases.Order())
        {
            if(before.DailyClaims.Contains(day+":"+phase))continue;
            var box=Grant(definition.Rewards[phase]);
            ImmutableArray<LocalAssetGrant> grants=plan is null?[box]:[box,Grant(plan.Stages[phase])];
            string message=plan is null?$"第{phase+1}阶段奖励":$"第{phase+1}阶段奖励，内含阶段礼盒和110级养成材料。";
            mailbox=LocalMailboxRules.Deliver(character,mailbox,$"fate:{definition.EventId}:{day}:{phase}",
                new("活动系统","命运的抉择Ⅱ阶段奖励",message,0,grants),stamp).Next;
        }

        // Separate permanent delivery receipts allow a harder clear later the same day.
        // The first extreme clear also earns the challenge milestone if still unclaimed.
        if(plan is not null && run.CompletedPhases.Count==5)
        {
            if(run.Client110Tier>=2)Bonus(2,"挑战","罪恶值达到30000，完成五阶段挑战，获得额外雾核。",plan.Challenge);
            if(run.Client110Tier>=3)Bonus(3,"极限","罪恶值达到60000，完成五阶段挑战，获得扭曲的次元晶体。",plan.Extreme);
        }
        return mailbox;

        void Bonus(byte tier,string title,string body,LocalFatePhaseReward reward)
        {
            string key=$"fate:{definition.EventId}:{day}:tier:{tier}";
            mailbox=LocalMailboxRules.Deliver(character,mailbox,key,
                new("活动系统",$"命运的抉择Ⅱ{title}奖励",body,0,[Grant(reward)]),stamp).Next;
        }
    }
}

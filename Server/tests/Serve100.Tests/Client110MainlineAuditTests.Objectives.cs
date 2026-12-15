using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class Client110MainlineAuditTests
{
    private static bool SupportsExtendedObjective(LocalQuestDefinition quest) => quest.Kind is
        LocalQuestKind.MeetNpc or LocalQuestKind.Seeking or LocalQuestKind.SeekAndMeetNpc or LocalQuestKind.Cinematic
        or LocalQuestKind.Question or LocalQuestKind.UiClick or LocalQuestKind.UseItemAndMeetNpc
        or LocalQuestKind.HuntEnemy or LocalQuestKind.HuntMonster or LocalQuestKind.ClearCondition;

    private static uint HeldCount(LocalAssetsSnapshot assets, uint template)
        => checked((uint)LocalItemRules.All(assets).Where(item => item.Location == 0 && item.Template.TemplateId == template)
            .Sum(item => (long)item.Count));

    private static async Task<(string? Action, string? Error)> ExerciseExtendedObjective(
        QuestCinematicTests.Fixture fixture, LocalQuestDefinition quest, LocalQuestCatalog catalog,
        LocalPvfItemTemplates items, LocalTownRoutes towns, LocalDungeonDefinition? dungeon,
        Func<SessionCommand, Task<LocalGameplayOutcome>> apply,
        Func<SessionCommand, LocalDungeonState, Task<LocalGameplayOutcome>> applyDungeon, byte chosenAnswer,
        LocalProgressionCatalog progression, LocalDungeonExperienceCatalog experience)
    {
        switch (quest.Kind)
        {
            case LocalQuestKind.Seeking:
            case LocalQuestKind.SeekAndMeetNpc:
                bool dialogue = quest.Kind == LocalQuestKind.SeekAndMeetNpc;
                var trigger = new LocalQuestTriggerCommand(quest.Id, 0, 0);
                if (dialogue && !await Stable(trigger, LocalGameplayStatus.Rejected))
                    return (null, "material dialogue accepted without its items or mutated stored facts");
                foreach (var requirement in quest.Materials.GroupBy(item => item.Template))
                {
                    uint count = checked((uint)requirement.Sum(item => (long)item.Count));
                    uint held = HeldCount(fixture.Assets, requirement.Key);
                    if (held >= count) continue;
                    if (items.Get(requirement.Key) is not { } ingredient)
                        return (null, $"material template {requirement.Key} is unavailable in the production item catalog");
                    await Grant(ingredient, count - held);
                }
                if (dialogue)
                {
                    var outcome = await apply(trigger);
                    if (outcome.Result != LocalGameplayStatus.Progressed || !await Stable(trigger, LocalGameplayStatus.Progressed))
                        return (null, $"material dialogue rejected or replay mutated facts: {outcome.Reason}");
                }
                return (dialogue ? "inventory and hand-in callback / exact material debit" : "inventory requirements / exact material debit", null);

            case LocalQuestKind.Question:
                var target = quest.NpcRangeTarget;
                if (target is null || quest.QuestionChoices == 0) return (null, "question has no frozen dialogue scene or choices");
                if (target.Town != 0)
                    await fixture.Position(target.Town, target.Area, (ushort)target.X, (ushort)target.Y);
                if (!await Stable(new LocalQuestAnswerCommand(quest.Id, (byte)quest.QuestionChoices), LocalGameplayStatus.Rejected))
                    return (null, "out-of-range answer accepted or mutated facts");
                var answer = new LocalQuestAnswerCommand(quest.Id, chosenAnswer);
                var answered = await apply(answer);
                if (answered.Result != LocalGameplayStatus.Progressed)
                    return (null, $"question scene or answer rejected: {answered.Reason}");
                if (!await Stable(answer, LocalGameplayStatus.Progressed) ||
                    quest.QuestionChoices > 1 &&
                    !await Stable(answer with { Answer = (byte)((chosenAnswer + 1) % quest.QuestionChoices) }, LocalGameplayStatus.Rejected))
                    return (null, "answer replay or attempted answer change mutated facts");
                return ($"question answer {chosenAnswer} / repeated answer and change checked", null);

            case LocalQuestKind.Cinematic when quest.DungeonCinematicTarget is not null:
                return dungeon is null ? (null, "no qualified actual dungeon/maze for the bound cinematic")
                    : await ExerciseDungeonMovie(fixture, quest, dungeon, applyDungeon);

            case LocalQuestKind.MeetNpc:
            case LocalQuestKind.Cinematic:
            case LocalQuestKind.UiClick:
                if (quest.TownCinematicTarget is { } scene)
                    await fixture.Position(scene.Town, scene.Area, fixture.Account.Selected!.X, fixture.Account.Selected.Y);
                var callback = new LocalQuestTriggerCommand(quest.Id, 0, 0);
                var progress = await apply(callback);
                if (progress.Result != LocalGameplayStatus.Progressed || !await Stable(callback, LocalGameplayStatus.Progressed))
                    return (null, $"callback rejected or replay mutated facts: {progress.Reason}");
                return ($"{quest.Kind} server callback / callback replay", null);

            case LocalQuestKind.UseItemAndMeetNpc:
                const uint template = LocalCommunicatorRules.ItemId;
                if (HeldCount(fixture.Assets, template) == 0)
                {
                    if (items.Get(template) is not { } device)
                        return (null, $"communicator template {template} is unavailable in the production item catalog");
                    await Grant(device, 1);
                }
                var item = LocalItemRules.All(fixture.Assets).Single(row => row.Location == 0 && row.Template.TemplateId == template);
                uint before = HeldCount(fixture.Assets, template);
                var request = new LocalCommunicatorCommand(item.Slot, item.Location, 0, LocalCommunicatorRules.Client110Action, 0, 0);
                var communicator = new LocalCommunicatorExecutor(fixture.AssetsStore, catalog, towns, new FoundationExecutor());
                var effect = await communicator.ExecuteAsync(request, fixture.Context(), default);
                using (var prepared = effect.Prepared)
                {
                    var used = (LocalCommunicatorOutcome)(prepared?.Success ?? effect).Outcome!;
                    if (used.Result != LocalCommunicatorStatus.Used || prepared is null)
                        return (null, $"communicator item use failed: {used.Reason}");
                    Check.True(prepared.Commit() is null);
                    fixture.Account = used.Account;
                    fixture.Assets = used.Assets!;
                }
                if (HeldCount(fixture.Assets, template) != before)
                    return (null, "communicator use changed the persistent reusable device amount");
                return ("communicator item-use transaction / reusable device retained", null);

            case LocalQuestKind.HuntEnemy:
            case LocalQuestKind.HuntMonster:
            case LocalQuestKind.ClearCondition:
                if (dungeon is null) return (null, "no qualified actual dungeon/maze");
                return quest is { Kind: LocalQuestKind.ClearCondition, Subtype: 11, Data.Length: 3 } && quest.Data[2] > 1
                    ? await ExerciseRoomCountObjective(fixture, quest, catalog, dungeon)
                    : await ExerciseCombatQuest(fixture, quest, catalog, dungeon, progression, experience);

            default:
                return (null, $"no verified objective driver for {quest.Kind}");
        }

        async Task Grant(LocalItemTemplate template, uint count)
        {
            var granted = LocalAssetsRules.PlanGrant(fixture.Account, fixture.Assets,
                new LocalAssetGrant(template, count, new LocalItemAttributes(0, template.MaximumDurability)));
            using var write = await fixture.AssetsStore.PrepareGameplayChangeAsync(
                fixture.Account, fixture.Assets, fixture.Account.Selected!, granted, default);
            write.Commit();
            fixture.Account = write.ProposedAccount;
            fixture.Assets = write.ProposedAssets;
        }

        async Task<bool> Stable(SessionCommand command, LocalGameplayStatus expected)
        {
            string before = await fixture.ReadFactsAsync();
            var outcome = await apply(command);
            return outcome.Result == expected && before == await fixture.ReadFactsAsync();
        }
    }
}

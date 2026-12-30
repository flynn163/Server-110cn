using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalSkillsModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> entryRoutes,ILocalQuestCatalog? quests=null)
    {
        foreach(var route in entryRoutes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
                ?new(route.Key,new InitializationHandler(route.Value)):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,29),new SkillHandler(quests));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,28),new SkillHandler(quests));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,483),new SkillHandler(quests));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,260),new SkillHandler(quests));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,439),new CommandLocksHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,331),new CommandSaveHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalComboPackets.UploadOpcode),new ComboChainHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,778),new QuickSlotSortHandler());
    }
    private sealed class QuickSlotSortHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalSkillQuickSlotSortPackets.Read(packet.Body);
            var result=await context.Session.SubmitAsync(new LocalSkillQuickSlotSortCommand(dto.Parameter,dto.Context),token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Skill quick-slot executor returned an unexpected result");
            await context.RecordResultAsync("LocalSkillQuickSlotSort"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,dto.Parameter,dto.Context,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Skill account lease lost");
            // Refresh the actual committed page before releasing the native UI.
            // Native post-reset contexts1/3 synchronize that committed page;
            // unsupported arrangement parameters still use the failure envelope.
            if(outcome.Account.Selected is {Gameplay.Initialized:true} character)
                await ProjectAsync(context,packet.Sequence,character,token);
            bool accepted=outcome.Result is LocalGameplayStatus.Slotted or LocalGameplayStatus.Unchanged;
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,778,packet.Sequence,
                accepted?LocalSkillQuickSlotSortPackets.Accepted():LocalSkillQuickSlotSortPackets.Rejected()),token);
            return new("LocalSkillQuickSlotSort"+outcome.Result,outcome.Reason);
        }
    }
    /// <summary>
    /// Publishes the combination chains. On a character that has never uploaded
    /// a C500 arrangement, the initial town projection also carries the raw PVF
    /// [preset combo skill] with commit set to create the bar: it makes the client
    /// rebuild every root from its own PVF copy and refresh UI window 0x373. The
    /// following pass repeats the same single page with commit clear and every
    /// chain trimmed to the skills the character actually owns, because the client
    /// sweeps each chain and auto-learns the next reachable step it finds missing,
    /// spending real SP (observed: 118->77 then 107, 120->64 then 65, 121->20 then
    /// 50, 119->112, 123->58). Without the trim the untouched PVF chain advertises
    /// 35 skills the character never learned.
    ///
    /// Once the character has saved chains, the commit frame is never emitted on
    /// character/channel entry (C120/C143): the captured town entry showed commit=1
    /// followed by the client re-uploading its PVF-rebuilt chains in C500, which
    /// permanently overwrote the player's arrangement. Re-projection publishes only
    /// the saved, trimmed chains with commit clear. Null preset publishes nothing.
    /// </summary>
    public static async ValueTask PublishCombinationsAsync(RouteContext context,ushort sequence,LocalCharacter character,ILocalSkillCatalog? skills,CancellationToken token,bool rebuild=false)
    {
        foreach(var frame in ComboProjection(character,skills,rebuild))
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,frame.Opcode,sequence,frame.Body),token);
    }
    /// <summary>
    /// The same two bodies as <see cref="PublishCombinationsAsync"/>, for the
    /// handlers that emit a batch of projection bodies instead of writing frame
    /// by frame (revival/TownStateRestored, EXP items, level tickets). Every one
    /// of those batches carries NOTI19, and NOTI19 rebuilds the skill objects the
    /// combination chains hang on, so the pair has to sit directly behind it.
    /// Empty for every job without a PVF [preset combo skill].
    /// </summary>
    public static (ushort Opcode,byte[] Body)[] ComboProjection(LocalCharacter character,ILocalSkillCatalog? skills,bool rebuild=false)
    {
        var groups=WireGroups(skills,character.Job);
        if(groups.Length==0)return [];
        var learned=character.Gameplay.Skills.Select(row=>row.Id).ToHashSet();
        // The client edits the bar itself and uploads the result with C2S 500, so
        // a saved copy is authoritative even when it disagrees with the PVF preset
        // (observed: root 122 uploaded as [58] while the PVF declares [31]). Only a
        // character that never uploaded falls back to the preset trimmed by what it
        // actually learned.
        var authoritative=character.Gameplay.ComboChains is {} saved
            ?Trimmed(saved.Select(group=>new LocalComboWireGroup(group.RootSkillId,group.ChildSkillIds.ToArray())).ToArray(),learned)
            :Trimmed(groups,learned);
        // The rebuilding pass (commit set) re-copies the raw PVF [combo set] onto
        // every root and makes the client rebuild each chain from PVF, wiping the
        // player's arrangement. It is only allowed when the character has never
        // uploaded a chain yet, so town/channel entry creates the bar once without
        // ever resetting a saved one.
        var trimmed=(LocalComboPackets.Opcode,LocalComboPackets.Combinations(authoritative,LocalComboPackets.TrimMarker));
        return rebuild&&character.Gameplay.ComboChains is null
            ?[(LocalComboPackets.Opcode,LocalComboPackets.Combinations(groups,LocalComboPackets.CommitMarker)),trimmed]
            :[trimmed];
    }
    private static LocalComboWireGroup[] Trimmed(LocalComboWireGroup[] groups,HashSet<ushort> learned)=>
        groups.Select(group=>new LocalComboWireGroup(group.RootSkillId,
            group.ChildSkillIds.Where(learned.Contains).ToArray())).ToArray();
    private static LocalComboWireGroup[] WireGroups(ILocalSkillCatalog? skills,byte job)=>
        skills?.ComboPreset(job) is {} preset
            ?preset.Groups.Select(group=>new LocalComboWireGroup(group.RootSkillId,group.ChildSkillIds.ToArray())).ToArray()
            :[];
    private sealed class ComboChainHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var groups=LocalComboPackets.ReadChains(packet.Body);
            var chains=groups.Select(group=>new LocalComboGroup(group.RootSkillId,group.ChildSkillIds.ToImmutableArray())).ToImmutableArray();
            var result=await context.Session.SubmitAsync(new LocalComboChainSaveCommand(chains),token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Combination chain executor returned an unexpected result");
            await context.RecordResultAsync("LocalComboChains"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,
                    Uploaded=LocalComboPackets.DescribeChains(groups),ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Skill account lease lost");
            // No verified native acknowledgement exists for this upload and the
            // client re-sends the same body on its own schedule anyway, so nothing
            // is answered here instead of inventing a reply shape.
            return new("LocalComboChains"+outcome.Result,outcome.Reason);
        }
    }
    private sealed class CommandLocksHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var configuration=LocalSkillsPackets.ReadCommandLocks(packet.Body).ToImmutableArray();
            var result=await context.Session.SubmitAsync(new LocalSkillCommandLockCommand(configuration),token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Skill command lock executor returned an unexpected result");
            await context.RecordResultAsync("LocalSkillCommandLocks"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Skill account lease lost");
            return new("LocalSkillCommandLocks"+outcome.Result,outcome.Reason);
        }
    }
    private sealed class InitializationHandler(IFrameHandler entry) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var snapshot=context.Session.Snapshot;
            var before=snapshot.Get<LocalAccountSnapshot>();
            // Special channels retain Selected during a shared run. C120/C143
            // then synchronize the existing scene after selection has completed.
            var sharedParty=snapshot.Get<LocalDungeonState>()?.SharedPartyGeneration??Guid.Empty;
            if(before is {Phase:LocalEntryPhase.Selected,Selected:{}}&&sharedParty==Guid.Empty)
            {
                // Validate the native sync body before creating the durable migration marker.
                if(packet.Opcode==143)_=LocalEntryPackets.ReadBootstrapRequest(packet.Body);else LocalEntryPackets.ReadEmptyRequest(packet.Body);
                var initialized=await context.Session.SubmitAsync(new LocalGameplayInitializeCommand(),token);
                if(initialized.Outcome is not LocalGameplayOutcome {Result:LocalGameplayStatus.Initialized or LocalGameplayStatus.Unchanged})
                    throw new ProtocolException("Selected character gameplay initialization failed");
                var restored=await context.Session.SubmitAsync(new LocalAutomaticAwakeningRecoverCommand(),token);
                if(restored.Outcome is not LocalGameplayOutcome {Result:LocalGameplayStatus.Initialized or LocalGameplayStatus.Unchanged})
                    throw new ProtocolException("Selected character automatic awakening recovery failed");
            }
            var result=await entry.HandleAsync(packet,context,token);
            if((LocalEntryModule.IsInitialTownProjection(result)||result.Outcome is "LocalEntryDuelLoading" or "LocalEntrySpecialLobbyLoading")
                && context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:{} character})
            {
                var displayed=LocalSkillBuilds.Display(character,LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>()));
                var configuration=LegacyCommandLocks512(displayed.Gameplay.CommandLocks);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,376,packet.Sequence,LocalSkillsPackets.CommandLocks(configuration)),token);
                // N1352 replaces all 30000 native flags. An empty character
                // must clear the previous character's cached movie preferences.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1352,packet.Sequence,
                    LocalClientPreferencePackets.CinematicFlags(character.Gameplay.SkippedCinematics??[])),token);
                await ProjectAsync(context,packet.Sequence,character,token,rebuildCombos:true);
            }
            // Apply committed conversion preferences after the final ready
            // actor synchronization. Current main uses full Mode1 here, so
            // retain that path instead of restoring the old inspect Mode3.
            if(result.Outcome is "LocalEntryTownReady" or "LocalEntryDuelReady" or "LocalEntrySpecialLobbyReady" or "LocalEntryOculusReady" or "LocalEntryRaidReady"
                && context.Session.Snapshot.Get<LocalAccountSnapshot>() is {Selected:{} ready})
            {
                var displayed=LocalSkillBuilds.Display(ready,LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>()));
                if(ready.Gameplay.Progression.ExperiencePresentation is {} readyPolicy && ready.Level>=readyPolicy.MaximumLevel)
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,37,packet.Sequence,
                        LocalEntryModule.CharacterState(ready)),token);
                if(displayed.Gameplay.CommandLocks is {} configuration
                    && LocalSkillsPackets.HasAttackTypeOverride(configuration.AsSpan()))
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,376,packet.Sequence,
                        LocalSkillsPackets.CommandLocks(LegacyCommandLocks512(configuration))),token);
            }
            return result;
        }
    }
    private static byte[] LegacyCommandLocks512(ImmutableArray<byte>? stored)
    {
        if(stored is not {} bytes)return EmptyCommandLocks();
        return bytes.Length==LocalSkillCommandLocks.Length?bytes.ToArray():bytes.AsSpan(0,LocalSkillCommandLocks.Length).ToArray();
    }
    private static byte[] EmptyCommandLocks()
    {
        var configuration=Enumerable.Repeat((byte)255,512).ToArray();configuration[186]=configuration[187]=0;return configuration;
    }
    private sealed class CommandSaveHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var entries=LocalSkillsPackets.ReadCommands(packet.Body);
            var updates=entries.Select(e=>new LocalSkillCommandUpdate(e.Id,e.Keys.ToImmutableArray())).ToImmutableArray();
            var result=await context.Session.SubmitAsync(new LocalSkillCommandSaveCommand(updates),token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Skill command executor returned an unexpected result");
            await context.RecordResultAsync("LocalSkillCommands"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Skill account lease lost");
            // Native ACK shape: class1/331 with body 0x01 followed by the
            // normalized committed list (the client applies exactly this list);
            // an empty committed list replies 0x01 0x00 (clear all). A refused
            // save replies with the native failure byte only.
            bool accepted=outcome.Result is LocalGameplayStatus.SkillCommandsSaved or LocalGameplayStatus.Unchanged;
            byte[] reply;
            if(accepted)
            {
                var committed=outcome.Account.Selected?.Gameplay.SkillCommands;
                byte[] body=committed is {Count:>0}
                    ?LocalSkillsPackets.Commands(CommandEntries(committed))
                    :new byte[]{0};
                reply=new byte[body.Length+1];reply[0]=1;body.CopyTo(reply.AsSpan(1));
            }
            else reply=[0];
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,331,packet.Sequence,reply),token);
            return new("LocalSkillCommands"+outcome.Result,outcome.Reason);
        }
    }
    private static LocalSkillCommandEntry[] CommandEntries(IReadOnlyDictionary<ushort,ImmutableArray<byte>> commands)=>
        commands.OrderBy(pair=>pair.Key).Select(pair=>new LocalSkillCommandEntry(pair.Key,pair.Value.ToArray())).ToArray();
    private sealed class SkillHandler(ILocalQuestCatalog? quests) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            SessionCommand command;byte tree=0,source=0,destination=0,resetAction=0;
            if(packet.Opcode==260)
            {var dto=LocalSkillStylePackets.ReadSwitch(packet.Body);command=new LocalSkillStyleSwitchCommand(dto.Current);}
            else if(packet.Opcode==29)
            {var dto=LocalSkillsPackets.ReadTraining(packet.Body);command=new LocalSkillTrainCommand(new(dto.Tree,dto.Mode,dto.Entries.Select(r=>new LocalSkillTrainingEntry(r.Id,r.Levels,r.Refund)).ToImmutableArray()));}
            else if(packet.Opcode==483)
            {var dto=LocalSkillsPackets.ReadReset(packet.Body);tree=dto.Tree;resetAction=dto.Action;command=new LocalSkillResetCommand(tree,resetAction);}
            else{var dto=LocalSkillsPackets.ReadSlot(packet.Body);(tree,source,destination)=dto;
                command=new LocalSkillSlotCommand(tree,source,destination,dto.ContextIndex,dto.Mode);}
            var result=await context.Session.SubmitAsync(command,token);
            var outcome=result.Outcome as LocalGameplayOutcome??throw new ProtocolException("Skill executor returned an unexpected result");
            await context.RecordResultAsync("LocalSkills"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {outcome.Reason,outcome.Error,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,
                Job=outcome.Account.Selected?.Job,GrowType=outcome.Account.Selected?.Gameplay.Progression.GrowType,
                TrainingRequest=(command as LocalSkillTrainCommand)?.Request,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalGameplayStatus.LeaseLost)throw new ProtocolException("Skill account lease lost");
            if(packet.Opcode==260)
            {
                bool switched=outcome.Result==LocalGameplayStatus.SkillStyleSwitched;
                // Publish complete committed pages before ACK activates the target pointers.
                if(switched)await ProjectAsync(context,packet.Sequence,outcome.Account.Selected!,token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,260,packet.Sequence,
                    switched?LocalSkillStylePackets.Accepted(LocalSkillStyles.NativeIndex(outcome.Account.Selected!.Gameplay))
                        :LocalSkillsPackets.Rejected(outcome.Error)),token);
                return new("LocalSkills"+outcome.Result,outcome.Reason);
            }
            if(packet.Opcode==483 && outcome.Account.Selected is {Gameplay.Initialized:true} resetCharacter)
            {
                // The native ACK arms the UI's PVF auto-allocation and subsequent
                // C2S29 mode1. Publish the committed reset/SP snapshot before it.
                // NOTI19 also releases the window's pending state after refusal.
                await ProjectAsync(context,packet.Sequence,resetCharacter,token);
                byte[] resetReply=outcome.Result is LocalGameplayStatus.SkillsReset or LocalGameplayStatus.Unchanged
                    ?LocalSkillsPackets.ResetAccepted(tree,resetAction is 1 or 3):LocalSkillsPackets.Rejected(outcome.Error);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,483,packet.Sequence,
                    resetReply),token);
                return new("LocalSkills"+outcome.Result,outcome.Reason);
            }
            byte[] body=outcome.Result is LocalGameplayStatus.Rejected or LocalGameplayStatus.PersistenceFailure ?LocalSkillsPackets.Rejected(outcome.Error)
                :packet.Opcode==28?LocalSkillsPackets.SlotAccepted(tree,source,destination)
                :outcome.Training is {} training?LocalSkillsPackets.TrainingAccepted(training.Tree,training.Sp,training.Tp,
                    OrderRows(training.Changed,outcome.Account.Selected?.Job??0,context.SkillCatalog),training.Mode)
                :throw new ProtocolException("Skill outcome omitted the committed training projection");
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,body),token);
            // ACK28 swaps the native slot pointers. A full NOTI19 clears and
            // rebuilds the skill objects, so do not append it to a slot move.
            if(outcome.Result==LocalGameplayStatus.Learned)
            {
                // The learn ACK already carries tree, SP, TP and every changed
                // row, so the dark knight never needs the full page here - and
                // must not get it. NOTI19 rebuilds every client skill object and
                // the combination bar hangs on those objects, which leaves two
                // ways to publish behind it and both are wrong: the commit-cleared
                // body drops the arrangement (the bar keeps drawing the destroyed
                // objects), and the commit-set body re-binds window 0x373 only by
                // re-copying the raw PVF [combo set] onto every root, which puts
                // the steps the player deleted back on screen (observed right
                // after a learn: 118 came back as 46,8,77,107,68,82 and 122 as
                // [31]). Keeping the objects untouched keeps the bar untouched,
                // and the client re-uploads its six chains on its own anyway.
                if(outcome.Account.Selected!.Job!=LocalSkillCombinations.Job)
                    await ProjectAsync(context,packet.Sequence,outcome.Account.Selected!,token);
                if(quests is not null&&LocalQuestDuelTraining.IsKnown(outcome.QuestId)&&outcome.Assets is {} assets)
                {
                    foreach(var projection in LocalQuestsModule.ProjectionPackets(outcome.Account.Selected!,assets,quests))
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,projection.Opcode,
                            packet.Sequence,projection.Body,compressed:projection.Opcode==356),token);
                    // N561 rebuilds the handbook, but ACK33 also reevaluates the
                    // native training Start button. Publish the committed count,
                    // not LocalGameplayOutcome.Remaining's default zero.
                    var definition=quests.Get(outcome.QuestId)??throw new ProtocolException("Training quest definition is unavailable");
                    uint remaining=LocalQuestsRules.Remaining(outcome.Account.Selected!,assets,definition,quests);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,33,packet.Sequence,
                        LocalQuestsPackets.Triggered(outcome.QuestId,remaining)),token);
                }
            }
            return new("LocalSkills"+outcome.Result,outcome.Reason);
        }
    }
    public static async ValueTask ProjectAsync(RouteContext context,ushort sequence,LocalCharacter character,CancellationToken token,bool rebuildCombos=false)
    {
        character=LocalSkillBuilds.Display(character,LocalSkillBuilds.IsDuel(context.Session.Snapshot.Get<LocalChannelState>()));
        var training=context.Session.Snapshot.Get<LocalDuelTrainingSkills>();
        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
        // Both ordinary and native training player objects consume the same
        // two-style wire. Only the admitted training scene projects the overlay.
        if(account is not null&&training is not null&&training.Current(account)
            &&LocalQuestDuelTraining.Ready(account,context.Session.Snapshot.Get<LocalChannelState>(),
                context.Session.Snapshot.Get<LocalDungeonState>(),context.Session.Snapshot.Get<LocalTownRecovery>()))
            character=character with {Gameplay=training.Profile};
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,19,sequence,SkillsBody(character,context.SkillCatalog)),token);
        // NOTI19 rebuilt the client's skill objects, and the combination chains
        // live on those objects, so the preset has to be replayed every time or
        // the A..H bars fall back to empty placeholders. Publishing here keeps
        // every re-projection consistent instead of relying on each caller.
        await PublishCombinationsAsync(context,sequence,character,context.SkillCatalog,token,rebuildCombos);
    }
    public static byte[] SkillsBody(LocalCharacter character,ILocalSkillCatalog? catalog=null)
    {
        var a=LocalSkillStyles.Page(character.Gameplay,0);var b=LocalSkillStyles.Page(character.Gameplay,1);
        var commands=character.Gameplay.SkillCommands;
        return LocalSkillsPackets.Skills(a.Sp,a.Tp,OrderRows(a.Skills,character.Job,catalog,commands),
            b.Sp,b.Tp,OrderRows(b.Skills,character.Job,catalog,commands),preserveRowOrder:catalog is not null);
    }
    internal static LocalSkillWireRow[] PageRows(LocalGameplayProfile profile,byte page)=>Rows(LocalSkillStyles.Page(profile,page).Skills);
    internal static LocalSkillWireRow[] OrderRows(ImmutableArray<LocalLearnedSkill> rows,byte job,ILocalSkillCatalog? catalog,
        IReadOnlyDictionary<ushort,ImmutableArray<byte>>? commands=null)
    {
        if(catalog is null)return Rows(rows,commands);
        return rows.OrderBy(r=>catalog.CommandRegistrationOrder(job,r.Id)).ThenBy(r=>r.Id)
            .Select(r=>new LocalSkillWireRow(r.Slot,r.Id,r.Level,
                commands is not null&&commands.TryGetValue(r.Id,out var keys)?keys:default)).ToArray();
    }
    private static LocalSkillWireRow[] Rows(ImmutableArray<LocalLearnedSkill> rows,
        IReadOnlyDictionary<ushort,ImmutableArray<byte>>? commands=null)=>
        rows.Select(r=>new LocalSkillWireRow(r.Slot,r.Id,r.Level,
            commands is not null&&commands.TryGetValue(r.Id,out var keys)?keys:default)).ToArray();
}

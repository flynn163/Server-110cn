using System.Collections.Immutable;
using System.Text;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class CrossAccountMailHostTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN B86 mail sender reselection during name lookup cannot charge postage", () => PendingSender(94));
        yield return ("110CN B86 mail sender reselection during peer reservation cannot commit a parcel", PendingParcel);
        yield return ("110CN B86 mail stale same-account lookup cannot enter the delegated send", () => PendingSender(94, same: true));
        yield return ("110CN B86 mail stale recipient query stops before ACK324", () => PendingSender(324));
        yield return ("110CN B86 mail sender reselection after commit suppresses the old bag but keeps delivery", SenderAfterCommit);
        yield return ("110CN B86 mail queued sender replay expires on reselection", () => QueuedSender(true));
        yield return ("110CN B86 mail queued sender replay survives a mailbox reload", () => QueuedSender(false));
        yield return ("110CN B86 mail sender lookup survives a reload of the same selection", () => PendingSender(94, reload: true));
        yield return ("110CN B65 mail queued arrival count cannot overwrite a newer delivery", QueuedCount);
        yield return ("110CN B65 mail queued arrival expires on same character reselection", () => QueuedSelection(true));
        yield return ("110CN B65 mail queued arrival survives a reload of the same unread letters", () => QueuedSelection(false));
        yield return ("110CN B65 mail fallback cannot attach an old alarm to a later selection", ReselectBeforeAlarm);
        yield return("CrossAccountMailHostTests disconnect between lookup and reservation preserves the requester",RecipientLeavesDuringLookup);
        yield return ("Cross account online mail resolves the exact owner without listing connections", IndexedRecipient);
        yield return ("Cross account mail publishes both live owners before ACK bag and mailbox alarm and replays once", Online);
        yield return ("110CN cross-account mail retry after recipient activity cannot charge the sender twice",RecipientChangedBeforeRetry);
        yield return ("110CN B60 mail single jade replay restores only the emptied odd inventory",
            () => WeiyangReplay(multi: false, retainOdd: false));
        yield return ("110CN B60 mail mixed replay restores both emptied inventories once each",
            () => WeiyangReplay(multi: true, retainOdd: false));
        yield return ("110CN B60 mail mixed replay retains the remaining jade and clears the compass inventory",
            () => WeiyangReplay(multi: true, retainOdd: true));
        yield return ("110CN B60 mail nonempty odd inventory replay adds no empty compass or duplicate snapshot",
            () => WeiyangReplay(multi: false, retainOdd: true));
        yield return ("Cross account mail updates an online unselected recipient roster without touching selected assets", OtherSelected);
        yield return ("Cross account mail supports offline recipients without a second online owner", Offline);
        yield return ("Cross account mail preserves same account fallback outside coordinated locks", SameAccount);
        yield return ("Cross account recipient query resolves the global name and preserves native server validation", RecipientQuery);
        yield return ("Cross account mail rejects unsupported server special recipient and account bound attachments", Rejections);
        yield return ("Cross account mail confirmed rollback leaves both owners unchanged and usable", Rollback);
        yield return ("Cross account mail unknown commit cancels both owners without publishing or ACK", UnknownCommit);
        yield return ("Cross account mail sender delivery failure preserves commit and recipient notification", SendFailure);
        yield return ("Cross account immediate arrival enqueue preserves the existing successful mail alarm baseline", ArrivalBaseline);
        yield return ("Cross account mail saturated delivery retires only its receiver and preserves the healthy peer notification", SaturatedDelivery);
        yield return ("Social owner acquisition sorts opposite inputs and releases partial acquisition on cancellation", OwnerAcquisition);
    }

    private static async Task PendingSender(ushort opcode, bool same = false, bool reload = false)
    {
        await using var f = await Fixture.Create();
        f.SenderContext = f.SenderContext with { Client110Bridge = true };
        if (same)
            f.Store.FoundOverride = new(f.SenderAccount, f.RecipientAccount.Selected!);
        f.Store.DuringFind = async () =>
        {
            if (reload) await f.Sender.SubmitAsync(new ReloadMailbox());
            else await f.Sender.SubmitAsync(new Reselect());
        };
        if (opcode == 324) await f.Query("MailReceiver", 1);
        else await f.Handle(server: 1);
        Check.Equal(0, f.FallbackCalls);
        Check.Equal(reload ? 1 : 0, f.Store.Prepares);
        Check.Equal(reload ? 1 : 0, f.Store.Commits);
        Check.Equal(reload ? 1 : 0, f.RecipientAccount.Selected!.Gameplay.Mailbox.Mails.Length);
        if (reload) Check.Bytes([1], f.SenderPackets.Single(p => p.Class == 1).Body);
        else
        {
            Check.Equal(100000L, f.Store.Sender.Assets!.Gold);
            Check.Equal(0, f.SenderPackets.Count);
            Check.Equal(0, f.RecipientPackets.Count);
        }
    }

    private static async Task PendingParcel()
    {
        await using var f = await Fixture.Create();
        var located = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.SenderContext = f.SenderContext with { Client110Bridge = true,
            FindOnlinePeer = _ => { located.TrySetResult(); return f.RecipientContext; } };
        var gate = LocalSessionProjectionGate.For(f.Recipient);
        await gate.WaitAsync();
        var original = f.Store.Sender.Assets!;
        var send = f.SendItems(315, original.Items);
        try
        {
            await located.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await f.Sender.SubmitAsync(new Reselect());
        }
        finally { gate.Release(); }
        await send;
        Check.Equal(0, f.Store.Prepares);
        Check.True(LocalItemRules.SameAssets(original, f.Store.Sender.Assets!));
        Check.True(f.RecipientAccount.Selected!.Gameplay.Mailbox.Mails.IsEmpty);
        Check.Equal(0, f.SenderPackets.Count + f.RecipientPackets.Count);
    }

    private static async Task SenderAfterCommit()
    {
        await using var f = await Fixture.Create();
        f.SenderContext = f.SenderContext with
        {
            Client110Bridge = true,
            RecordResultAsync = async (outcome, _) =>
            {
                if (outcome == "LocalPlayerMailSent") await f.Sender.SubmitAsync(new Reselect());
            }
        };
        await f.Handle(server: 1, attachment: true);
        Check.Equal(1, f.Store.Commits);
        Check.Equal(98895L, f.Store.Sender.Assets!.Gold);
        Check.Equal(1, f.RecipientAccount.Selected!.Gameplay.Mailbox.Mails.Length);
        Check.Equal((ushort)99, f.RecipientPackets.Single().Opcode);
        Check.Equal(0, f.SenderPackets.Count);
    }

    private static async Task QueuedSender(bool reselect)
    {
        await using var f = await Fixture.Create();
        f.SenderContext = f.SenderContext with { Client110Bridge = true };
        await f.Handle(server: 1, attachment: true);
        Func<bool>? current = null;
        f.SenderContext = f.SenderContext with { TrySendProjection = (_, guard, _) =>
            { current = guard; return true; } };
        await f.Handle(server: 1, attachment: true);
        Check.True(current is not null && current());
        if (reselect) await f.Sender.SubmitAsync(new Reselect());
        else await f.Sender.SubmitAsync(new ReloadMailbox());
        Check.Equal(!reselect, current!());
        Check.Equal(1, f.Store.Commits);
        Check.Equal(1, f.RecipientPackets.Count);
    }

    private static async Task RecipientLeavesDuringLookup()
    {
        await using var f = await Fixture.Create();
        var gate = LocalSessionProjectionGate.For(f.Recipient);
        await gate.WaitAsync();
        var found = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.SenderContext = f.SenderContext with {FindOnlinePeer = _ => { found.SetResult(); return f.RecipientContext; }};
        var send = f.Handle();
        try
        {
            await found.Task.WaitAsync(TimeSpan.FromSeconds(3));
            f.Recipient.Cancel();
        }
        finally { gate.Release(); }
        await send;
        Check.True(f.Sender.Snapshot.Active);
        Check.Equal(0, f.Store.Prepares);
        Check.Equal((byte)0, f.SenderPackets.Single(p=>p.Class==1&&p.Opcode==94).Body[0]);
    }

    private static async Task IndexedRecipient()
    {
        await using var f = await Fixture.Create();
        bool available = false;
        int lookups = 0;
        f.SenderContext = f.SenderContext with
        {
            OnlinePeers = () => throw new InvalidOperationException("Mail enumerated unrelated connections"),
            FindOnlinePeer = session =>
            {
                lookups++;
                Check.Equal(f.Recipient.Id, session);
                return available ? f.RecipientContext : null;
            }
        };
        await f.Handle();
        Check.Equal(0, f.Store.Commits);
        available = true;
        await f.Handle();
        Check.Equal(2, lookups);
        Check.Equal(1, f.Store.Commits);
    }

    private static async Task Online()
    {
        await using var f = await Fixture.Create();
        await f.Handle();
        Check.Equal(1, f.Store.Commits); Check.Equal(99795L, f.Sender.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        Check.Equal(1L, f.SenderAccount.Selected!.Revision); Check.Equal(1L, f.RecipientAccount.Selected!.Revision);
        Check.Equal(1, f.RecipientAccount.Selected.Gameplay.Mailbox.Mails.Length);
        Check.Equal("94,14", string.Join(',', f.SenderPackets.Select(p => p.Opcode)));
        Check.Bytes([1], f.SenderPackets[0].Body); Check.Equal((ushort)99, f.RecipientPackets.Single().Opcode);
        Check.Bytes([1, 0], f.RecipientPackets.Single().Body);
        Check.True(f.BothPublishedAtSend);
        await f.Handle(server: 0);
        await f.Handle(recipient: "MAILRECEIVER", server: 0);
        Check.Equal(1, f.Store.Commits); Check.Equal(1, f.Store.Prepares);
        Check.Equal(1, f.RecipientAccount.Selected.Gameplay.Mailbox.Mails.Length);
        Check.Equal(1, f.RecipientPackets.Count);
        Check.Equal(99795L, f.Sender.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
    }

    private static async Task RecipientChangedBeforeRetry()
    {
        await using var f=await Fixture.Create(offline:true);
        f.SenderContext=f.SenderContext with {Client110Bridge=true};
        await f.Handle(server:1,attachment:true);
        Check.Equal(1,f.Store.Commits);
        var before=f.Sender.Snapshot.Get<LocalAssetsSnapshot>()!;
        var recipient=f.Store.Recipient.Account;
        var target=recipient.Characters[0];
        var changed=target with {Revision=target.Revision+1};
        f.Store.Recipient=f.Store.Recipient with {Account=recipient with {Characters=recipient.Characters.SetItem(0,changed)}};
        await f.Handle(server:0,attachment:true);
        Check.Equal(1,f.Store.Commits);
        Check.True(LocalItemRules.SameAssets(before,f.Sender.Snapshot.Get<LocalAssetsSnapshot>()!));
        Check.Equal(1,f.Store.Recipient.Account.Characters[0].Gameplay.Mailbox.Mails.Length);
        Check.Equal(2,f.SenderPackets.Count(p=>p.Class==1&&p.Opcode==94&&p.Body[0]==1));
        await f.Handle(server:1,attachment:true,sequence:41);
        Check.Equal(2,f.Store.Commits);
        Check.Equal(2,f.Store.Recipient.Account.Characters[0].Gameplay.Mailbox.Mails.Length);
    }
    private static async Task WeiyangReplay(bool multi, bool retainOdd)
    {
        var jade = LocalPlayerTradeTests.WeiyangItem(kind: 0, slot: 5);
        ImmutableArray<LocalItemAsset> sent = multi
            ? [jade, LocalPlayerTradeTests.WeiyangItem(kind: 1, slot: 1), LocalPlayerTradeTests.WeiyangItem(kind: 2, slot: 3)]
            : [jade];
        var held = retainOdd ? sent.Add(LocalPlayerTradeTests.WeiyangItem(kind: 0, slot: 7)) : sent;
        await using var f = await Fixture.Create(weiyang: held);
        f.SenderContext = f.SenderContext with { Client110Bridge = true };
        ushort opcode = multi ? (ushort)315 : (ushort)94;
        var first = await f.SendItems(opcode, sent);
        Check.True(first.Outcome == "LocalPlayerMailSent", first.Detail ?? first.Outcome);
        var after = f.Sender.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(100000L - LocalPlayerMailRules.Fee(0, sent.Length), after.Gold);
        Check.Equal(multi ? 1L : 0L, after.AccountRevision);
        Check.Equal(after.AccountRevision, f.SenderAccount.AssetRevision);
        Check.Equal(retainOdd ? 1 : 0, after.Items.Length);
        var letter = f.RecipientAccount.Selected!.Gameplay.Mailbox.Mails.Single();
        Check.True(letter.Attachments.Select(a => a.Asset.InstanceId).SequenceEqual(sent.Select(a => a.InstanceId)));
        Check.Equal(1, f.RecipientPackets.Count);
        var containers = sent.GroupBy(row => row.Location).ToArray();
        Check.Equal(2 + containers.Length, f.SenderPackets.Count);
        foreach (var group in containers)
        {
            var delta = f.SenderPackets.Single(p => p.Class == 0 && p.Opcode == 14 && p.Body[0] == group.Key);
            Check.Bytes(Client110WeiyangPackets.ClearSlots(group.Key, group.Select(row => row.Slot).ToArray()), delta.Body);
        }

        // Simulate a lost sender projection by retaining only the retransmission.
        f.SenderPackets.Clear();
        var replay = await f.SendItems(opcode, sent);
        Check.Equal("LocalPlayerMailReplayed", replay.Outcome);
        Check.Equal(1, f.Store.Prepares);
        Check.Equal(1, f.Store.Commits);
        Check.Equal(1, f.RecipientPackets.Count);
        Check.Equal(letter, f.RecipientAccount.Selected!.Gameplay.Mailbox.Mails.Single());
        Check.True(LocalItemRules.SameAssets(after, f.Sender.Snapshot.Get<LocalAssetsSnapshot>()!));
        Check.Equal(2 + containers.Length, f.SenderPackets.Count);
        Check.True(f.SenderPackets.All(p => p.Sequence == 40));
        Check.Equal(opcode, f.SenderPackets[0].Opcode);
        Check.Bytes([1], f.SenderPackets[0].Body);
        Check.Bytes(Client110AssetsSkillsModule.OrdinaryBagPacket110(after), f.SenderPackets[1].Body);
        foreach (var group in containers)
        {
            var full = f.SenderPackets.Single(p => p.Class == 0 && p.Opcode == 13 && p.Body[0] == group.Key);
            if (retainOdd && group.Key == LocalWeiyangAssetRules.OddInventory)
                Check.Bytes(Client110AssetsSkillsModule.WeiyangOddBagPacket110(after), full.Body);
            else
                Check.Bytes([group.Key, 0, 0], full.Body);
        }
    }

    private static async Task OtherSelected()
    {
        foreach (bool list in new[] { false, true })
        {
            await using var f = await Fixture.Create(otherSelected: !list, characterList: list);
            var selected = f.RecipientAccount.Selected; var beforeAssets = f.Recipient.Snapshot.Get<LocalAssetsSnapshot>();
            await f.Handle();
            Check.Equal(selected?.Id, f.RecipientAccount.Selected?.Id);
            Check.Equal(beforeAssets?.Revision, f.Recipient.Snapshot.Get<LocalAssetsSnapshot>()?.Revision);
            Check.Equal(1, f.RecipientAccount.Characters.Single(c => c.Id == 2).Gameplay.Mailbox.Mails.Length);
            Check.Equal(0, f.RecipientPackets.Count); Check.Equal(1, f.Store.Commits);
        }
    }

    private static async Task Offline()
    {
        await using var f = await Fixture.Create(offline: true);
        await f.Handle();
        Check.Equal(1, f.Store.Commits); Check.Equal(1, f.Store.Recipient.Account.Characters.Single(c => c.Id == 2).Gameplay.Mailbox.Mails.Length);
        Check.Equal(Guid.Empty, f.Store.Recipient.Account.OwnerGuid); Check.Equal(0, f.RecipientPackets.Count);
        await f.Handle(); Check.Equal(1, f.Store.Commits);
    }

    private static async Task SameAccount()
    {
        await using var f = await Fixture.Create();
        var same = f.Store.Sender.Account.Characters[0] with { Id = 4, Name = "SameReceiver", StorageSlot = 1 };
        f.Store.FoundOverride = new(f.Store.Sender.Account, same);
        await f.Handle(recipient: same.Name);
        Check.Equal(1, f.FallbackCalls); Check.Equal(0, f.Store.Prepares);
        Check.Equal("fallback", f.Sender.Snapshot.LastCommand);
    }

    private static async Task RecipientQuery()
    {
        await using var f = await Fixture.Create();
        await f.Query("mailreceiver", 0);
        Check.Bytes(Convert.FromHexString("010C0000004D61696C52656365697665720605000000000000"), f.SenderPackets.Single().Body);
        Check.Equal(0, f.Store.Prepares); Check.Equal(0, f.Store.Commits);
        await f.Query("missing", 6); Check.Bytes([0, 21, 0], f.SenderPackets[^1].Body);
        await f.Query("MailReceiver", 7); Check.Bytes([0, 2, 0], f.SenderPackets[^1].Body);
    }

    private static async Task Rejections()
    {
        await using var f = await Fixture.Create();
        foreach (byte server in new byte[] { 5, 7, 255 })
        { await f.Handle(server: server); Check.Bytes([0, 17, 0], f.SenderPackets[^1].Body); }
        await f.Handle(special: 1); Check.Bytes([0, 17, 0], f.SenderPackets[^1].Body);
        f.Policy.Rule = LocalMailAttachmentRule.Account;
        await f.Handle(attachment: true); Check.Bytes([0, 217, 0], f.SenderPackets[^1].Body);
        Check.Equal(0, f.Store.Prepares); Check.Equal(0, f.Store.Commits);
        Check.Equal(100000L, f.Sender.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        Check.Equal(0, f.RecipientAccount.Characters[0].Gameplay.Mailbox.Mails.Length);
    }

    private static async Task Rollback()
    {
        await using var f = await Fixture.Create(); f.Store.CommitError = new LocalEntryPersistenceException("Commit", new IOException("rolled back"));
        await f.Handle();
        Check.Bytes([0, 17, 0], f.SenderPackets.Single().Body);
        Check.Equal(100000L, f.Sender.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        Check.Equal(0, f.RecipientAccount.Selected!.Gameplay.Mailbox.Mails.Length);
        Check.True(f.Sender.Snapshot.Active && f.Recipient.Snapshot.Active);
        Check.True(f.Sender.UncertainCommit == null && f.Recipient.UncertainCommit == null);
        f.Store.CommitError = null; await f.Handle(); Check.Equal(1, f.Store.Commits);
    }

    private static async Task UnknownCommit()
    {
        await using var f = await Fixture.Create(); var original = new IOException("unknown commit"); f.Store.CommitError = original;
        try { await f.Handle(); throw new Exception("Expected commit error"); }
        catch (IOException error) { Check.True(ReferenceEquals(original, error)); }
        Check.True(!f.Sender.Snapshot.Active && !f.Recipient.Snapshot.Active);
        Check.True(ReferenceEquals(original, f.Sender.UncertainCommit!.Cause) && ReferenceEquals(original, f.Recipient.UncertainCommit!.Cause));
        Check.Equal(100000L, f.Sender.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        Check.Equal(0, f.SenderPackets.Count); Check.Equal(0, f.RecipientPackets.Count);
    }

    private static async Task SendFailure()
    {
        await using var f = await Fixture.Create(); f.FailSenderSend = true;
        await Check.ThrowsAsync<IOException>(async () => await f.Handle());
        Check.Equal(1, f.Store.Commits); Check.Equal(1, f.RecipientPackets.Count);
        Check.Equal(99795L, f.Sender.Snapshot.Get<LocalAssetsSnapshot>()!.Gold);
        f.FailSenderSend = false; await f.Handle(); Check.Equal(1, f.Store.Commits);
        Check.True(f.Sender.Snapshot.Active && f.Recipient.Snapshot.Active);
    }

    private static async Task OwnerAcquisition()
    {
        await using var f = await Fixture.Create();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var held = await LocalSocialOwners.AcquireAsync([f.RecipientContext, f.SenderContext], deadline.Token);
        Check.True(held.Reservations[0].Session.Id.CompareTo(held.Reservations[1].Session.Id) < 0);
        using var cancellation = new CancellationTokenSource();
        var blocked = LocalSocialOwners.AcquireAsync([f.SenderContext, f.RecipientContext], cancellation.Token);
        cancellation.Cancel(); await Check.ThrowsAsync<OperationCanceledException>(async () => await blocked);
        await held.DisposeAsync(); await held.DisposeAsync();
        var ordered = new[] { f.SenderContext, f.RecipientContext }.OrderBy(c => c.Session.Id).ToArray();
        await using (var high = await LocalSocialOwners.AcquireAsync([ordered[1]], deadline.Token))
        {
            using var partialCancellation = new CancellationTokenSource();
            var partial = LocalSocialOwners.AcquireAsync(ordered, partialCancellation.Token);
            Check.True(!partial.IsCompleted); partialCancellation.Cancel();
            await Check.ThrowsAsync<OperationCanceledException>(async () => await partial);
            await using var lowAgain = await LocalSocialOwners.AcquireAsync([ordered[0]], deadline.Token);
        }
        await using var next = await LocalSocialOwners.AcquireAsync([f.SenderContext, f.RecipientContext], deadline.Token);
        await next.ReleaseReservationsAsync();
        await f.Sender.SubmitAsync(new ObserveFrameCommand("resumed"), deadline.Token);
    }

    private static async Task QueuedCount()
    {
        await using var f = await Fixture.Create();
        f.SenderContext = f.SenderContext with { Client110Bridge = true };
        List<Func<bool>> guards = [];
        f.RecipientContext = f.RecipientContext with { TrySendProjection = (frames, guard, _) =>
        {
            Check.True(guard());
            guards.Add(guard);
            var alarm = PacketCodec.Decode(frames.Single(), TransportKind.Game, PacketDirection.ServerToClient);
            Check.Equal((ushort)99, alarm.Opcode);
            Check.Bytes([(byte)guards.Count, 0], alarm.Body);
            return true;
        }};
        await f.Handle(server: 1);
        await f.Handle(server: 1, sequence: 41);
        await f.Handle(server: 1, sequence: 41);
        Check.Equal(2, f.Store.Commits);
        Check.Equal(2, guards.Count);
        Check.True(!guards[0]());
        Check.True(guards[1]());
    }

    private static async Task QueuedSelection(bool reselect)
    {
        await using var f = await Fixture.Create();
        f.SenderContext = f.SenderContext with { Client110Bridge = true };
        Func<bool>? current = null;
        f.RecipientContext = f.RecipientContext with { TrySendProjection = (_, guard, _) =>
        { current = guard; return true; }};
        await f.Handle(server: 1);
        Check.True(current is not null && current());
        if (reselect) await f.Recipient.SubmitAsync(new Reselect());
        else
        {
            var original = f.RecipientAccount.Selected!.Gameplay.Mailbox;
            await f.Recipient.SubmitAsync(new ReloadMailbox());
            Check.True(!ReferenceEquals(original, f.RecipientAccount.Selected!.Gameplay.Mailbox));
        }
        Check.Equal(!reselect, current!());
        Check.Equal(1, f.RecipientAccount.Selected!.Gameplay.Mailbox.Mails.Length);
    }

    private static async Task ReselectBeforeAlarm()
    {
        await using var f = await Fixture.Create();
        f.SenderContext = f.SenderContext with
        {
            Client110Bridge = true,
            RecordResultAsync = async (outcome, _) =>
            {
                if (outcome == "LocalPlayerMailSent") await f.Recipient.SubmitAsync(new Reselect());
            }
        };
        await f.Handle(server: 1);
        Check.Equal(1L, f.Recipient.Snapshot.Get<LocalChannelState>()!.SelectionGeneration);
        Check.Equal(1, f.Store.Commits);
        Check.Equal(1, f.RecipientAccount.Selected!.Gameplay.Mailbox.Mails.Length);
        Check.Equal(0, f.RecipientPackets.Count);
        Check.Bytes([1], f.SenderPackets[0].Body);
    }

    private static async Task ArrivalBaseline()
    {
        await using var f = await Fixture.Create();
        var planned = await f.Recipient.SubmitAsync(new LocalMailAlarmCommand(Reset: true));
        var plan = ((LocalMailAlarmOutcome)planned.Outcome!).Plan!;
        await f.Recipient.SubmitAsync(new LocalMailAlarmSentCommand(plan));
        var baseline = f.Recipient.Snapshot.Get<LocalMailAlarmState>();
        Check.True(baseline != null); Action? sent = null; int batches = 0;
        f.RecipientContext = f.RecipientContext with
        {
            TrySendProjection = (frames, guard, completed) =>
            {
                Check.True(guard()); batches++; sent = completed;
                Check.True(ReferenceEquals(baseline, f.Recipient.Snapshot.Get<LocalMailAlarmState>()));
                var frame = PacketCodec.Decode(frames.Single(), TransportKind.Game, PacketDirection.ServerToClient);
                Check.Equal((ushort)99, frame.Opcode); Check.Equal((ushort)0, frame.Sequence); Check.Bytes([1, 0], frame.Body);
                return true;
            }
        };
        await f.Handle(); Check.Equal(1, batches);
        Check.True(ReferenceEquals(baseline, f.Recipient.Snapshot.Get<LocalMailAlarmState>()));
        sent!();
        Check.True(ReferenceEquals(baseline, f.Recipient.Snapshot.Get<LocalMailAlarmState>()));
        await f.Handle(); Check.Equal(1, batches); Check.Equal(1, f.Store.Commits);
    }

    private static async Task SaturatedDelivery()
    {
        await using (var f = await Fixture.Create())
        {
            f.SenderContext = f.SenderContext with { TrySendProjection = (_, guard, _) =>
            { Check.True(guard()); f.Sender.Cancel(); f.CancelRequest(); return false; } };
            await f.Handle();
            Check.Equal(1, f.Store.Commits); Check.Equal(0, f.SenderPackets.Count);
            Check.Equal((ushort)99, f.RecipientPackets.Single().Opcode);
            Check.True(!f.Sender.Snapshot.Active && f.Recipient.Snapshot.Active);
        }
        await using (var f = await Fixture.Create())
        {
            f.RecipientContext = f.RecipientContext with { TrySendProjection = (_, guard, _) =>
            { Check.True(guard()); f.Recipient.Cancel(); return false; } };
            await f.Handle();
            Check.Equal(1, f.Store.Commits); Check.Equal(0, f.RecipientPackets.Count);
            Check.Equal("94,14", string.Join(',', f.SenderPackets.Select(p => p.Opcode)));
            Check.True(f.Sender.Snapshot.Active && !f.Recipient.Snapshot.Active);
        }
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public GameSession Sender = null!, Recipient = null!;
        public RouteContext SenderContext = null!, RecipientContext = null!;
        public Store Store = null!; public Policy Policy = new();
        public List<WirePacket> SenderPackets = [], RecipientPackets = [];
        public bool BothPublishedAtSend = true, FailSenderSend;
        public int FallbackCalls;
        public LocalAccountSnapshot SenderAccount => Sender.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalAccountSnapshot RecipientAccount => Recipient.Snapshot.Get<LocalAccountSnapshot>()!;
        private IReadOnlyDictionary<ushort, IFrameHandler> _handlers = null!;
        private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(10));

        public static async Task<Fixture> Create(bool otherSelected = false, bool characterList = false, bool offline = false,
            ImmutableArray<LocalItemAsset> weiyang = default)
        {
            var f = new Fixture();
            f.Policy.Weiyang = weiyang;
            LocalSocialParticipant Participant(Guid owner, bool sender)
            {
                var first = Character(sender ? (ushort)1 : (ushort)2, sender ? "MailSender" : "MailReceiver");
                var characters = sender ? ImmutableArray.Create(first) : ImmutableArray.Create(first, Character(3, "MailOther") with { StorageSlot = 1 });
                var selected = sender ? first : offline || characterList ? null : otherSelected ? characters[1] : first;
                var account = new LocalAccountSnapshot(sender ? "cloud:1" : "cloud:2", !sender && offline ? Guid.Empty : owner, 1,
                    !sender && offline ? LocalEntryPhase.Exited : selected == null ? LocalEntryPhase.CharacterList : LocalEntryPhase.TownReady, characters, selected);
                LocalAssetsSnapshot? assets = selected == null ? null : new(owner, 1, selected.Id, 0, []) { Gold = sender ? 100000 : 0 };
                if (sender)
                {
                    var template = new LocalItemTemplate(110, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 10, 0, 1, ushort.MaxValue, Hash);
                    assets = assets! with { Items = weiyang.IsDefault
                        ? [new(Guid.NewGuid(), template, 4, 0, 121, new(0, 0), new byte[119].ToImmutableArray(), [])] : weiyang };
                }
                return new(account, assets);
            }
            f.Sender = new(8, new LocalMailboxPresentationExecutor(new SeedExecutor(id => Participant(id, true))));
            f.Recipient = new(8, new LocalMailboxPresentationExecutor(new SeedExecutor(id => Participant(id, false))));
            await f.Sender.SubmitAsync(new Boot(), f._deadline.Token); await f.Recipient.SubmitAsync(new Boot(), f._deadline.Token);
            f.Store = new(new(f.SenderAccount, f.Sender.Snapshot.Get<LocalAssetsSnapshot>()), new(f.RecipientAccount, f.Recipient.Snapshot.Get<LocalAssetsSnapshot>()), f.Policy);
            ValueTask Send(bool sender, byte[] raw)
            {
                if (sender && f.FailSenderSend) throw new IOException("sender connection failed");
                if (f.Store.Commits > 0)
                    f.BothPublishedAtSend &= f.SenderAccount.Selected!.Revision == f.Store.Sender.Account.Selected!.Revision
                        && (offline || f.RecipientAccount.Characters[0].Revision == f.Store.Recipient.Account.Characters[0].Revision);
                (sender ? f.SenderPackets : f.RecipientPackets).Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }
            f.SenderContext = new(f.Sender, (raw, _) => Send(true, raw), (_, _) => ValueTask.CompletedTask) { AuthenticatedAccount = "cloud:1" };
            f.RecipientContext = new(f.Recipient, (raw, _) => Send(false, raw), (_, _) => ValueTask.CompletedTask) { AuthenticatedAccount = "cloud:2" };
            f.SenderContext = f.SenderContext with { OnlinePeers = () => offline ? [f.SenderContext] : [f.SenderContext, f.RecipientContext] };
            var fallback = new Fallback(f);
            var routes = new LocalCrossAccountMailModule(f.Store, f.Policy).Routes(new ushort[] { 94, 315, 324 }
                .Select(op => new KeyValuePair<RouteKey, IFrameHandler>(new(TransportKind.Game, PacketDirection.ClientToServer, 1, op), fallback)));
            f._handlers = routes.ToDictionary(r => r.Key.Opcode, r => r.Value);
            return f;
        }

        public async Task Handle(string recipient = "MailReceiver", byte server = 6, uint special = 0, bool attachment = false, ushort sequence = 40)
        {
            var writer = new PacketWriter().Block(Encoding.ASCII.GetBytes(recipient)).U32(100).U8(0).U16(attachment ? (ushort)121 : (ushort)0)
                .U32(attachment ? 110u : 0u).U32(attachment ? 1u : 0u).Block("hello"u8).U32(special).U8(server);
            await _handlers[94].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 94, sequence, false, writer.Bytes(), []), SenderContext, _deadline.Token);
        }
        public async Task<RouteResult> SendItems(ushort opcode, ImmutableArray<LocalItemAsset> items)
        {
            var writer = new PacketWriter().Block("MailReceiver"u8).U32(0);
            if (opcode == 315) writer.U8(checked((byte)items.Length));
            foreach (var item in items)
                writer.U8(item.Location).U16(item.Slot).U32(item.Template.TemplateId).U32(item.Count);
            writer.Block("hello"u8).U32(0).U8(1);
            return await _handlers[opcode].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1,
                opcode, 40, false, writer.Bytes(), []), SenderContext, _deadline.Token);
        }

        public async Task Query(string name, byte server)
            => await _handlers[324].HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 324, 41, false,
                new PacketWriter().Block(Encoding.ASCII.GetBytes(name)).U8(server).Bytes(), []), SenderContext, _deadline.Token);
        public void CancelRequest() => _deadline.Cancel();
        public async ValueTask DisposeAsync() { await Sender.DisposeAsync(); await Recipient.DisposeAsync(); _deadline.Dispose(); }
        private sealed class Fallback(Fixture fixture) : IFrameHandler
        {
            public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
            {
                fixture.FallbackCalls++; await context.Session.SubmitAsync(new ObserveFrameCommand("fallback"), token); return new("Fallback");
            }
        }
    }

    private const string Hash = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static LocalCharacter Character(ushort id, string name) => new(id, 0, name, 0, 5, 0, 0,
        new(ImmutableDictionary<string, long>.Empty.Add("inventory_limit", 10000)), 38, 0, 1, 1, 0, 0, Hash);
    private sealed record Boot : SessionCommand;
    private sealed record Reselect : SessionCommand;
    private sealed record ReloadMailbox : SessionCommand;
    private sealed record Publication(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome { public string Status => "Applied"; }
    private sealed class SeedExecutor(Func<Guid, LocalSocialParticipant> participant) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is Reselect) return ValueTask.FromResult(new CommandEffect("Reselect",
                new Publication([new LocalChannelState(LocalChannelKind.Town, true) { SelectionGeneration = 1 }])));
            if (command is ReloadMailbox)
            {
                var account = context.Snapshot.Get<LocalAccountSnapshot>()!;
                var actor = account.Selected!;
                var box = actor.Gameplay.Mailbox;
                var copy = box with { Mails = box.Mails.Select(mail => mail with { }).ToImmutableArray() };
                var updated = actor with { Gameplay = actor.Gameplay with { Mailbox = copy } };
                return ValueTask.FromResult(new CommandEffect("ReloadMailbox", new Publication([account with
                {
                    Selected = updated, Characters = account.Characters.Select(c => c.Id == actor.Id ? updated : c).ToImmutableArray()
                }])));
            }
            if (command is not Boot) return ValueTask.FromResult(new CommandEffect(((ObserveFrameCommand)command).Name));
            var state = participant(context.SessionId);
            return ValueTask.FromResult(new CommandEffect("Boot", new Publication(state.Assets == null ? [state.Account] : [state.Account, state.Assets])));
        }
    }
    private sealed class Policy : ILocalPlayerMailPolicy
    {
        public ImmutableArray<LocalItemAsset> Weiyang;
        public bool AllowClient110ExtendedMail => !Weiyang.IsDefault;
        public LocalItemTemplate? WeiyangTradeTemplate(uint id) => Weiyang.IsDefault ? null
            : Weiyang.FirstOrDefault(row => row.Template.TemplateId == id)?.Template;
        public LocalMailAttachmentRule Rule = LocalMailAttachmentRule.Free;
        public long GoldCarryLimit(byte level) => 10000000;
        public long ItemWeight(uint templateId) => 1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id) => id == 110 ? new(id, Hash, Rule) : null;
    }
    private sealed class Store(LocalSocialParticipant sender, LocalSocialParticipant recipient, Policy policy) : ILocalSocialTransferStore
    {
        public LocalSocialParticipant Sender = sender, Recipient = recipient;
        public LocalSocialCharacter? FoundOverride;
        public Exception? CommitError;
        public int Prepares, Commits;
        public Func<Task>? DuringFind;
        public async Task<LocalSocialCharacter?> FindSocialCharacterAsync(string name, CancellationToken token)
        {
            if (DuringFind is { } during) await during();
            return FoundOverride ?? (Recipient.Account.Characters.FirstOrDefault(c => LocalEntryRules.NameKey(c.Name) == LocalEntryRules.NameKey(name)) is { } character ? new LocalSocialCharacter(Recipient.Account, character) : null);
        }
        public Task<LocalSocialParticipant> ReadSocialParticipantAsync(LocalAccountSnapshot expected, CancellationToken token)
        {
            var current = expected.Account == Sender.Account.Account ? Sender : Recipient;
            if (!LocalAssetsRules.SameAccountFacts(current.Account, expected)) throw new LocalEntryLeaseException();
            return Task.FromResult(current);
        }
        public ValueTask<IPreparedLocalSocialTransferWrite> PrepareSocialTransferAsync(LocalSocialTransferPlan plan, CancellationToken token)
        {
            plan.Proof.Validate(plan, policy); Prepares++;
            var write = new Write(this, Materialize(plan.Sender, plan.SenderNext), Materialize(plan.Recipient, plan.RecipientNext), plan);
            plan.Proof.ValidateMaterialized(plan, write);
            return ValueTask.FromResult<IPreparedLocalSocialTransferWrite>(write);
        }
        private static LocalSocialParticipant Materialize(LocalSocialParticipant before, LocalSocialCharacterChange change)
        {
            var character = change.Character with { Revision = change.Character.Revision + 1, Gameplay = change.Character.Gameplay.MaterializePendingAssets(Guid.NewGuid) };
            var account = before.Account with { Characters = before.Account.Characters.Select(c => c.Id == character.Id ? character : c).ToImmutableArray(), Selected = before.Account.Selected?.Id == character.Id ? character : before.Account.Selected };
            // Match MySqlStateStore.SocialTransfers for account-wide compass removals.
            if (before.Assets is {} original && change.Assets is {} next && LocalPlayerTradeRules.SharedInventoryChanged(original, next))
                account = account with { AssetRevision = checked(account.AssetRevision + 1) };
            return new(account, change.Assets?.CharacterId == character.Id
                ? change.Assets with { Revision = character.Revision, AccountRevision = account.AssetRevision } : change.Assets);
        }
        private sealed class Write(Store store, LocalSocialParticipant senderNext, LocalSocialParticipant recipientNext, LocalSocialTransferPlan plan) : IPreparedLocalSocialTransferWrite
        {
            public LocalSocialParticipant ProposedSender => senderNext;
            public LocalSocialParticipant ProposedRecipient => recipientNext;
            public LocalCharacter ProposedSenderCharacter => senderNext.Account.Characters.Single(c => c.Id == plan.SenderNext.Character.Id);
            public LocalCharacter ProposedRecipientCharacter => recipientNext.Account.Characters.Single(c => c.Id == plan.RecipientNext.Character.Id);
            public void Commit()
            {
                if (store.CommitError != null) throw store.CommitError;
                store.Sender = senderNext; store.Recipient = recipientNext; store.Commits++;
            }
            public void Dispose() { }
        }
    }
}

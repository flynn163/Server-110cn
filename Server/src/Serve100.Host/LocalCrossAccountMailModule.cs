using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Resolves remote recipients and coordinates their original owners around one prepared asset transaction.</summary>
public sealed class LocalCrossAccountMailModule(ILocalSocialTransferStore store, ILocalPlayerMailPolicy policy, TimeProvider? clock = null)
{
    private readonly ILocalSocialTransferStore _store = store;
    private readonly ILocalPlayerMailPolicy _policy = policy;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    public IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> inner)
    {
        foreach (var route in inner)
            yield return route.Key is { Transport: TransportKind.Game, Direction: PacketDirection.ClientToServer, Class: 1, Opcode: 94 or 315 or 324 }
                ? new(route.Key, new Handler(this, route.Value)) : route;
    }

    // Capture only identity, not an inventory revision or the entire account.
    private readonly record struct SenderSelection(string? Account, Guid? Owner, long? Epoch, ushort? Character,
        uint? Created, long? Selection)
    {
        public static SenderSelection Capture(SessionSnapshot snapshot)
        {
            var account = snapshot.Get<LocalAccountSnapshot>();
            return new(account?.Account, account?.OwnerGuid, account?.Epoch, account?.Selected?.Id,
                account?.Selected?.Created, snapshot.Get<LocalChannelState>()?.SelectionGeneration);
        }
        public bool Current(SessionSnapshot snapshot) => snapshot.Active && this == Capture(snapshot);
    }

    private sealed class Handler(LocalCrossAccountMailModule module, IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken token)
        {
            Func<SessionSnapshot, bool>? senderCurrent = context.Client110Bridge
                ? SenderSelection.Capture(context.Session.Snapshot).Current : null;
            LocalSocialOwners? owners = null;
            bool commitInvoked = false, sendingSuccess = false, delegated = false;
            try
            {
                LocalPlayerMailSendCommand? send = null; string name; byte server;
                if (packet.Opcode == 324)
                {
                    var query = ReadRecipient(packet.Body, context.Client110Bridge);
                    name = query.Name; server = query.RecipientServer;
                }
                else
                {
                    var request = ReadSend(packet.Opcode, packet.Body, context.Client110Bridge);
                    name = request.Recipient; server = request.RecipientServer;
                    send = new(packet.Sequence, name, request.Gold,
                        request.Attachments.Select(a => new LocalPlayerMailAttachmentInput(a.Space, a.Slot, a.TemplateId, a.Count)).ToImmutableArray(),
                        request.Body, request.SpecialRecipient);
                }
                byte expectedGroup = context.Client110Bridge ? (byte)Client110ChannelDirectoryPackets.DefaultServerGroup : (byte)6;
                if (server != 0 && server != expectedGroup) throw new ProtocolException("Player mail recipient server is not hosted here");
                if (!LocalPlayerMailRules.TextFits(name, 19, 19) || string.IsNullOrWhiteSpace(name))
                    throw new LocalPlayerMailRejectedException(LocalPlayerMailError.Invalid, "Player mail recipient name is invalid");
                var destination = await module._store.FindSocialCharacterAsync(name, token)
                    ?? throw new LocalPlayerMailRejectedException(LocalPlayerMailError.RecipientMissing, "Player mail recipient does not exist");
                var afterLookup = context.Session.Snapshot;
                if (senderCurrent is not null && !senderCurrent(afterLookup)) throw new LocalEntryLeaseException();
                var initial = afterLookup.Get<LocalAccountSnapshot>();
                // Existing same-account routes already own projection locking. Delegate before acquiring any gate.
                if (initial?.Account == destination.Account.Account)
                { delegated = true; return await inner.HandleAsync(packet, context, token); }

                RouteContext? recipientContext = null;
                if (send != null && destination.Account.OwnerGuid != Guid.Empty && destination.Account.Phase != LocalEntryPhase.Exited)
                {
                    recipientContext = context.OnlinePeer(destination.Account.OwnerGuid);
                    if (recipientContext?.Session.Snapshot.Get<LocalAccountSnapshot>()?.Account != destination.Account.Account)
                        throw new LocalPlayerMailRejectedException(LocalPlayerMailError.InvalidPhase, "The online recipient account owner is unavailable");
                }
                owners = await LocalSocialOwners.TryAcquirePeerAsync(context, recipientContext, token)
                    ?? throw new LocalPlayerMailRejectedException(LocalPlayerMailError.InvalidPhase, "Mail recipient disconnected");
                var senderSnapshot = owners.Snapshot(context);
                if (senderCurrent is not null && !senderCurrent(senderSnapshot)) throw new LocalEntryLeaseException();
                var sender = await ReadOwner(context, senderSnapshot);
                if (!LocalPlayerMailRules.CanUseMailbox(new(context.Session.Id, senderSnapshot), sender.Account, out _))
                    throw new LocalPlayerMailRejectedException(LocalPlayerMailError.InvalidPhase, "Player mail requires the selected ready town owner");
                if (send == null)
                {
                    await owners.ReleaseReservationsAsync(); sendingSuccess = true;
                    byte[] foundBody = context.Client110Bridge
                        ? Client110SkillsMailPackets.RecipientFound(destination.Character.Name, expectedGroup, destination.Character.Level,
                            destination.Character.Job, destination.Character.Gameplay.Progression.GrowType)
                        : LocalPlayerMailPackets.RecipientAccepted(destination.Character.Name, 6, destination.Character.Level,
                            destination.Character.Job, destination.Character.Gameplay.Progression.GrowType);
                    await Ack(foundBody);
                    return new("LocalPlayerMailRecipientFound");
                }
                var recipientSnapshot = recipientContext == null ? null : owners.Snapshot(recipientContext);
                var recipientSelection = recipientSnapshot?.Get<LocalChannelState>()?.SelectionGeneration;
                var recipient = recipientContext == null
                    ? await module._store.ReadSocialParticipantAsync(destination.Account, token)
                    : await ReadOwner(recipientContext, recipientSnapshot!);
                var selectedRecipient = recipient.Account.Characters.SingleOrDefault(c => c.Id == destination.Character.Id
                    && LocalEntryRules.NameKey(c.Name) == LocalEntryRules.NameKey(send.Recipient))
                    ?? throw new LocalPlayerMailRejectedException(LocalPlayerMailError.RecipientMissing, "Player mail recipient changed before reservation");
                string requestKey = JsonSerializer.Serialize(new { packet.Opcode, Request = send with { Recipient = LocalEntryRules.NameKey(send.Recipient) } });
                long selection = senderSnapshot.Get<LocalChannelState>()?.SelectionGeneration ?? 0;
                // The request includes the original sequence and attachments. Reading, claiming or
                // switching characters at the other end must not turn a retransmission into a second send.
                if (senderSnapshot.Get<LocalCrossAccountMailReplay>() is { } replay && replay.Request == requestKey
                    && replay.SenderSelection == selection && Same(sender, replay.Sender)
                    && replay.RecipientAccount == recipient.Account.Account && replay.RecipientCharacter == selectedRecipient.Id)
                {
                    await owners.ReleaseReservationsAsync(); sendingSuccess = true;
                    await SendSender(sender.Assets!, replayed: send);
                    return new("LocalPlayerMailReplayed");
                }
                var mail = LocalPlayerMailRules.PlanToRecipient(sender.Account, sender.Assets!, recipient.Account, selectedRecipient.Id,
                    send, module._policy, module._clock.GetUtcNow().ToUnixTimeSeconds(), Guid.NewGuid());
                var proof = new LocalSocialPlayerMailProof(mail);
                var plan = new LocalSocialTransferPlan(sender, recipient, new(mail.Sender, mail.Assets), new(mail.Recipient, recipient.Assets), proof);
                LocalSocialParticipant afterSender, afterRecipient;
                IReadOnlyList<SessionResult>? result;
                LocalEntryPersistenceException? rollback = null;
                using (var write = await module._store.PrepareSocialTransferAsync(plan, token))
                {
                    proof.ValidateMaterialized(plan, write);
                    afterSender = write.ProposedSender; afterRecipient = write.ProposedRecipient;
                    var evidence = new LocalCrossAccountMailReplay(requestKey, afterSender, selection, afterRecipient.Account.Account, mail.Recipient.Id, mail.MailId, mail.Fee);
                    var effects = new Dictionary<GameSession, CommandEffect>
                    {
                        [context.Session] = new("LocalPlayerMail", new Publication(afterSender, evidence))
                    };
                    if (recipientContext != null) effects.Add(recipientContext.Session, new("LocalPlayerMailReceived", new Publication(afterRecipient)));
                    result = owners.TryCommit(effects, () =>
                    {
                        commitInvoked = true;
                        try { write.Commit(); return true; }
                        catch (LocalEntryPersistenceException error) { rollback = error; return false; }
                    }, token);
                }
                if (result == null) return await Reject(LocalPlayerMailError.PersistenceFailure, rollback?.Phase ?? "Commit rolled back");
                await owners.ReleaseReservationsAsync(); sendingSuccess = true;
                await context.RecordResultAsync("LocalPlayerMailSent", JsonSerializer.Serialize(new { mail.MailId, mail.Fee, Recipient = selectedRecipient.Id, ClientUI = "NOT_OBSERVED" }));
                var notifications = new List<Task> { SendSender(afterSender.Assets!,senderSnapshot.Get<LocalAssetsSnapshot>()).AsTask() };
                if (recipientContext != null && afterRecipient.Account.Selected?.Id == selectedRecipient.Id)
                {
                    // This immediate arrival hint owns no successfully-sent alarm baseline. Normal mailbox routes
                    // continue to maintain LocalMailAlarmState after their complete projections are sent.
                    var committed = afterRecipient.Account;
                    var mailbox = committed.Selected!.Gameplay.Mailbox;
                    var page = LocalMailboxRules.Project(mailbox);
                    // Reservations are already released. Never bind an old absolute count to a later
                    // selection, or let a queued arrival overwrite a newer mailbox projection.
                    bool ArrivalCurrent(SessionSnapshot snapshot)
                        => snapshot.Get<LocalChannelState>()?.SelectionGeneration == recipientSelection
                            && snapshot.Get<LocalAccountSnapshot>() is { Selected: { } current } account
                            && account.Account == committed.Account && account.OwnerGuid == committed.OwnerGuid
                            && account.Epoch == committed.Epoch && current.Id == selectedRecipient.Id
                            // A separate transaction can reload the same mailbox into a new object.
                            && (ReferenceEquals(current.Gameplay.Mailbox, mailbox)
                                || page.UnreadIds.SetEquals(LocalMailboxRules.Project(current.Gameplay.Mailbox).UnreadIds));
                    notifications.Add(LocalSocialDelivery.SendFramesAsync(recipientContext,
                        [PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 99, 0, LocalMailPackets.AlarmCount(page.Unread))],
                        CancellationToken.None, TimeSpan.FromSeconds(5), context.Client110Bridge ? ArrivalCurrent : null).AsTask());
                }
                await Task.WhenAll(notifications);
                return new("LocalPlayerMailSent");
            }
            catch (ProtocolException error) when (!delegated && !commitInvoked && !sendingSuccess) { return await Reject(LocalPlayerMailError.Invalid, error.Message); }
            catch (LocalPlayerMailRejectedException error) when (!delegated && !commitInvoked && !sendingSuccess) { return await Reject(error.Error, error.Message); }
            catch (LocalEntryLeaseException) when (!delegated && !commitInvoked && !sendingSuccess) { return await Reject(LocalPlayerMailError.InvalidPhase, "Player mail participant changed"); }
            catch (LocalEntryPersistenceException error) when (!delegated && !commitInvoked && !sendingSuccess) { return await Reject(LocalPlayerMailError.PersistenceFailure, error.Phase); }
            catch (InvalidDataException error) when (!delegated && !commitInvoked && !sendingSuccess) { return await Reject(LocalPlayerMailError.InvalidAttachment, error.Message); }
            catch (OverflowException) when (!delegated && !commitInvoked && !sendingSuccess) { return await Reject(LocalPlayerMailError.Invalid, "Player mail quantity or wallet overflow"); }
            finally { if (owners != null) await owners.DisposeAsync(); }

            async Task<LocalSocialParticipant> ReadOwner(RouteContext peer, SessionSnapshot snapshot)
            {
                var account = snapshot.Get<LocalAccountSnapshot>() ?? throw new LocalEntryLeaseException();
                if (!snapshot.Active || !LocalEntryRules.Owns(account, peer.Session.Id)) throw new LocalEntryLeaseException();
                // Roster views may retain a previous selection's inactive asset module in the immutable dictionary.
                var assets = account.Selected == null ? null : snapshot.Get<LocalAssetsSnapshot>();
                if (account.Selected != null && assets == null) throw new LocalEntryLeaseException();
                var current = await module._store.ReadSocialParticipantAsync(account, token);
                if (!Same(current, new(account, assets))) throw new LocalEntryLeaseException();
                return current;
            }
            ValueTask Reply(byte[][] frames) => LocalSocialDelivery.SendFramesAsync(context, frames, token,
                TimeSpan.FromSeconds(5), senderCurrent);
            ValueTask Ack(byte[] body) => Reply(
                [PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, packet.Opcode, packet.Sequence, body)]);
            async ValueTask SendSender(LocalAssetsSnapshot assets, LocalAssetsSnapshot? before = null,
                LocalPlayerMailSendCommand? replayed = null)
            {
                // Build the projection from the committed immutable assets, without rerunning the business request.
                byte[][] inventory;
                if (context.Client110Bridge)
                {
                    var list = new List<byte[]>
                    {
                        PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, 13, packet.Sequence, Client110AssetsSkillsModule.OrdinaryBagPacket110(assets))
                    };
                    foreach (var (weiyangOpcode, weiyangBody) in Client110AssetsSkillsModule.BuildWeiyangInventoryChangePackets110(before, assets))
                        list.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, weiyangOpcode, packet.Sequence, weiyangBody));
                    // A replay has no old slots for the delta. The full projection above already
                    // includes every nonempty bag. Restore each emptied source bag only once.
                    if (replayed is not null)
                    {
                        foreach (byte location in new[] { LocalWeiyangAssetRules.OddInventory, LocalWeiyangAssetRules.CompassInventory })
                        {
                            if (!replayed.Attachments.Any(a => a.Space == location) || assets.Items.Any(row => row.Location == location))
                                continue;
                            var body = location == LocalWeiyangAssetRules.OddInventory
                                ? Client110AssetsSkillsModule.WeiyangOddBagPacket110(assets)
                                : Client110AssetsSkillsModule.WeiyangCompassBagPacket110(assets);
                            list.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, Client110EntryPackets.CargoNoticeOpcode, packet.Sequence, body));
                        }
                    }
                    inventory = list.ToArray();
                }
                else
                {
                    inventory = before is not null && LocalInventoryAcquisitionModule.CanProjectDelta(before,assets)
                        ? LocalInventoryAcquisitionModule.Delta(before,assets,refreshWallets:false)
                            .Select(body=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,14,packet.Sequence,body)).ToArray()
                        : [PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.BagPacket(assets))];
                }
                await Reply([PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, packet.Opcode, packet.Sequence,
                    LocalPlayerMailPackets.Accepted()), ..inventory]);
            }
            async ValueTask<RouteResult> Reject(LocalPlayerMailError error, string reason)
            {
                if (owners != null) await owners.ReleaseReservationsAsync();
                await context.RecordResultAsync("LocalPlayerMailRejected", JsonSerializer.Serialize(new { Error = error, Reason = reason, ClientUI = "NOT_OBSERVED" }));
                if (error == LocalPlayerMailError.MailboxFull && context.Client110Bridge)
                {
                    await Reply(
                    [
                        PacketCodec.EncodeGame(PacketDirection.ServerToClient, 1, packet.Opcode, packet.Sequence, LocalCommercePackets.Rejected(Error(error, packet.Opcode))),
                        PacketCodec.EncodeGame(PacketDirection.ServerToClient, 0, LocalServerNoticePackets.Opcode, packet.Sequence, LocalServerNoticePackets.Announcement("对方邮箱已满，无法发送邮件。"))
                    ]);
                }
                else
                {
                    await Ack(LocalCommercePackets.Rejected(Error(error, packet.Opcode)));
                }
                return new("LocalPlayerMailRejected", reason);
            }
        }
    }

    private static LocalPlayerMailRecipientRequest ReadRecipient(ReadOnlySpan<byte> body, bool allowClient110Padding)
    {
        try { return LocalPlayerMailPackets.ReadRecipient(body, LocalMailBodyForm.NativeFields, client110: allowClient110Padding); }
        catch (ProtocolException) when (allowClient110Padding)
        {
            return LocalPlayerMailPackets.ReadRecipient(body, LocalMailBodyForm.FinalizedPlaintext, client110: true);
        }
    }

    private static LocalPlayerMailSendRequest ReadSend(ushort opcode, ReadOnlySpan<byte> body, bool allowClient110Padding)
    {
        try { return LocalPlayerMailPackets.ReadSend(opcode, body, LocalMailBodyForm.NativeFields, client110: allowClient110Padding); }
        catch (ProtocolException) when (allowClient110Padding)
        {
            return LocalPlayerMailPackets.ReadSend(opcode, body, LocalMailBodyForm.FinalizedPlaintext, client110: true);
        }
    }

    private static bool Same(LocalSocialParticipant first, LocalSocialParticipant second)
        => LocalAssetsRules.SameAccountFacts(first.Account, second.Account)
            && (first.Assets == null ? second.Assets == null : second.Assets != null && LocalItemRules.SameAssets(first.Assets, second.Assets));
    private sealed record Publication(LocalSocialParticipant Participant, LocalCrossAccountMailReplay? Replay = null) : IModuleOutcome
    {
        public string Status => "Sent";
        public ImmutableArray<IModuleState> StateChanges
        {
            get
            {
                ImmutableArray<IModuleState> changes = Participant.Assets == null ? [Participant.Account] : [Participant.Account, Participant.Assets];
                return Replay == null ? changes : changes.Add(Replay);
            }
        }
    }
    private static ushort Error(LocalPlayerMailError error, ushort opcode) => checked((ushort)(opcode == 324
        ? error switch { LocalPlayerMailError.RecipientMissing => 21, LocalPlayerMailError.SelfSend => 7, _ => 2 }
        : error switch
        {
            LocalPlayerMailError.RecipientMissing => 3, LocalPlayerMailError.SelfSend => 7, LocalPlayerMailError.InsufficientGold => 10,
            LocalPlayerMailError.ReceiverGoldLimit => 14, LocalPlayerMailError.Empty => 22, LocalPlayerMailError.NotTradable => 23,
            LocalPlayerMailError.DailyGoldLimit => 95, LocalPlayerMailError.ItemLocked => 214, LocalPlayerMailError.AccountBound => 217,
            LocalPlayerMailError.LimitedPeriod => 219, LocalPlayerMailError.SenderLevel => 227, LocalPlayerMailError.ExpiredItem => 235, _ => 17
        }));
}

namespace Serve100.Game;

/// <summary>The last committed send belongs to the sender's selection. Recipient activity cannot undo a delivery.</summary>
public sealed record LocalCrossAccountMailReplay(string Request, LocalSocialParticipant Sender,
    long SenderSelection, string RecipientAccount, ushort RecipientCharacter, long MailId, uint Fee) : IModuleState;

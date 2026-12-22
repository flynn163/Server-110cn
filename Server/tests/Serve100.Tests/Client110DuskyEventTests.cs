using System.Buffers.Binary;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static class Client110DuskyEventTests
{
    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("Dusky2666 final clear matrix and cumulative credit", Matrix);
        yield return ("Dusky2666 request bounds and four native rows", Wire);
        yield return ("Dusky2666 independent character mail and replay", Mail);
    }

    private static Task Matrix()
    {
        foreach (var (members, hard, mask) in new[] { (1,false,1), (3,true,3), (4,false,5), (4,true,15) })
        {
            Check.Equal((byte)0, Client110DuskyEvent.Credit(0, false, hard, members));
            Check.Equal((byte)mask, Client110DuskyEvent.Credit(0, true, hard, members));
        }
        Check.Equal((byte)0x17, Client110DuskyEvent.Credit(0x15, true, true, 1));
        return Task.CompletedTask;
    }

    private static Task Wire()
    {
        byte[] body = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(body, 2666);
        body[4] = 3;
        foreach (int length in new[] { 8, 12, 16 }) Check.Equal(3, Client110DuskyEventModule.ReadRow(body.AsSpan(0, length)));
        body[15] = 1;
        Check.Equal(-1, Client110DuskyEventModule.ReadRow(body));
        body[4] = 4;
        Check.Equal(-1, Client110DuskyEventModule.ReadRow(body.AsSpan(0, 8)));
        byte[] notice = Client110DuskyEventModule.Notice(0x13);
        Check.Equal(57, notice.Length);
        Check.Equal((byte)4, notice[0]);
        for (int i = 0; i < 4; i++)
        {
            Check.Equal((byte)i, notice[1 + i * 14]);
            Check.Equal((byte)(i < 2 ? 1 : 0), notice[3 + i * 14]);
            Check.Equal((byte)(i == 1 ? 1 : 0), notice[7 + i * 14]);
        }
        return Task.CompletedTask;
    }

    private sealed class Templates : ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id) => new(id, LocalItemKind.Stackable, 65, 120, ushort.MaxValue,
            1000, 0, 1, ushort.MaxValue, new('B', 64));
    }

    private static Task Mail()
    {
        var player = new LocalCharacter(1, 0, "Test", 0, 110, 1, 1, default!, 1, 1, 0, 0, 0, 0, new('A', 64))
            { Gameplay = LocalGameplayProfile.Empty with { Dusky2666 = 15 } };
        var other = player with { Id = 2 };
        uint[] expected = [490033765, 490034090, 490034091, 490034092];
        for (int i = 0; i < 4; i++)
        {
            var profile = Client110DuskyEvent.Claim(player, i, new Templates(), DateTimeOffset.UtcNow);
            var mail = profile.Mailbox.Mails.Single(m => m.DeliveryKey == $"dusky-2666:1:{i}");
            Check.Equal(expected[i], mail.Attachments.Single().Asset.Template.TemplateId);
            player = player with { Gameplay = JsonSerializer.Deserialize<LocalGameplayProfile>(JsonSerializer.Serialize(profile))! };
            try
            {
                Client110DuskyEvent.Claim(player, i, new Templates(), DateTimeOffset.UtcNow);
                throw new Exception("Replay accepted");
            }
            catch (InvalidDataException) { }
        }
        Check.Equal(4, player.Gameplay.Mailbox.Mails.Length);
        Check.Equal(0, other.Gameplay.Mailbox.Mails.Length);
        Check.Equal((byte)15, other.Gameplay.Dusky2666);
        return Task.CompletedTask;
    }
}

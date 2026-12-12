using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal static class MySqlMailboxReadJson
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new MailArrayConverter() }
    };

    internal static readonly JsonSerializerOptions GameplayWithoutMailbox = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                info =>
                {
                    if (info.Type == typeof(LocalGameplayProfile))
                        info.Properties.Remove(info.Properties.Single(property => property.Name == nameof(LocalGameplayProfile.Mailbox)));
                }
            }
        }
    };

    internal static IEnumerable<JsonElement> OrderedMails(JsonElement projection)
    {
        if (!projection.TryGetProperty("Rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new JsonException("Invalid mailbox row projection.");

        var ordered = new List<(uint Position, string Key, JsonElement Mail)>(rows.GetArrayLength());
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() != 3 || row[1].ValueKind != JsonValueKind.String ||
                row[0].ValueKind != JsonValueKind.Number || !row[0].TryGetUInt32(out uint position))
                throw new JsonException("Invalid mailbox row position.");
            ordered.Add((position, row[1].GetString()!, row[2]));
        }

        // The binary storage key breaks ties without dropping any rows.
        return ordered.OrderBy(row => row.Position).ThenBy(row => row.Key, StringComparer.Ordinal).Select(row => row.Mail);
    }

    private sealed class MailArrayConverter : JsonConverter<ImmutableArray<LocalMail>>
    {
        public override ImmutableArray<LocalMail> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
                return JsonSerializer.Deserialize<ImmutableArray<LocalMail>>(ref reader);

            using var projection = JsonDocument.ParseValue(ref reader);
            return OrderedMails(projection.RootElement)
                .Select(mail => mail.Deserialize<LocalMail>() ?? throw new JsonException("Invalid mailbox letter."))
                .ToImmutableArray();
        }

        public override void Write(Utf8JsonWriter writer, ImmutableArray<LocalMail> value, JsonSerializerOptions options)
            => JsonSerializer.Serialize(writer, value);
    }
}

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    // Lost Land's two blocks occupy disjoint cells of the same native maze.
    // Bind this policy to the verified 110CN source so other repeated blocks
    // keep their existing meaning, including older versions of this dungeon.
    private static string? Client110LostLandMaps(string source, string maze)
    {
        string normalized = Grammar(@"\s+").Replace(source, " ").Trim();
        string sourceHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        if (sourceHash != "EDF04D0D0A9DCE379DFE4A15C5547D0708A38D8B27DBF48581EB031E23324041")
            return null;

        var blocks = Matches(maze, @"^\[map specification\][ \t]*\r?\n(.*?)^\[/map specification\]")
            .Select(match => match.Groups[1].Value.Trim()).ToArray();
        if (blocks is not [var primary, var extension])
            throw new InvalidDataException("110CN Lost Land requires both native map specifications");

        return primary + "\n" + extension;
    }

    internal static ImmutableArray<LocalLostLandItemTable> ParseLostLandItemTables(string text)
    {
        string block = Block(text, "special passive object item", optional: true);
        if (string.IsNullOrWhiteSpace(block))
            return [];
        // Script.pvf stores every table on one line. The unpacked tree keeps one
        // table per line. Both forms are the same number stream: index, -1, count, pairs.
        long[] values = Numbers(block);
        var tables = ImmutableArray.CreateBuilder<LocalLostLandItemTable>();
        var seen = new HashSet<int>();
        for (int at = 0; at < values.Length;)
        {
            if (values.Length - at < 3)
                throw new InvalidDataException("Lost Land special item row is incomplete");
            int index = checked((int)values[at]);
            int marker = checked((int)values[at + 1]);
            int count = checked((int)values[at + 2]);
            if (marker != -1 || count < 1 || count > 16 || values.Length - at < 3 + count * 2 || !seen.Add(index))
                throw new InvalidDataException("Lost Land special item row has an unsupported index or length");
            var rows = ImmutableArray.CreateBuilder<LocalLostLandItemRow>(count);
            for (int i = 0; i < count; i++)
            {
                uint item = checked((uint)values[at + 3 + i * 2]);
                int weight = checked((int)values[at + 4 + i * 2]);
                if (item == 0 || weight is < 1 or > 10000)
                    throw new InvalidDataException("Lost Land special item weight is outside 1..10000");
                rows.Add(new(item, weight));
            }
            tables.Add(new(index, rows.ToImmutable()));
            at += 3 + count * 2;
        }
        return tables.ToImmutable();
    }

    internal static string LostLandDropHash(string text)
    {
        string block = Block(text, "special passive object item", optional: true);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(block.Trim())));
    }

    internal static LocalDungeonRoom AttachLostLandObjects(LocalDungeonRoom room, string mapText, ImmutableArray<LocalLostLandItemTable> tables)
    {
        string block = Block(mapText, "special passive object", optional: true);
        if (string.IsNullOrWhiteSpace(block))
            return room;
        // Archive text keeps a header and its item rows on one line. The unpacked
        // tree splits them. Walk tags and numbers in order so both match.
        var tokens = Matches(block, @"`\[(item|trap)\]`|-?\d+").ToArray();
        var grouped = new Dictionary<uint, ImmutableArray<int>>();
        var instances = new List<LocalLostLandObjectDrop>();
        int objectIndex = 0;
        int at = 0;
        while (at < tokens.Length)
        {
            if (tokens.Length - at < 5 || tokens[at].Value.StartsWith('`'))
                throw new InvalidDataException("Lost Land special object header is incomplete");
            long[] header = new long[5];
            for (int i = 0; i < 5; i++)
                header[i] = Number(tokens[at++].Value);
            if (header[0] <= 0 || header[4] is < 1 or > 16)
                throw new InvalidDataException("Lost Land special object header is incomplete");
            uint code = checked((uint)header[0]);
            int count = checked((int)header[4]);
            var indexes = ImmutableArray.CreateBuilder<int>(count);
            for (int row = 0; row < count; row++)
            {
                if (at >= tokens.Length || !tokens[at].Value.StartsWith("`", StringComparison.Ordinal))
                    throw new InvalidDataException("Lost Land special object is missing an item line");
                string tag = tokens[at++].Value;
                bool trap = tag.Contains("[trap]", StringComparison.OrdinalIgnoreCase);
                if (!trap && !tag.Contains("[item]", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Lost Land special object line is not an item or trap");
                if (tokens.Length - at < 5)
                    throw new InvalidDataException("Lost Land special object is missing an item line");
                long[] values = new long[5];
                for (int i = 0; i < 5; i++)
                {
                    if (tokens[at].Value.StartsWith("`", StringComparison.Ordinal))
                        throw new InvalidDataException("Lost Land special object item line is not a single unrestricted roll");
                    values[i] = Number(tokens[at++].Value);
                }
                if (trap)
                    continue;
                if (values[1] != 1 || values[2] != -1 || values[3] != -1 || values[4] != -1)
                    throw new InvalidDataException("Lost Land special object item line is not a single unrestricted roll");
                int index = checked((int)values[0]);
                if (!tables.Any(table => table.Index == index))
                    throw new InvalidDataException("Lost Land special object references a missing item table");
                indexes.Add(index);
            }
            if (indexes.Count > 0)
            {
                var frozen = indexes.ToImmutable();
                if (grouped.TryGetValue(code, out var previous) && !previous.SequenceEqual(frozen))
                    throw new InvalidDataException("Lost Land special object repeats a code with a different item table");
                grouped[code] = frozen;
                instances.Add(new(code, frozen, objectIndex));
            }
            objectIndex++;
        }
        if (instances.Count == 0 && objectIndex == 0)
            return room;
        // Trap-only rows still occupy a list index, matching the client object order.
        if (instances.Count == 0)
            return room;
        if (grouped.Count == 0)
            return room;
        var codes = room.PassiveObjectCodes.ToBuilder();
        var drops = ImmutableArray.CreateBuilder<LocalLostLandObjectDrop>(instances.Count);
        foreach (var instance in instances)
        {
            if (!codes.Contains(instance.Code))
                codes.Add(instance.Code);
            drops.Add(instance);
        }
        return room with { PassiveObjectCodes = codes.ToImmutable(), LostLandObjectDrops = drops.ToImmutable() };
    }
}

using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Native kind5/6 menu destinations are distinct from ordinary town36 roads.</summary>
internal static class SeriaWarpCatalog
{
    public const string ResourcePath = "UI/WarpGate/WarpGate.xui";
    private const int MaximumBytes = 1024 * 1024;
    internal sealed record Warp(ushort Town, ushort Area, byte Kind, byte MinimumLevel, ushort? RequiredQuest,
        ushort X, ushort Y, ushort Width, ushort Height)
    {
        public ushort SourceTown { get; init; } = 38;
        public ushort SourceArea { get; init; } = 1;
        public bool AnySourceTown { get; init; }
        public bool Client110DefaultButton { get; init; }
        public bool AnyWarpKind { get; init; }
        public ImmutableArray<ushort> ExtraRequiredQuests { get; init; } = [];
    }

    public static ImmutableArray<Warp> Read(string xui, string room)
    {
        ArgumentNullException.ThrowIfNull(xui);
        ArgumentNullException.ThrowIfNull(room);
        if (xui.Length > MaximumBytes || room.Length > MaximumBytes)
            throw new InvalidDataException("Seria warp input exceeds its bounded parser budget");
        string animation = Block(room, "town movable area with animation");
        const string movablePattern = @"^\s*\[movable area\]\s*(.*?)^\s*\[/movable area\]";
        var movableAreas = Matches(animation, movablePattern);
        if (movableAreas.Count != Matches(animation, @"\[movable area\]").Count
            || movableAreas.Count != Matches(animation, @"\[/movable area\]").Count
            || Regex.Replace(animation, movablePattern, "", RegexOptions.Multiline | RegexOptions.Singleline
                | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)).Trim().Length != 0)
            throw new InvalidDataException("Seria menu animation has an invalid movable-area boundary");
        if (Matches(animation, @"\[is seria room warp\]").Count != 1
            || !Match(animation, @"^\s*\[is seria room warp\]\s*1\s*(?=\[|\z)").Success)
            throw new InvalidDataException("Seria room lacks its unique enabled warp menu marker");
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xui.TrimEnd('\0')),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                    MaxCharactersInDocument = MaximumBytes });
            document = XDocument.Load(reader);
        }
        catch (XmlException ex) { throw new InvalidDataException("Invalid Seria warp menu XML", ex); }
        if (document.Root?.Name != "ROOT") throw new InvalidDataException("Seria warp menu has an invalid root");
        var buttons = document.Descendants().Where(button =>
            ((string?)button.Attribute("ID"))?.StartsWith("STR:TeleportBtn", StringComparison.Ordinal) == true).ToArray();
        if (buttons.Any(button => button.Name != "CNButton"
                || !Match((string)button.Attribute("ID")!, @"\ASTR:TeleportBtn\d+\z").Success))
            throw new InvalidDataException("Malformed Seria warp menu control");
        if (buttons.Select(button => (string)button.Attribute("ID")!).Distinct(StringComparer.Ordinal).Count() != buttons.Length)
            throw new InvalidDataException("Duplicate Seria warp menu control");
        var warps = ImmutableArray.CreateBuilder<Warp>();
        foreach (var (id, town, area, kind) in new (string, ushort, ushort, byte)[]
                 { ("STR:TeleportBtn2", 39, 0, 5), ("STR:TeleportBtn3", 39, 2, 5),
                   ("STR:TeleportBtn4", 38, 0, 6), ("STR:TeleportBtn6", 117, 1, 5),
                   ("STR:TeleportBtn0", 38, 5, 5), ("STR:TeleportBtn1", 40, 4, 5),
                   ("STR:TeleportBtn5", 76, 0, 6), ("STR:TeleportBtn7", 125, 0, 5) })
        {
            var button = buttons.SingleOrDefault(button => (string?)button.Attribute("ID") == id)
                ?? throw new InvalidDataException("Missing Seria warp menu control: " + id);
            if (MenuNumber(button, "townIndex", byte.MaxValue) != town || MenuNumber(button, "areaIndex", byte.MaxValue) != area
                || (id is "STR:TeleportBtn6" or "STR:TeleportBtn7") && (string?)button.Attribute("localizeType") != "STR:chn"
                || button.Attribute("localizeType") is { } locale && locale.Value != "STR:chn"
                || button.Attribute("connectionEventIndex") is { } eventIndex && eventIndex.Value != "NUM:0")
                throw new InvalidDataException("Seria warp menu control has an unsupported target or condition");
            int quest = MenuNumber(button, "clearQuest", 29999);
            int x = MenuNumber(button, "townXPos", short.MaxValue), y = MenuNumber(button, "townYPos", short.MaxValue);
            int width = MenuNumber(button, "townAreaWidth", short.MaxValue), height = MenuNumber(button, "townAreaHeight", short.MaxValue);
            if (width == 0 || height == 0 || x + width > short.MaxValue + 1 || y + height > short.MaxValue + 1)
                throw new InvalidDataException("Seria warp menu has an invalid destination rectangle");
            warps.Add(new(town, area, kind, (byte)MenuNumber(button, "requireLevel", byte.MaxValue),
                quest == 0 ? null : (ushort)quest, (ushort)x, (ushort)y, (ushort)width, (ushort)height));
        }
        return warps.ToImmutable();
    }

    // The owning town catalog must first qualify both source and target positions.
    public static bool Allows(ImmutableArray<Warp> warps, LocalCharacter character, LocalTownPoint from,
        LocalTownPoint to, byte kind, bool relaxedQuestGates = false) => from.Direction <= 7 && to.Direction <= 7
        && warps.Any(warp => (warp.AnySourceTown || (warp.SourceTown == from.Town && warp.SourceArea == from.Area))
            && AllowsDestination(warp, character, to, kind, relaxedQuestGates));

    internal static bool AllowsDestination(Warp warp, LocalCharacter character, LocalTownPoint to, byte kind, bool relaxedQuestGates)
        => warp.Town == to.Town && warp.Area == to.Area
            && (warp.Kind == kind || (warp.AnyWarpKind && kind is 5 or 6))
            && character.Level >= warp.MinimumLevel
            && (warp.RequiredQuest is not { } quest
                || character.Gameplay.Quests.Cleared.GetValueOrDefault(quest) != 0
                || (relaxedQuestGates && !character.Gameplay.Quests.Active.ContainsKey(quest)))
            && (warp.ExtraRequiredQuests.IsDefaultOrEmpty
                || warp.ExtraRequiredQuests.Any(q => character.Gameplay.Quests.Cleared.GetValueOrDefault(q) != 0
                    || (relaxedQuestGates && !character.Gameplay.Quests.Active.ContainsKey(q))))
            && (warp.Width == 0 ? to.X == warp.X : to.X >= warp.X && to.X < warp.X + warp.Width)
            && (warp.Height == 0 ? to.Y == warp.Y : to.Y >= warp.Y && to.Y < warp.Y + warp.Height);

    private static int MenuNumber(XElement button, string name, int maximum)
    {
        string text = (string?)button.Attribute(name) ?? throw new InvalidDataException("Seria warp menu lacks " + name);
        if (!text.StartsWith("NUM:", StringComparison.Ordinal) || text[4..].Any(c => c is < '0' or > '9')
            || text.Length == 4 || !int.TryParse(text.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            || value > maximum) throw new InvalidDataException("Seria warp menu has invalid " + name);
        return value;
    }
    private static string Block(string text, string tag)
    {
        if (Matches(text, @"\[" + Regex.Escape(tag) + @"\]").Count != 1
            || Matches(text, @"\[/" + Regex.Escape(tag) + @"\]").Count != 1)
            throw new InvalidDataException("Missing or duplicate Seria menu map tag: " + tag);
        var blocks = Matches(text, @"^\s*\[" + Regex.Escape(tag) + @"\]\s*(.*?)^\s*\[/" + Regex.Escape(tag) + @"\]");
        if (blocks.Count != 1) throw new InvalidDataException("Invalid Seria menu map block: " + tag);
        return blocks[0].Groups[1].Value;
    }
    private static Match Match(string text, string expression) => Regex.Match(text, expression,
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static MatchCollection Matches(string text, string expression) => Regex.Matches(text, expression,
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}

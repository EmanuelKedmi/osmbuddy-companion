using System.Globalization;
using System.Text.RegularExpressions;

namespace MarketNotes.Companion.Overlay;

/// <summary>
/// Rolled numbers on the client's own item tooltip. "WEAPON ATTACK : 8"
/// and "Magic Attack +78" both mean the same thing: that stat is currently 8
/// or 78 on this copy of the item.
/// </summary>
public static class TooltipStats
{
    private static readonly (string Pattern, string Label)[] Names =
    [
        ("Weapon\\s*Attack|W\\.?\\s*ATK|PAD", "Weapon Attack"),
        ("Magic\\s*Attack|M\\.?\\s*ATK|MAD", "Magic Attack"),
        ("Weapon\\s*Def(?:en[cs]e)?|W\\.?\\s*DEF|PDD", "Weapon Def"),
        ("Magic\\s*Def(?:en[cs]e)?|M\\.?\\s*DEF|MDD", "Magic Def"),
        ("Avoidability|Avoid|EVA", "Avoidability"),
        ("Accuracy|ACC", "Accuracy"),
        ("Max\\s*HP|HP", "HP"),
        ("Max\\s*MP|MP", "MP"),
        ("Speed", "Speed"),
        ("Jump", "Jump"),
        ("STR", "STR"),
        ("DEX", "DEX"),
        ("INT", "INT"),
        ("LUK", "LUK"),
    ];

    public static IReadOnlyDictionary<string, int> FromLines(IEnumerable<string> lines)
    {
        var found = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in lines)
        {
            if (!TryRead(raw, out var label, out var value)) continue;
            found[label] = value;
        }

        return found;
    }

    public static bool TryRead(string? raw, out string label, out int value)
    {
        label = "";
        value = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var line = raw.Trim();
        foreach (var (pattern, name) in Names)
        {
            var match = Regex.Match(
                line,
                $@"^(?:{pattern})\s*[:.]?\s*[+]?\s*(-?\d+)\s*$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success) continue;
            if (!int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            {
                return false;
            }

            label = name;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Merge the catalog ranges with the numbers OCR read off this tooltip.
    /// Missing rolls stay blank so the card can still show range and average.
    /// </summary>
    public static IReadOnlyList<GearRoll> Apply(IReadOnlyList<GearRoll> ranges, IReadOnlyDictionary<string, int> rolled)
    {
        if (ranges.Count == 0) return ranges;
        if (rolled.Count == 0) return ranges;
        var rows = new List<GearRoll>(ranges.Count);
        foreach (var range in ranges)
        {
            if (rolled.TryGetValue(range.Stat, out var value))
            {
                rows.Add(range with { Rolled = value });
            }
            else
            {
                rows.Add(range);
            }
        }

        return rows;
    }
}

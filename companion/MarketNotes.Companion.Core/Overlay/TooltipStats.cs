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
        ("Weapon\\s*Att[a-z]{0,4}|W\\.?\\s*ATK|PAD", "Weapon Attack"),
        ("Magic\\s*Att[a-z]{0,4}|M\\.?\\s*ATK|MAD", "Magic Attack"),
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
            // One OCR blob may hold several "STAT : n" pairs — take each.
            foreach (var (label, value) in ReadAll(raw))
            {
                found[label] = value;
            }
        }

        return found;
    }

    public static bool TryRead(string? raw, out string label, out int value)
    {
        foreach (var pair in ReadAll(raw))
        {
            label = pair.Label;
            value = pair.Value;
            return true;
        }

        label = "";
        value = 0;
        return false;
    }

    private static IEnumerable<(string Label, int Value)> ReadAll(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) yield break;
        var line = raw.Trim();
        foreach (var (pattern, name) in Names)
        {
            // Substring match — OCR often glues rows or drops line breaks.
            foreach (Match match in Regex.Matches(
                line,
                $@"(?:{pattern})\s*[:.]?\s*[+]?\s*(-?\d+)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                if (!int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                {
                    continue;
                }

                yield return (name, value);
            }
        }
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

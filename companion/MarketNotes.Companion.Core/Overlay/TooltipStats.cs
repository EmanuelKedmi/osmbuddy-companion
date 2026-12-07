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
    // Tall-tip OCR mangles Attack / INT / HP often — keep patterns soft.
    private static readonly (string Pattern, string Label)[] Names =
    [
        // Soft heads: "WEAPON" / "EAPON" / "Iagic" / "Attck" — never bare "Attack".
        ("(?:W(?:eapon|apon)?|Eapon|I'?Veapon)\\s*Att[a-z]{0,5}|W\\.?\\s*ATK|PAD", "Weapon Attack"),
        ("(?:M(?:agic|aglc|agi)?|Iagic)\\s*Att[a-z]{0,5}|M\\.?\\s*ATK|MAD", "Magic Attack"),
        ("Weapon\\s*Def(?:en[cs]e)?|W\\.?\\s*DEF|PDD", "Weapon Def"),
        ("Magic\\s*Def(?:en[cs]e)?|M\\.?\\s*DEF|MDD", "Magic Def"),
        ("Avoidability|Avoid|EVA", "Avoidability"),
        ("Accuracy|ACC", "Accuracy"),
        ("Max\\s*H\\s*P|MaxHP|\\bHP\\b", "HP"),
        ("Max\\s*M\\s*P|MaxMP|\\bMP\\b", "MP"),
        ("Speed", "Speed"),
        ("Jump", "Jump"),
        ("\\bSTR\\b", "STR"),
        ("\\bDEX\\b", "DEX"),
        ("\\bINT\\b", "INT"),
        ("\\bLUK\\b", "LUK"),
    ];

    public static IReadOnlyDictionary<string, int> FromLines(IEnumerable<string> lines)
    {
        var list = lines as IList<string> ?? lines.ToList();
        var found = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // Pass 1: same-line and glued matches on every line.
        for (var i = 0; i < list.Count; i++)
        {
            if (IsReqLine(list[i])) continue;
            foreach (var (label, value) in ReadAll(list[i]))
            {
                found[label] = value;
            }
        }

        // Pass 2: split "WEAPON ATTACK" / ": 52" pairs (do not skip lines that
        // already contributed — tall tips often interleave labels and values).
        for (var i = 0; i + 1 < list.Count; i++)
        {
            if (IsReqLine(list[i])) continue;
            if (!TryLabelOnly(list[i], out var lone)) continue;
            if (!TryValueOnly(list[i + 1], out var number)) continue;
            found[lone] = number;
        }

        // Pass 3: join adjacent lines and re-scan (OCR breaks mid-phrase).
        for (var i = 0; i + 1 < list.Count; i++)
        {
            if (IsReqLine(list[i]) || IsReqLine(list[i + 1])) continue;
            var joined = list[i].Trim() + " " + list[i + 1].Trim();
            foreach (var (label, value) in ReadAll(joined))
            {
                found.TryAdd(label, value);
            }
        }

        return found;
    }

    /// <summary>
    /// REQ LEV / REQ INT / etc. are requirements, not rolled STATS — \bINT\b
    /// would otherwise treat "REQ INT : 64" as INT=64.
    /// </summary>
    private static bool IsReqLine(string? raw) =>
        !string.IsNullOrWhiteSpace(raw)
        && Regex.IsMatch(
            raw.Trim(),
            @"^'?R(?:EQ|EC)(?:UIRED)?(?:\s*(?:LEV(?:EL)?|STR|DEX|INT|LUK))?\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Keep OCR hits that belong on this equip's catalog rows (and sit near the
    /// rolled range). Merges multiple incomplete OCR passes for tall tips.
    /// </summary>
    public static void MergeInto(
        IDictionary<string, int> target,
        IReadOnlyDictionary<string, int> found,
        IReadOnlyList<GearRoll> expected)
    {
        if (found.Count == 0) return;
        if (expected.Count == 0)
        {
            foreach (var pair in found) target[pair.Key] = pair.Value;
            return;
        }

        foreach (var roll in expected)
        {
            if (!found.TryGetValue(roll.Stat, out var value)) continue;
            // Allow slight OCR digit noise outside the true roll band.
            if (value < roll.Min - 3 || value > roll.Max + 3) continue;
            target[roll.Stat] = value;
        }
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

    private static bool TryLabelOnly(string? raw, out string label)
    {
        label = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var line = raw.Trim();
        if (Regex.IsMatch(line, @"\d", RegexOptions.CultureInvariant)) return false;
        foreach (var (pattern, name) in Names)
        {
            if (Regex.IsMatch(
                line,
                $@"^(?:{pattern})\s*[:.]?\s*$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                label = name;
                return true;
            }
        }

        return false;
    }

    private static bool TryValueOnly(string? raw, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var match = Regex.Match(
            raw.Trim(),
            @"^[:.]?\s*[+]?\s*(-?\d+)\s*$",
            RegexOptions.CultureInvariant);
        if (!match.Success) return false;
        return int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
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

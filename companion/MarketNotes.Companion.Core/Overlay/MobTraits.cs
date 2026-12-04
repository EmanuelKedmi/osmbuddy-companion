using System.Text.RegularExpressions;

namespace MarketNotes.Companion.Overlay;

/// <summary>
/// Boss / undead flags and MapleStory <c>elem</c> codes from catalog.json
/// (letter + strength digit: 1 immune, 2 strong, 3 weak).
/// </summary>
public static class MobTraits
{
    private static readonly Regex Chunk = new(
        @"([A-Za-z])(\d)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static IReadOnlyList<string> Lines(MobInfo mob)
    {
        var lines = new List<string>();
        if (mob.Boss) lines.Add("Boss");
        if (mob.Undead) lines.Add("Undead");
        foreach (var line in ElemLines(mob.Elem))
        {
            if (!lines.Contains(line, StringComparer.OrdinalIgnoreCase)) lines.Add(line);
        }

        return lines;
    }

    public static IReadOnlyList<string> ElemLines(string? elem)
    {
        if (string.IsNullOrWhiteSpace(elem)) return [];
        var weak = new List<string>();
        var strong = new List<string>();
        var immune = new List<string>();
        foreach (Match match in Chunk.Matches(elem.Trim()))
        {
            var element = ElementName(match.Groups[1].Value[0]);
            if (element == null) continue;
            switch (match.Groups[2].Value)
            {
                case "3":
                    weak.Add(element);
                    break;
                case "2":
                    strong.Add(element);
                    break;
                case "1":
                    immune.Add(element);
                    break;
            }
        }

        var lines = new List<string>();
        if (weak.Count > 0) lines.Add("Weak to " + Join(weak));
        if (strong.Count > 0) lines.Add("Strong against " + Join(strong));
        if (immune.Count > 0) lines.Add("Immune to " + Join(immune));
        return lines;
    }

    private static string Join(IReadOnlyList<string> parts) =>
        parts.Count switch
        {
            1 => parts[0],
            2 => $"{parts[0]} and {parts[1]}",
            _ => string.Join(", ", parts.Take(parts.Count - 1)) + ", and " + parts[^1],
        };

    private static string? ElementName(char code) => char.ToUpperInvariant(code) switch
    {
        'F' => "Fire",
        'I' => "Ice",
        'L' => "Lightning",
        'S' => "Poison",
        'H' => "Holy",
        'D' => "Dark",
        'P' => "Physical",
        _ => null,
    };
}

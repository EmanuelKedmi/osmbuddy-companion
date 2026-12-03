using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MarketNotes.Companion.Data;
using MarketNotes.Companion.Farm;

namespace MarketNotes.Companion.Overlay;

/// <summary>
/// One possible drop from a mob. Chance uses the catalog unit of 1,000,000.
/// <see cref="UnknownRate"/> is true when the library listed the item but the
/// averaged private-server sources had no chance.
/// </summary>
public readonly record struct MobDropRow(
    string Name,
    int Min,
    int Max,
    int Chance,
    bool UnknownRate,
    bool Meso,
    int ItemId = 0,
    string Cat = "",
    int? ScrollRate = null);

/// <summary>
/// Per-mob drop rows from catalog.json. Separate from <see cref="MapDrops"/>,
/// which aggregates spawn-weighted chances for a whole hunting map.
/// </summary>
public static class MobDrops
{
    private const int ChanceUnit = 1_000_000;
    private static readonly Regex Percent = new(
        @"(\d+)\s*%",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex OreName = new(
        @"\bOre\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly object Gate = new();
    private static Dictionary<int, IReadOnlyList<MobDropRow>>? _byMob;

    public static IReadOnlyList<MobDropRow> For(int mobId)
    {
        Ensure();
        return _byMob!.TryGetValue(mobId, out var rows) ? rows : [];
    }

    public static IReadOnlyList<MobDropRow> For(MobInfo? mob) =>
        mob == null ? [] : For(mob.Id);

    /// <summary>
    /// Roster order: mesos → elixirs → ores → summoning rocks → scrolls
    /// (30%, 60%, 70%, 10%, then other rates) → maple items → mastery/skill
    /// books → everything else.
    /// </summary>
    public static IReadOnlyList<MobDropRow> Ordered(IEnumerable<MobDropRow> rows) =>
        rows
            .OrderBy(FamilyRank)
            .ThenBy(ScrollRank)
            .ThenByDescending(row => row.UnknownRate ? -1 : row.Chance)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>0 = meso … higher = later families. Exposed for tests.</summary>
    public static int FamilyRank(MobDropRow row)
    {
        if (row.Meso || row.ItemId == 0 && row.Name.Equals("Meso", StringComparison.OrdinalIgnoreCase))
            return 0;
        if (IsElixir(row)) return 1;
        if (IsOre(row)) return 2;
        if (IsSummonRock(row)) return 3;
        if (IsScroll(row)) return 4;
        if (IsMaple(row)) return 5;
        if (IsBook(row)) return 6;
        return 7;
    }

    /// <summary>Inside the scroll family: 30 → 60 → 70 → 10 → other.</summary>
    public static int ScrollRank(MobDropRow row)
    {
        if (!IsScroll(row)) return 0;
        return row.ScrollRate switch
        {
            30 => 0,
            60 => 1,
            70 => 2,
            10 => 3,
            _ => 4,
        };
    }

    /// <summary>Human chance text: "1 / N", "?", or a meso range.</summary>
    public static string ChanceText(MobDropRow row)
    {
        if (row.UnknownRate || row.Chance <= 0) return "?";
        return KillsPerDrop.FromPerKill(row.Chance / (double)ChanceUnit);
    }

    public static string QtyText(MobDropRow row)
    {
        if (row.Min == row.Max) return row.Min.ToString(CultureInfo.InvariantCulture);
        return $"{row.Min}–{row.Max}";
    }

    public static string Line(MobDropRow row)
    {
        var chance = ChanceText(row);
        if (row.Meso) return $"Meso · {QtyText(row)} · {chance}";
        return $"{row.Name} · ×{QtyText(row)} · {chance}";
    }

    private static bool IsElixir(MobDropRow row) =>
        row.Name.Contains("Elixir", StringComparison.OrdinalIgnoreCase);

    private static bool IsOre(MobDropRow row) =>
        OreName.IsMatch(row.Name)
        || (row.ItemId is >= 4010000 and <= 4029999)
        || (row.ItemId is >= 4004000 and <= 4004004);

    private static bool IsSummonRock(MobDropRow row) =>
        row.ItemId is 4006000 or 4006001
        || row.Name.Contains("Summoning Rock", StringComparison.OrdinalIgnoreCase)
        || row.Name.Equals("The Magic Rock", StringComparison.OrdinalIgnoreCase);

    private static bool IsScroll(MobDropRow row) =>
        row.Cat.Equals("scroll", StringComparison.OrdinalIgnoreCase)
        || row.Name.Contains("Scroll for", StringComparison.OrdinalIgnoreCase)
        || row.Name.Contains("Dark Scroll", StringComparison.OrdinalIgnoreCase);

    private static bool IsMaple(MobDropRow row) =>
        row.Name.StartsWith("Maple ", StringComparison.OrdinalIgnoreCase);

    private static bool IsBook(MobDropRow row) =>
        row.Name.Contains("[Mastery Book]", StringComparison.OrdinalIgnoreCase)
        || row.Name.Contains("[Skill Book]", StringComparison.OrdinalIgnoreCase);

    private static void Ensure()
    {
        if (_byMob != null) return;
        lock (Gate)
        {
            if (_byMob != null) return;
            var byMob = new Dictionary<int, IReadOnlyList<MobDropRow>>();
            var names = new Dictionary<int, (string Name, string Cat)>();
            var scrollRates = new Dictionary<int, int>();
            try
            {
                var path = DataFiles.Find("catalog.json");
                if (path != null)
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(path));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("items", out var items))
                    {
                        foreach (var item in items.EnumerateArray())
                        {
                            if (!item.TryGetProperty("id", out var idNode) || !idNode.TryGetInt32(out var id)) continue;
                            var display = Clean(item.TryGetProperty("name", out var nameNode) ? nameNode.GetString() : null);
                            if (display.Length == 0 || names.ContainsKey(id)) continue;
                            var cat = Clean(item.TryGetProperty("cat", out var catNode) ? catNode.GetString() : null);
                            names[id] = (display, cat);
                            if (TryPercent(display, out var rate)) scrollRates[id] = rate;
                        }
                    }

                    if (root.TryGetProperty("scrolls", out var scrolls) && scrolls.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var scroll in scrolls.EnumerateArray())
                        {
                            if (!scroll.TryGetProperty("id", out var idNode) || !idNode.TryGetInt32(out var id)) continue;
                            var label = Clean(scroll.TryGetProperty("name", out var nameNode) ? nameNode.GetString() : null);
                            if (label.Length == 0)
                            {
                                label = Clean(scroll.TryGetProperty("matchedTo", out var matchNode) ? matchNode.GetString() : null);
                            }

                            if (TryPercent(label, out var rate)) scrollRates[id] = rate;
                        }
                    }

                    if (root.TryGetProperty("drops", out var drops))
                    {
                        foreach (var mob in drops.EnumerateObject())
                        {
                            if (!int.TryParse(mob.Name, out var mobId)) continue;
                            byMob[mobId] = Ordered(ReadRows(mob.Value, names, scrollRates));
                        }
                    }
                }
            }
            catch
            {
                // Empty tables until catalog.json is present.
            }

            _byMob = byMob;
        }
    }

    private static IEnumerable<MobDropRow> ReadRows(
        JsonElement rows,
        Dictionary<int, (string Name, string Cat)> names,
        Dictionary<int, int> scrollRates)
    {
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 4) continue;
            if (!row[0].TryGetInt32(out var itemId)) continue;
            if (!row[1].TryGetInt32(out var min)) min = 1;
            if (!row[2].TryGetInt32(out var max)) max = min;
            if (max < min) (min, max) = (max, min);
            if (!TryChance(row[3], out var chance)) chance = 0;
            if (itemId == 0)
            {
                yield return new MobDropRow("Meso", min, max, chance, chance <= 0, Meso: true);
                continue;
            }

            if (!names.TryGetValue(itemId, out var item) || item.Name.Length == 0) continue;
            scrollRates.TryGetValue(itemId, out var storedRate);
            int? rate = storedRate > 0 ? storedRate : TryPercent(item.Name, out var parsed) ? parsed : null;
            yield return new MobDropRow(
                item.Name,
                min,
                max,
                chance,
                chance <= 0,
                Meso: false,
                ItemId: itemId,
                Cat: item.Cat,
                ScrollRate: rate);
        }
    }

    private static bool TryPercent(string text, out int rate)
    {
        var match = Percent.Match(text ?? "");
        if (match.Success && int.TryParse(match.Groups[1].Value, out rate) && rate is > 0 and <= 100)
        {
            return true;
        }

        rate = 0;
        return false;
    }

    private static bool TryChance(JsonElement element, out int chance)
    {
        if (element.TryGetInt32(out chance)) return true;
        if (element.TryGetDouble(out var number) && number >= 0 && number <= int.MaxValue)
        {
            chance = (int)number;
            return true;
        }

        chance = 0;
        return false;
    }

    private static string Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        return Regex.Replace(value.Trim(), @"\s+", " ");
    }
}

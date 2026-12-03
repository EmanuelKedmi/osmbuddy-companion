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
    bool Meso);

/// <summary>
/// Per-mob drop rows from catalog.json. Separate from <see cref="MapDrops"/>,
/// which aggregates spawn-weighted chances for a whole hunting map.
/// </summary>
public static class MobDrops
{
    private const int ChanceUnit = 1_000_000;

    private static readonly object Gate = new();
    private static Dictionary<int, IReadOnlyList<MobDropRow>>? _byMob;
    private static Dictionary<int, string>? _itemNames;

    public static IReadOnlyList<MobDropRow> For(int mobId)
    {
        Ensure();
        return _byMob!.TryGetValue(mobId, out var rows) ? rows : [];
    }

    public static IReadOnlyList<MobDropRow> For(MobInfo? mob) =>
        mob == null ? [] : For(mob.Id);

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

    private static void Ensure()
    {
        if (_byMob != null) return;
        lock (Gate)
        {
            if (_byMob != null) return;
            var byMob = new Dictionary<int, IReadOnlyList<MobDropRow>>();
            var names = new Dictionary<int, string>();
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
                            names[id] = display;
                        }
                    }

                    if (root.TryGetProperty("drops", out var drops))
                    {
                        foreach (var mob in drops.EnumerateObject())
                        {
                            if (!int.TryParse(mob.Name, out var mobId)) continue;
                            byMob[mobId] = ReadRows(mob.Value, names);
                        }
                    }
                }
            }
            catch
            {
                // Empty tables until catalog.json is present.
            }

            _itemNames = names;
            _byMob = byMob;
        }
    }

    private static IReadOnlyList<MobDropRow> ReadRows(JsonElement rows, Dictionary<int, string> names)
    {
        var found = new List<MobDropRow>();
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
                found.Add(new MobDropRow("Meso", min, max, chance, chance <= 0, Meso: true));
                continue;
            }

            if (!names.TryGetValue(itemId, out var name) || name.Length == 0) continue;
            found.Add(new MobDropRow(name, min, max, chance, chance <= 0, Meso: false));
        }

        return found
            .OrderBy(row => row.Meso ? 0 : 1)
            .ThenByDescending(row => row.UnknownRate ? -1 : row.Chance)
            .ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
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

/// <summary>
/// Pure sticky-pin hide rules for the hover card. Keeps the payload when the
/// pointer leaves the subject so the user can reach the card and scroll.
/// </summary>
public static class HoverPin
{
    public static bool ShouldHideOnMiss(bool pinned) => !pinned;

    public static bool ShouldReplace(bool pinned, string? shownKey, string? nextKey)
    {
        if (string.IsNullOrWhiteSpace(nextKey)) return false;
        if (!pinned) return true;
        if (string.IsNullOrWhiteSpace(shownKey)) return true;
        return !string.Equals(shownKey.Trim(), nextKey.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}

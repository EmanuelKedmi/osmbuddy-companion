using System.Text.Json;
using System.Text.RegularExpressions;
using MarketNotes.Companion.Data;

namespace MarketNotes.Companion.Overlay;

public sealed class MobInfo
{
    public required int Id { get; init; }
    public required string Name { get; init; }
    public int Level { get; init; }
    public long Hp { get; init; }
    public int Exp { get; init; }
    public int Eva { get; init; }
    public int Acc { get; init; }
    public int Pad { get; init; }
    public int Mad { get; init; }
    public int Pdd { get; init; }
    public int Mdd { get; init; }
    public bool Undead { get; init; }
    public bool Boss { get; init; }
    /// <summary>Raw catalog <c>elem</c> string (e.g. H3, F2I3). Empty when absent.</summary>
    public string Elem { get; init; } = "";
    public IReadOnlyList<int> Maps { get; init; } = [];
}

/// <summary>
/// Mobs from <c>catalog.json</c>. The map roster filters with
/// <see cref="OnMap"/> over each mob's <c>maps[]</c>.
/// </summary>
public static class MobCatalog
{
    private static readonly object Gate = new();
    private static List<MobInfo>? _mobs;

    public static IReadOnlyList<MobInfo> All()
    {
        Ensure();
        return _mobs!;
    }

    public static MobInfo? ById(int id)
    {
        Ensure();
        foreach (var mob in _mobs!)
        {
            if (mob.Id == id) return mob;
        }

        return null;
    }

    /// <summary>
    /// Monsters that list this map on <c>catalog.mobs[].maps</c>. Prefer this
    /// over <c>catalog.maps.spawns</c> so Magatia labs (and other v62-missing
    /// maps) still resolve when only the mob rows know the id.
    /// </summary>
    public static IReadOnlyList<MobInfo> OnMap(int mapId)
    {
        Ensure();
        return _mobs!
            .Where(mob => mob.Maps.Contains(mapId))
            .OrderByDescending(mob => mob.Level)
            .ThenBy(mob => mob.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Stand-frame art for the roster. GMS/62 matches the catalog; CDN may
    /// 404 for a few ids — the UI shows a placeholder then.
    /// </summary>
    public static Uri ArtUri(int mobId) =>
        new($"https://maplestory.io/api/GMS/62/mob/{mobId}/render/stand");

    /// <summary>
    /// Inventory icon for a drop row. Meso (id 0) has no item icon on the CDN.
    /// </summary>
    public static Uri? ItemIconUri(int itemId) =>
        itemId <= 0 ? null : new($"https://maplestory.io/api/GMS/62/item/{itemId}/icon");

    private static void Ensure()
    {
        if (_mobs != null) return;
        lock (Gate)
        {
            if (_mobs != null) return;
            var mobs = new List<MobInfo>();
            try
            {
                var path = DataFiles.Find("catalog.json");
                if (path != null)
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(path));
                    if (doc.RootElement.TryGetProperty("mobs", out var rows))
                    {
                        foreach (var row in rows.EnumerateArray())
                        {
                            var mob = Read(row);
                            if (mob == null) continue;
                            mobs.Add(mob);
                        }
                    }
                }
            }
            catch
            {
                // Empty book until catalog.json is beside the exe.
            }

            _mobs = mobs;
        }
    }

    private static MobInfo? Read(JsonElement row)
    {
        if (!row.TryGetProperty("id", out var idNode) || !idNode.TryGetInt32(out var id)) return null;
        var name = Clean(row.TryGetProperty("name", out var nameNode) ? nameNode.GetString() : null);
        if (name.Length == 0) return null;
        var maps = new List<int>();
        if (row.TryGetProperty("maps", out var mapNode) && mapNode.ValueKind == JsonValueKind.Array)
        {
            foreach (var map in mapNode.EnumerateArray())
            {
                if (map.TryGetInt32(out var mapId)) maps.Add(mapId);
            }
        }

        return new MobInfo
        {
            Id = id,
            Name = name,
            Level = Int(row, "level"),
            Hp = Long(row, "hp"),
            Exp = Int(row, "exp"),
            Eva = Int(row, "eva"),
            Acc = Int(row, "acc"),
            Pad = Int(row, "pad"),
            Mad = Int(row, "mad"),
            Pdd = Int(row, "pdd"),
            Mdd = Int(row, "mdd"),
            Undead = Flag(row, "undead"),
            Boss = Flag(row, "boss"),
            Elem = Clean(row.TryGetProperty("elem", out var elemNode) ? elemNode.GetString() : null),
            Maps = maps,
        };
    }

    private static int Int(JsonElement row, string name) =>
        row.TryGetProperty(name, out var node) && node.TryGetInt32(out var value) ? value : 0;

    private static long Long(JsonElement row, string name)
    {
        if (!row.TryGetProperty(name, out var node)) return 0;
        if (node.TryGetInt64(out var value)) return value;
        if (node.TryGetInt32(out var small)) return small;
        return 0;
    }

    private static bool Flag(JsonElement row, string name) =>
        row.TryGetProperty(name, out var node) && node.ValueKind == JsonValueKind.True;

    private static string Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        return Regex.Replace(value.Trim(), @"\s+", " ");
    }
}

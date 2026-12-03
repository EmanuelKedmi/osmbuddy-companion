using System.Text.Json;
using System.Text.RegularExpressions;
using MarketNotes.Companion.Data;
using MarketNotes.Companion.Farm;

namespace MarketNotes.Companion.Overlay;

/// <summary>
/// One mob from catalog.json. Stats are the library / GMS v62 fields the
/// companion already ships; they are not read from the client.
/// </summary>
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
    public IReadOnlyList<int> Maps { get; init; } = [];
}

/// <summary>
/// A ranked guess for the hovered nameplate. <see cref="Confidence"/> is a
/// 0–100 score when the matcher can estimate one; null when rank-only.
/// </summary>
public readonly record struct MobCandidate(MobInfo Mob, int? Confidence);

/// <summary>
/// Loads catalog.json mobs and ranks OCR text against them. Several near
/// matches stay in the list so the hover card can switch without re-reading.
/// </summary>
public static class MobCatalog
{
    private static readonly object Gate = new();
    private static List<MobInfo>? _mobs;
    private static Dictionary<string, List<MobInfo>>? _byKey;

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
    /// Rank catalog mobs for an OCR nameplate. Prefer exact keys, then close
    /// edits, then shared last-word stems (Black/Blue Kentaurus). When a map
    /// id is known, mobs that spawn there sort ahead of the rest. Always
    /// returns at least the top band when anything is plausible.
    /// </summary>
    public static IReadOnlyList<MobCandidate> Rank(string? text, int? mapId = null)
    {
        var key = DropLines.NormalizeKey(text ?? "");
        if (key.Length < 2) return [];
        Ensure();

        var scored = new List<(MobInfo Mob, int Distance, bool OnMap, int Confidence)>();
        foreach (var mob in _mobs!)
        {
            var nameKey = DropLines.NormalizeKey(mob.Name);
            if (nameKey.Length == 0) continue;
            var distance = Distance(key, nameKey);
            if (distance == null) continue;
            var onMap = mapId is int id && mob.Maps.Contains(id);
            var confidence = Confidence(key, nameKey, distance.Value);
            scored.Add((mob, distance.Value, onMap, confidence));
        }

        if (scored.Count == 0) return [];

        scored.Sort((left, right) =>
        {
            var map = right.OnMap.CompareTo(left.OnMap);
            if (map != 0) return map;
            var dist = left.Distance.CompareTo(right.Distance);
            if (dist != 0) return dist;
            var conf = right.Confidence.CompareTo(left.Confidence);
            if (conf != 0) return conf;
            return string.Compare(left.Mob.Name, right.Mob.Name, StringComparison.OrdinalIgnoreCase);
        });

        var bestDistance = scored[0].Distance;
        var bestOnMap = scored[0].OnMap;
        var bestConfidence = scored[0].Confidence;
        var kept = new List<MobCandidate>();
        foreach (var row in scored)
        {
            if (row.Distance > bestDistance + 1) continue;
            if (bestOnMap && !row.OnMap && row.Distance > bestDistance) continue;
            if (row.Confidence < bestConfidence - 20 && row.Distance > bestDistance) continue;
            kept.Add(new MobCandidate(row.Mob, row.Confidence));
            if (kept.Count >= 8) break;
        }

        return kept;
    }

    /// <summary>
    /// Try each OCR line and keep the strongest ranked set. Longer name-like
    /// lines are preferred when several produce candidates.
    /// </summary>
    public static IReadOnlyList<MobCandidate> RankLines(IEnumerable<string> lines, int? mapId = null)
    {
        IReadOnlyList<MobCandidate> best = [];
        var bestScore = int.MinValue;
        foreach (var line in MobNameplate.Candidates(lines))
        {
            var ranked = Rank(line, mapId);
            if (ranked.Count == 0) continue;
            var score = (ranked[0].Confidence ?? 0) * 10 + line.Length;
            if (score < bestScore) continue;
            bestScore = score;
            best = ranked;
        }

        return best;
    }

    private static int? Distance(string key, string name)
    {
        if (key == name) return 0;
        if (name.StartsWith(key, StringComparison.Ordinal) && key.Length >= 4) return Math.Max(1, name.Length - key.Length);
        if (key.StartsWith(name, StringComparison.Ordinal) && name.Length >= 4) return Math.Max(1, key.Length - name.Length);

        var keyTail = LastWord(key);
        var nameTail = LastWord(name);
        if (keyTail.Length >= 4 && keyTail == nameTail) return 2 + Math.Abs(key.Length - name.Length);

        var allowed = Math.Max(1, Math.Min(3, name.Length / 6));
        if (Math.Abs(key.Length - name.Length) > allowed + 1) return null;
        var edits = EditDistance(key, name, allowed);
        return edits <= allowed ? edits : null;
    }

    private static int Confidence(string key, string name, int distance)
    {
        if (distance <= 0 && key == name) return 100;
        var span = Math.Max(name.Length, key.Length);
        if (span <= 0) return 50;
        var raw = 100.0 * (1.0 - distance / (double)span);
        if (LastWord(key) == LastWord(name) && key != name) raw = Math.Min(raw, 78);
        return Math.Clamp((int)Math.Round(raw), 35, 99);
    }

    private static string LastWord(string key)
    {
        var at = key.LastIndexOf(' ');
        return at < 0 ? key : key[(at + 1)..];
    }

    private static int EditDistance(string left, string right, int allowed)
    {
        if (Math.Abs(left.Length - right.Length) > allowed) return allowed + 1;
        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (var j = 0; j <= right.Length; j++) previous[j] = j;
        for (var i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            var minRow = current[0];
            var leftChar = left[i - 1];
            for (var j = 1; j <= right.Length; j++)
            {
                var cost = leftChar == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
                if (current[j] < minRow) minRow = current[j];
            }

            if (minRow > allowed) return allowed + 1;
            (previous, current) = (current, previous);
        }

        return previous[right.Length];
    }

    private static void Ensure()
    {
        if (_mobs != null) return;
        lock (Gate)
        {
            if (_mobs != null) return;
            var mobs = new List<MobInfo>();
            var byKey = new Dictionary<string, List<MobInfo>>(StringComparer.Ordinal);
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
                            var key = DropLines.NormalizeKey(mob.Name);
                            if (key.Length == 0) continue;
                            if (!byKey.TryGetValue(key, out var list))
                            {
                                list = [];
                                byKey[key] = list;
                            }

                            list.Add(mob);
                        }
                    }
                }
            }
            catch
            {
                // Empty book. Rank returns nothing until catalog.json is beside the exe.
            }

            _mobs = mobs;
            _byKey = byKey;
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

/// <summary>
/// Picks name-like OCR lines from a nameplate crop. Filters out HP/level
/// chrome that sometimes sits near the monster.
/// </summary>
public static class MobNameplate
{
    private static readonly Regex Noise = new(
        @"^(?:hp|mp|lv|lvl|level|exp)\b|\d+\s*/\s*\d+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static IEnumerable<string> Candidates(IEnumerable<string> lines)
    {
        foreach (var raw in lines)
        {
            var line = Regex.Replace(raw ?? "", @"\s+", " ").Trim();
            if (line.Length < 2) continue;
            if (Noise.IsMatch(line)) continue;
            if (line.Count(char.IsLetter) < 2) continue;
            yield return line;
        }
    }

    public static string? FromLines(IEnumerable<string> lines)
    {
        string? best = null;
        foreach (var line in Candidates(lines))
        {
            if (best == null || line.Length > best.Length) best = line;
        }

        return best;
    }
}

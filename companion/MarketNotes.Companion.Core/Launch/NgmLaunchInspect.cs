namespace MarketNotes.Companion.Launch;

/// <summary>
/// Reads an ngm:// launch far enough to name the game and, when the passport
/// starts with a numeric id, that id. Token and session values are not copied
/// into the report.
/// </summary>
public static class NgmLaunchInspect
{
    public const string OsmWorldId = "ac4b74314918466b958744404215cef1";
    public const string WorldsGame = "106603";

    private static readonly HashSet<string> SecretFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "token", "a2sk", "a2skey", "passport", "npp", "cookie", "session", "auth", "password", "pwd",
    };

    public sealed record Report(string Text, string? Game, string? MemberId);

    /// <summary>
    /// MapleStory Worlds launching the Old School Maple world page.
    /// </summary>
    public static bool IsOsmLaunch(string? argument)
    {
        var flags = ReadFlags(argument);
        if (flags == null) return false;
        var worlds = false;
        var world = false;
        foreach (var flag in flags)
        {
            if (flag.Name.Equals("game", StringComparison.OrdinalIgnoreCase)
                && flag.Value.StartsWith(WorldsGame, StringComparison.Ordinal))
                worlds = true;
            if ((flag.Name.Equals("position", StringComparison.OrdinalIgnoreCase)
                    || flag.Name.Equals("passarg", StringComparison.OrdinalIgnoreCase))
                && flag.Value.Contains(OsmWorldId, StringComparison.OrdinalIgnoreCase))
                world = true;
        }

        return worlds && world;
    }

    public static Report? Describe(string? argument)
    {
        var flags = ReadFlags(argument);
        if (flags == null || argument == null) return null;
        var lines = new List<string>
        {
            "argumentLength: " + argument!.Length,
            "flags: " + (flags.Count == 0 ? "(none)" : string.Join(", ", flags.Select(flag => flag.Name.ToLowerInvariant()))),
        };
        string? game = null;
        string? memberId = null;
        var worldId = WorldId(flags);
        foreach (var flag in flags)
        {
            if (IsSecret(flag.Name) || !CanShow(flag.Name, flag.Value))
            {
                var allowMemberId = flag.Name.Contains("token", StringComparison.OrdinalIgnoreCase);
                var line = SensitiveLine(flag.Name, flag.Value, worldId, allowMemberId, out var id);
                if (id != null) memberId ??= id;
                lines.Add(line);
                continue;
            }

            var shown = PublicValue(flag.Name, flag.Value);
            lines.Add(flag.Name.ToLowerInvariant() + ": " + shown);
            if (flag.Name.Equals("game", StringComparison.OrdinalIgnoreCase))
                game = shown;
        }

        return new Report(string.Join(Environment.NewLine, lines), game, memberId);
    }

    private static List<Flag>? ReadFlags(string? argument)
    {
        if (!NgmLaunch.IsLaunchArgument(argument)) return null;
        var text = argument!;
        var start = 0;
        while (start < text.Length && char.IsWhiteSpace(text[start])) start++;
        text = text[start..];
        if (text.StartsWith("ngm:", StringComparison.OrdinalIgnoreCase)) text = text[4..];
        var decoded = Unescape(text.TrimStart('/'));
        if (decoded.StartsWith("launch/", StringComparison.OrdinalIgnoreCase)) decoded = decoded[7..];
        else if (decoded.StartsWith("launch", StringComparison.OrdinalIgnoreCase)
            && (decoded.Length == 6 || char.IsWhiteSpace(decoded[6])))
            decoded = decoded[6..];
        return ParseFlags(decoded.Trim());
    }

    private static string Unescape(string text)
    {
        var current = text;
        for (var pass = 0; pass < 2 && current.Contains('%'); pass++)
        {
            try
            {
                var next = Uri.UnescapeDataString(current);
                if (next == current) return current;
                current = next;
            }
            catch (UriFormatException)
            {
                return current;
            }
        }

        return current;
    }

    private static List<Flag> ParseFlags(string payload)
    {
        var flags = new List<Flag>();
        var i = 0;
        while (i < payload.Length)
        {
            while (i < payload.Length && char.IsWhiteSpace(payload[i])) i++;
            if (i >= payload.Length) break;
            if (payload[i] != '-')
            {
                while (i < payload.Length && !char.IsWhiteSpace(payload[i])) i++;
                continue;
            }

            var nameStart = ++i;
            while (i < payload.Length && (char.IsLetterOrDigit(payload[i]) || payload[i] == '_')) i++;
            if (i >= payload.Length || payload[i] != ':' || i == nameStart)
            {
                while (i < payload.Length && !char.IsWhiteSpace(payload[i])) i++;
                continue;
            }

            var name = payload[nameStart..i];
            i++;
            string value;
            if (i < payload.Length && payload[i] is '\'' or '"')
            {
                var quote = payload[i++];
                var valueStart = i;
                while (i < payload.Length && payload[i] != quote) i++;
                value = payload[valueStart..i];
                if (i < payload.Length) i++;
            }
            else
            {
                var valueStart = i;
                while (i < payload.Length && !char.IsWhiteSpace(payload[i])) i++;
                value = payload[valueStart..i];
            }

            flags.Add(new Flag(name, value));
        }

        return flags;
    }

    private static bool IsSecret(string name)
    {
        if (SecretFlags.Contains(name)) return true;
        return name.Contains("token", StringComparison.OrdinalIgnoreCase)
            || name.Contains("cookie", StringComparison.OrdinalIgnoreCase);
    }

    private static string? WorldId(List<Flag> flags)
    {
        foreach (var flag in flags)
        {
            if (!flag.Name.Equals("position", StringComparison.OrdinalIgnoreCase)) continue;
            var match = GuidIn(StripQuery(flag.Value));
            if (match != null) return match;
        }

        return null;
    }

    private static string? GuidIn(string value)
    {
        for (var i = 0; i + 32 <= value.Length; i++)
        {
            var hex = true;
            for (var j = 0; j < 32; j++)
            {
                if (!Uri.IsHexDigit(value[i + j]))
                {
                    hex = false;
                    break;
                }
            }

            if (!hex) continue;
            if (i > 0 && Uri.IsHexDigit(value[i - 1])) continue;
            if (i + 32 < value.Length && Uri.IsHexDigit(value[i + 32])) continue;
            return value.Substring(i, 32);
        }

        return null;
    }

    private static string SensitiveLine(string name, string value, string? worldId, bool allowMemberId, out string? memberId)
    {
        var shape = Classify(value, out memberId);
        if (!allowMemberId) memberId = null;
        var line = name.ToLowerInvariant() + ": present, length " + value.Length + ", shape " + shape;
        if (memberId != null) line += ", memberId " + memberId;
        if (worldId != null && value.Contains(worldId, StringComparison.OrdinalIgnoreCase))
            line += ", embeds the world id";
        return line;
    }

    private static string Classify(string value, out string? memberId)
    {
        var shape = Shape(value, out memberId);
        if (shape != "opaque") return shape;
        if (IsJwt(value)) return "jwt";
        if (IsHex(value)) return "hex";
        if (IsBase64Url(value)) return "base64url";
        return shape;
    }

    private static bool IsJwt(string value)
    {
        var parts = value.Split('.');
        if (parts.Length != 3) return false;
        foreach (var part in parts)
        {
            if (part.Length == 0 || !IsBase64Url(part)) return false;
        }

        return true;
    }

    private static bool IsHex(string value)
    {
        if (value.Length < 16 || (value.Length % 2) != 0) return false;
        foreach (var c in value)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }

        return true;
    }

    private static bool IsBase64Url(string value)
    {
        if (value.Length < 16) return false;
        var hasDigit = false;
        var hasUpper = false;
        foreach (var c in value)
        {
            if (char.IsAsciiDigit(c))
            {
                hasDigit = true;
                continue;
            }

            if (char.IsAsciiLetterUpper(c))
            {
                hasUpper = true;
                continue;
            }

            if (char.IsAsciiLetterLower(c)) continue;
            if (c is '-' or '_' or '+' or '/' or '=') continue;
            return false;
        }

        // Lowercase words joined by hyphens are a label, not an encoded ticket.
        if (value.Contains('-') && !hasUpper) return false;
        return hasDigit || hasUpper;
    }

    private static string Shape(string value, out string? memberId)
    {
        memberId = null;
        if (value.Length == 0) return "empty";
        var i = 0;
        while (i < value.Length && char.IsDigit(value[i])) i++;
        if (i is >= 4 and <= 16 && i < value.Length && value[i] is ':' or '|')
        {
            memberId = value[..i];
            return "numeric-id-then-separator";
        }

        return "opaque";
    }

    private static bool CanShow(string name, string value)
    {
        if (name.Equals("position", StringComparison.OrdinalIgnoreCase))
            value = StripQuery(value);
        var limit = name.Equals("position", StringComparison.OrdinalIgnoreCase)
            || name.Equals("dll", StringComparison.OrdinalIgnoreCase)
            || name.Equals("gamedir", StringComparison.OrdinalIgnoreCase)
            ? 200
            : 80;
        if (name.Equals("passarg", StringComparison.OrdinalIgnoreCase) && value.Length > 40)
            return false;
        return IsSafe(value, limit);
    }

    private static string PublicValue(string name, string value)
    {
        if (name.Equals("position", StringComparison.OrdinalIgnoreCase))
            value = StripQuery(value);
        return value.Length == 0 ? "empty" : value;
    }

    private static string StripQuery(string value)
    {
        var cut = value.Length;
        var query = value.IndexOf('?');
        var hash = value.IndexOf('#');
        if (query >= 0) cut = Math.Min(cut, query);
        if (hash >= 0) cut = Math.Min(cut, hash);
        return value[..cut];
    }

    private static bool IsSafe(string value, int max)
    {
        if (value.Length > max) return false;
        foreach (var c in value)
        {
            if (char.IsAsciiLetterOrDigit(c)) continue;
            if (c is ' ' or '_' or '.' or ':' or '@' or '/' or '+' or '-' or '|' or ',' or '\\') continue;
            return false;
        }

        return true;
    }

    private readonly record struct Flag(string Name, string Value);
}

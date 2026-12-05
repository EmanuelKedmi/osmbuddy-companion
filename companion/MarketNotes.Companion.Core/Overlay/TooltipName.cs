using System.Text.RegularExpressions;
using MarketNotes.Companion.Scanning;

namespace MarketNotes.Companion.Overlay;

/// <summary>
/// The item name is the first title line that is not a stat. A catalog match
/// uses the catalog spelling only when the OCR text actually looks like that
/// name — loose TryRecover from tip-chrome junk was settling Maple Shine Wand
/// to “Khan” on tip 04a91df.
/// </summary>
public static partial class TooltipName
{
    public static string? FromLines(IReadOnlyList<string> lines)
    {
        foreach (var raw in lines)
        {
            var line = Upgrades().Replace(raw.Trim(), "");
            if (line.Length < 2 || line.StartsWith('(')) continue;
            if (StatLine().IsMatch(line)) continue;
            // Live 82192bb: pale-loose bound battle HUD ("Mob:", "Exp:", "Mobi").
            if (IsBattleChrome(line)) continue;
            if (PriceCatalog.TryExact(line, out var exact) && exact.Length > 0) return exact;
            if (TryEquipOcrHint(line, out var hinted)) return hinted;
            if (PriceCatalog.TryRecover(line, out var canonical)
                && canonical.Length > 0
                && LooksLike(line, canonical))
            {
                return canonical;
            }

            // Keep raw OCR only when it is not battle chrome — Bind still gates.
            if (IsBattleChrome(line)) continue;
            return line;
        }

        return null;
    }

    /// <summary>
    /// Battle Analysis / kill feed chrome — not an item tooltip title.
    /// </summary>
    public static bool IsBattleChrome(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return false;
        var trimmed = line.Trim();
        if (BattleChrome().IsMatch(trimmed)) return true;
        var soft = SoftLetters(trimmed);
        return soft is "mob" or "mobi" or "mobs"
            or "exp" or "expt" or "experience"
            or "meso" or "mesos" or "mesot"
            or "dmg" or "damage"
            or "elapsed" or "battle" or "battleanalysis";
    }

    /// <summary>
    /// Notes card binds only for catalog items or equips with roll ranges —
    /// never Pricing-only for HUD garbage like “Mobi”.
    /// </summary>
    public static bool CanBindItem(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || IsBattleChrome(name)) return false;
        if (PriceCatalog.TryExact(name, out _)) return true;
        return GearRolls.For(name).Count > 0;
    }

    /// <summary>
    /// Soft letter match for known tall equips that OCR mangling hits often
    /// (Maole / M@Dle → Maple Shine Wand; GoIden / Crow → Golden Crow).
    /// </summary>
    public static bool TryEquipOcrHint(string line, out string name)
    {
        name = "";
        var soft = SoftLetters(line);
        if (soft.Length < 4) return false;

        if (LooksLikeMapleShine(soft, line))
        {
            name = "Maple Shine Wand";
            return true;
        }

        if (LooksLikeGoldenCrow(soft, line))
        {
            name = "Golden Crow";
            return true;
        }

        return false;
    }

    /// <summary>True when OCR letters are plausibly the catalog name (not a random short hit).</summary>
    public static bool LooksLike(string ocr, string canonical)
    {
        var a = SoftLetters(ocr);
        var b = SoftLetters(canonical);
        if (a.Length < 5 || b.Length < 5) return false;
        if (string.Equals(a, b, StringComparison.Ordinal)) return true;
        if (Math.Abs(a.Length - b.Length) <= 2 && EditDistance(a, b) <= 2) return true;
        if (b.StartsWith(a, StringComparison.Ordinal) && a.Length >= Math.Max(5, b.Length - 4)) return true;
        if (a.StartsWith(b, StringComparison.Ordinal) && b.Length >= 5) return true;
        // Shared first token (multi-word equips): "maple …" / "golden …"
        var ocrToken = FirstTokenLetters(ocr);
        var catToken = FirstTokenLetters(canonical);
        if (ocrToken.Length >= 4 && catToken.Length >= 4
            && EditDistance(ocrToken, catToken) <= 1
            && SoftLetters(canonical).Contains(ocrToken, StringComparison.Ordinal))
        {
            return ocr.Contains(' ') || a.Length >= catToken.Length;
        }

        return false;
    }

    private static bool LooksLikeMapleShine(string soft, string line)
    {
        // maple / maole / madle / m@dle (soft @→a). Never bare "Maple…" alone —
        // live phantom: Maple888 chat, Maple Claws quest, Maple Buddy UI → Wand card.
        var head = soft.Length <= 5 ? soft : soft[..5];
        var mapleHead = EditDistance(head, "maple") <= 1 || soft.StartsWith("maple", StringComparison.Ordinal);
        if (!mapleHead) return false;

        if (soft.Contains("mapleshine", StringComparison.Ordinal)
            || soft.Contains("mapleshinewand", StringComparison.Ordinal))
        {
            return true;
        }

        var hasShine = soft.Contains("shine", StringComparison.Ordinal)
            || Regex.IsMatch(line, @"sh[i1l]ne", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var hasWand = soft.Contains("wand", StringComparison.Ordinal)
            || Regex.IsMatch(line, @"w[a@]nd", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (hasShine || hasWand) return true;

        // Short title-band OCR like "Maole" / "M@Dle S". Plain "maple" alone is
        // Maple888 chat / Maple Buddy — digits strip to maple and must not bind.
        if (soft is "maple" or "maples") return false;
        return soft.Length <= 8;
    }

    /// <summary>
    /// True when OCR lines look like a client item tooltip (REQ / CATEGORY /
    /// upgrades), not chat, quests, or the companion Notes card itself.
    /// </summary>
    public static bool LooksLikeItemTooltip(IEnumerable<string>? lines)
    {
        if (lines == null) return false;
        var joined = string.Join("|", lines);
        if (string.IsNullOrWhiteSpace(joined)) return false;
        if (LooksLikeNotesCard(joined)) return false;
        return TipChrome().IsMatch(joined);
    }

    public static bool LooksLikeNotesCard(string? raw) =>
        !string.IsNullOrWhiteSpace(raw)
        && NotesCardChrome().IsMatch(raw);

    private static bool LooksLikeGoldenCrow(string soft, string line)
    {
        if (soft.Contains("goldencrow", StringComparison.Ordinal)) return true;
        if (EditDistance(soft, "goldencrow") <= 3 && soft.Length >= 8) return true;

        var hasCrow = soft.Contains("crow", StringComparison.Ordinal)
            || Regex.IsMatch(line, @"cr[o0]w", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!hasCrow) return false;

        var hasGolden = soft.Contains("golden", StringComparison.Ordinal)
            || soft.Contains("goiden", StringComparison.Ordinal)
            || soft.Contains("colden", StringComparison.Ordinal)
            || soft.Contains("goldn", StringComparison.Ordinal)
            || Regex.IsMatch(line, @"go[l1I]den|g[o0]ld", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (hasGolden) return true;

        // Hunt often gets only "Crow" / "Cr0w" from the title band.
        return soft is "crow" or "cr0w" || soft.EndsWith("crow", StringComparison.Ordinal) && soft.Length <= 8;
    }

    private static string SoftLetters(string value)
    {
        var chars = new char[value.Length];
        var n = 0;
        foreach (var ch in value)
        {
            if (ch is '@') { chars[n++] = 'a'; continue; }
            if (ch is '0') { chars[n++] = 'o'; continue; }
            if (ch is '1') { chars[n++] = 'l'; continue; }
            if (!char.IsLetter(ch)) continue;
            chars[n++] = char.ToLowerInvariant(ch);
        }

        return new string(chars, 0, n);
    }

    private static string FirstTokenLetters(string value)
    {
        var span = value.Trim();
        var end = 0;
        while (end < span.Length && !char.IsWhiteSpace(span[end])) end++;
        return SoftLetters(span[..end]);
    }

    private static int EditDistance(string left, string right)
    {
        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (var j = 0; j <= right.Length; j++) previous[j] = j;
        for (var i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            var leftChar = left[i - 1];
            for (var j = 1; j <= right.Length; j++)
            {
                var cost = leftChar == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[right.Length];
    }

    /// <summary>
    /// A stat row, not an item whose name starts with the same word.
    /// "DEX : +5" and "Weapon Attack +3" are stats. "DEX Crystal Ore" and
    /// "Speed Potion" are items.
    /// </summary>
    [GeneratedRegex(
        @"^(?:(?:STR|DEX|INT|LUK|HP|MP|Max ?HP|Max ?MP|Weapon Attack|Magic Attack|Weapon Def|Magic Def|Accuracy|Avoidability|Speed|Jump)\s*[:.]?\s*[+\-]?\d|(?:Req(?:uired)?(?:\s+(?:Level|LEV|STR|DEX|INT|LUK))?|Number of upgrades|Upgrades available|Attack Speed|Category|Item Lev(?:el)?|Item EXP)\b.*[:.].+)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StatLine();

    [GeneratedRegex(@"\s*\(\+\d+\)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Upgrades();

    [GeneratedRegex(
        @"^(?:Mob[il]?s?|Exp(?:t|erience)?|Mesot?s?|Dmg|Damage|Elapsed|Battle(?:\s*Analysis)?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BattleChrome();

    [GeneratedRegex(
        @"\bREQ(?:UIRED)?\s*(?:LEV(?:EL)?|STR|DEX|INT|LUK)\b|\bCATEGORY\b|\bNUMBER\s+OF\s+UPGRADES\b|\bUPGRADES\s+AVAILABLE\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TipChrome();

    [GeneratedRegex(
        @"\bMedian\s+list|\bMedian\s+sale|\bActive\s+shops?\b|\bPricing\b|\bNPC\s*[·•.]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotesCardChrome();
}

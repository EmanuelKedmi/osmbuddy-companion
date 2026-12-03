using System.Globalization;
using System.Text;

namespace MarketNotes.Companion.Overlay;

/// <summary>
/// Stage timings for one monster-hover attempt. A short summary goes on the
/// Notes status; the full line is written to mob-hover.log for agents.
/// </summary>
public sealed class MobHoverTiming
{
    public string? Name { get; set; }
    public string? RawOcr { get; set; }
    public int Candidates { get; set; }
    public bool FromHold { get; set; }
    public bool CardShown { get; set; }

    public long CropMs { get; set; }
    public long InkMs { get; set; }
    public long OcrMs { get; set; }
    public long RankMs { get; set; }
    public long RecognizeMs { get; set; }
    public long DropsMs { get; set; }
    public long ComposeMs { get; set; }
    public long ShowMs { get; set; }
    public long BindMs { get; set; }

    public long TotalMs => RecognizeMs + BindMs;

    /// <summary>One line for the Notes panel — short enough not to drown the UI.</summary>
    public string StatusLine(string? fallbackName = null)
    {
        var name = string.IsNullOrWhiteSpace(Name) ? fallbackName?.Trim() : Name.Trim();
        if (string.IsNullOrWhiteSpace(name)) name = "monster";
        if (FromHold && CardShown)
            return $"{name} · hold · bind {BindMs}ms (drops {DropsMs} show {ShowMs})";
        if (CardShown)
            return $"{name} · {TotalMs}ms · ocr {OcrMs} rank {RankMs} drops {DropsMs} show {ShowMs}";
        if (Candidates > 0)
            return $"Reading… · recognize {RecognizeMs}ms (ocr {OcrMs} rank {RankMs})";
        if (!string.IsNullOrWhiteSpace(RawOcr))
            return $"No catalog match for “{RawOcr}” · ocr {OcrMs}ms";
        return $"Reading… · ocr {OcrMs}ms";
    }

    public string LogLine()
    {
        var culture = CultureInfo.InvariantCulture;
        return string.Create(culture, $"name={Name ?? "-"} raw={RawOcr ?? "-"} candidates={Candidates} hold={FromHold} shown={CardShown} crop={CropMs} ink={InkMs} ocr={OcrMs} rank={RankMs} recognize={RecognizeMs} drops={DropsMs} compose={ComposeMs} show={ShowMs} bind={BindMs} total={TotalMs}");
    }
}

/// <summary>
/// Append-only monster hover timings at
/// %LocalAppData%/MarketNotes.Companion/mob-hover.log.
/// </summary>
public static class MobHoverLog
{
    private static readonly object Gate = new();
    private const int MaxBytes = 2_000_000;

    public static string FilePath()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root)) root = AppContext.BaseDirectory;
        return Path.Combine(root, "MarketNotes.Companion", "mob-hover.log");
    }

    public static void Append(MobHoverTiming timing)
    {
        try
        {
            var path = FilePath();
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            lock (Gate)
            {
                Trim(path);
                var block = new StringBuilder();
                block.Append("--- ")
                    .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
                    .Append(' ')
                    .Append(timing.LogLine())
                    .AppendLine();
                File.AppendAllText(path, block.ToString());
            }
        }
        catch
        {
            // Timing must never break the hover path.
        }
    }

    private static void Trim(string path)
    {
        if (!File.Exists(path)) return;
        var info = new FileInfo(path);
        if (info.Length < MaxBytes) return;
        try { File.Delete(path); }
        catch { /* keep writing */ }
    }
}

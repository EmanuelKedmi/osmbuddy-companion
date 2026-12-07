using System.Globalization;
using System.Text;

namespace MarketNotes.Companion.Overlay;

/// <summary>
/// Temporary live diagnosis for item Notes (Crow / Maple Shine Wand).
/// Append-only at %LocalAppData%/MarketNotes.Companion/notes-hover.log.
/// Short StatusLine is safe to put on the Notes panel for SagivPC.
/// </summary>
public sealed class NotesHoverTrace
{
    public string Stage { get; set; } = "";
    public string? Find { get; set; }
    public string? Tip { get; set; }
    public string? TitleRect { get; set; }
    public string? OcrRaw { get; set; }
    public string? OcrName { get; set; }
    public string? Sections { get; set; }
    public string? Rolls { get; set; }
    public string? Needles { get; set; }
    public string? Note { get; set; }

    public string StatusLine()
    {
        var parts = new List<string> { Stage };
        if (!string.IsNullOrWhiteSpace(Find)) parts.Add(Find);
        if (!string.IsNullOrWhiteSpace(OcrName)) parts.Add("name=" + OcrName);
        else if (!string.IsNullOrWhiteSpace(OcrRaw)) parts.Add("ocr=" + Trim(OcrRaw, 28));
        if (!string.IsNullOrWhiteSpace(Sections)) parts.Add("sec=" + Sections);
        if (!string.IsNullOrWhiteSpace(Needles)) parts.Add("needle=" + Trim(Needles, 40));
        if (!string.IsNullOrWhiteSpace(Note)) parts.Add(Note);
        return string.Join(" · ", parts);
    }

    public string LogLine()
    {
        var c = CultureInfo.InvariantCulture;
        return string.Create(
            c,
            $"stage={Stage} find={Find ?? "-"} tip={Tip ?? "-"} title={TitleRect ?? "-"} ocrRaw={OcrRaw ?? "-"} ocrName={OcrName ?? "-"} sections={Sections ?? "-"} rolls={Rolls ?? "-"} needles={Needles ?? "-"} note={Note ?? "-"}");
    }

    private static string Trim(string value, int max) =>
        value.Length <= max ? value : value[..(max - 1)] + "…";
}

public static class NotesHoverLog
{
    private static readonly object Gate = new();
    private const int MaxBytes = 2_000_000;
    private static string? _lastStatus;
    private static long _lastWriteMs;

    public static string FilePath()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root)) root = AppContext.BaseDirectory;
        return Path.Combine(root, "MarketNotes.Companion", "notes-hover.log");
    }

    public static void Append(NotesHoverTrace trace)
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
                    .Append(trace.LogLine())
                    .AppendLine();
                File.AppendAllText(path, block.ToString());
            }
        }
        catch
        {
            // Diagnosis must never break hover.
        }
    }

    /// <summary>Throttle identical status spam so the Notes panel stays readable.</summary>
    public static bool ShouldShowStatus(string status)
    {
        var now = Environment.TickCount64;
        if (string.Equals(status, _lastStatus, StringComparison.Ordinal) && now - _lastWriteMs < 400)
        {
            return false;
        }

        _lastStatus = status;
        _lastWriteMs = now;
        return true;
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

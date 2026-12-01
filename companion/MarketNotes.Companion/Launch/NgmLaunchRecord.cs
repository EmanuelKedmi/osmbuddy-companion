using System.IO;
using MarketNotes.Companion.Launch;
using MarketNotes.Companion.Modes;

namespace MarketNotes.Companion;

/// <summary>
/// A dev build appends the redacted fields of each ngm:// launch.
/// The login ticket itself is not written.
/// </summary>
public static class NgmLaunchRecord
{
    private const int MaxEntries = 20;

    public static void Write(string argument)
    {
        if (!DebugLog.DevBuild) return;
        try
        {
            var report = NgmLaunchInspect.Describe(argument);
            if (report == null) return;
            var path = RecordPath();
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var prior = File.Exists(path) ? File.ReadAllText(path) : "";
            var entries = new List<string>();
            foreach (var entry in prior.Split("\n---\n", StringSplitOptions.RemoveEmptyEntries))
                entries.Add(entry.TrimEnd());
            var stamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz");
            entries.Add(stamp + "\n" + report.Text.Replace("\r\n", "\n"));
            if (entries.Count > MaxEntries) entries.RemoveRange(0, entries.Count - MaxEntries);
            File.WriteAllText(path, string.Join("\n---\n", entries) + "\n");
        }
        catch
        {
            // A failed note still lets Play reach NGM.
        }
    }

    /// <summary>
    /// A one-line note when a record was just written. Null when this build
    /// does not record, or the file is older than <paramref name="within"/>.
    /// </summary>
    public static string? RecentStatus(TimeSpan within)
    {
        if (!DebugLog.DevBuild) return null;
        try
        {
            var path = RecordPath();
            if (!File.Exists(path)) return null;
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > within) return null;
            var text = File.ReadAllText(path);
            var game = LastValue(text, "game: ");
            return game == null
                ? "Recorded the redacted launch fields in ngm-launch-record.txt."
                : "Recorded game " + game + " in ngm-launch-record.txt.";
        }
        catch
        {
            return null;
        }
    }

    public static string RecordPath()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root)) root = AppContext.BaseDirectory;
        return System.IO.Path.Combine(root, "MarketNotes.Companion", "ngm-launch-record.txt");
    }

    private static string? LastValue(string text, string label)
    {
        var at = text.LastIndexOf(label, StringComparison.Ordinal);
        if (at < 0) return null;
        var start = at + label.Length;
        var end = text.IndexOf('\n', start);
        var value = (end < 0 ? text[start..] : text[start..end]).Trim();
        if (value.Length == 0 || value.StartsWith("present,", StringComparison.Ordinal)) return null;
        return value;
    }
}

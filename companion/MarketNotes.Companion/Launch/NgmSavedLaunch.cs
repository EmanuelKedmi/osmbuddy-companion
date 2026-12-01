using System.IO;
using System.Security.Cryptography;
using System.Text;
using MarketNotes.Companion.Launch;

namespace MarketNotes.Companion;

/// <summary>
/// The last Old School Maple ngm:// handoff, protected for this Windows user.
/// Other games are not saved. The value is not logged.
/// </summary>
public static class NgmSavedLaunch
{
    public static bool Save(string argument)
    {
        if (!NgmLaunchInspect.IsOsmLaunch(argument)) return false;
        try
        {
            var secret = Encoding.UTF8.GetBytes(argument);
            var protectedBytes = ProtectedData.Protect(secret, null, DataProtectionScope.CurrentUser);
            var path = SavedPath();
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllBytes(path, protectedBytes);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryRead(out string argument)
    {
        argument = "";
        try
        {
            var path = SavedPath();
            if (!File.Exists(path)) return false;
            var secret = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            var text = Encoding.UTF8.GetString(secret);
            if (!NgmLaunchInspect.IsOsmLaunch(text)) return false;
            argument = text;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string SavedPath()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root)) root = AppContext.BaseDirectory;
        return Path.Combine(root, "MarketNotes.Companion", "ngm-osm-launch.bin");
    }
}

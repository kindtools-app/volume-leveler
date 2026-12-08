namespace VolumeLeveler.Core.Model;

/// <summary>
/// Builds stable identities for applications. Rules are remembered by executable path; paths are
/// compared case-insensitively (Windows file system semantics) and may contain any Unicode.
/// </summary>
public static class AppKeys
{
    public const string SystemSounds = "#system-sounds";
    private const string ProcessPrefix = "#process:";

    public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;

    public static string ForSystemSounds() => SystemSounds;

    /// <summary>Key for an app whose executable path could not be resolved (e.g. access denied).</summary>
    public static string ForProcessName(string processName) =>
        ProcessPrefix + (string.IsNullOrWhiteSpace(processName) ? "unknown" : processName.Trim());

    /// <summary>Normalizes an executable path into a key. Returns null for unusable input.</summary>
    public static string? ForExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string p = path.Trim().Trim('"');
        if (p.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) p = @"\\" + p[8..];
        else if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) p = p[4..];
        if (p.Length == 0) return null;
        try
        {
            p = Path.GetFullPath(p);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            // Keep the trimmed text; still a stable identity.
        }
        return p;
    }

    /// <summary>Picks the best key for a session.</summary>
    public static string For(bool isSystemSounds, string? executablePath, string? processName) =>
        isSystemSounds ? SystemSounds : ForExecutable(executablePath) ?? ForProcessName(processName ?? "");

    public static bool IsPseudoKey(string key) => key.StartsWith('#');

    /// <summary>File name of the executable (e.g. "Discord.exe"), or the process name for pseudo keys.</summary>
    public static string FileNameOf(string key)
    {
        if (key == SystemSounds) return "System sounds";
        if (key.StartsWith(ProcessPrefix, StringComparison.Ordinal)) return key[ProcessPrefix.Length..];
        try { return Path.GetFileName(key); } catch (ArgumentException) { return key; }
    }
}

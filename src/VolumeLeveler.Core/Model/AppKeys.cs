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

    /// <summary>
    /// Normalizes an executable path into a key. Returns null for unusable input. Version numbers in the path are
    /// replaced (see <see cref="StripVersion"/>), so an app keeps its rule when an update moves it to a new folder.
    /// </summary>
    public static string? ForExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string p = path.Trim().Trim('"');
        if (p.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) p = @"\\" + p[8..];
        else if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) p = p[4..];
        if (p.Length == 0) return null;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                p = Path.GetFullPath(p);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
                // Keep the trimmed text; still a stable identity.
            }
        }
        return StripVersion(p);
    }

    /// <summary>
    /// Normalizes a stored key (settings or journal from an older version). Pseudo keys are kept as they are.
    /// </summary>
    public static string Normalize(string key) =>
        string.IsNullOrEmpty(key) || IsPseudoKey(key) ? key : StripVersion(key);

    /// <summary>
    /// Replaces the version part of folders that change with every update:
    /// <list type="bullet">
    /// <item>Squirrel installers (Discord, Slack, …): <c>…\Discord\app-1.0.9187\Discord.exe</c> → <c>…\Discord\app-*\Discord.exe</c>;</item>
    /// <item>MSIX / Store apps: <c>…\WindowsApps\MSTeams_24295.605.3225.8804_x64__8wekyb3d8bbwe\ms-teams.exe</c> →
    /// <c>…\WindowsApps\MSTeams_8wekyb3d8bbwe\ms-teams.exe</c> (the package family name).</item>
    /// </list>
    /// </summary>
    public static string StripVersion(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var parts = path.Split('\\');
        bool changed = false;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            string segment = parts[i];
            if (segment.Length > 4 && segment.StartsWith("app-", StringComparison.OrdinalIgnoreCase) && IsVersion(segment[4..]))
            {
                parts[i] = "app-*";
                changed = true;
            }
            else if (i > 0 && parts[i - 1].Equals("WindowsApps", StringComparison.OrdinalIgnoreCase)
                     && segment.Split('_') is { Length: 5 } fields && fields[0].Length > 0 && IsVersion(fields[1]) && fields[4].Length > 0)
            {
                parts[i] = fields[0] + "_" + fields[4];
                changed = true;
            }
        }
        return changed ? string.Join('\\', parts) : path;
    }

    private static bool IsVersion(string text)
    {
        var numbers = text.Split('.');
        if (numbers.Length is < 2 or > 4) return false;
        foreach (var n in numbers)
        {
            if (n.Length == 0) return false;
            foreach (char c in n)
                if (c is < '0' or > '9') return false;
        }
        return true;
    }

    /// <summary>Picks the best key for a session.</summary>
    public static string For(bool isSystemSounds, string? executablePath, string? processName) =>
        isSystemSounds ? SystemSounds : ForExecutable(executablePath) ?? ForProcessName(processName ?? "");

    public static bool IsPseudoKey(string key) => key.StartsWith('#');

    /// <summary>File name of the executable (e.g. "Discord.exe"), or the process name for pseudo keys.</summary>
    public static string FileNameOf(string key)
    {
        if (key == SystemSounds) return Localization.Strings.Get("App_SystemSounds");
        if (key.StartsWith(ProcessPrefix, StringComparison.Ordinal)) return key[ProcessPrefix.Length..];
        int slash = key.LastIndexOfAny(['\\', '/']);
        return slash >= 0 ? key[(slash + 1)..] : key;
    }
}

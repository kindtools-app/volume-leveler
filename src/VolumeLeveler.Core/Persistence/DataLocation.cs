namespace VolumeLeveler.Core.Persistence;

/// <summary>
/// Where Volume Leveler keeps its settings, volume journal and log. Order:
/// <list type="number">
/// <item><c>VOLUMELEVELER_DATA</c> environment variable (a separate profile, e.g. for tests and screenshots);</item>
/// <item>Store (MSIX) build: always the per-user folder (the install folder is read-only);</item>
/// <item>portable: the <c>Data</c> folder next to the exe, when files can be written there;</item>
/// <item>otherwise <c>%LOCALAPPDATA%\VolumeLeveler</c>, e.g. for an exe in Program Files.</item>
/// </list>
/// </summary>
public sealed record DataLocation(string Directory, bool IsPortable)
{
    public const string FolderName = "Data";
    public const string OverrideVariable = "VOLUMELEVELER_DATA";
    public const string SettingsFileName = "settings.json";
    public const string JournalFileName = "volume-journal.json";
    public const string LogFileName = "log.txt";

    public string SettingsFile => Path.Combine(Directory, SettingsFileName);

    public string JournalFile => Path.Combine(Directory, JournalFileName);

    public string LogFile => Path.Combine(Directory, LogFileName);

    /// <summary>The folder used by Volume Leveler 1.0 and by the Store build.</summary>
    public static string ProfileDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VolumeLeveler");

    /// <summary>Resolves the location for this process.</summary>
    public static DataLocation ForCurrentProcess(bool isPackaged) => Resolve(
        Environment.GetEnvironmentVariable(OverrideVariable),
        Path.GetDirectoryName(Environment.ProcessPath), // AppContext.BaseDirectory is unreliable in single-file
        isPackaged,
        ProfileDirectory,
        CanWrite);

    public static DataLocation Resolve(string? overrideDirectory, string? exeDirectory, bool isPackaged, string profileDirectory, Func<string, bool> canWrite)
    {
        ArgumentNullException.ThrowIfNull(canWrite);
        if (!string.IsNullOrWhiteSpace(overrideDirectory))
        {
            return new DataLocation(Path.GetFullPath(overrideDirectory), IsPortable: false);
        }

        if (!isPackaged && !string.IsNullOrEmpty(exeDirectory))
        {
            var portable = Path.Combine(exeDirectory, FolderName);
            if (System.IO.Directory.Exists(portable) ? canWrite(portable) : canWrite(exeDirectory))
            {
                return new DataLocation(portable, IsPortable: true);
            }
        }

        return new DataLocation(profileDirectory, IsPortable: false);
    }

    /// <summary>A trial file can be created (and is removed again) in the folder.</summary>
    public static bool CanWrite(string directory)
    {
        try
        {
            var probe = Path.Combine(directory, ".volumeleveler-write-test-" + Guid.NewGuid().ToString("N")[..8]);
            using (File.Create(probe, 1, FileOptions.DeleteOnClose))
            {
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// First portable start: copies the settings (rules, excluded apps) and a pending volume journal from the old
    /// per-user folder, so moving to the portable exe keeps them. Never overwrites or deletes anything.
    /// Returns true when a file was copied.
    /// </summary>
    public bool MigrateFrom(string profileDirectory)
    {
        if (!IsPortable || File.Exists(SettingsFile))
        {
            return false;
        }

        bool copied = false;
        foreach (var name in new[] { SettingsFileName, JournalFileName })
        {
            var source = Path.Combine(profileDirectory, name);
            var target = Path.Combine(Directory, name);
            if (!File.Exists(source) || File.Exists(target))
            {
                continue;
            }

            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                File.Copy(source, target, overwrite: false);
                copied = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return copied;
    }
}

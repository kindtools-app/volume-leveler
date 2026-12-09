using Kindtools.Common.Storage;

namespace VolumeLeveler.Core.Persistence;

/// <summary>Volume Leveler's files in its data folder (see <see cref="DataLocation"/>).</summary>
public static class DataFiles
{
    public const string FolderName = "VolumeLeveler";
    public const string OverrideVariable = "VOLUMELEVELER_DATA";
    public const string Settings = "settings.json";
    public const string Journal = "volume-journal.json";
    public const string Log = "log.txt";

    /// <summary>Settings, journal and log in %LOCALAPPDATA%\VolumeLeveler unless portable or overridden.</summary>
    public static DataLocationOptions Options => DataLocationOptions.InLocalAppData(FolderName, OverrideVariable);

    /// <summary>The per-user folder (Volume Leveler 1.0 and the Store build); a first portable start copies from it.</summary>
    public static string ProfileDirectory => Options.ProfileSettingsDirectory;
}

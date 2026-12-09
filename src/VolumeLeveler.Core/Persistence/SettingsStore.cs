using Kindtools.Common.Storage;
using System.Text.Json;
using VolumeLeveler.Core.Model;

namespace VolumeLeveler.Core.Persistence;

/// <summary>Loads and saves <see cref="AppSettings"/> as JSON. Thread-safe.</summary>
public sealed class SettingsStore
{
    private readonly object _gate = new();
    private readonly Action<string>? _log;

    public SettingsStore(string path, Action<string>? log = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        FilePath = path;
        _log = log;
    }

    public string FilePath { get; }

    /// <summary>
    /// Loads settings. A missing file yields defaults; a corrupt file is renamed to
    /// <c>*.corrupt</c> (so the user's data is not silently lost) and defaults are returned.
    /// </summary>
    public AppSettings Load()
    {
        lock (_gate)
        {
            string? text;
            try
            {
                text = AtomicFile.ReadAllTextOrNull(FilePath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _log?.Invoke($"Cannot read settings: {e.Message}");
                return new AppSettings();
            }
            if (text is null) return new AppSettings();

            try
            {
                var s = JsonSerializer.Deserialize<AppSettings>(text, Json.Options);
                return (s ?? new AppSettings()).Sanitized();
            }
            catch (JsonException e)
            {
                _log?.Invoke($"Settings file is corrupt, using defaults: {e.Message}");
                try { File.Copy(FilePath, FilePath + ".corrupt", overwrite: true); }
                catch (Exception ce) when (ce is IOException or UnauthorizedAccessException) { }
                return new AppSettings();
            }
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string json = JsonSerializer.Serialize(settings.Sanitized(), Json.Options);
        lock (_gate)
        {
            AtomicFile.WriteAllText(FilePath, json);
        }
    }
}

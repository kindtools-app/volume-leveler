using Kindtools.Common.Storage;
using System.Text.Json;
using VolumeLeveler.Core.Model;

namespace VolumeLeveler.Core.Persistence;

/// <summary>
/// Crash-safety journal. While the leveler holds an app below its manual volume, the manual
/// volume is recorded here (keyed by device + app). If the process dies without restoring,
/// the next run finds the entry and puts the app back to the recorded volume.
/// <para>Not thread-safe: owned by the audio worker thread.</para>
/// </summary>
public sealed class VolumeJournal
{
    private readonly Dictionary<string, float> _entries = new(AppKeys.Comparer);
    private readonly Action<string>? _log;

    /// <param name="path">File to persist to; null keeps the journal in memory only (tests).</param>
    public VolumeJournal(string? path, Action<string>? log = null)
    {
        FilePath = path;
        _log = log;
    }

    public string? FilePath { get; }

    /// <summary>True when the in-memory state differs from what was last written.</summary>
    public bool IsDirty { get; private set; }

    public int Count => _entries.Count;

    public IReadOnlyDictionary<string, float> Entries => _entries;

    public static string KeyFor(string deviceId, string appKey) => deviceId + "|" + appKey;

    /// <summary>"device|app" with the app part normalized like <see cref="AppKeys.Normalize"/> (journals from older versions).</summary>
    private static string NormalizeKey(string key)
    {
        int bar = key.IndexOf('|', StringComparison.Ordinal);
        return bar < 0 ? key : key[..(bar + 1)] + AppKeys.Normalize(key[(bar + 1)..]);
    }

    public bool TryGet(string deviceId, string appKey, out float manualVolume) =>
        _entries.TryGetValue(KeyFor(deviceId, appKey), out manualVolume);

    /// <summary>Records the manual volume. Returns true if a NEW entry was created.</summary>
    public bool Set(string deviceId, string appKey, float manualVolume)
    {
        string k = KeyFor(deviceId, appKey);
        float v = Math.Clamp(float.IsFinite(manualVolume) ? manualVolume : 1f, 0f, 1f);
        if (_entries.TryGetValue(k, out float old))
        {
            if (Math.Abs(old - v) > 1e-6f) { _entries[k] = v; IsDirty = true; }
            return false;
        }
        _entries[k] = v;
        IsDirty = true;
        return true;
    }

    public void Remove(string deviceId, string appKey)
    {
        if (_entries.Remove(KeyFor(deviceId, appKey))) IsDirty = true;
    }

    public void Load()
    {
        _entries.Clear();
        IsDirty = false;
        if (FilePath is null) return;
        try
        {
            string? text = AtomicFile.ReadAllTextOrNull(FilePath);
            if (string.IsNullOrWhiteSpace(text)) return;
            var data = JsonSerializer.Deserialize<Dictionary<string, float>>(text, Json.Options);
            if (data is null) return;
            foreach (var (k, v) in data)
                if (!string.IsNullOrEmpty(k) && float.IsFinite(v)) _entries[NormalizeKey(k)] = Math.Clamp(v, 0f, 1f);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _log?.Invoke($"Cannot read volume journal: {e.Message}");
        }
    }

    /// <summary>Writes the journal (or deletes the file when empty). Returns false on I/O failure.</summary>
    public bool Save()
    {
        if (FilePath is null) { IsDirty = false; return true; }
        try
        {
            if (_entries.Count == 0)
            {
                if (File.Exists(FilePath)) File.Delete(FilePath);
            }
            else
            {
                AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(_entries, Json.Options));
            }
            IsDirty = false;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log?.Invoke($"Cannot write volume journal: {e.Message}");
            return false;
        }
    }
}

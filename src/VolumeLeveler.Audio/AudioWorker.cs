using VolumeLeveler.Core.Localization;
using System.Collections.Concurrent;
using System.Diagnostics;
using VolumeLeveler.Core.Mixer;
using VolumeLeveler.Core.Model;
using VolumeLeveler.Core.Persistence;

namespace VolumeLeveler.Audio;

/// <summary>Everything the UI needs after one tick.</summary>
public sealed record AudioStatus(
    MixerSnapshot Mixer,
    IReadOnlyList<AudioDeviceInfo> Devices,
    string? DeviceId,
    string? DeviceName,
    string? Error);

/// <summary>
/// Runs all Core Audio work on one dedicated MTA thread: device and session objects are created,
/// used and released there, so no COM object ever crosses an apartment. Other threads talk to it
/// only through a command queue; it reports back through <see cref="StatusUpdated"/> (raised on the
/// worker thread — subscribers must marshal to their own thread).
/// </summary>
public sealed class AudioWorker : IMixerController, IDisposable
{
    /// <summary>Polling period while leveling or showing meters (~33 Hz); slower when idle, see <see cref="TickPolicy"/>.</summary>
    public static readonly TimeSpan TickInterval = TickPolicy.Fast;

    private static readonly TimeSpan DeviceCheckInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(2);

    private readonly ConcurrentQueue<Action> _commands = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly VolumeJournal _journal;
    private readonly Action<string> _log;
    private readonly Thread _thread;
    private volatile bool _stopRequested;
    private AppSettings _settings;

    // Worker-thread state.
    private WasapiDeviceManager? _devices;
    // One source + mixer per active output device: every device is leveled at once, the settings'
    // DeviceId only picks which one the UI shows (switching never restores or forgets anything).
    private readonly Dictionary<string, DeviceMixer> _mixers = new(StringComparer.Ordinal);
    private DeviceMixer? _shown;
    private IReadOnlyList<AudioDeviceInfo> _deviceList = [];
    private string? _error;

    public AudioWorker(AppSettings settings, VolumeJournal journal, Action<string> log)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _thread = new Thread(Run) { Name = "Audio worker", IsBackground = true };
        _thread.SetApartmentState(ApartmentState.MTA);
    }

    /// <summary>The window shows live meters: keep polling fast even when nothing is leveled.</summary>
    public bool WindowVisible
    {
        get => _windowVisible;
        set
        {
            _windowVisible = value;
            if (value) SafeWake();
        }
    }

    private volatile bool _windowVisible = true;

    /// <summary>Raised on the worker thread after every tick.</summary>
    public event Action<AudioStatus>? StatusUpdated;

    public void Start() => _thread.Start();

    public void UpdateSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Enqueue(() =>
        {
            _settings = settings;
            foreach (var m in _mixers.Values) m.Core.ApplySettings(settings);
            ChooseShown();
        });
    }

    public void SetManualVolume(string appKey, float volume) => Enqueue(() => _shown?.Core.SetManualVolume(appKey, volume));

    public void SetMuted(string appKey, bool muted) => Enqueue(() => _shown?.Core.SetMuted(appKey, muted));

    /// <summary>
    /// Restores every app's volume and stops the thread. Returns false if the worker did not finish
    /// within <paramref name="timeout"/>.
    /// </summary>
    public bool Stop(TimeSpan timeout)
    {
        if (!_thread.IsAlive) return true;
        // Called from the worker itself (e.g. a crash handler on this thread): joining would only
        // wait for ourselves. The loop exits and restores once control returns to it.
        if (Thread.CurrentThread == _thread)
        {
            _stopRequested = true;
            return false;
        }
        _stopRequested = true;
        SafeWake();
        return _thread.Join(timeout);
    }

    public void Dispose()
    {
        if (!_stopRequested) Stop(TimeSpan.FromSeconds(5));
        if (!_thread.IsAlive) _wake.Dispose();
    }

    private void Enqueue(Action command)
    {
        if (_stopRequested) return;
        _commands.Enqueue(command);
        SafeWake();
    }

    private void SafeWake()
    {
        try { _wake.Set(); } catch (ObjectDisposedException) { }
    }

    // ------------------------------------------------------------------ worker thread

    private void Run()
    {
        var clock = Stopwatch.StartNew();
        TimeSpan lastDeviceCheck = TimeSpan.Zero;
        TimeSpan nextRetry = TimeSpan.Zero;
        TimeSpan interval = TickInterval;
        try
        {
            while (!_stopRequested)
            {
                TimeSpan tickStart = clock.Elapsed;
                try
                {
                    if (_devices is null && tickStart >= nextRetry)
                    {
                        _devices = new WasapiDeviceManager(SafeWake);
                        SyncDevices();
                    }

                    RunCommands();

                    if (_devices is not null)
                    {
                        bool changed = _devices.ConsumeDefaultChanged() | _devices.ConsumeDevicesChanged();
                        if (!changed && tickStart - lastDeviceCheck >= DeviceCheckInterval)
                        {
                            lastDeviceCheck = tickStart;
                            changed = _mixers.Count == 0 || _mixers.Values.Any(m => !m.Source.IsDeviceActive());
                        }
                        if (changed) SyncDevices();
                    }

                    interval = TickPolicy.Idle;
                    double now = clock.Elapsed.TotalSeconds;
                    foreach (var m in _mixers.Values)
                    {
                        if (m.Source.ConsumeSessionCreated()) m.Core.RequestRefresh();
                        m.Last = m.Core.Tick(now);
                        var wanted = TickPolicy.IntervalFor(m.Last, _windowVisible);
                        if (wanted < interval) interval = wanted;
                    }
                    if (_mixers.Count == 0) interval = TickPolicy.IntervalFor(MixerSnapshot.Empty, _windowVisible);
                    Publish(_shown?.Last ?? MixerSnapshot.Empty);
                }
                catch (Exception e)
                {
                    // Something unexpected (e.g. the audio service restarted). Tear everything down
                    // and rebuild after a short pause instead of crashing the app.
                    _log($"Audio worker error: {e}");
                    _error = Strings.Get("Audio_ErrorRetrying");
                    CloseAll();
                    DisposeDevices();
                    nextRetry = clock.Elapsed + RetryInterval;
                    Publish(MixerSnapshot.Empty);
                }

                TimeSpan wait = interval - (clock.Elapsed - tickStart);
                if (wait > TimeSpan.Zero) _wake.WaitOne(wait);
            }
        }
        finally
        {
            // Run any remaining commands (e.g. a last manual-volume change), then restore.
            try { RunCommands(); } catch (Exception e) { _log($"Command failed during shutdown: {e.Message}"); }
            CloseAll();
            DisposeDevices();
        }
    }

    private void RunCommands()
    {
        while (_commands.TryDequeue(out var command))
        {
            try
            {
                command();
            }
            catch (Exception e)
            {
                _log($"Audio command failed: {e}");
            }
        }
    }

    /// <summary>Opens a mixer for every new active device and closes (restores) those that are gone.</summary>
    private void SyncDevices()
    {
        if (_devices is null) return;
        _deviceList = _devices.GetDevices();
        foreach (var (id, m) in _mixers.ToList())
        {
            if (_deviceList.Any(d => d.Id == id) && m.Source.IsDeviceActive()) continue;
            Close(m);
            _mixers.Remove(id);
        }
        foreach (var d in _deviceList)
        {
            if (_mixers.ContainsKey(d.Id)) continue;
            var source = _devices.OpenExact(d.Id, SafeWake);
            if (source is null) continue;
            _mixers[d.Id] = new DeviceMixer(source, new MixerCore(source, _settings, _journal, _log));
            _log($"Opened output device '{source.DeviceName}'.");
        }
        ChooseShown();
    }

    /// <summary>The chosen device if it is there, else the default one.</summary>
    private void ChooseShown()
    {
        DeviceMixer? shown = null;
        if (_settings.DeviceId is { } wanted) _mixers.TryGetValue(wanted, out shown);
        if (shown is null && _deviceList.FirstOrDefault(d => d.IsDefault) is { } def) _mixers.TryGetValue(def.Id, out shown);
        shown ??= _mixers.Values.FirstOrDefault();
        _shown = shown;
        _error = shown is null ? Strings.Get("Audio_ErrorNoDevice")
            : _settings.DeviceId is { } id && id != shown.Source.DeviceId ? Strings.Get("Audio_ErrorDeviceMissing")
            : null;
    }

    private void Close(DeviceMixer m)
    {
        try
        {
            m.Core.ReleaseAll(); // instant restore
            m.Core.Dispose();
        }
        catch (Exception e)
        {
            _log($"Restoring volumes failed: {e.Message}");
        }
        try { m.Source.Dispose(); } catch (Exception e) { _log($"Releasing device failed: {e.Message}"); }
    }

    private void CloseAll()
    {
        foreach (var m in _mixers.Values) Close(m);
        _mixers.Clear();
        _shown = null;
    }

    private void DisposeDevices()
    {
        try { _devices?.Dispose(); } catch (Exception e) { _log($"Releasing device enumerator failed: {e.Message}"); }
        _devices = null;
    }

    private void Publish(MixerSnapshot snapshot)
    {
        var handler = StatusUpdated;
        if (handler is null) return;
        try
        {
            handler(new AudioStatus(snapshot, _deviceList, _shown?.Source.DeviceId, _shown?.Source.DeviceName, _error));
        }
        catch (Exception e)
        {
            _log($"Status subscriber failed: {e.Message}");
        }
    }

    private sealed class DeviceMixer(WasapiSessionSource source, MixerCore core)
    {
        public WasapiSessionSource Source { get; } = source;
        public MixerCore Core { get; } = core;
        public MixerSnapshot Last { get; set; } = MixerSnapshot.Empty;
    }
}

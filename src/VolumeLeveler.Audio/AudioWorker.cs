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
    private WasapiSessionSource? _source;
    private MixerCore? _core;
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
            bool deviceChanged = !string.Equals(settings.DeviceId, _settings.DeviceId, StringComparison.Ordinal);
            _settings = settings;
            if (deviceChanged) OpenDevice();
            else _core?.ApplySettings(settings);
        });
    }

    public void SetManualVolume(string appKey, float volume) => Enqueue(() => _core?.SetManualVolume(appKey, volume));

    public void SetMuted(string appKey, bool muted) => Enqueue(() => _core?.SetMuted(appKey, muted));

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
                        _deviceList = _devices.GetDevices();
                        OpenDevice();
                    }

                    RunCommands();

                    if (_devices is not null)
                    {
                        bool defaultChanged = _devices.ConsumeDefaultChanged();
                        bool devicesChanged = _devices.ConsumeDevicesChanged();
                        if (devicesChanged || defaultChanged) _deviceList = _devices.GetDevices();

                        // Also "following the default" while the chosen device is missing and we fell back to it.
                        bool followsDefault = _settings.DeviceId is null || _source is null || _source.DeviceId != _settings.DeviceId;
                        bool sourceDead = false;
                        if (tickStart - lastDeviceCheck >= DeviceCheckInterval)
                        {
                            lastDeviceCheck = tickStart;
                            sourceDead = _source is null || !_source.IsDeviceActive();
                        }

                        bool wrongDevice = _source is not null && _settings.DeviceId is { } wanted && wanted != _source.DeviceId
                                           && _deviceList.Any(d => d.Id == wanted);
                        if ((defaultChanged && followsDefault) || sourceDead || wrongDevice || (devicesChanged && _source is not null && !_source.IsDeviceActive()))
                        {
                            OpenDevice();
                        }

                        if (_source?.ConsumeSessionCreated() == true) _core?.RequestRefresh();
                    }

                    var snapshot = _core?.Tick(clock.Elapsed.TotalSeconds) ?? MixerSnapshot.Empty;
                    Publish(snapshot);
                    interval = TickPolicy.IntervalFor(snapshot, _windowVisible);
                }
                catch (Exception e)
                {
                    // Something unexpected (e.g. the audio service restarted). Tear everything down
                    // and rebuild after a short pause instead of crashing the app.
                    _log($"Audio worker error: {e}");
                    _error = Strings.Get("Audio_ErrorRetrying");
                    CloseDevice(restore: true);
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
            CloseDevice(restore: true);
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

    private void OpenDevice()
    {
        CloseDevice(restore: true);
        if (_devices is null) return;
        _source = _devices.Open(_settings.DeviceId, SafeWake);
        if (_source is null)
        {
            _error = Strings.Get("Audio_ErrorNoDevice");
            return;
        }
        _error = _settings.DeviceId is { } wanted && wanted != _source.DeviceId
            ? Strings.Get("Audio_ErrorDeviceMissing")
            : null;
        _core = new MixerCore(_source, _settings, _journal, _log);
        _log($"Opened output device '{_source.DeviceName}'.");
    }

    private void CloseDevice(bool restore)
    {
        try
        {
            if (restore) _core?.ReleaseAll();
            _core?.Dispose();
        }
        catch (Exception e)
        {
            _log($"Restoring volumes failed: {e.Message}");
        }
        _core = null;
        try { _source?.Dispose(); } catch (Exception e) { _log($"Releasing device failed: {e.Message}"); }
        _source = null;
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
            handler(new AudioStatus(snapshot, _deviceList, _source?.DeviceId, _source?.DeviceName, _error));
        }
        catch (Exception e)
        {
            _log($"Status subscriber failed: {e.Message}");
        }
    }
}

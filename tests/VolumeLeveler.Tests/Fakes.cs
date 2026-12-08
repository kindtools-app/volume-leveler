using VolumeLeveler.Core.Mixer;

namespace VolumeLeveler.Tests;

/// <summary>State of a simulated audio session (what WASAPI would hold).</summary>
public sealed class FakeSessionState
{
    public FakeSessionState(string instanceId, string? exePath, int pid = 100)
    {
        InstanceId = instanceId;
        ExecutablePath = exePath;
        ProcessId = pid;
    }

    public string InstanceId { get; }
    public string? ExecutablePath { get; set; }
    public string? ProcessName { get; set; }
    public int ProcessId { get; }
    public bool IsSystemSounds { get; init; }
    public string DisplayName { get; set; } = "App";
    public float Peak { get; set; }
    public float Volume { get; set; } = 1f;
    public bool Muted { get; set; }
    public SessionState State { get; set; } = SessionState.Active;
    public bool ProcessAlive { get; set; } = true;

    /// <summary>When set, every call on any handle of this session throws (session/device died).</summary>
    public Exception? Failure { get; set; }

    public List<float> Writes { get; } = [];

    /// <summary>Runs before a volume write is applied (lets tests observe ordering).</summary>
    public Action<float>? BeforeWrite { get; set; }
}

/// <summary>A handle to a session, like one WASAPI COM reference. Disposal is tracked.</summary>
public sealed class FakeSessionHandle(FakeSessionState state, FakeSessionSource source) : IAudioSession
{
    public FakeSessionState State { get; } = state;
    public bool IsDisposed { get; private set; }

    public string InstanceId => Guard().InstanceId;
    public int ProcessId => Guard().ProcessId;
    public bool IsSystemSounds => Guard().IsSystemSounds;
    public string? ExecutablePath => Guard().ExecutablePath;
    public string? ProcessName => Guard().ProcessName;
    public string DisplayName => Guard().DisplayName;

    public float GetPeak() => Guard().Peak;
    public float GetVolume() => Guard().Volume;

    public void SetVolume(float volume)
    {
        var s = Guard();
        s.BeforeWrite?.Invoke(volume);
        s.Volume = volume;
        s.Writes.Add(volume);
    }

    public bool GetMute() => Guard().Muted;
    public void SetMute(bool mute) => Guard().Muted = mute;
    public SessionState GetState() => Guard().State;
    public bool IsProcessAlive() => Guard().ProcessAlive;

    public void Dispose()
    {
        if (IsDisposed) throw new InvalidOperationException("Handle disposed twice.");
        IsDisposed = true;
        source.OnDisposed(this);
    }

    private FakeSessionState Guard()
    {
        if (IsDisposed) throw new ObjectDisposedException("handle");
        if (State.Failure is { } f) throw f;
        return State;
    }
}

/// <summary>
/// A simulated device. Like WASAPI, every enumeration returns NEW handles that the caller owns,
/// so leaks (handles never disposed) can be counted.
/// </summary>
public sealed class FakeSessionSource(string deviceId = "device-1") : IAudioSessionSource
{
    private readonly List<FakeSessionHandle> _live = [];

    public string DeviceId { get; } = deviceId;
    public bool MeterIncludesSessionVolume { get; set; }
    public List<FakeSessionState> Sessions { get; } = [];
    public Exception? EnumerationFailure { get; set; }
    public int EnumerationCount { get; private set; }

    /// <summary>Handles handed out and not yet disposed.</summary>
    public int LiveHandles => _live.Count;

    public FakeSessionState Add(string instanceId, string? exePath, float peak = 0.5f, float volume = 1f, int pid = 100)
    {
        var s = new FakeSessionState(instanceId, exePath, pid) { Peak = peak, Volume = volume, DisplayName = Path.GetFileNameWithoutExtension(exePath ?? "app") };
        Sessions.Add(s);
        return s;
    }

    public IReadOnlyList<IAudioSession> GetSessions()
    {
        EnumerationCount++;
        if (EnumerationFailure is { } f) throw f;
        var list = new List<IAudioSession>();
        foreach (var s in Sessions)
        {
            var h = new FakeSessionHandle(s, this);
            _live.Add(h);
            list.Add(h);
        }
        return list;
    }

    internal void OnDisposed(FakeSessionHandle h) => _live.Remove(h);
}

/// <summary>Deterministic clock that drives MixerCore.Tick.</summary>
public sealed class FakeClock
{
    public double Now { get; private set; }

    public double Advance(double seconds)
    {
        Now += seconds;
        return Now;
    }
}

namespace VolumeLeveler.Core.Mixer;

public enum SessionState
{
    Inactive = 0,
    Active = 1,
    Expired = 2,
}

/// <summary>
/// One audio session (an app's stream on one device). Implemented over WASAPI in the Audio
/// project and by fakes in tests. Any member may throw when the session or device died; the
/// mixer treats an exception as "session gone".
/// <para>Implementations are used from a single thread (the audio worker).</para>
/// </summary>
public interface IAudioSession : IDisposable
{
    /// <summary>Unique per session instance (WASAPI session instance identifier).</summary>
    string InstanceId { get; }

    int ProcessId { get; }

    bool IsSystemSounds { get; }

    /// <summary>Full path of the process image, or null if it could not be determined.</summary>
    string? ExecutablePath { get; }

    /// <summary>Process name (without extension), used when the path is unavailable.</summary>
    string? ProcessName { get; }

    /// <summary>Best human-readable name for the app.</summary>
    string DisplayName { get; }

    /// <summary>Peak amplitude (0..1) from the session's meter.</summary>
    float GetPeak();

    float GetVolume();

    void SetVolume(float volume);

    bool GetMute();

    void SetMute(bool mute);

    SessionState GetState();

    /// <summary>False once the owning process has exited (system sounds: always true).</summary>
    bool IsProcessAlive();
}

/// <summary>Provides the sessions of one output device.</summary>
public interface IAudioSessionSource
{
    /// <summary>Endpoint id of the device the sessions belong to.</summary>
    string DeviceId { get; }

    /// <summary>
    /// True when the session meter reports the level AFTER the session volume was applied. The
    /// mixer then divides the meter reading by the volume to recover the app's own level.
    /// </summary>
    bool MeterIncludesSessionVolume { get; }

    /// <summary>
    /// Enumerates current sessions. The caller owns every returned handle and must dispose the
    /// ones it does not keep.
    /// </summary>
    IReadOnlyList<IAudioSession> GetSessions();
}

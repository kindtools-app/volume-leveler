using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using VolumeLeveler.Audio.Interop;
using VolumeLeveler.Core.Localization;
using VolumeLeveler.Core.Mixer;

namespace VolumeLeveler.Audio;

/// <summary>
/// One WASAPI audio session. Owns exactly one reference on the session's runtime callable wrapper
/// and releases it deterministically in <see cref="Dispose"/>. Must be used on the MTA thread that
/// created it (the audio worker).
/// </summary>
internal sealed class WasapiSession : IAudioSession
{
    /// <summary>Event context passed with our volume changes (identifies them in notifications).</summary>
    private static Guid s_eventContext = new("6F1C1B7A-2B8E-4B53-9C1E-6B0B8D0A5E11");

    private IAudioSessionControl2? _control;
    private readonly ISimpleAudioVolume _volume;
    private readonly IAudioMeterInformation _meter;
    private readonly Func<int, string?> _pathResolver;
    private SafeProcessHandle? _process;
    private bool _processOpened, _pathResolved, _nameResolved, _processNameResolved;
    private string? _exePath, _processName, _displayName;

    private WasapiSession(IAudioSessionControl2 control, string instanceId, int pid, bool isSystem, Func<int, string?> pathResolver)
    {
        _control = control;
        // Casting a COM object performs QueryInterface; the same RCW is returned, so a single
        // ReleaseComObject in Dispose releases everything.
        _volume = (ISimpleAudioVolume)control;
        _meter = (IAudioMeterInformation)control;
        InstanceId = instanceId;
        ProcessId = pid;
        IsSystemSounds = isSystem;
        _pathResolver = pathResolver;
    }

    public string InstanceId { get; }
    public int ProcessId { get; }
    public bool IsSystemSounds { get; }

    // The descriptive members below are resolved lazily: the mixer re-enumerates sessions every
    // second and only needs them for sessions it has not seen before.

    public string? ExecutablePath
    {
        get
        {
            if (!_pathResolved)
            {
                _exePath = IsSystemSounds ? null : _pathResolver(ProcessId);
                _pathResolved = true;
            }
            return _exePath;
        }
    }

    public string? ProcessName
    {
        get
        {
            if (!_processNameResolved)
            {
                _processName = IsSystemSounds ? null
                    : ExecutablePath is { } path ? Path.GetFileNameWithoutExtension(path)
                    : ProcessInfo.TryGetProcessName(ProcessId);
                _processNameResolved = true;
            }
            return _processName;
        }
    }

    public string DisplayName
    {
        get
        {
            if (!_nameResolved)
            {
                _displayName = ResolveDisplayName();
                _nameResolved = true;
            }
            return _displayName!;
        }
    }

    /// <summary>
    /// Wraps a session control. Takes ownership of <paramref name="control"/> (releases it on failure).
    /// Returns null if the session is unusable.
    /// </summary>
    internal static WasapiSession? TryCreate(IAudioSessionControl2 control, Func<int, string?> pathResolver)
    {
        try
        {
            Check(control.GetSessionInstanceIdentifier(out IntPtr idPtr));
            string? id = ProcessInfo.TakeCoTaskString(idPtr);
            if (id is null)
            {
                ReleaseQuietly(control);
                return null;
            }

            // AUDCLNT_S_NO_SINGLE_PROCESS (a success code) is returned for cross-process sessions;
            // the pid is still the creator's.
            Check(control.GetProcessId(out uint pid));
            bool isSystem = control.IsSystemSoundsSession() == CoreAudioConstants.S_OK;
            return new WasapiSession(control, id, (int)pid, isSystem, pathResolver);
        }
        catch (Exception e) when (e is COMException or InvalidCastException or InvalidComObjectException)
        {
            ReleaseQuietly(control);
            return null;
        }
    }

    public float GetPeak()
    {
        Check(Meter.GetPeakValue(out float peak));
        return peak;
    }

    public float GetVolume()
    {
        Check(Volume.GetMasterVolume(out float level));
        return level;
    }

    public void SetVolume(float volume)
    {
        Check(Volume.SetMasterVolume(Math.Clamp(volume, 0f, 1f), ref s_eventContext));
    }

    public bool GetMute()
    {
        Check(Volume.GetMute(out bool mute));
        return mute;
    }

    public void SetMute(bool mute)
    {
        Check(Volume.SetMute(mute, ref s_eventContext));
    }

    public SessionState GetState()
    {
        Check(Control.GetState(out AudioSessionState state));
        return (SessionState)state;
    }

    public bool IsProcessAlive()
    {
        if (IsSystemSounds) return true;
        if (!_processOpened)
        {
            _process = ProcessInfo.TryOpenForLiveness(ProcessId);
            _processOpened = true;
        }
        if (_process is null) return true; // cannot tell; assume alive
        return ProcessInfo.IsAlive(_process);
    }

    public void Dispose()
    {
        var c = Interlocked.Exchange(ref _control, null);
        if (c is null) return;
        ReleaseQuietly(c);
        _process?.Dispose();
    }

    private string ResolveDisplayName()
    {
        string? sessionName = null;
        try
        {
            if (Control.GetDisplayName(out IntPtr namePtr) >= 0)
                sessionName = ProcessInfo.ResolveIndirectString(ProcessInfo.TakeCoTaskString(namePtr), IsSystemSounds ? null : ExecutablePath);
        }
        catch (COMException)
        {
        }

        if (IsSystemSounds) return sessionName ?? Strings.Get("App_SystemSounds");
        return sessionName
               ?? (ExecutablePath is { } p ? ProcessInfo.FriendlyNameForExecutable(p) : null)
               ?? ProcessName
               ?? Strings.Format("App_UnknownProcess", ProcessId);
    }

    private IAudioSessionControl2 Control => _control ?? throw new ObjectDisposedException(nameof(WasapiSession));

    private ISimpleAudioVolume Volume => _control is null ? throw new ObjectDisposedException(nameof(WasapiSession)) : _volume;

    private IAudioMeterInformation Meter => _control is null ? throw new ObjectDisposedException(nameof(WasapiSession)) : _meter;

    private static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    internal static void ReleaseQuietly(object? comObject)
    {
        if (comObject is null || !Marshal.IsComObject(comObject)) return;
        try { Marshal.ReleaseComObject(comObject); }
        catch (Exception e) when (e is InvalidComObjectException or ArgumentException) { }
    }
}

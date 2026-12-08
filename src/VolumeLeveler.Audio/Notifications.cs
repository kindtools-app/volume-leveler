using System.Runtime.InteropServices;
using VolumeLeveler.Audio.Interop;

namespace VolumeLeveler.Audio;

/// <summary>
/// Receives device notifications on arbitrary system threads. It must never call back into
/// Core Audio from a callback (that can deadlock), so it only raises flags that the audio worker
/// consumes on its own thread.
/// </summary>
[ComVisible(true)]
internal sealed class DeviceNotificationClient : IMMNotificationClient
{
    private int _devicesChanged;
    private int _defaultChanged;
    private readonly Action _wake;

    public DeviceNotificationClient(Action wake) => _wake = wake;

    public bool ConsumeDevicesChanged() => Interlocked.Exchange(ref _devicesChanged, 0) != 0;

    public bool ConsumeDefaultChanged() => Interlocked.Exchange(ref _defaultChanged, 0) != 0;

    public int OnDeviceStateChanged(string deviceId, uint newState) => SignalDevices();

    public int OnDeviceAdded(string deviceId) => SignalDevices();

    public int OnDeviceRemoved(string deviceId) => SignalDevices();

    public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId)
    {
        if (flow == EDataFlow.eRender && role == ERole.eConsole)
        {
            Interlocked.Exchange(ref _defaultChanged, 1);
            return SignalDevices();
        }
        return CoreAudioConstants.S_OK;
    }

    public int OnPropertyValueChanged(string deviceId, PropertyKey key)
    {
        // Friendly-name changes (renaming a device) refresh the device list.
        if (key.fmtid == CoreAudioConstants.PKEY_Device_FriendlyName.fmtid && key.pid == CoreAudioConstants.PKEY_Device_FriendlyName.pid)
            return SignalDevices();
        return CoreAudioConstants.S_OK;
    }

    private int SignalDevices()
    {
        Interlocked.Exchange(ref _devicesChanged, 1);
        try { _wake(); } catch (ObjectDisposedException) { }
        return CoreAudioConstants.S_OK;
    }
}

/// <summary>Flags that a new session was created on the device. Same threading rules as above.</summary>
[ComVisible(true)]
internal sealed class SessionNotificationClient : IAudioSessionNotification
{
    private int _created;
    private readonly Action _wake;

    public SessionNotificationClient(Action wake) => _wake = wake;

    public bool ConsumeCreated() => Interlocked.Exchange(ref _created, 0) != 0;

    public int OnSessionCreated(object newSession)
    {
        // We re-enumerate on the worker thread instead of using this object; drop our reference.
        WasapiSession.ReleaseQuietly(newSession);
        Interlocked.Exchange(ref _created, 1);
        try { _wake(); } catch (ObjectDisposedException) { }
        return CoreAudioConstants.S_OK;
    }
}

using System.Runtime.InteropServices;
using VolumeLeveler.Audio.Interop;
using VolumeLeveler.Core.Mixer;

namespace VolumeLeveler.Audio;

/// <summary>An output device as shown in the device picker.</summary>
public sealed record AudioDeviceInfo(string Id, string Name, bool IsDefault);

/// <summary>
/// Owns the MMDeviceEnumerator and device notifications. Create, use and dispose on the audio
/// worker's MTA thread only.
/// </summary>
internal sealed class WasapiDeviceManager : IDisposable
{
    private IMMDeviceEnumerator? _enumerator;
    private readonly DeviceNotificationClient _client;
    private bool _registered;

    public WasapiDeviceManager(Action wake)
    {
        var type = Type.GetTypeFromCLSID(CoreAudioConstants.CLSID_MMDeviceEnumerator, throwOnError: true)!;
        _enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
        _client = new DeviceNotificationClient(wake);
        _registered = _enumerator.RegisterEndpointNotificationCallback(_client) >= 0;
    }

    public bool ConsumeDevicesChanged() => _client.ConsumeDevicesChanged();

    public bool ConsumeDefaultChanged() => _client.ConsumeDefaultChanged();

    public string? GetDefaultDeviceId()
    {
        if (Enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out var device) < 0 || device is null)
            return null;
        try
        {
            return device.GetId(out string id) >= 0 ? id : null;
        }
        finally
        {
            WasapiSession.ReleaseQuietly(device);
        }
    }

    public IReadOnlyList<AudioDeviceInfo> GetDevices()
    {
        var result = new List<AudioDeviceInfo>();
        string? defaultId = GetDefaultDeviceId();
        if (Enumerator.EnumAudioEndpoints(EDataFlow.eRender, CoreAudioConstants.DEVICE_STATE_ACTIVE, out var collection) < 0 || collection is null)
            return result;
        try
        {
            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out var device) < 0 || device is null) continue;
                try
                {
                    if (device.GetId(out string id) < 0) continue;
                    result.Add(new AudioDeviceInfo(id, GetFriendlyName(device) ?? "Unknown device", id == defaultId));
                }
                finally
                {
                    WasapiSession.ReleaseQuietly(device);
                }
            }
        }
        finally
        {
            WasapiSession.ReleaseQuietly(collection);
        }
        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        return result;
    }

    /// <summary>
    /// Opens the requested device, or the default output device when <paramref name="deviceId"/>
    /// is null or no longer available. Returns null when there is no output device at all.
    /// </summary>
    public WasapiSessionSource? Open(string? deviceId, Action wake)
    {
        IMMDevice? device = null;
        if (!string.IsNullOrEmpty(deviceId) && Enumerator.GetDevice(deviceId, out var d) >= 0 && d is not null)
        {
            if (d.GetState(out uint state) >= 0 && state == CoreAudioConstants.DEVICE_STATE_ACTIVE) device = d;
            else WasapiSession.ReleaseQuietly(d);
        }
        if (device is not null)
        {
            // Create takes ownership of the device. If the chosen device cannot be activated, fall
            // back to the default device rather than having no device at all.
            var chosen = WasapiSessionSource.Create(device, wake);
            if (chosen is not null) return chosen;
        }
        if (Enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, out var def) < 0 || def is null)
            return null;
        return WasapiSessionSource.Create(def, wake);
    }

    /// <summary>Opens exactly this device if it is active (no fallback); null otherwise.</summary>
    public WasapiSessionSource? OpenExact(string deviceId, Action wake)
    {
        if (Enumerator.GetDevice(deviceId, out var d) < 0 || d is null) return null;
        if (d.GetState(out uint state) >= 0 && state == CoreAudioConstants.DEVICE_STATE_ACTIVE)
            return WasapiSessionSource.Create(d, wake); // takes ownership
        WasapiSession.ReleaseQuietly(d);
        return null;
    }

    internal static string? GetFriendlyName(IMMDevice device)
    {
        if (device.OpenPropertyStore(CoreAudioConstants.STGM_READ, out var store) < 0 || store is null) return null;
        try
        {
            var key = CoreAudioConstants.PKEY_Device_FriendlyName;
            if (store.GetValue(ref key, out var pv) < 0) return null;
            try
            {
                return pv.vt == PropVariant.VT_LPWSTR && pv.p != IntPtr.Zero ? Marshal.PtrToStringUni(pv.p) : null;
            }
            finally
            {
                _ = NativeMethods.PropVariantClear(ref pv);
            }
        }
        finally
        {
            WasapiSession.ReleaseQuietly(store);
        }
    }

    private IMMDeviceEnumerator Enumerator => _enumerator ?? throw new ObjectDisposedException(nameof(WasapiDeviceManager));

    public void Dispose()
    {
        var e = _enumerator;
        if (e is null) return;
        _enumerator = null;
        if (_registered)
        {
            try { e.UnregisterEndpointNotificationCallback(_client); } catch (COMException) { }
            _registered = false;
        }
        WasapiSession.ReleaseQuietly(e);
    }
}

/// <summary>Sessions of one output device (WASAPI IAudioSessionManager2). MTA worker thread only.</summary>
internal sealed class WasapiSessionSource : IAudioSessionSource, IDisposable
{
    private IMMDevice? _device;
    private IAudioSessionManager2? _manager;
    private readonly SessionNotificationClient _notifications;
    private bool _registered;

    private WasapiSessionSource(IMMDevice device, IAudioSessionManager2 manager, string id, string name, Action wake)
    {
        _device = device;
        _manager = manager;
        DeviceId = id;
        DeviceName = name;
        _notifications = new SessionNotificationClient(wake);
        _registered = manager.RegisterSessionNotification(_notifications) >= 0;
    }

    public string DeviceId { get; }

    public string DeviceName { get; }

    /// <summary>
    /// Session meters report the stream level before the session volume is applied (measured on
    /// Windows 10/11: the meter of an app at 10% volume reads the same as at 100%).
    /// </summary>
    public bool MeterIncludesSessionVolume => false;

    /// <summary>Takes ownership of <paramref name="device"/>.</summary>
    public static WasapiSessionSource? Create(IMMDevice device, Action wake)
    {
        try
        {
            Marshal.ThrowExceptionForHR(device.GetId(out string id));
            string name = WasapiDeviceManager.GetFriendlyName(device) ?? "Output device";
            var iid = CoreAudioConstants.IID_IAudioSessionManager2;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, CoreAudioConstants.CLSCTX_ALL, IntPtr.Zero, out object obj));
            return new WasapiSessionSource(device, (IAudioSessionManager2)obj, id, name, wake);
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            WasapiSession.ReleaseQuietly(device);
            return null;
        }
    }

    public bool ConsumeSessionCreated() => _notifications.ConsumeCreated();

    /// <summary>False once the device was unplugged or disabled.</summary>
    public bool IsDeviceActive()
    {
        var d = _device;
        if (d is null) return false;
        try
        {
            return d.GetState(out uint state) >= 0 && state == CoreAudioConstants.DEVICE_STATE_ACTIVE;
        }
        catch (COMException)
        {
            return false;
        }
    }

    public IReadOnlyList<IAudioSession> GetSessions()
    {
        var manager = _manager ?? throw new ObjectDisposedException(nameof(WasapiSessionSource));
        Marshal.ThrowExceptionForHR(manager.GetSessionEnumerator(out var enumerator));
        var result = new List<IAudioSession>();
        try
        {
            Marshal.ThrowExceptionForHR(enumerator.GetCount(out int count));
            for (int i = 0; i < count; i++)
            {
                if (enumerator.GetSession(i, out var control) < 0 || control is null) continue;
                var session = WasapiSession.TryCreate(control, ProcessInfo.TryGetExecutablePath);
                if (session is not null) result.Add(session);
            }
        }
        catch
        {
            foreach (var s in result) s.Dispose();
            throw;
        }
        finally
        {
            WasapiSession.ReleaseQuietly(enumerator);
        }
        return result;
    }

    public void Dispose()
    {
        var m = _manager;
        if (m is null) return;
        _manager = null;
        if (_registered)
        {
            try { m.UnregisterSessionNotification(_notifications); } catch (COMException) { }
            _registered = false;
        }
        WasapiSession.ReleaseQuietly(m);
        WasapiSession.ReleaseQuietly(_device);
        _device = null;
    }
}

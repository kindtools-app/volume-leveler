namespace VolumeLeveler.Services;

/// <summary>
/// Ensures only one leveler runs per user session (two instances would fight over volumes).
/// A second launch signals the first one to show its window (or, with <c>--exit</c>, to quit)
/// and exits itself.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const string Id = "VolumeLeveler-5B0C8E61-0F2D-4E0A-9C55-93A4C3D1F7E2";
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private readonly EventWaitHandle _exitEvent;
    private readonly List<RegisteredWaitHandle> _registrations = [];
    private readonly bool _owned;

    /// <param name="suffix">Keeps a <c>--demo</c> instance apart from the normal one.</param>
    public SingleInstance(string suffix = "")
    {
        string id = @"Local\" + Id + suffix;
        _mutex = new Mutex(initiallyOwned: true, id, out _owned);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, id + "-show");
        _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, id + "-exit");
    }

    /// <summary>True if this process is the first instance.</summary>
    public bool IsFirstInstance => _owned;

    /// <summary>Asks the running instance to show its window.</summary>
    public void SignalShow() => _showEvent.Set();

    /// <summary>Asks the running instance to restore volumes and quit.</summary>
    public void SignalExit() => _exitEvent.Set();

    /// <summary>Callbacks run on a thread-pool thread whenever another launch asks.</summary>
    public void Listen(Action onShowRequested, Action onExitRequested)
    {
        _registrations.Add(ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => onShowRequested(), null, Timeout.Infinite, executeOnlyOnce: false));
        _registrations.Add(ThreadPool.RegisterWaitForSingleObject(_exitEvent, (_, _) => onExitRequested(), null, Timeout.Infinite, executeOnlyOnce: true));
    }

    public void Dispose()
    {
        foreach (var r in _registrations) r.Unregister(null);
        _registrations.Clear();
        _showEvent.Dispose();
        _exitEvent.Dispose();
        if (_owned)
        {
            try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        }
        _mutex.Dispose();
    }
}

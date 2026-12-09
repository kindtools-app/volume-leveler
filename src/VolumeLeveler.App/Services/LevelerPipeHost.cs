using Kindtools.Common.Interop;
using Kindtools.Common.Windows;
using VolumeLeveler.Audio;
using VolumeLeveler.Core.Interop;
using VolumeLeveler.Core.Model;

namespace VolumeLeveler.Services;

/// <summary>
/// Shares the Leveler's status, read-only, with other Kindtools apps of the same user in the same Windows session
/// (Quick Pair's "Apps" section). Nothing can be changed through it; the only other command shows the window. Turned on and off in Settings.
/// </summary>
internal sealed class LevelerPipeHost : IAsyncDisposable
{
    /// <summary>At most 4 status messages per second, and only when something visible changed.</summary>
    private static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(250);

    private readonly Action<string> _log;
    private readonly Action _showWindow;
    private readonly Lock _lock = new();
    private PipeServer? _server;
    private LevelerStatus _current = new(false, null, []);
    private LevelerStatus? _sent;
    private DateTime _lastSent;
    private int _sending;

    /// <param name="showWindow">Brings the main window to the front; called on a pool thread.</param>
    public LevelerPipeHost(Action<string> log, Action showWindow)
    {
        _log = log;
        _showWindow = showWindow;
    }

    public bool IsRunning => _server is not null;

    public void Start(string version)
    {
        if (_server is not null) return;
        var commands = new Dictionary<string, PipeCommandHandler>
        {
            [LevelerPipe.GetStatus] = (_, _) => Task.FromResult<object?>(Current),
            [LevelerPipe.ShowWindow] = (_, _) =>
            {
                _showWindow();
                return Task.FromResult<object?>(null);
            },
        };
        _server = new PipeServer(
            SecurePipes.NameFor(LevelerPipe.App),
            new HelloData(LevelerPipe.App, version, PipeFraming.ProtocolVersion),
            commands,
            [LevelerPipe.StatusChanged],
            SecurePipes.CreateServerStream,
            _log);
        _server.ClientConnected += hello => _log($"Kindtools app connected: {DisplayNames.Clean(hello.App)} {DisplayNames.Clean(hello.Version)}");
        _server.Start();
    }

    public async Task StopAsync()
    {
        var server = _server;
        _server = null;
        if (server is not null) await server.DisposeAsync().ConfigureAwait(false);
    }

    private LevelerStatus Current
    {
        get { lock (_lock) return _current; }
    }

    /// <summary>Called on the audio worker thread after every tick.</summary>
    public void OnWorkerStatus(AudioStatus status)
    {
        var server = _server;
        if (server is null) return;
        var next = LevelerStatusBuilder.Build(status.Mixer, status.DeviceName is null ? null : DisplayNames.Clean(status.DeviceName));
        lock (_lock)
        {
            _current = next;
            if (LevelerStatusBuilder.AreSame(next, _sent) || DateTime.UtcNow - _lastSent < MinInterval || server.ClientCount == 0) return;
            if (Interlocked.Exchange(ref _sending, 1) != 0) return; // the previous message is still on its way
            _sent = next;
            _lastSent = DateTime.UtcNow;
        }

        _ = Task.Run(async () =>
        {
            try { await server.BroadcastAsync(LevelerPipe.StatusChanged, next).ConfigureAwait(false); }
            catch (ObjectDisposedException) { }
            finally { Volatile.Write(ref _sending, 0); }
        });
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}

using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VolumeLeveler.Audio;
using VolumeLeveler.Core.Mixer;
using VolumeLeveler.Core.Model;

namespace VolumeLeveler.Services;

/// <summary>
/// <c>--demo</c>: made-up apps with moving meters for screenshots and the Store listing. Touches no real audio session,
/// no startup entry and no settings file.
/// </summary>
internal sealed class DemoMixer : IMixerController, IDisposable
{
    private sealed record DemoApp(string Name, string Path, string Glyph, Color Color, double LevelDb, double GainDb, double Speed, bool Active = true)
    {
        public float Volume { get; set; } = 0.8f;
        public bool Muted { get; set; }
    }

    private static readonly AudioDeviceInfo[] Devices =
    [
        new("demo-speakers", "Speakers (Studio Audio)", true),
        new("demo-headphones", "Headphones (USB Audio)", false),
    ];

    private readonly List<DemoApp> _apps =
    [
        new("Music Player", @"C:\Demo\Music Player.exe", "\uE8D6", Color.FromRgb(0x8E, 0x44, 0xEF), -14, -4.5, 1.3),
        new("Web Browser", @"C:\Demo\Web Browser.exe", "\uE774", Color.FromRgb(0x00, 0x78, 0xD4), -7, -11.0, 0.9),
        new("Voice Chat", @"C:\Demo\Voice Chat.exe", "\uE720", Color.FromRgb(0x10, 0x89, 0x3E), -23, 0.0, 2.6),
        new("Racing Game", @"C:\Demo\Racing Game.exe", "\uE7FC", Color.FromRgb(0xD1, 0x34, 0x38), -5, -12.5, 0.6),
        new("Video Player", @"C:\Demo\Video Player.exe", "\uE714", Color.FromRgb(0xCA, 0x50, 0x10), -30, -2.0, 1.0, Active: false),
    ];

    private readonly DispatcherTimer _timer;
    private readonly DateTime _start = DateTime.UtcNow;
    private AppSettings _settings;

    public DemoMixer(AppSettings settings, Action<AudioStatus> publish)
    {
        _settings = settings with
        {
            Rules = [new AppRule { AppKey = @"C:\Demo\Voice Chat.exe", DisplayName = "Voice Chat", Mode = Core.Leveling.LevelingMode.VoiceChat }],
        };
        _apps[2].Volume = 0.9f;
        _apps[3].Volume = 0.65f;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += (_, _) => publish(Snapshot());
        _timer.Start();
    }

    /// <summary>The demo's own rules (the voice chat app uses voice mode), for the view-model to start from.</summary>
    public AppSettings Settings => _settings;

    public void SetManualVolume(string appKey, float volume)
    {
        if (Find(appKey) is { } app) app.Volume = volume;
    }

    public void SetMuted(string appKey, bool muted)
    {
        if (Find(appKey) is { } app) app.Muted = muted;
    }

    public void UpdateSettings(AppSettings settings) => _settings = settings;

    public void Dispose() => _timer.Stop();

    /// <summary>Icon of a made-up app: a colored rounded square with a Fluent glyph.</summary>
    public ImageSource? IconFor(string path)
    {
        var app = Find(path);
        if (app is null) return null;
        const int Size = 64;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(app.Color), null, new Rect(0, 0, Size, Size), 14, 14);
            var text = new FormattedText(app.Glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe Fluent Icons, Segoe MDL2 Assets"), 34, Brushes.White, 1.0);
            dc.DrawText(text, new Point((Size - text.Width) / 2, (Size - text.Height) / 2));
        }

        var bitmap = new RenderTargetBitmap(Size, Size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private DemoApp? Find(string key) => _apps.FirstOrDefault(a => AppKeys.Comparer.Equals(a.Path, key));

    private AudioStatus Snapshot()
    {
        double t = (DateTime.UtcNow - _start).TotalSeconds;
        var deviceId = _settings.DeviceId ?? Devices[0].Id;
        var apps = new List<AppSnapshot>();
        int i = 0;
        foreach (var app in _apps)
        {
            i++;
            var rule = _settings.RuleFor(app.Path, app.Name);
            if (rule.Excluded) continue;
            bool leveling = _settings.LevelingEnabled && rule.LevelingEnabled;
            // A wobbling level with short dips, different for every app.
            double wobble = 4 * Math.Sin(t * app.Speed + i) + 2 * Math.Sin(t * app.Speed * 3.7 + 2 * i);
            double input = app.Active ? Math.Min(-1, app.LevelDb + wobble) : -90;
            double gain = leveling && app.Active ? app.GainDb + 0.6 * Math.Sin(t * 0.4 + i) : 0;
            double volumeDb = 20 * Math.Log10(Math.Max(0.001, app.Volume));
            double output = app.Muted || !app.Active ? -90 : input + gain + volumeDb;
            float applied = (float)(app.Volume * Math.Pow(10, gain / 20));
            apps.Add(new AppSnapshot(
                app.Path, app.Name, app.Path, IsSystemSounds: false, SessionCount: 1, app.Active,
                app.Volume, applied, app.Muted, input, output, app.Active ? input : null, gain, leveling, IsGated: false, rule));
        }

        apps.Add(new AppSnapshot(
            AppKeys.SystemSounds, "System sounds", null, IsSystemSounds: true, SessionCount: 1, IsActive: false,
            1f, 1f, false, -90, -90, null, 0, _settings.LevelingEnabled && _settings.RuleFor(AppKeys.SystemSounds).LevelingEnabled, IsGated: true, _settings.RuleFor(AppKeys.SystemSounds, "System sounds")));
        var name = Devices.FirstOrDefault(d => d.Id == deviceId)?.Name;
        return new AudioStatus(new MixerSnapshot(deviceId, _settings.LevelingEnabled, apps), Devices, deviceId, name, Error: null);
    }
}

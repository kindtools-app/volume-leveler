using Kindtools.Common;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VolumeLeveler.Audio;
using VolumeLeveler.Core.Leveling;
using VolumeLeveler.Core.Localization;
using VolumeLeveler.Core.Mixer;
using VolumeLeveler.Core.Model;
using VolumeLeveler.Core.Persistence;
using VolumeLeveler.Services;

namespace VolumeLeveler.ViewModels;

public sealed record DeviceOption(string? Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>An entry of a settings drop-down (theme, language).</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1716", Justification = "C# only; never used from VB.")]
public sealed record Option<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public sealed class ExcludedAppViewModel(string key, string name, IRelayCommand<string> include)
{
    public string Key { get; } = key;
    public string Name { get; } = name;
    public string FileName { get; } = AppKeys.FileNameOf(key);
    public IRelayCommand<string> IncludeCommand { get; } = include;
}

/// <summary>
/// Main window state. Lives on the UI thread; receives worker status through
/// <see cref="OnWorkerStatus"/>, which is safe to call from any thread.
/// </summary>
public sealed partial class MainViewModel : ObservableObject
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan NoticeDuration = TimeSpan.FromSeconds(10);

    private readonly SettingsStore? _store;
    private readonly IStartupRegistration _startup;
    private readonly IconCache _icons;
    private readonly Action<string> _log;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _noticeTimer;
    private string? _notice;
    private string? _audioError;
    private readonly Dictionary<string, AppItemViewModel> _items = new(AppKeys.Comparer);
    private AppSettings _settings;
    private AudioStatus? _pendingStatus;
    private MixerSnapshot? _lastMixer;
    private int _applyScheduled;
    private DateTime _lastApply = DateTime.UtcNow;
    private bool _updatingDevices;
    private bool _buildingOptions;
    private IReadOnlyList<AudioDeviceInfo> _lastDevices = [];

    /// <param name="store">Null in demo mode: nothing is saved.</param>
    public MainViewModel(AppSettings settings, SettingsStore? store, IMixerController mixer, IStartupRegistration startup, IconCache icons, Action<string> log)
    {
        _settings = settings;
        Services.VolumeSound.Enabled = settings.VolumeSound;
        _store = store;
        Mixer = mixer;
        _startup = startup;
        _icons = icons;
        _log = log;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = SaveDelay };
        _saveTimer.Tick += (_, _) => SaveNow();
        _noticeTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher) { Interval = NoticeDuration };
        _noticeTimer.Tick += (_, _) => ShowNotice(null);
        _startWithWindows = startup.IsEnabled;
        Devices.Add(new DeviceOption(null, Strings.Get("Device_Default")));
        _selectedDevice = Devices[0];
        BuildOptions();
        RebuildExcluded();
        UpdateStatusText();
    }

    public IMixerController Mixer { get; }

    public AppSettings Settings => _settings;

    public ObservableCollection<AppItemViewModel> Apps { get; } = [];

    public ObservableCollection<ExcludedAppViewModel> ExcludedApps { get; } = [];

    public ObservableCollection<DeviceOption> Devices { get; } = [];

    public IReadOnlyList<Option<ThemeMode>> ThemeOptions { get; private set; } = [];

    public IReadOnlyList<Option<string>> LanguageOptions { get; private set; } = [];

    /// <summary>Raised when leveling or startup state changes (tray menu keeps in sync).</summary>
    public event Action? TrayStateChanged;

    /// <summary>Raised after the user picked another theme.</summary>
    public event Action? ThemeChanged;

    /// <summary>Raised after the user picked another language; the app switches <see cref="Strings.Culture"/>.</summary>
    public event Action? LanguageChanged;

    /// <summary>When false (window hidden) meters are not updated and the UI gets at most one status a second.</summary>
    public bool IsUiVisible
    {
        get => _uiVisible;
        set
        {
            if (_uiVisible == value) return;
            _uiVisible = value;
            UiVisibilityChanged?.Invoke(value);
        }
    }

    /// <summary>Raised when <see cref="IsUiVisible"/> changes (the worker polls slower while hidden and idle).</summary>
    public event Action<bool>? UiVisibilityChanged;

    private volatile bool _uiVisible = true;
    private long _lastScheduledTicks;

    /// <summary>Exe / portable build only: the Store updates the app itself.</summary>
    public bool ShowUpdateSettings { get; init; } = true;

    /// <summary>Folder with settings.json, the volume journal and the log.</summary>
    public string DataDirectory { get; init; } = "";

    [ObservableProperty]
    private DeviceOption? _selectedDevice;

    [ObservableProperty]
    private bool _startWithWindows;

    [ObservableProperty]
    private bool _isSettingsOpen;

    [ObservableProperty]
    private string _statusText = "";

    /// <summary>
    /// What the notice bar shows: a message about something the user just did (kept for <see cref="NoticeDuration"/>),
    /// otherwise the audio worker's current problem.
    /// </summary>
    public string? ErrorText => _notice ?? _audioError;

    [ObservableProperty]
    private bool _hasApps;

    public bool HasExcludedApps => ExcludedApps.Count > 0;

    public bool LevelingEnabled
    {
        get => _settings.LevelingEnabled;
        set => Update(s => s with { LevelingEnabled = value });
    }

    /// <summary>Leveling is paused until the user resumes it (also across restarts): apps play at their own volumes.</summary>
    public bool IsPaused => !_settings.LevelingEnabled;

    [RelayCommand]
    private void TogglePause() => LevelingEnabled = !LevelingEnabled;

    /// <summary>Play the soft Volume Leveler sound after the user releases an app's volume slider.</summary>
    public bool VolumeSound
    {
        get => _settings.VolumeSound;
        set => Update(s => s with { VolumeSound = value });
    }

    public double TargetDb
    {
        get => _settings.TargetDb;
        set => Update(s => s with { TargetDb = Math.Round(value) });
    }

    public double MaxBoostDb
    {
        get => _settings.MaxBoostDb;
        set => Update(s => s with { MaxBoostDb = Math.Round(value) });
    }

    public double MaxCutDb
    {
        get => _settings.MaxCutDb;
        set => Update(s => s with { MaxCutDb = Math.Round(value) });
    }

    public double GateDb
    {
        get => _settings.GateDb;
        set => Update(s => s with { GateDb = Math.Round(value) });
    }

    public bool LevelNewApps
    {
        get => _settings.LevelNewApps;
        set => Update(s => s with { LevelNewApps = value });
    }

    public bool CloseToTray
    {
        get => _settings.CloseToTray;
        set => Update(s => s with { CloseToTray = value });
    }

    public bool CheckForUpdates
    {
        get => _settings.CheckForUpdates;
        set => Update(s => s with { CheckForUpdates = value });
    }

    public bool ShareWithKindtoolsApps
    {
        get => _settings.ShareWithKindtoolsApps;
        set
        {
            if (value == _settings.ShareWithKindtoolsApps) return;
            Update(s => s with { ShareWithKindtoolsApps = value });
            SharingChanged?.Invoke();
        }
    }

    /// <summary>Raised when <see cref="ShareWithKindtoolsApps"/> changes.</summary>
    public event Action? SharingChanged;

    public ThemeMode Theme
    {
        get => _settings.Theme;
        set
        {
            if (_buildingOptions || value == _settings.Theme) return;
            Update(s => s with { Theme = value });
            ThemeChanged?.Invoke();
        }
    }

    public string Language
    {
        get => _settings.Language;
        set
        {
            // While the option lists are replaced the combo box briefly reports no selection: not a user choice.
            if (_buildingOptions || value is null) return;
            var code = Strings.Normalize(value);
            if (code == _settings.Language) return;
            Update(s => s with { Language = code });
            LanguageChanged?.Invoke();
        }
    }

    public string TargetText => Format(TargetDb, "0 'dB'");
    public string MaxBoostText => Format(MaxBoostDb, "0 'dB'");
    public string MaxCutText => Format(MaxCutDb, "0 'dB'");
    public string GateText => Format(GateDb, "0 'dB'");

    public double MinTargetDb => LevelerParameters.MinTargetDb;
    public double MaxTargetDb => LevelerParameters.MaxTargetDb;
    public double MinGateDb => LevelerParameters.MinGateDb;
    public double MaxGateDb => LevelerParameters.MaxGateDb;
    public double MaxBoostLimitDb => LevelerParameters.MaxBoostLimitDb;
    public double MaxCutLimitDb => LevelerParameters.MaxCutLimitDb;

    partial void OnSelectedDeviceChanged(DeviceOption? value)
    {
        if (_updatingDevices || value is null) return;
        Update(s => s with { DeviceId = value.Id });
    }

    partial void OnStartWithWindowsChanged(bool value)
    {
        try
        {
            _startup.SetEnabled(value);
            if (_notice is not null && !value) ShowNotice(null);
        }
        catch (InvalidOperationException e)
        {
            _log($"Changing start with Windows failed: {e.InnerException?.Message ?? e.Message}");
            ShowNotice(e.Message);
        }

        bool actual = _startup.IsEnabled;
        if (actual != value)
        {
            _startWithWindows = actual;
            _dispatcher.BeginInvoke(() => OnPropertyChanged(nameof(StartWithWindows)));
        }

        TrayStateChanged?.Invoke();
    }

    [RelayCommand]
    private void ToggleSettings() => IsSettingsOpen = !IsSettingsOpen;

    [RelayCommand]
    private void ResetLevelerDefaults()
    {
        var d = new AppSettings();
        Update(s => s with { TargetDb = d.TargetDb, MaxBoostDb = d.MaxBoostDb, MaxCutDb = d.MaxCutDb, GateDb = d.GateDb });
    }

    [RelayCommand]
    private void IncludeApp(string? key)
    {
        if (key is null) return;
        var rule = _settings.FindRule(key);
        if (rule is null) return;
        Update(s => s.WithRule(rule with { Excluded = false }));
    }

    /// <summary>Changes one app's rule (creating it from the defaults when needed) and persists it.</summary>
    public void UpdateRule(string key, string displayName, Func<AppRule, AppRule> change)
    {
        var current = _settings.RuleFor(key, displayName);
        var updated = change(current) with { AppKey = key, DisplayName = displayName };
        if (updated == current) return;
        Update(s => s.WithRule(updated));
    }

    /// <summary>Applies a settings change: UI, worker, and a debounced save.</summary>
    public void Update(Func<AppSettings, AppSettings> change)
    {
        var updated = change(_settings).Sanitized();
        if (updated == _settings) return;
        bool levelingChanged = updated.LevelingEnabled != _settings.LevelingEnabled;
        _settings = updated;
        Mixer.UpdateSettings(updated);
        _saveTimer.Stop();
        _saveTimer.Start();

        OnPropertyChanged(nameof(LevelingEnabled));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(VolumeSound));
        Services.VolumeSound.Enabled = updated.VolumeSound;
        OnPropertyChanged(nameof(TargetDb));
        OnPropertyChanged(nameof(MaxBoostDb));
        OnPropertyChanged(nameof(MaxCutDb));
        OnPropertyChanged(nameof(GateDb));
        OnPropertyChanged(nameof(LevelNewApps));
        OnPropertyChanged(nameof(CloseToTray));
        OnPropertyChanged(nameof(CheckForUpdates));
        OnPropertyChanged(nameof(ShareWithKindtoolsApps));
        OnPropertyChanged(nameof(Theme));
        OnPropertyChanged(nameof(Language));
        OnPropertyChanged(nameof(TargetText));
        OnPropertyChanged(nameof(MaxBoostText));
        OnPropertyChanged(nameof(MaxCutText));
        OnPropertyChanged(nameof(GateText));

        foreach (var item in _items.Values) item.SetRule(_settings.RuleFor(item.Key, item.DisplayName));
        RebuildExcluded();
        UpdateStatusText(_lastMixer);
        if (levelingChanged) TrayStateChanged?.Invoke();
    }

    /// <summary>Shows a message about something the user did; it stays even while the audio worker reports status. Null hides it.</summary>
    public void ShowNotice(string? text)
    {
        _noticeTimer.Stop();
        _notice = string.IsNullOrWhiteSpace(text) ? null : text;
        if (_notice is not null) _noticeTimer.Start();
        OnPropertyChanged(nameof(ErrorText));
    }

    public void SaveNow()
    {
        _saveTimer.Stop();
        if (_store is null) return;
        try
        {
            _store.Save(_settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"Saving settings failed: {e.Message}");
            ShowNotice(Strings.Format("Error_Save", e.Message));
        }
    }

    /// <summary>The language changed: texts built in code are rebuilt (XAML texts follow by themselves).</summary>
    public void RefreshTexts()
    {
        BuildOptions();
        var devices = _lastDevices;
        _lastDevices = [];
        UpdateDevices(devices);
        foreach (var item in _items.Values) item.RefreshTexts();
        OnPropertyChanged(nameof(TargetText));
        OnPropertyChanged(nameof(MaxBoostText));
        OnPropertyChanged(nameof(MaxCutText));
        OnPropertyChanged(nameof(GateText));
        UpdateStatusText(_lastMixer);
    }

    /// <summary>Called on the worker thread. Coalesces updates so the UI thread is never flooded.</summary>
    public void OnWorkerStatus(AudioStatus status)
    {
        Volatile.Write(ref _pendingStatus, status);
        long now = Environment.TickCount64;
        // Hidden window: the UI only needs errors and the device list, so wake it at most once a second.
        if (!_uiVisible && now - Interlocked.Read(ref _lastScheduledTicks) < 1000) return;
        if (Interlocked.Exchange(ref _applyScheduled, 1) == 0 && !_dispatcher.HasShutdownStarted)
        {
            Interlocked.Exchange(ref _lastScheduledTicks, now);
            _dispatcher.BeginInvoke(DispatcherPriority.Background, ApplyPendingStatus);
        }
    }

    private void ApplyPendingStatus()
    {
        Interlocked.Exchange(ref _applyScheduled, 0);
        var status = Interlocked.Exchange(ref _pendingStatus, null);
        if (status is null) return;
        try
        {
            ApplyStatus(status);
        }
        catch (Exception e)
        {
            _log($"Updating the UI failed: {e}");
        }
    }

    internal void ApplyStatus(AudioStatus status)
    {
        var now = DateTime.UtcNow;
        double dt = Math.Clamp((now - _lastApply).TotalSeconds, 0, 1);
        _lastApply = now;

        if (!string.Equals(_audioError, status.Error, StringComparison.Ordinal))
        {
            _audioError = status.Error;
            OnPropertyChanged(nameof(ErrorText));
        }
        UpdateDevices(status.Devices);
        _lastMixer = status.Mixer;
        if (!IsUiVisible) return;

        var order = new List<AppItemViewModel>(status.Mixer.Apps.Count);
        var seen = new HashSet<string>(AppKeys.Comparer);
        foreach (var app in status.Mixer.Apps)
        {
            if (app.Rule.Excluded || _settings.FindRule(app.Key)?.Excluded == true) continue;
            if (!_items.TryGetValue(app.Key, out var item))
            {
                item = new AppItemViewModel(this, app, _icons.Get(app.ExecutablePath));
                item.SetRule(_settings.RuleFor(app.Key, app.DisplayName));
                _items.Add(app.Key, item);
            }
            item.Update(app, dt);
            order.Add(item);
            seen.Add(app.Key);
        }

        foreach (var key in _items.Keys.Where(k => !seen.Contains(k)).ToList()) _items.Remove(key);
        SyncCollection(Apps, order);
        HasApps = Apps.Count > 0;
        UpdateStatusText(status.Mixer);
    }

    private void UpdateDevices(IReadOnlyList<AudioDeviceInfo> devices)
    {
        if (ReferenceEquals(devices, _lastDevices) || (devices.Count > 0 && devices.SequenceEqual(_lastDevices)))
            return;
        _lastDevices = devices;
        _updatingDevices = true;
        try
        {
            var options = new List<DeviceOption>();
            var def = devices.FirstOrDefault(d => d.IsDefault);
            options.Add(new DeviceOption(null, def is null ? Strings.Get("Device_Default") : Strings.Format("Device_DefaultNamed", def.Name)));
            options.AddRange(devices.Select(d => new DeviceOption(d.Id, d.Name)));
            if (_settings.DeviceId is { } wanted && options.All(o => o.Id != wanted))
                options.Add(new DeviceOption(wanted, Strings.Get("Device_Missing")));

            Devices.Clear();
            foreach (var o in options) Devices.Add(o);
            SelectedDevice = options.First(o => o.Id == _settings.DeviceId);
        }
        finally
        {
            _updatingDevices = false;
        }
    }

    private void BuildOptions()
    {
        _buildingOptions = true;
        try
        {
            BuildOptionLists();
        }
        finally
        {
            _buildingOptions = false;
        }
    }

    private void BuildOptionLists()
    {
        ThemeOptions =
        [
            new(ThemeMode.System, Strings.Get("Theme_System")),
            new(ThemeMode.Light, Strings.Get("Theme_Light")),
            new(ThemeMode.Dark, Strings.Get("Theme_Dark")),
        ];
        LanguageOptions = [new Option<string>("", Strings.Get("Language_System")), .. Strings.SupportedLanguages.Select(code => new Option<string>(code, Strings.NativeName(code)))];
        OnPropertyChanged(nameof(ThemeOptions));
        OnPropertyChanged(nameof(LanguageOptions));
        OnPropertyChanged(nameof(Theme));
        OnPropertyChanged(nameof(Language));
    }

    private void RebuildExcluded()
    {
        var include = IncludeAppCommand;
        var wanted = _settings.Rules.Where(r => r.Excluded)
            .Select(r => new ExcludedAppViewModel(r.AppKey, r.DisplayName ?? AppKeys.FileNameOf(r.AppKey), include))
            .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        if (wanted.Select(w => w.Key).SequenceEqual(ExcludedApps.Select(e => e.Key))) return;
        ExcludedApps.Clear();
        foreach (var e in wanted) ExcludedApps.Add(e);
        OnPropertyChanged(nameof(HasExcludedApps));
    }

    private void UpdateStatusText(MixerSnapshot? mixer = null)
    {
        if (!_settings.LevelingEnabled)
        {
            StatusText = Strings.Get("Status_Off");
            return;
        }
        int leveled = mixer?.Apps.Count(a => a.IsLeveling) ?? 0;
        int playing = mixer?.Apps.Count(a => a.IsLeveling && a.IsActive) ?? 0;
        StatusText = mixer is null
            ? Strings.Format("Status_Target", TargetText)
            : Strings.Format("Status_Leveling", leveled, playing, TargetText);
    }

    private static void SyncCollection(ObservableCollection<AppItemViewModel> target, List<AppItemViewModel> desired)
    {
        for (int i = target.Count - 1; i >= 0; i--)
            if (!desired.Contains(target[i])) target.RemoveAt(i);
        for (int i = 0; i < desired.Count; i++)
        {
            int at = target.IndexOf(desired[i]);
            if (at < 0) target.Insert(i, desired[i]);
            else if (at != i) target.Move(at, i);
        }
    }

    private static string Format(double v, string format) =>
        v.ToString(format, CultureInfo.CurrentCulture).Replace('-', '−');
}

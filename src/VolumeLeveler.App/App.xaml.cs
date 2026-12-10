using System.Globalization;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Kindtools.Common;
using Kindtools.Common.Logging;
using Kindtools.Common.Storage;
using Kindtools.Common.Updates;
using Kindtools.Common.Windows;
using Kindtools.Common.Windows.Startup;
using VolumeLeveler.Audio;
using VolumeLeveler.Core;
using VolumeLeveler.Core.Localization;
using VolumeLeveler.Core.Model;
using VolumeLeveler.Core.Persistence;
using VolumeLeveler.Services;
using VolumeLeveler.ViewModels;
using VolumeLeveler.Views;

namespace VolumeLeveler;

/// <summary>Composition root: wires the audio worker, view-models, tray icon, theme, language and update checks.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Disposed in ShutdownServices when the app exits.")]
public partial class App : Application
{
    /// <summary>"VolumeLeveler.exe --exit" asks a running instance to restore volumes and quit.</summary>
    public const string ExitArgument = "--exit";

    /// <summary>"--demo": made-up apps for screenshots; runs next to a normal instance and changes nothing.</summary>
    public const string DemoArgument = "--demo";

    /// <summary>"--minimized": started with Windows, stays in the tray.</summary>
    public const string MinimizedArgument = "--minimized";

    /// <summary>Single-instance object names used since 1.0 (a new version must still find an old running one).</summary>
    private const string InstanceId = @"Local\VolumeLeveler-5B0C8E61-0F2D-4E0A-9C55-93A4C3D1F7E2";

    /// <summary>The exe as attached to GitHub releases (self-update of the exe / portable build).</summary>
    private const string ExeAssetName = "VolumeLeveler.exe";

    /// <summary>Registry value under HKCU\…\Run (exe build) and TaskId in the MSIX manifest (Store build).</summary>
    private const string RunValueName = "VolumeLeveler";
    private const string StartupTaskId = "VolumeLevelerStartup";

    private static readonly TimeSpan WorkerStopTimeout = TimeSpan.FromSeconds(4);

    private SingleInstance? _singleInstance;
    private FileLog? _log;
    private DataLocation? _location;
    private AudioWorker? _worker;
    private LevelerPipeHost? _pipeHost;
    private DemoMixer? _demoMixer;
    private bool _demo;
    private bool _background;
    private string? _updatedFrom;
    private MainViewModel? _viewModel;
    private MainWindow? _window;
    private TrayIcon? _tray;
    private Window? _menuHost;
    private ThemeManager? _theme;
    private IStartupRegistration? _startup;
    private readonly CultureInfo _systemUiCulture = CultureInfo.CurrentUICulture;
    private UpdateChecker? _updates;
    private UpdateCheckResult? _lastUpdate;
    private DispatcherTimer? _updateTimer;
    private HttpClient? _http;
    private AboutViewModel? _aboutViewModel;
    private AboutWindow? _aboutWindow;
    private int _shutdownStarted;
    private bool _trayHintShown;

    private static Version AppVersion { get; } = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);

    private AppEdition Edition => PackageInfo.EditionFor(_location?.IsPortable == true);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        bool exitRequested = HasArgument(e.Args, ExitArgument);
        _demo = HasArgument(e.Args, DemoArgument);
        string instance = InstanceId + (_demo ? ".Demo" : "");
        // Started by a self-update: the old exe is still closing (restoring volumes), wait for it instead of signalling it.
        _updatedFrom = UpdateInstaller.TryGetUpdatedFrom(e.Args, out var from) ? from : null;
        _singleInstance = new SingleInstance(instance, instance + "-show", instance + "-exit", _updatedFrom is null ? default : TimeSpan.FromSeconds(20));
        if (!_singleInstance.IsFirstInstance || exitRequested)
        {
            if (!_singleInstance.IsFirstInstance)
            {
                if (exitRequested) _singleInstance.SignalExit();
                else _singleInstance.SignalShow();
            }
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown(0);
            return;
        }

        // Portable (Data next to the exe), Store or per-user folder: decided before anything is logged or loaded.
        bool packaged = PackageInfo.IsPackaged;
        _location = DataLocation.ForCurrentProcess(DataFiles.Options, packaged);
        bool migrated = !_demo && _location.MigrateFrom(DataFiles.ProfileDirectory, DataFiles.Settings, DataFiles.Journal);
        _log = new FileLog(_location.LogPath(DataFiles.Log));
        Shell.Log = Log;
        _log.Write($"Starting Volume Leveler {AppVersion.ToString(3)} ({Edition}, data: {_location.SettingsDirectory}{(migrated ? ", settings copied from the old folder" : "")}{(_demo ? ", demo" : "")}{(_updatedFrom is null ? "" : ", updated from " + _updatedFrom)}).");
        if (!packaged && Environment.ProcessPath is { } exePath) _ = CleanUpAfterUpdateAsync(exePath);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _log?.Write($"Unobserved task exception: {args.Exception}");
            args.SetObserved();
        };

        var store = new SettingsStore(_location.SettingsPath(DataFiles.Settings), Log);
        AppSettings settings = store.Load();
        if (_demo)
        {
            // Screenshots: default leveling settings, but the language and theme of the (separate) data folder.
            settings = new AppSettings() with { Language = settings.Language, Theme = settings.Theme, CheckForUpdates = false };
        }
        Strings.Culture = Strings.Resolve(settings.Language, _systemUiCulture);
        _trayHintShown = settings.TrayHintShown;

        _theme = new ThemeManager(this);
        _theme.Apply(settings.Theme);
        _theme.Changed += (_, _) => OnThemeChanged();

        IMixerController mixer;
        IconCache icons;
        if (_demo)
        {
            _startup = new NoStartupRegistration();
            _demoMixer = new DemoMixer(settings, status => _viewModel?.OnWorkerStatus(status));
            settings = _demoMixer.Settings;
            mixer = _demoMixer;
            icons = new IconCache { Override = _demoMixer.IconFor };
        }
        else
        {
            var journal = new VolumeJournal(_location.SettingsPath(DataFiles.Journal), Log);
            journal.Load();
            if (journal.Count > 0) Log($"Volume journal has {journal.Count} entr{(journal.Count == 1 ? "y" : "ies")} from a previous run; they will be restored.");
            if (packaged)
            {
                var task = new PackagedStartupRegistration(StartupTaskId, Strings.Get);
                task.Preload();
                _startup = task;
            }
            else
            {
                var runKey = new RunKeyStartupRegistration(
                    Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "VolumeLeveler.exe"), RunValueName, MinimizedArgument, Strings.Get);
                runKey.Repair();
                _startup = runKey;
            }

            _worker = new AudioWorker(settings, journal, Log);
            mixer = _worker;
            icons = new IconCache();
        }

        _viewModel = new MainViewModel(settings, _demo ? null : store, mixer, _startup, icons, Log)
        {
            ShowUpdateSettings = !packaged,
            DataDirectory = _location.SettingsDirectory,
        };
        if (_worker is not null)
        {
            _worker.StatusUpdated += _viewModel.OnWorkerStatus;
            _worker.WindowVisible = _viewModel.IsUiVisible;
            _viewModel.UiVisibilityChanged += visible => _worker.WindowVisible = visible;
            _pipeHost = new LevelerPipeHost(Log, () => Dispatcher.BeginInvoke(ShowMainWindow));
            _worker.StatusUpdated += _pipeHost.OnWorkerStatus;
            _viewModel.SharingChanged += ApplySharing;
            ApplySharing();
        }
        _viewModel.TrayStateChanged += UpdateTray;
        _viewModel.ThemeChanged += () => _theme.Apply(_viewModel.Settings.Theme);
        _viewModel.LanguageChanged += ApplyLanguage;

        _window = new MainWindow(_viewModel, _theme.IsDark) { LogFile = _location.LogPath(DataFiles.Log) };
        _window.HiddenToTray += OnHiddenToTray;
        _window.AboutRequested += ShowAbout;

        _tray = new TrayIcon(ThemeManager.IsTaskbarLight);
        _tray.LeftClick += (_, _) => ShowMainWindow();
        _tray.RightClick += (_, _) => ShowTrayMenu();
        _tray.MiddleClick += (_, _) => _viewModel?.TogglePauseCommand.Execute(null);
        _tray.Show();
        UpdateTray();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        _singleInstance.Listen(
            onShowRequested: () => Dispatcher.BeginInvoke(ShowMainWindow),
            onExitRequested: () => Dispatcher.BeginInvoke(ExitApplication));
        _worker?.Start();

#if UPDATE_TEST
        bool updateTest = Environment.GetEnvironmentVariable("KINDTOOLS_UPDATE_TEST_URL") is { Length: > 0 };
#else
        const bool updateTest = false;
#endif
        if (!packaged && (!_demo || updateTest)) StartUpdateChecks();
        if (_updatedFrom is not null && !packaged)
        {
            _tray.ShowBalloon(Strings.Get("Balloon_UpdatedTitle"), Strings.Format("Balloon_UpdatedText", UpdateChecker.Format(AppVersion)));
        }
#if UPDATE_TEST
        if (_updates is not null && HasArgument(e.Args, "--test-install-update"))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
            {
                // End-to-end test: the same path as clicking "Check for updates" and "Install and restart".
                ShowAbout();
                if (_aboutViewModel is not { } about) return;
                await about.CheckCommand.ExecuteAsync(null);
                Log($"Test: check done, can install={about.CanInstall}");
                await about.InstallCommand.ExecuteAsync(null);
                Log($"Test: install finished, failed={about.InstallFailed}, status={about.UpdateStatus}");
            });
        }

        if (_updates is not null && HasArgument(e.Args, "--render-about-update"))
        {
            var checker = _updates;
            _ = Task.Run(async () =>
            {
                var result = await checker.CheckAsync(includeSkipped: true);
                await Dispatcher.InvokeAsync(() => _lastUpdate = result);
            });
        }
#endif

        // Screenshot switches only work with --demo: they write a file wherever asked and must not touch real apps.
        foreach (var (option, show) in !_demo ? [] : new (string, Func<Window?>)[]
        {
            ("--render-main", () => { _window.Show(); return _window; }),
            ("--render-main-paused", () => { _viewModel.LevelingEnabled = false; _window.Show(); return _window; }),
            ("--render-settings", () => { _viewModel.IsSettingsOpen = true; _window.Show(); return _window; }),
            ("--render-about", () => { ShowAbout(); return _aboutWindow; }),
#if UPDATE_TEST
            ("--render-about-update", () => { ShowAbout(); return _aboutWindow; }), // after the check above
#endif
        })
        {
            int index = Array.FindIndex(e.Args, a => string.Equals(a, option, StringComparison.OrdinalIgnoreCase));
            if (index >= 0 && index + 1 < e.Args.Length)
            {
                RenderWindowAndExit(show, e.Args[index + 1]);
                return;
            }
        }

        bool background = _background = HasArgument(e.Args, MinimizedArgument) || PackageInfo.WasLaunchedByStartupTask();
        if (background)
        {
            _viewModel.IsUiVisible = false;
            _trayHintShown = true; // started with Windows: the user knows where it lives
        }
        else
        {
            _window.Show();
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Windows is logging off / shutting down: restore volumes while we still can.
        Log($"Session ending ({e.ReasonSessionEnding}).");
        ShutdownServices();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ShutdownServices();
        base.OnExit(e);
    }

    // ---- Windows ------------------------------------------------------------------------------------------------

    private void ShowMainWindow()
    {
        if (_window is null || Volatile.Read(ref _shutdownStarted) != 0) return;
        _window.ShowAndActivate();
    }

    private void ShowSettings()
    {
        if (_viewModel is null) return;
        _viewModel.IsSettingsOpen = true;
        ShowMainWindow();
    }

    private void ShowAbout()
    {
        if (_theme is null || Volatile.Read(ref _shutdownStarted) != 0) return;
        if (_aboutWindow is null)
        {
            _aboutViewModel = new AboutViewModel(AppVersion, Edition, _updates, _lastUpdate, PackageInfo.IsPackaged ? null : InstallUpdateAsync);
            _aboutWindow = new AboutWindow(_aboutViewModel, _theme.IsDark);
            _aboutWindow.Closed += (_, _) =>
            {
                _aboutWindow = null;
                _aboutViewModel = null;
            };
            _aboutWindow.Show();
        }

        if (_aboutWindow.WindowState == WindowState.Minimized) _aboutWindow.WindowState = WindowState.Normal;
        _aboutWindow.Activate();
    }

    private void ExitApplication()
    {
        _aboutWindow?.Close();
        _menuHost?.Close();
        if (_window is not null) _window.AllowClose = true;
        _window?.Close();
        Shutdown(0);
    }

    private void OnHiddenToTray()
    {
        if (_trayHintShown) return;
        _trayHintShown = true;
        _viewModel?.Update(s => s with { TrayHintShown = true });
        _tray?.ShowBalloon(Strings.Get("Balloon_HiddenTitle"), Strings.Get("Balloon_HiddenText"), ShowMainWindow);
    }

    /// <summary>Docs / Store screenshots: shows a window, saves its client area as PNG and exits.</summary>
    private void RenderWindowAndExit(Func<Window?> show, string path)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var window = show();
            var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            wait.Tick += (_, _) =>
            {
                wait.Stop();
                try
                {
                    if (window?.Content is FrameworkElement content) SaveSnapshot(window, content, path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    Log($"Rendering a window failed: {ex}");
                }

                ExitApplication();
            };
            wait.Start();
        };
        timer.Start();
    }

    private static void SaveSnapshot(Window window, FrameworkElement content, string path)
    {
        // The client area: content plus its margin, drawn through a brush so the margin offset is kept.
        var size = new Size(content.ActualWidth + content.Margin.Left + content.Margin.Right, content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
        var dpi = VisualTreeHelper.GetDpi(content);
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(size.Width * dpi.DpiScaleX), (int)Math.Ceiling(size.Height * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(window.Background, null, new Rect(size));
            // Viewbox in absolute units: the whole client area around the content, so nothing at its edge is clipped.
            var area = new Rect(0, 0, size.Width, size.Height);
            var brush = new VisualBrush(content) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = area, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
            dc.DrawRectangle(brush, null, new Rect(size));
        }

        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    // ---- Tray -----------------------------------------------------------------------------------------------------

    private void UpdateTray()
    {
        if (_viewModel is null || _tray is null) return;
        bool on = _viewModel.LevelingEnabled;
        _tray.SetState(ThemeManager.IsTaskbarLight, on);
        _tray.SetTooltip(Strings.Get(on ? "Tray_On" : "Tray_Off"));
    }

    private void ShowTrayMenu()
    {
        if (_viewModel is null || Volatile.Read(ref _shutdownStarted) != 0) return;

        // A context menu needs a foreground window of ours, otherwise it doesn't close when clicking elsewhere.
        _menuHost ??= CreateMenuHost();
        _menuHost.Show();
        Native.SetForegroundWindow(new WindowInteropHelper(_menuHost).Handle);

        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        menu.Items.Add(MenuItem(Strings.Get("Menu_Open"), ShowMainWindow, bold: true));
        menu.Items.Add(MenuItem(Strings.Get("Menu_Settings"), ShowSettings));
        menu.Items.Add(new Separator());
        bool paused = _viewModel.IsPaused;
        menu.Items.Add(MenuItem(Strings.Get(paused ? "Menu_Resume" : "Menu_Pause"), () => _viewModel.TogglePauseCommand.Execute(null)));
        var startup = MenuItem(Strings.Get("Settings_StartWithWindows"), () => _viewModel.StartWithWindows = !_viewModel.StartWithWindows);
        startup.IsChecked = _viewModel.StartWithWindows;
        menu.Items.Add(startup);
        menu.Items.Add(MenuItem(Strings.Get("Menu_VolumeMixer"), () => Shell.Open("ms-settings:apps-volume")));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem("♥ " + Strings.Get("About_SupportButton"), () => Shell.Open(AppLinks.Support)));
        menu.Items.Add(MenuItem(Strings.Get("Menu_About"), ShowAbout));
        menu.Items.Add(MenuItem(Strings.Get("Menu_Exit"), ExitApplication));
        menu.Closed += (_, _) => _menuHost?.Hide();
        menu.IsOpen = true;
    }

    private static Window CreateMenuHost()
    {
        var host = new Window
        {
            Width = 0,
            Height = 0,
            Left = -32000,
            Top = -32000,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = true,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Title = "Volume Leveler menu",
        };
        host.SourceInitialized += (_, _) => Native.HideFromAltTab(new WindowInteropHelper(host).Handle);
        return host;
    }

    private static MenuItem MenuItem(string header, Action action, bool bold = false)
    {
        var item = new MenuItem { Header = header, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        item.Click += (_, _) => action();
        return item;
    }

    // ---- Theme and language ---------------------------------------------------------------------------------------

    private void OnThemeChanged()
    {
        bool dark = _theme?.IsDark == true;
        _window?.ApplyTitleBar(dark);
        _aboutWindow?.ApplyTitleBar(dark);
        UpdateTray();
    }

    /// <summary>DPI or resolution changed: the tray icon bitmap must be re-rendered at the new size.</summary>
    /// <summary>Starts or stops sharing the status with other Kindtools apps, as set in Settings.</summary>
    private void ApplySharing()
    {
        if (_pipeHost is null || _viewModel is null) return;
        if (_viewModel.Settings.ShareWithKindtoolsApps) _pipeHost.Start(UpdateChecker.Format(AppVersion));
        else _ = _pipeHost.StopAsync();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() => _tray?.Rerender());

    /// <summary>The user picked another language in Settings: open windows and the tray switch at once.</summary>
    private void ApplyLanguage()
    {
        if (_viewModel is null) return;
        Strings.Culture = Strings.Resolve(_viewModel.Settings.Language, _systemUiCulture);
        Log($"Language: {Strings.Language}");
        _viewModel.RefreshTexts();
        _aboutViewModel?.RefreshTexts();
        UpdateTray();
    }

    // ---- Updates (exe / portable build) ---------------------------------------------------------------------------

    private void StartUpdateChecks()
    {
        if (_viewModel is null) return;
        var http = _http = UpdateChecker.CreateHttpClient("VolumeLeveler", AppVersion);
        var vm = _viewModel;
        var source = ReleaseSource.GitHub(AppLinks.RepositoryName);
#if UPDATE_TEST
        // Local end-to-end tests of the self-update only (built with -p:UpdateTest=true, never released).
        if (Environment.GetEnvironmentVariable("KINDTOOLS_UPDATE_TEST_URL") is { Length: > 0 } testUrl)
        {
            source = ReleaseSource.LocalTest(AppLinks.RepositoryName, new Uri(testUrl));
        }
#endif
        _updates = new UpdateChecker(
            source,
            ct => UpdateChecker.FetchLatestAsync(http, source, ct),
            new SettingsUpdateState(() => vm.Settings, vm.Update),
            AppVersion,
            ExeAssetName);

        // First look shortly after start (not during the sign-in rush), then the hourly tick checks whether a day has passed.
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(1);
            await CheckForUpdatesInBackgroundAsync();
        };
        _updateTimer.Start();
    }

    private async Task CheckForUpdatesInBackgroundAsync()
    {
        if (_updates is null || !_updates.IsDue() || Volatile.Read(ref _shutdownStarted) != 0) return;
        var result = await _updates.CheckAsync();
        Log($"Update check: {result.Status}{(result.Update is { } u ? " " + UpdateChecker.Format(u.Version) : "")}");
        if (result.Update is not { } update || Volatile.Read(ref _shutdownStarted) != 0) return;
        _lastUpdate = result;
        _tray?.ShowBalloon(
            Strings.Format("Balloon_UpdateTitle", UpdateChecker.Format(update.Version)),
            Strings.Get("Balloon_UpdateText"),
            ShowAbout);
    }

    /// <summary>"Install and restart" in the About window: download, verify, swap the exe, start it and exit.</summary>
    private async Task<UpdateInstallResult> InstallUpdateAsync(UpdateInfo update, IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (_updates is null || Environment.ProcessPath is not { } exePath || Volatile.Read(ref _shutdownStarted) != 0)
        {
            return new UpdateInstallResult(UpdateInstallError.NotAvailable);
        }

        using var http = UpdateInstaller.CreateHttpClient("VolumeLeveler", AppVersion);
        var installer = new UpdateInstaller(update, _updates.Source, exePath, AppVersion, PackageInfo.IsPackaged, http);
        Log($"Downloading update {UpdateChecker.Format(update.Version)}.");
        var result = await installer.DownloadAndVerifyAsync(progress, cancellationToken);
        Log($"Update download: {result}");
        if (!result.Succeeded || Volatile.Read(ref _shutdownStarted) != 0) return result;

        try { _viewModel?.SaveNow(); } catch (Exception ex) { Log($"Saving settings before the update failed: {ex.Message}"); }
        var args = new List<string>();
        if (_background) args.Add(MinimizedArgument);
        if (_demo) args.Add(DemoArgument);
        result = installer.ApplyAndRestart(args);
        Log($"Update install: {result}");
        if (result.Succeeded) ExitApplication(); // restores volumes; the new instance waits for the single-instance mutex
        return result;
    }

    /// <summary>Removes what an earlier update left (the old exe, the download folder); retried while the old exe closes.</summary>
    private async Task CleanUpAfterUpdateAsync(string exePath)
    {
        try
        {
            await UpdateInstaller.CleanUpAsync(exePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            Log($"Cleaning up after an update failed: {ex.Message}");
        }
    }

    // ---- Shutdown and errors --------------------------------------------------------------------------------------

    /// <summary>Stops the worker (which restores every app's volume), saves settings, removes the tray icon.</summary>
    private void ShutdownServices()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0) return;
        if (_singleInstance is null) return; // a second instance that only signalled the first one
        _updateTimer?.Stop();
        _http?.Dispose();
        try { _viewModel?.SaveNow(); } catch (Exception ex) { Log($"Saving settings on exit failed: {ex.Message}"); }
        if (_worker is not null)
        {
            _worker.StatusUpdated -= _viewModel!.OnWorkerStatus;
            if (_pipeHost is not null)
            {
                _worker.StatusUpdated -= _pipeHost.OnWorkerStatus;
                try { _pipeHost.StopAsync().Wait(TimeSpan.FromSeconds(1)); } catch (AggregateException ex) { Log($"Closing the pipe failed: {ex.InnerException?.Message}"); }
            }
            if (!_worker.Stop(WorkerStopTimeout)) Log("Audio worker did not stop in time; the journal will restore volumes on next start.");
            _worker.Dispose();
        }
        _demoMixer?.Dispose();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _theme?.Dispose();
        _tray?.Dispose();
        _singleInstance?.Dispose();
        _singleInstance = null;
        Log("Exited.");
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log($"Unhandled UI exception: {e.Exception}");
        e.Handled = true;
        ShutdownServices();
        MessageBox.Show(Strings.Get("Crash_Text") + "\n\n" + e.Exception.Message, "Volume Leveler", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        // Last chance (non-UI thread crash): try to restore volumes before the process dies.
        Log($"Fatal exception: {e.ExceptionObject}");
        try { _worker?.Stop(TimeSpan.FromSeconds(2)); } catch (Exception ex) { Log($"Restore during crash failed: {ex.Message}"); }
    }

    private void Log(string message) => _log?.Write(message);

    private static bool HasArgument(string[] args, string name) =>
        args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
}

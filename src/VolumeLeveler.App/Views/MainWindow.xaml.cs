using Kindtools.Common.Windows;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using VolumeLeveler.Core;
using VolumeLeveler.Core.Localization;
using VolumeLeveler.Services;
using VolumeLeveler.ViewModels;

namespace VolumeLeveler.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _dark;

    internal MainWindow(MainViewModel viewModel, bool dark)
    {
        _viewModel = viewModel;
        _dark = dark;
        DataContext = viewModel;
        InitializeComponent();
        VersionText.Text = $"{AppLinks.ProductName} {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}";
        FitToWorkArea();
        SourceInitialized += (_, _) => ApplyTitleBar(_dark);
        IsVisibleChanged += (_, _) => _viewModel.IsUiVisible = IsVisible && WindowState != WindowState.Minimized;
        StateChanged += (_, _) => _viewModel.IsUiVisible = IsVisible && WindowState != WindowState.Minimized;
    }

    /// <summary>Set by the app when the user really wants to quit (not just hide to tray).</summary>
    public bool AllowClose { get; set; }

    /// <summary>Raised the first time the window is hidden to the tray.</summary>
    public event Action? HiddenToTray;

    /// <summary>"About Volume Leveler" in Settings: the app owns the About window.</summary>
    public event Action? AboutRequested;

    /// <summary>Path of the log file, for "Open log".</summary>
    public string LogFile { get; set; } = "";

    public void ApplyTitleBar(bool dark)
    {
        _dark = dark;
        Native.SetDarkTitleBar(new WindowInteropHelper(this).Handle, dark);
    }

    public void ShowAndActivate()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        // Bring to front even if another app has focus.
        Topmost = true;
        Topmost = false;
        Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose && _viewModel.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            HiddenToTray?.Invoke();
            return;
        }
        base.OnClosing(e);
    }

    /// <summary>
    /// Shrinks the window to fit small or heavily scaled screens (e.g. 1080p at 200 % leaves only
    /// ~520 DIP) and centers it inside the work area so the title bar is never off-screen.
    /// </summary>
    private void FitToWorkArea()
    {
        var area = SystemParameters.WorkArea;
        const double margin = 12;
        Width = Math.Min(Width, Math.Max(320, area.Width - 2 * margin));
        Height = Math.Min(Height, Math.Max(320, area.Height - 2 * margin));
        MinWidth = Math.Min(MinWidth, Width);
        MinHeight = Math.Min(MinHeight, Height);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + Math.Max(0, (area.Height - Height) / 2);
    }

    private void OnSupport(object sender, RoutedEventArgs e) => Shell.Open(AppLinks.Support);

    private void OnAbout(object sender, RoutedEventArgs e) => AboutRequested?.Invoke();

    private void OnOpenDataFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_viewModel.DataDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _viewModel.ShowNotice(Strings.Format("Error_OpenFolder", ex.Message));
            return;
        }

        if (!Shell.OpenFolder(_viewModel.DataDirectory)) _viewModel.ShowNotice(Strings.Format("Error_OpenFolder", _viewModel.DataDirectory));
    }

    private void OnOpenLog(object sender, RoutedEventArgs e)
    {
        if (File.Exists(LogFile)) Shell.Open(LogFile);
    }
}

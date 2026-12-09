using Kindtools.Common.Windows;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using VolumeLeveler.Core;
using VolumeLeveler.Core.Localization;
using VolumeLeveler.Services;
using VolumeLeveler.ViewModels;

namespace VolumeLeveler.Views;

public partial class AboutWindow : Window
{
    private readonly AboutViewModel _viewModel;
    private bool _dark;

    internal AboutWindow(AboutViewModel viewModel, bool dark)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        _dark = dark;
        SourceInitialized += (_, _) => ApplyTitleBar(_dark);
    }

    public void ApplyTitleBar(bool dark)
    {
        _dark = dark;
        Native.SetDarkTitleBar(new WindowInteropHelper(this).Handle, dark);
    }

    private void OnDownload(object sender, RoutedEventArgs e) => Shell.Open(_viewModel.AvailableUpdate?.PageUrl ?? AppLinks.Releases);

    private void OnSupport(object sender, RoutedEventArgs e) => Shell.Open(AppLinks.Support);

    private void OnWebsite(object sender, RoutedEventArgs e) => Shell.Open(AppLinks.Website);

    private void OnIssues(object sender, RoutedEventArgs e) => Shell.Open(AppLinks.Issues);

    private void OnLicense(object sender, RoutedEventArgs e) => ShowDocument("About_License", "LICENSE.txt");

    private void OnPrivacy(object sender, RoutedEventArgs e) => ShowDocument("About_Privacy", "PRIVACY.md");

    /// <summary>License and privacy policy are embedded in the exe, so they can be read offline.</summary>
    private void ShowDocument(string titleKey, string resource)
    {
        string text;
        try
        {
            var info = Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/{resource}"));
            using var reader = new StreamReader(info.Stream);
            text = reader.ReadToEnd();
        }
        catch (IOException)
        {
            return;
        }

        var box = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(16),
            FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12.5,
        };
        box.SetResourceReference(BackgroundProperty, "Brush.Surface");
        box.SetResourceReference(ForegroundProperty, "Brush.Text");
        var window = new Window
        {
            Title = $"{Strings.Get(titleKey)} – Volume Leveler",
            Width = 640,
            Height = 600,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = box,
            Icon = Icon,
        };
        bool dark = _dark;
        window.SourceInitialized += (_, _) => Native.SetDarkTitleBar(new WindowInteropHelper(window).Handle, dark);
        window.Show();
    }
}

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VolumeLeveler.Core;
using VolumeLeveler.Core.Localization;
using VolumeLeveler.Core.Updates;

namespace VolumeLeveler.ViewModels;

public enum AppEdition
{
    /// <summary>Microsoft Store (MSIX) package.</summary>
    Store,

    /// <summary>Exe keeping its settings in the Data folder next to it.</summary>
    Portable,

    /// <summary>Exe keeping its settings in the user profile (e.g. installed under Program Files).</summary>
    Standard,
}

/// <summary>The About window: version, edition, links and the manual update check.</summary>
public sealed partial class AboutViewModel : ObservableObject
{
    private readonly UpdateChecker? _updates;
    private UpdateCheckResult? _result;

    /// <param name="updates">Null in the Store build: the Store updates the app.</param>
    public AboutViewModel(Version version, AppEdition edition, UpdateChecker? updates, UpdateCheckResult? lastResult = null)
    {
        Version = version;
        Edition = edition;
        _updates = updates;
        _result = lastResult?.Status == UpdateCheckStatus.UpdateAvailable ? lastResult : null;
    }

    public Version Version { get; }

    public AppEdition Edition { get; }

    public string VersionText => Strings.Format("About_Version", UpdateChecker.Format(Version));

    public string EditionText => Edition switch
    {
        AppEdition.Store => Strings.Get("About_EditionStore"),
        AppEdition.Portable => Strings.Get("About_EditionPortable"),
        _ => Strings.Get("About_EditionStandard"),
    };

    public string CopyrightText => Strings.Format("About_Copyright", AppLinks.Publisher, AppLinks.LicenseName);

    public bool CanCheckForUpdates => _updates is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateStatus))]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    private bool _isChecking;

    public UpdateInfo? AvailableUpdate => _result?.Update;

    public bool HasUpdate => AvailableUpdate is not null;

    public string UpdateStatus => IsChecking
        ? Strings.Get("About_Checking")
        : _result?.Status switch
        {
            UpdateCheckStatus.UpToDate => Strings.Get("About_UpToDate"),
            UpdateCheckStatus.Failed => Strings.Get("About_CheckFailed"),
            UpdateCheckStatus.UpdateAvailable when _result.Update is { } u => Strings.Format("About_UpdateAvailable", UpdateChecker.Format(u.Version)),
            _ => Strings.Get("About_UpdatesHint"),
        };

    /// <summary>The language changed.</summary>
    public void RefreshTexts() => OnPropertyChanged(string.Empty);

    private bool CanCheck() => !IsChecking && _updates is not null;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckAsync()
    {
        if (_updates is null) return;
        IsChecking = true;
        try
        {
            _result = await _updates.CheckAsync(includeSkipped: true).ConfigureAwait(true);
        }
        finally
        {
            IsChecking = false;
            RaiseResult();
        }
    }

    private bool CanSkip() => _result?.Update is not null;

    [RelayCommand(CanExecute = nameof(CanSkip))]
    private void Skip()
    {
        if (_result?.Update is not { } update) return;
        _updates?.Skip(update);
        _result = new UpdateCheckResult(UpdateCheckStatus.UpToDate);
        RaiseResult();
    }

    private void RaiseResult()
    {
        OnPropertyChanged(nameof(AvailableUpdate));
        OnPropertyChanged(nameof(HasUpdate));
        OnPropertyChanged(nameof(UpdateStatus));
        SkipCommand.NotifyCanExecuteChanged();
    }
}

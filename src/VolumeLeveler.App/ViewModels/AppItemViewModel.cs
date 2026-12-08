using System.Globalization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VolumeLeveler.Core.Leveling;
using VolumeLeveler.Core.Localization;
using VolumeLeveler.Core.Mixer;
using VolumeLeveler.Core.Model;

namespace VolumeLeveler.ViewModels;

/// <summary>One row of the mixer (one application, possibly several audio sessions).</summary>
public sealed partial class AppItemViewModel : ObservableObject
{
    /// <summary>Meter scale: −60 dBFS … 0 dBFS.</summary>
    public const double MeterFloorDb = -60;

    /// <summary>How long after the user touched the slider incoming values are ignored (prevents fighting).</summary>
    private static readonly TimeSpan UserEditGrace = TimeSpan.FromMilliseconds(700);

    private readonly MainViewModel _owner;
    private AppRule _rule;
    private bool _updatingFromSnapshot;
    private DateTime _lastUserVolumeEdit = DateTime.MinValue;
    private DateTime _lastUserMuteEdit = DateTime.MinValue;
    private AppSnapshot? _last;

    public AppItemViewModel(MainViewModel owner, AppSnapshot snapshot, ImageSource? icon)
    {
        _owner = owner;
        Key = snapshot.Key;
        IsSystemSounds = snapshot.IsSystemSounds;
        Icon = icon;
        _rule = snapshot.Rule;
        _displayName = NameOf(snapshot);
        _volumePercent = Math.Round(snapshot.ManualVolume * 100);
        _isMuted = snapshot.Muted;
        _customTargetDb = snapshot.Rule.TargetDb ?? owner.TargetDb;
    }

    public string Key { get; }

    public bool IsSystemSounds { get; }

    public ImageSource? Icon { get; }

    public bool HasIcon => Icon is not null;

    /// <summary>Segoe glyph shown when no icon is available.</summary>
    public string Glyph => IsSystemSounds ? "" : "";

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    private string _subtitle = "";

    [ObservableProperty]
    private double _volumePercent;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private double _meterLevel;

    [ObservableProperty]
    private double _inputMeterLevel;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private string _gainText = "";

    [ObservableProperty]
    private string _gainToolTip = "";

    [ObservableProperty]
    private bool _isReducing;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private double _customTargetDb;

    public bool LevelingEnabled
    {
        get => _rule.LevelingEnabled;
        set => UpdateRule(r => r with { LevelingEnabled = value });
    }

    public bool IsVoiceChat
    {
        get => _rule.Mode == LevelingMode.VoiceChat;
        set => UpdateRule(r => r with { Mode = value ? LevelingMode.VoiceChat : LevelingMode.Normal });
    }

    public bool UseCustomTarget
    {
        get => _rule.TargetDb is not null;
        set => UpdateRule(r => r with { TargetDb = value ? CustomTargetDb : null });
    }

    public string CustomTargetText => CustomTargetDb.ToString("0 'dB'", CultureInfo.CurrentCulture);

    public string VolumeText => VolumePercent.ToString("0'%'", CultureInfo.CurrentCulture);

    public string MuteGlyph => IsMuted ? "" : "";

    public string MuteToolTip => Strings.Get(IsMuted ? "App_Unmute" : "App_Mute");

    public string VolumeName => Strings.Format("App_VolumeName", DisplayName);

    partial void OnVolumePercentChanged(double value)
    {
        OnPropertyChanged(nameof(VolumeText));
        if (_updatingFromSnapshot) return;
        _lastUserVolumeEdit = DateTime.UtcNow;
        _owner.Mixer.SetManualVolume(Key, (float)Math.Clamp(value / 100.0, 0, 1));
    }

    partial void OnIsMutedChanged(bool value)
    {
        OnPropertyChanged(nameof(MuteGlyph));
        OnPropertyChanged(nameof(MuteToolTip));
        if (_updatingFromSnapshot) return;
        _lastUserMuteEdit = DateTime.UtcNow;
        _owner.Mixer.SetMuted(Key, value);
    }

    partial void OnCustomTargetDbChanged(double value)
    {
        OnPropertyChanged(nameof(CustomTargetText));
        if (_updatingFromSnapshot || _rule.TargetDb is null) return;
        UpdateRule(r => r with { TargetDb = Math.Round(value) });
    }

    [RelayCommand]
    private void ToggleMute() => IsMuted = !IsMuted;

    [RelayCommand]
    private void ToggleExpanded() => IsExpanded = !IsExpanded;

    [RelayCommand]
    private void Exclude() => UpdateRule(r => r with { Excluded = true });

    /// <summary>Called by the owner when the stored rule changed.</summary>
    internal void SetRule(AppRule rule)
    {
        if (rule == _rule) return;
        _rule = rule;
        _updatingFromSnapshot = true;
        try
        {
            if (rule.TargetDb is double t) CustomTargetDb = t;
        }
        finally
        {
            _updatingFromSnapshot = false;
        }
        OnPropertyChanged(nameof(LevelingEnabled));
        OnPropertyChanged(nameof(IsVoiceChat));
        OnPropertyChanged(nameof(UseCustomTarget));
    }

    /// <summary>Applies the latest worker snapshot (UI thread).</summary>
    internal void Update(AppSnapshot s, double dtSeconds)
    {
        _updatingFromSnapshot = true;
        try
        {
            DisplayName = NameOf(s);
            Subtitle = BuildSubtitle(s);
            IsActive = s.IsActive;
            // A status computed before our mute command ran must not flip the button back.
            if (IsMuted != s.Muted && DateTime.UtcNow - _lastUserMuteEdit > UserEditGrace) IsMuted = s.Muted;
            double percent = Math.Round(s.ManualVolume * 100);
            if (DateTime.UtcNow - _lastUserVolumeEdit > UserEditGrace && Math.Abs(percent - VolumePercent) >= 1)
                VolumePercent = percent;
        }
        finally
        {
            _updatingFromSnapshot = false;
        }

        MeterLevel = Ballistics(MeterLevel, ToMeter(s.OutputPeakDb), dtSeconds);
        InputMeterLevel = Ballistics(InputMeterLevel, ToMeter(s.InputPeakDb), dtSeconds);

        _last = s;
        UpdateGainTexts(s);
    }

    /// <summary>The language changed.</summary>
    internal void RefreshTexts()
    {
        OnPropertyChanged(nameof(MuteToolTip));
        if (_last is not { } s) return;
        DisplayName = NameOf(s);
        Subtitle = BuildSubtitle(s);
        UpdateGainTexts(s);
    }

    partial void OnDisplayNameChanged(string value) => OnPropertyChanged(nameof(VolumeName));

    private void UpdateGainTexts(AppSnapshot s)
    {
        double reduction = s.GainReductionDb;
        IsReducing = s.IsLeveling && reduction < -0.5;
        if (!s.IsLeveling)
        {
            GainText = "";
            GainToolTip = Strings.Get("App_LevelingOffTip");
        }
        else
        {
            GainText = reduction > -0.05 ? "0 dB" : reduction.ToString("0.0 'dB'", CultureInfo.CurrentCulture).Replace('-', '−');
            string state = !s.IsActive ? " " + Strings.Get("App_NotPlaying")
                : s.IsGated ? " " + Strings.Get("App_Holding") : "";
            GainToolTip = Strings.Format("App_GainTip", Math.Abs(reduction).ToString("0.0", CultureInfo.CurrentCulture)) + state;
        }
    }

    private static string BuildSubtitle(AppSnapshot s)
    {
        string name = s.IsSystemSounds ? Strings.Get("App_SystemSoundsHint") : AppKeys.FileNameOf(s.Key);
        if (s.SessionCount > 1) name += " · " + Strings.Format("App_Streams", s.SessionCount);
        return name;
    }

    private static string NameOf(AppSnapshot s) => s.IsSystemSounds ? Strings.Get("App_SystemSounds") : s.DisplayName;

    internal static double ToMeter(double db) => Math.Clamp((db - MeterFloorDb) / -MeterFloorDb, 0, 1);

    /// <summary>Instant rise, ~1.2 s full-scale fall — like a hardware meter.</summary>
    private static double Ballistics(double previous, double target, double dt) =>
        target >= previous ? target : Math.Max(target, previous - dt / 1.2);

    private void UpdateRule(Func<AppRule, AppRule> change) => _owner.UpdateRule(Key, DisplayName, change);
}

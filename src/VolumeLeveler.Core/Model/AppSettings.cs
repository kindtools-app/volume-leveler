using VolumeLeveler.Core.Leveling;

namespace VolumeLeveler.Core.Model;

/// <summary>All persisted user settings. Immutable: create modified copies with <c>with</c>.</summary>
public sealed record AppSettings
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    /// <summary>Master switch for automatic leveling (the manual mixer keeps working when off).</summary>
    public bool LevelingEnabled { get; init; } = true;

    public double TargetDb { get; init; } = LevelerParameters.Default.TargetDb;
    public double GateDb { get; init; } = LevelerParameters.Default.GateDb;
    public double MaxBoostDb { get; init; } = LevelerParameters.Default.MaxBoostDb;
    public double MaxCutDb { get; init; } = LevelerParameters.Default.MaxCutDb;

    /// <summary>Whether apps without a stored rule are leveled automatically.</summary>
    public bool LevelNewApps { get; init; } = true;

    /// <summary>Output device endpoint id; null follows the Windows default device.</summary>
    public string? DeviceId { get; init; }

    /// <summary>Closing the window keeps the app running in the notification area.</summary>
    public bool CloseToTray { get; init; } = true;

    /// <summary>A soft sound plays after the user releases an app's volume slider.</summary>
    public bool VolumeSound { get; init; } = true;

    public IReadOnlyList<AppRule> Rules { get; init; } = [];

    /// <summary>The "still running in the notification area" balloon was shown once; it is not repeated.</summary>
    public bool TrayHintShown { get; init; }

    /// <summary>UI language code ("pl", "de", …); empty follows the Windows display language.</summary>
    public string Language { get; init; } = "";

    public ThemeMode Theme { get; init; } = ThemeMode.System;

    /// <summary>Exe / portable build: look for a newer release on GitHub once a day (the Store build never does).</summary>
    public bool CheckForUpdates { get; init; } = true;

    public DateTimeOffset? LastUpdateCheck { get; init; }

    /// <summary>Let other Kindtools apps of this user (Quick Pair) see the Leveler's app list, read-only.</summary>
    public bool ShareWithKindtoolsApps { get; init; } = true;

    /// <summary>A release the user chose to skip ("1.2.0"); newer ones are announced again.</summary>
    public string? SkippedVersion { get; init; }

    /// <summary>Base leveling parameters (normal profile, global target).</summary>
    public LevelerParameters BaseParameters =>
        new LevelerParameters(TargetDb, GateDb, MaxBoostDb, MaxCutDb, LevelerProfile.Normal).Sanitized();

    /// <summary>Parameters for an app, taking its mode and target override into account.</summary>
    public LevelerParameters ParametersFor(AppRule rule)
    {
        var b = BaseParameters;
        return (b with
        {
            TargetDb = rule.TargetDb ?? b.TargetDb,
            Profile = LevelerProfile.For(rule.Mode),
        }).Sanitized();
    }

    public AppRule? FindRule(string appKey)
    {
        foreach (var r in Rules)
            if (AppKeys.Comparer.Equals(r.AppKey, appKey)) return r;
        return null;
    }

    /// <summary>Stored rule, or the default rule for an app seen for the first time.</summary>
    public AppRule RuleFor(string appKey, string? displayName = null) =>
        FindRule(appKey) ?? DefaultRules.For(appKey, displayName, LevelNewApps);

    /// <summary>Returns a copy with the rule inserted or replaced (matched by key, case-insensitive).</summary>
    public AppSettings WithRule(AppRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var list = new List<AppRule>(Rules.Count + 1);
        bool replaced = false;
        foreach (var r in Rules)
        {
            if (AppKeys.Comparer.Equals(r.AppKey, rule.AppKey))
            {
                if (!replaced) list.Add(rule);
                replaced = true;
            }
            else list.Add(r);
        }
        if (!replaced) list.Add(rule);
        return this with { Rules = list };
    }

    public AppSettings WithoutRule(string appKey) =>
        this with { Rules = Rules.Where(r => !AppKeys.Comparer.Equals(r.AppKey, appKey)).ToList() };

    /// <summary>Fixes values that may come from a hand-edited or older settings file.</summary>
    public AppSettings Sanitized()
    {
        var p = BaseParameters;
        var rules = new List<AppRule>();
        var index = new Dictionary<string, (int Position, string OriginalKey)>(AppKeys.Comparer);
        foreach (var original in Rules ?? [])
        {
            if (original is null || string.IsNullOrWhiteSpace(original.AppKey)) continue;
            var r = original with { AppKey = AppKeys.Normalize(original.AppKey) };
            if (index.TryGetValue(r.AppKey, out var existing))
            {
                // The same key twice (hand-edited file): the first one wins. Two version folders of one app from an
                // older version (Discord's app-1.0.1 and app-1.0.2): the later one wins, rules are appended when created.
                if (AppKeys.Comparer.Equals(existing.OriginalKey, original.AppKey)) continue;
                rules.RemoveAt(existing.Position);
                foreach (var key in index.Keys.ToList())
                    if (index[key].Position > existing.Position) index[key] = (index[key].Position - 1, index[key].OriginalKey);
            }
            double? t = r.TargetDb is { } td && double.IsFinite(td)
                ? Math.Clamp(td, LevelerParameters.MinTargetDb, LevelerParameters.MaxTargetDb)
                : null;
            var mode = Enum.IsDefined(r.Mode) ? r.Mode : LevelingMode.Normal;
            index[r.AppKey] = (rules.Count, original.AppKey);
            rules.Add(r with { TargetDb = t, Mode = mode });
        }
        string? device = string.IsNullOrWhiteSpace(DeviceId) ? null : DeviceId;
        return this with
        {
            Version = CurrentVersion,
            Language = Localization.Strings.Normalize(Language),
            Theme = Enum.IsDefined(Theme) ? Theme : ThemeMode.System,
            SkippedVersion = string.IsNullOrWhiteSpace(SkippedVersion) ? null : SkippedVersion.Trim(),
            TargetDb = p.TargetDb,
            GateDb = p.GateDb,
            MaxBoostDb = p.MaxBoostDb,
            MaxCutDb = p.MaxCutDb,
            DeviceId = device,
            Rules = rules,
        };
    }
}

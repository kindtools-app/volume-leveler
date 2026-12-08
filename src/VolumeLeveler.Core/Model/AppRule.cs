using VolumeLeveler.Core.Leveling;

namespace VolumeLeveler.Core.Model;

/// <summary>Per-application settings, remembered by executable path (see <see cref="AppKeys"/>).</summary>
public sealed record AppRule
{
    /// <summary>Normalized identity of the app (full executable path or a <c>#</c>-prefixed pseudo key).</summary>
    public required string AppKey { get; init; }

    /// <summary>Last known friendly name, so the rule can be shown while the app is not running.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Whether the automatic leveler adjusts this app.</summary>
    public bool LevelingEnabled { get; init; } = true;

    public LevelingMode Mode { get; init; } = LevelingMode.Normal;

    /// <summary>Per-app target loudness override in dBFS; null uses the global target.</summary>
    public double? TargetDb { get; init; }

    /// <summary>Excluded apps are never leveled or adjusted (only a leftover from a crashed run is undone).</summary>
    public bool Excluded { get; init; }
}

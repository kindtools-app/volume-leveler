using VolumeLeveler.Core.Model;

namespace VolumeLeveler.Core.Mixer;

/// <summary>Immutable state of one app, published to the UI.</summary>
public sealed record AppSnapshot(
    string Key,
    string DisplayName,
    string? ExecutablePath,
    bool IsSystemSounds,
    int SessionCount,
    bool IsActive,
    float ManualVolume,
    float AppliedVolume,
    bool Muted,
    double InputPeakDb,
    double OutputPeakDb,
    double? LoudnessDb,
    double GainReductionDb,
    bool IsLeveling,
    bool IsGated,
    AppRule Rule);

/// <summary>Immutable state of the mixer after one tick.</summary>
public sealed record MixerSnapshot(string DeviceId, bool LevelingEnabled, IReadOnlyList<AppSnapshot> Apps, bool Returning = false)
{
    public static MixerSnapshot Empty { get; } = new("", false, []);
}

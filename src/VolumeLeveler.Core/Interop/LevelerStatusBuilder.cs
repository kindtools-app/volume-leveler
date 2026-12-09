using Kindtools.Common.Interop;
using VolumeLeveler.Core.Leveling;
using VolumeLeveler.Core.Mixer;

namespace VolumeLeveler.Core.Interop;

/// <summary>
/// Turns a mixer tick into the read-only status other Kindtools apps (Quick Pair) may see. Only what a user sees in
/// the Leveler's own list goes out: no meter readings, no loudness history, no program paths beyond the app key.
/// Values are rounded so the status changes only when something visible changes.
/// </summary>
public static class LevelerStatusBuilder
{
    public static LevelerStatus Build(MixerSnapshot mixer, string? deviceName)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        var apps = mixer.Apps
            .Where(a => !a.Rule.Excluded)
            .Select(a => new LevelerApp(
                a.Key,
                a.DisplayName,
                a.IsActive,
                a.Rule.LevelingEnabled && mixer.LevelingEnabled,
                a.Rule.Mode == LevelingMode.VoiceChat,
                a.Muted,
                Math.Round(Math.Clamp(a.ManualVolume, 0f, 1f), 2),
                a.IsLeveling && double.IsFinite(a.GainReductionDb) ? (int)Math.Clamp(Math.Round(a.GainReductionDb), -60, 40) : 0))
            .ToList();
        return new LevelerStatus(mixer.LevelingEnabled, deviceName, apps);
    }

    /// <summary>Value equality (records compare lists by reference).</summary>
    public static bool AreSame(LevelerStatus? a, LevelerStatus? b) =>
        ReferenceEquals(a, b) || (a is not null && b is not null
            && a.LevelingEnabled == b.LevelingEnabled
            && string.Equals(a.Device, b.Device, StringComparison.Ordinal)
            && a.Apps.SequenceEqual(b.Apps));
}

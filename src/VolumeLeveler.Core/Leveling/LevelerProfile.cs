namespace VolumeLeveler.Core.Leveling;

/// <summary>Time constants (in seconds) that define how quickly the leveler reacts.</summary>
/// <param name="DetectorTime">Smoothing of the loudness estimate (mean-square of the meter peaks).</param>
/// <param name="AttackTime">How fast the gain goes DOWN when the app gets louder than the target.</param>
/// <param name="ReleaseTime">How fast the gain comes back UP when the app gets quieter.</param>
public sealed record LevelerProfile(double DetectorTime, double AttackTime, double ReleaseTime)
{
    public static LevelerProfile Normal { get; } = new(DetectorTime: 1.2, AttackTime: 0.5, ReleaseTime: 4.0);

    public static LevelerProfile VoiceChat { get; } = new(DetectorTime: 0.35, AttackTime: 0.15, ReleaseTime: 0.9);

    public static LevelerProfile For(LevelingMode mode) => mode == LevelingMode.VoiceChat ? VoiceChat : Normal;
}

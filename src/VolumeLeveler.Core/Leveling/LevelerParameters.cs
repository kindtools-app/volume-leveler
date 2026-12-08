namespace VolumeLeveler.Core.Leveling;

/// <summary>Everything a <see cref="LevelingChannel"/> needs to compute its gain.</summary>
/// <param name="TargetDb">Desired loudness (dBFS of the smoothed meter level).</param>
/// <param name="GateDb">Peaks below this are treated as silence/noise: the leveler freezes.</param>
/// <param name="MaxBoostDb">Largest gain above the target reference (also the headroom reserved below the manual volume).</param>
/// <param name="MaxCutDb">Largest attenuation below the target reference (positive number).</param>
/// <param name="Profile">Timing.</param>
public sealed record LevelerParameters(
    double TargetDb,
    double GateDb,
    double MaxBoostDb,
    double MaxCutDb,
    LevelerProfile Profile)
{
    public const double MinTargetDb = -50, MaxTargetDb = -3;
    public const double MinGateDb = -80, MaxGateDb = -20;
    public const double MaxBoostLimitDb = 24, MaxCutLimitDb = 48;

    public static LevelerParameters Default { get; } =
        new(TargetDb: -18, GateDb: -50, MaxBoostDb: 6, MaxCutDb: 24, LevelerProfile.Normal);

    /// <summary>Returns a copy with every value forced into a sane range.</summary>
    public LevelerParameters Sanitized() => new(
        Clamp(TargetDb, MinTargetDb, MaxTargetDb, Default.TargetDb),
        Clamp(GateDb, MinGateDb, MaxGateDb, Default.GateDb),
        Clamp(MaxBoostDb, 0, MaxBoostLimitDb, Default.MaxBoostDb),
        Clamp(MaxCutDb, 0, MaxCutLimitDb, Default.MaxCutDb),
        new LevelerProfile(
            Clamp(Profile?.DetectorTime ?? double.NaN, 0.01, 30, LevelerProfile.Normal.DetectorTime),
            Clamp(Profile?.AttackTime ?? double.NaN, 0.01, 30, LevelerProfile.Normal.AttackTime),
            Clamp(Profile?.ReleaseTime ?? double.NaN, 0.01, 60, LevelerProfile.Normal.ReleaseTime)));

    private static double Clamp(double v, double min, double max, double fallback) =>
        double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;
}

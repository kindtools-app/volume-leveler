namespace VolumeLeveler.Core.Leveling;

/// <summary>
/// Pure, deterministic per-app leveling state machine. Feed it the (pre-volume) peak level of an
/// audio stream at a regular interval and it returns the gain (dB) that moves the stream toward
/// the target loudness.
/// <para>
/// Windows can only attenuate an application, so the gain is relative to a reference that sits
/// <c>MaxBoostDb</c> below the user's manual volume. The applied volume is
/// <c>manual × 10^((gain − MaxBoostDb)/20)</c> (see <see cref="VolumeFactor"/>), which by
/// construction never exceeds the manual volume.
/// </para>
/// Not thread-safe; owned by a single thread.
/// </summary>
public sealed class LevelingChannel
{
    /// <summary>Larger time steps (e.g. after the PC resumed from sleep) are clamped to this.</summary>
    public const double MaxStepSeconds = 0.25;

    /// <summary>Peaks are clamped to this (float pipelines can exceed 0 dBFS slightly).</summary>
    public const double MaxPeak = 4.0;

    private double _meanSquare;

    /// <param name="initialGainDb">
    /// Starting gain. NaN (the default) means "not decided yet": the app stays at its manual volume
    /// until the first non-silent audio arrives, and the gain then starts directly at the value that
    /// audio calls for (no full-volume blast while the attack catches up, no cut for an app that has
    /// only ever been silent).
    /// </param>
    public LevelingChannel(double initialGainDb = double.NaN)
    {
        GainDb = initialGainDb;
    }

    /// <summary>Current gain in dB relative to the target reference (see class remarks); NaN until decided.</summary>
    public double GainDb { get; private set; }

    /// <summary>Smoothed loudness estimate in dBFS, or null before any non-silent audio was seen.</summary>
    public double? LoudnessDb => HasEstimate ? Decibels.FromPower(_meanSquare) : null;

    public bool HasEstimate { get; private set; }

    /// <summary>True when the last processed sample was below the silence gate.</summary>
    public bool IsGated { get; private set; } = true;

    /// <summary>Advances the channel by <paramref name="dtSeconds"/> with a new meter reading.</summary>
    /// <param name="peak">Linear peak amplitude of the stream before the session volume (0..1).</param>
    /// <param name="adjustGain">False only updates the loudness estimate (leveling switched off).</param>
    /// <returns>The new gain in dB.</returns>
    public double Process(double peak, double dtSeconds, LevelerParameters p, bool adjustGain = true)
    {
        ArgumentNullException.ThrowIfNull(p);
        if (!double.IsFinite(dtSeconds) || dtSeconds <= 0) return GainDb;
        double dt = Math.Min(dtSeconds, MaxStepSeconds);

        if (!double.IsFinite(peak) || peak < 0) peak = 0;
        peak = Math.Min(peak, MaxPeak);

        // Silence gate: below the threshold neither the loudness estimate nor the gain moves.
        // This is what prevents "pumping" (the noise floor being boosted during pauses).
        if (Decibels.FromLinear(peak) < p.GateDb)
        {
            IsGated = true;
            return GainDb;
        }

        IsGated = false;
        double power = peak * peak;
        if (!HasEstimate)
        {
            _meanSquare = power;
            HasEstimate = true;
        }
        else
        {
            _meanSquare += (power - _meanSquare) * Coefficient(dt, p.Profile.DetectorTime);
        }

        if (!adjustGain) return GainDb;

        double desired = Math.Clamp(p.TargetDb - Decibels.FromPower(_meanSquare), -p.MaxCutDb, p.MaxBoostDb);
        if (double.IsNaN(GainDb))
        {
            GainDb = desired;
            return GainDb;
        }

        double tau = desired < GainDb ? p.Profile.AttackTime : p.Profile.ReleaseTime;
        GainDb += (desired - GainDb) * Coefficient(dt, tau);

        // Limits also apply if the limits were tightened while the gain was outside them.
        GainDb = Math.Clamp(GainDb, -p.MaxCutDb, p.MaxBoostDb);
        return GainDb;
    }

    /// <summary>Sets the gain directly (leveling resumed mid-return: start from the volume now playing).</summary>
    public void SetGain(double gainDb, LevelerParameters p)
    {
        ArgumentNullException.ThrowIfNull(p);
        if (double.IsFinite(gainDb)) GainDb = Math.Clamp(gainDb, -p.MaxCutDb, p.MaxBoostDb);
    }

    /// <summary>One-pole smoothing coefficient: fraction of the remaining distance covered in <paramref name="dt"/>.</summary>
    internal static double Coefficient(double dt, double timeConstant) =>
        timeConstant <= 0 ? 1.0 : 1.0 - Math.Exp(-dt / timeConstant);

    /// <summary>Converts a gain into a volume factor (0..1) to multiply the manual volume with.</summary>
    public static double VolumeFactor(double gainDb, LevelerParameters p) =>
        double.IsNaN(gainDb) ? 1.0 : Math.Clamp(Decibels.ToLinear(gainDb - p.MaxBoostDb), 0.0, 1.0);
}

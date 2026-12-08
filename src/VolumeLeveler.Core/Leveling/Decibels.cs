namespace VolumeLeveler.Core.Leveling;

/// <summary>Small helpers for converting between linear amplitude and decibels.</summary>
public static class Decibels
{
    /// <summary>Floor used for "silence" so log10 never sees zero.</summary>
    public const double MinDb = -120.0;

    public static double FromLinear(double amplitude)
    {
        if (double.IsNaN(amplitude) || amplitude <= 0) return MinDb;
        return Math.Max(MinDb, 20.0 * Math.Log10(amplitude));
    }

    /// <summary>Converts a mean-square (power) value to decibels.</summary>
    public static double FromPower(double power)
    {
        if (double.IsNaN(power) || power <= 0) return MinDb;
        return Math.Max(MinDb, 10.0 * Math.Log10(power));
    }

    public static double ToLinear(double db) => db <= MinDb ? 0.0 : Math.Pow(10.0, db / 20.0);
}

namespace VolumeLeveler.Core.Mixer;

/// <summary>How often the audio worker polls (B7: less CPU and battery while nothing needs fast updates).</summary>
public static class TickPolicy
{
    /// <summary>~33 Hz: leveling something, or the window shows live meters.</summary>
    public static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(30);

    /// <summary>4 Hz: nothing is playing or leveling is off, and the window is hidden.</summary>
    public static readonly TimeSpan Idle = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Idle when the window is hidden and there is nothing to level: the master switch is off, or no app is playing.
    /// New sessions wake the worker at once, so a starting app is picked up without waiting for the next tick.
    /// </summary>
    public static TimeSpan IntervalFor(MixerSnapshot snapshot, bool windowVisible)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (windowVisible || snapshot.Returning) return Fast; // a gentle return needs smooth steps
        bool work = snapshot.LevelingEnabled && snapshot.Apps.Any(a => a.IsActive && a.IsLeveling);
        return work ? Fast : Idle;
    }
}

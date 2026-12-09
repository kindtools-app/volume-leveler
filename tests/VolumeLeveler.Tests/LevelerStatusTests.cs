using VolumeLeveler.Core.Interop;
using VolumeLeveler.Core.Leveling;
using VolumeLeveler.Core.Mixer;
using VolumeLeveler.Core.Model;

namespace VolumeLeveler.Tests;

public class LevelerStatusTests
{
    private static AppSnapshot App(string key, double gainDb = -3.4, bool leveling = true, bool excluded = false, LevelingMode mode = LevelingMode.Normal) =>
        new(key, key + " name", null, false, 1, true, 0.756f, 0.5f, false, -10, -14, -20, gainDb, leveling, false,
            new AppRule { AppKey = key, Mode = mode, Excluded = excluded });

    [Fact]
    public void Builds_a_rounded_status_without_excluded_apps()
    {
        var mixer = new MixerSnapshot("dev", true, [App("a", mode: LevelingMode.VoiceChat), App("b", excluded: true), App("c", gainDb: 5.6, leveling: false)]);
        var status = LevelerStatusBuilder.Build(mixer, "Speakers");
        Assert.True(status.LevelingEnabled);
        Assert.Equal("Speakers", status.Device);
        Assert.Equal(["a", "c"], status.Apps.Select(a => a.Key));
        Assert.Equal(-3, status.Apps[0].GainDb);
        Assert.True(status.Apps[0].VoiceChat);
        Assert.Equal(0.76, status.Apps[0].Volume);
        Assert.Equal(0, status.Apps[1].GainDb); // not leveling right now
    }

    [Fact]
    public void Tiny_meter_changes_do_not_count_as_a_change()
    {
        var one = LevelerStatusBuilder.Build(new MixerSnapshot("dev", true, [App("a", gainDb: -3.1)]), "S");
        var two = LevelerStatusBuilder.Build(new MixerSnapshot("dev", true, [App("a", gainDb: -2.9)]), "S");
        var three = LevelerStatusBuilder.Build(new MixerSnapshot("dev", true, [App("a", gainDb: -6)]), "S");
        Assert.True(LevelerStatusBuilder.AreSame(one, two));
        Assert.False(LevelerStatusBuilder.AreSame(one, three));
        Assert.False(LevelerStatusBuilder.AreSame(one, null));
    }

    [Fact]
    public void Infinite_gain_is_reported_as_zero()
    {
        var status = LevelerStatusBuilder.Build(new MixerSnapshot("dev", true, [App("a", gainDb: double.NegativeInfinity)]), null);
        Assert.Equal(0, status.Apps[0].GainDb);
    }
}

public class TickPolicyTests
{
    private static AppSnapshot App(bool active, bool leveling) =>
        new("a", "a", null, false, 1, active, 1, 1, false, -10, -10, -20, 0, leveling, false, new AppRule { AppKey = "a" });

    [Fact]
    public void Polls_fast_only_when_needed()
    {
        Assert.Equal(TickPolicy.Fast, TickPolicy.IntervalFor(MixerSnapshot.Empty, windowVisible: true));
        Assert.Equal(TickPolicy.Idle, TickPolicy.IntervalFor(MixerSnapshot.Empty, windowVisible: false));
        Assert.Equal(TickPolicy.Fast, TickPolicy.IntervalFor(new MixerSnapshot("d", true, [App(true, true)]), false));
        Assert.Equal(TickPolicy.Idle, TickPolicy.IntervalFor(new MixerSnapshot("d", true, [App(false, true)]), false));
        Assert.Equal(TickPolicy.Idle, TickPolicy.IntervalFor(new MixerSnapshot("d", true, [App(true, false)]), false));
        Assert.Equal(TickPolicy.Idle, TickPolicy.IntervalFor(new MixerSnapshot("d", false, [App(true, true)]), false));
    }
}

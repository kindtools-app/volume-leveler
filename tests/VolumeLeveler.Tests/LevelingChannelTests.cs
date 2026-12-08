using VolumeLeveler.Core.Leveling;

namespace VolumeLeveler.Tests;

public class LevelingChannelTests
{
    private const double Dt = 1.0 / 30;

    private static readonly LevelerParameters Defaults = LevelerParameters.Default;

    private static double Run(LevelingChannel ch, double peak, double seconds, LevelerParameters p, double dt = Dt)
    {
        int steps = (int)Math.Round(seconds / dt);
        for (int i = 0; i < steps; i++) ch.Process(peak, dt, p);
        return ch.GainDb;
    }

    private static double Lin(double db) => Math.Pow(10, db / 20);

    [Fact]
    public void Loud_steady_signal_converges_to_target()
    {
        var ch = new LevelingChannel();
        // Steady -6 dBFS signal, target -18 → 12 dB cut.
        double gain = Run(ch, Lin(-6), 30, Defaults);
        Assert.Equal(-12, gain, 1);
        Assert.Equal(-6, ch.LoudnessDb!.Value, 1);
        Assert.False(ch.IsGated);
    }

    [Fact]
    public void Quiet_signal_is_boosted_only_up_to_max_boost()
    {
        var ch = new LevelingChannel();
        double gain = Run(ch, Lin(-40), 60, Defaults); // wants +22 dB
        Assert.Equal(Defaults.MaxBoostDb, gain, 2);
    }

    [Fact]
    public void Very_loud_signal_is_cut_only_down_to_max_cut()
    {
        var p = Defaults with { TargetDb = -45, MaxCutDb = 24 };
        var ch = new LevelingChannel();
        double gain = Run(ch, 1.0, 30, p); // wants -45 dB
        Assert.Equal(-24, gain, 2);
    }

    [Fact]
    public void Gain_never_leaves_limits_even_after_limits_shrink()
    {
        var ch = new LevelingChannel();
        Run(ch, 1.0, 30, Defaults with { MaxCutDb = 40, TargetDb = -40 });
        Assert.True(ch.GainDb < -30);
        ch.Process(1.0, Dt, Defaults with { MaxCutDb = 10, TargetDb = -40 });
        Assert.True(ch.GainDb >= -10 - 1e-9);
    }

    [Fact]
    public void Silence_after_audio_does_not_move_gain_or_loudness()
    {
        var ch = new LevelingChannel();
        Run(ch, Lin(-6), 30, Defaults);
        double gain = ch.GainDb;
        double loudness = ch.LoudnessDb!.Value;

        Run(ch, 0, 120, Defaults);                 // digital silence
        Run(ch, Lin(Defaults.GateDb - 5), 120, Defaults); // noise floor below the gate

        Assert.Equal(gain, ch.GainDb, 12);
        Assert.Equal(loudness, ch.LoudnessDb!.Value, 12);
        Assert.True(ch.IsGated);
    }

    [Fact]
    public void Noise_below_gate_from_the_start_is_never_boosted()
    {
        var ch = new LevelingChannel(initialGainDb: 0);
        Run(ch, Lin(-65), 60, Defaults);
        Assert.Equal(0, ch.GainDb);
        Assert.False(ch.HasEstimate);
        Assert.Null(ch.LoudnessDb);
    }

    [Fact]
    public void Speech_with_pauses_does_not_pump()
    {
        // 200 ms of speech at -10 dBFS alternating with 300 ms of near-silence (below the gate).
        var ch = new LevelingChannel();
        var gains = new List<double>();
        for (int cycle = 0; cycle < 120; cycle++)
        {
            for (int i = 0; i < 6; i++) ch.Process(Lin(-10), Dt, Defaults);
            for (int i = 0; i < 9; i++) gains.Add(ch.Process(Lin(-70), Dt, Defaults));
        }
        var settled = gains.Skip(gains.Count / 2).ToList();
        Assert.True(settled.Max() - settled.Min() < 0.5, $"gain swung {settled.Max() - settled.Min():0.00} dB");
        Assert.Equal(-8, settled.Last(), 0); // target -18 vs speech -10 → about -8 dB
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.15)]
    public void Attack_follows_its_time_constant(double attack)
    {
        // Instant detector isolates the gain smoothing.
        var p = Defaults with { Profile = new LevelerProfile(DetectorTime: 1e-6, AttackTime: attack, ReleaseTime: 5) };
        var ch = new LevelingChannel(initialGainDb: 0);
        const double dt = 0.001;
        Run(ch, Lin(-8), attack, p, dt); // desired = -10 dB
        // One time constant covers 1 - 1/e ≈ 63.2 % of the distance.
        Assert.Equal(-10 * (1 - Math.Exp(-1)), ch.GainDb, 1);
    }

    [Fact]
    public void Release_follows_its_time_constant()
    {
        var p = Defaults with { Profile = new LevelerProfile(DetectorTime: 1e-6, AttackTime: 0.1, ReleaseTime: 2.0) };
        var ch = new LevelingChannel(initialGainDb: -10);
        const double dt = 0.001;
        Run(ch, Lin(-18), 2.0, p, dt); // signal exactly at target → desired 0 dB
        Assert.Equal(-10 * Math.Exp(-1), ch.GainDb, 1);
    }

    [Fact]
    public void Normal_mode_attacks_faster_than_it_releases()
    {
        var p = Defaults with { Profile = LevelerProfile.Normal with { DetectorTime = 1e-6 } };
        double down = TimeToReach(new LevelingChannel(0), Lin(-8), -9, p);   // toward -10
        double up = TimeToReach(new LevelingChannel(-10), Lin(-18), -1, p);  // toward 0
        Assert.True(down < up / 4, $"attack {down:0.00}s vs release {up:0.00}s");
    }

    [Fact]
    public void Voice_mode_converges_much_faster_than_normal_mode()
    {
        double normal = TimeToReach(new LevelingChannel(0), Lin(-6), -11, Defaults with { Profile = LevelerProfile.Normal });
        double voice = TimeToReach(new LevelingChannel(0), Lin(-6), -11, Defaults with { Profile = LevelerProfile.VoiceChat });
        Assert.True(voice < normal / 2, $"voice {voice:0.00}s vs normal {normal:0.00}s");
        Assert.True(voice < 1.0, $"voice mode should settle within a second, took {voice:0.00}s");
    }

    [Fact]
    public void Voice_mode_evens_out_loud_and_quiet_speakers()
    {
        var p = Defaults with { Profile = LevelerProfile.VoiceChat };
        var ch = new LevelingChannel();
        Run(ch, Lin(-8), 3, p);   // loud speaker
        double loudOut = -8 + ch.GainDb;
        Run(ch, Lin(-24), 6, p);  // quiet speaker
        double quietOut = -24 + ch.GainDb;
        // Input differs by 16 dB; output differs by far less (limited by max boost).
        Assert.True(Math.Abs(loudOut - quietOut) < 7, $"loud {loudOut:0.0} vs quiet {quietOut:0.0}");
    }

    [Fact]
    public void Huge_time_step_is_clamped()
    {
        var p = Defaults with { Profile = new LevelerProfile(1e-6, 0.5, 4) };
        var a = new LevelingChannel(0);
        var b = new LevelingChannel(0);
        a.Process(Lin(-6), 3600, p); // PC resumed from sleep
        b.Process(Lin(-6), LevelingChannel.MaxStepSeconds, p);
        Assert.Equal(b.GainDb, a.GainDb, 12);
    }

    [Theory]
    [InlineData(double.NaN, Dt)]
    [InlineData(double.PositiveInfinity, Dt)]
    [InlineData(-1.0, Dt)]
    [InlineData(0.5, double.NaN)]
    [InlineData(0.5, -1.0)]
    [InlineData(0.5, 0.0)]
    public void Invalid_input_never_corrupts_state(double peak, double dt)
    {
        var ch = new LevelingChannel(-3);
        ch.Process(peak, dt, Defaults);
        Assert.True(double.IsFinite(ch.GainDb));
        Assert.InRange(ch.GainDb, -Defaults.MaxCutDb, Defaults.MaxBoostDb);
    }

    [Theory]
    [InlineData(-30.0)]
    [InlineData(0.0)]
    [InlineData(6.0)]
    [InlineData(40.0)]
    public void Volume_factor_never_exceeds_manual_volume(double gain)
    {
        double f = LevelingChannel.VolumeFactor(gain, Defaults);
        Assert.InRange(f, 0, 1);
    }

    [Fact]
    public void Volume_factor_is_one_at_full_boost_and_reduced_by_headroom_at_target()
    {
        Assert.Equal(1.0, LevelingChannel.VolumeFactor(Defaults.MaxBoostDb, Defaults), 9);
        Assert.Equal(Lin(-Defaults.MaxBoostDb), LevelingChannel.VolumeFactor(0, Defaults), 9);
    }

    [Fact]
    public void AdjustGain_false_only_updates_loudness()
    {
        var ch = new LevelingChannel(2);
        Run(ch, Lin(-6), 5, Defaults);
        var frozen = new LevelingChannel(2);
        for (int i = 0; i < 150; i++) frozen.Process(Lin(-6), Dt, Defaults, adjustGain: false);
        Assert.Equal(2, frozen.GainDb);
        Assert.Equal(-6, frozen.LoudnessDb!.Value, 1);
    }

    [Fact]
    public void Undecided_gain_keeps_manual_volume_then_snaps_on_first_audio()
    {
        var ch = new LevelingChannel();
        Assert.True(double.IsNaN(ch.GainDb));
        Assert.Equal(1.0, LevelingChannel.VolumeFactor(ch.GainDb, Defaults));
        ch.Process(0, Dt, Defaults); // silence: still undecided
        Assert.True(double.IsNaN(ch.GainDb));
        ch.Process(Lin(-6), Dt, Defaults);
        Assert.Equal(-12, ch.GainDb, 6); // straight to the value the audio calls for
    }

    [Fact]
    public void Sanitized_parameters_are_clamped_and_finite()
    {
        var p = new LevelerParameters(double.NaN, 10, -5, 1000, new LevelerProfile(0, double.PositiveInfinity, -1)).Sanitized();
        Assert.Equal(LevelerParameters.Default.TargetDb, p.TargetDb);
        Assert.Equal(LevelerParameters.MaxGateDb, p.GateDb);
        Assert.Equal(0, p.MaxBoostDb);
        Assert.Equal(LevelerParameters.MaxCutLimitDb, p.MaxCutDb);
        Assert.True(p.Profile.DetectorTime > 0 && double.IsFinite(p.Profile.AttackTime) && p.Profile.ReleaseTime > 0);
    }

    private static double TimeToReach(LevelingChannel ch, double peak, double gainDb, LevelerParameters p)
    {
        bool down = ch.GainDb > gainDb;
        for (int i = 1; i < 30 * 120; i++)
        {
            ch.Process(peak, Dt, p);
            if (down ? ch.GainDb <= gainDb : ch.GainDb >= gainDb) return i * Dt;
        }
        return double.PositiveInfinity;
    }
}

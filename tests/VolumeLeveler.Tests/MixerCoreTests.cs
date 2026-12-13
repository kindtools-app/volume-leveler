using System.Runtime.InteropServices;
using VolumeLeveler.Core.Leveling;
using VolumeLeveler.Core.Mixer;
using VolumeLeveler.Core.Model;
using VolumeLeveler.Core.Persistence;

namespace VolumeLeveler.Tests;

public class MixerCoreTests
{
    private const double Dt = 1.0 / 30;
    private const string Player = @"C:\Program Files\Player\player.exe";
    private const string Chat = @"C:\Users\Łucja\AppData\Local\Discord\app-1.0\Discord.exe";

    private readonly FakeSessionSource _source = new();
    private readonly FakeClock _clock = new();
    private readonly VolumeJournal _journal = new(path: null);
    private readonly List<string> _log = [];

    private MixerCore NewCore(AppSettings? settings = null, IAudioSessionSource? source = null, VolumeJournal? journal = null) =>
        new(source ?? _source, settings ?? new AppSettings(), journal ?? _journal, _log.Add);

    private MixerSnapshot RunFor(MixerCore core, double seconds)
    {
        MixerSnapshot snap = MixerSnapshot.Empty;
        int steps = (int)Math.Round(seconds / Dt);
        for (int i = 0; i < steps; i++) snap = core.Tick(_clock.Advance(Dt));
        return snap;
    }

    private static double Lin(double db) => Math.Pow(10, db / 20);

    private static double Db(double v) => 20 * Math.Log10(v);

    [Fact]
    public void Kindtools_feedback_sounds_are_neither_listed_nor_leveled()
    {
        var qp = _source.Add("qp", @"C:\Tools\Quick Pair\QuickPair.exe", pid: 7);
        var own = _source.Add("own", @"C:\Somewhere\Leveler-renamed.exe", pid: Environment.ProcessId);
        _source.Add("s1", Player, pid: 1);
        float qpVolume = qp.Volume, ownVolume = own.Volume;
        using var core = NewCore();

        var snap = RunFor(core, 2);

        Assert.Single(snap.Apps, a => !a.IsSystemSounds);
        Assert.Equal(qpVolume, qp.Volume);
        Assert.Equal(ownVolume, own.Volume);
    }

    [Fact]
    public void Sessions_of_the_same_executable_are_grouped_into_one_app()
    {
        var a = _source.Add("s1", Player, pid: 1);
        var b = _source.Add("s2", Player.ToUpperInvariant(), pid: 2); // case differs: same app
        _source.Add("s3", Chat, pid: 3);
        using var core = NewCore();

        var snap = RunFor(core, 1);

        Assert.Equal(2, snap.Apps.Count);
        var player = snap.Apps.Single(x => x.Key.EndsWith("player.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, player.SessionCount);
        Assert.Equal(a.Volume, b.Volume, 4); // both sessions get the same volume
    }

    [Fact]
    public void Loud_app_is_turned_down_and_never_above_the_manual_volume()
    {
        var s = _source.Add("s1", Player, peak: (float)Lin(-3), volume: 0.8f);
        using var core = NewCore();

        var snap = RunFor(core, 20);

        var app = snap.Apps.Single();
        Assert.Equal(0.8f, app.ManualVolume, 4);
        // target -18, signal -3: gain -15, minus the 6 dB headroom → 21 dB below the manual volume.
        Assert.Equal(-21, Db(s.Volume / 0.8), 0);
        Assert.All(s.Writes, w => Assert.True(w <= 0.8f + 1e-6, $"wrote {w} above manual 0.8"));
        Assert.True(app.IsLeveling);
    }

    [Fact]
    public void Quiet_app_is_raised_at_most_to_the_manual_volume()
    {
        var s = _source.Add("s1", Player, peak: (float)Lin(-45), volume: 0.6f);
        using var core = NewCore();
        RunFor(core, 60);
        Assert.Equal(0.6f, s.Volume, 3);
        Assert.All(s.Writes, w => Assert.True(w <= 0.6f + 1e-6));
    }

    [Fact]
    public void Two_apps_with_different_loudness_end_up_equally_loud()
    {
        var loud = _source.Add("s1", Player, peak: (float)Lin(-4), pid: 1);
        var quiet = _source.Add("s2", Chat, peak: (float)Lin(-16), pid: 2);
        using var core = NewCore(new AppSettings().WithRule(new AppRule { AppKey = Chat, Mode = LevelingMode.Normal }));
        RunFor(core, 40);
        double loudOut = -4 + Db(loud.Volume);
        double quietOut = -16 + Db(quiet.Volume);
        Assert.Equal(loudOut, quietOut, 0);
    }

    [Fact]
    public void Inactive_app_gets_its_manual_volume_back_after_a_short_delay()
    {
        var s = _source.Add("s1", Player, peak: (float)Lin(-3));
        using var core = NewCore();
        RunFor(core, 10);
        Assert.True(s.Volume < 0.5f);

        s.State = SessionState.Inactive;
        s.Peak = 0;
        RunFor(core, MixerCore.InactiveRestoreDelaySeconds / 2);
        Assert.True(s.Volume < 0.5f, "should not restore immediately (stream restarts are common)");
        RunFor(core, MixerCore.InactiveRestoreDelaySeconds / 2 + MixerCore.ReturnSeconds + 0.1);
        Assert.Equal(1f, s.Volume, 4);

        // Playing again: the remembered gain is applied right away, no full-volume blast.
        s.State = SessionState.Active;
        s.Peak = (float)Lin(-3);
        RunFor(core, Dt * 2);
        Assert.True(s.Volume < 0.5f);
    }

    [Fact]
    public void Disappearing_session_is_released_and_app_removed()
    {
        _source.Add("s1", Player, pid: 1);
        var chat = _source.Add("s2", Chat, pid: 2);
        using var core = NewCore();
        RunFor(core, 1);

        _source.Sessions.Remove(chat);
        core.RequestRefresh();
        var snap = RunFor(core, Dt);

        Assert.Single(snap.Apps);
        Assert.Equal(1, core.SessionCount);
        Assert.Equal(1, _source.LiveHandles);
    }

    [Fact]
    public void Session_dying_mid_update_is_dropped_without_affecting_others()
    {
        var a = _source.Add("s1", Player, peak: (float)Lin(-3), pid: 1);
        var b = _source.Add("s2", Chat, peak: (float)Lin(-3), pid: 2);
        using var core = NewCore();
        RunFor(core, 2);

        b.Failure = new COMException("AUDCLNT_E_DEVICE_INVALIDATED", unchecked((int)0x88890004));
        _source.Sessions.Remove(b);
        var snap = RunFor(core, 3);

        Assert.Single(snap.Apps);
        Assert.Equal(1, _source.LiveHandles);
        Assert.True(a.Volume < 0.5f, "the healthy app keeps being leveled");
        Assert.Contains(_log, l => l.Contains("unusable", StringComparison.Ordinal));
    }

    [Fact]
    public void Session_failing_during_a_volume_write_is_dropped()
    {
        var s = _source.Add("s1", Player, peak: (float)Lin(-3));
        using var core = NewCore();
        RunFor(core, 1);
        s.BeforeWrite = _ => throw new COMException("gone");
        s.Peak = (float)Lin(-20); // forces a different volume → a write
        RunFor(core, 3);          // must not throw; the session is dropped and re-discovered
        Assert.Contains(_log, l => l.Contains("unusable", StringComparison.Ordinal));
        Assert.True(_source.LiveHandles <= 1, $"{_source.LiveHandles} handles leaked");
        Assert.Equal(_source.LiveHandles, core.SessionCount);
    }

    [Fact]
    public void External_volume_change_becomes_the_new_manual_volume()
    {
        var s = _source.Add("s1", Player, peak: (float)Lin(-3));
        using var core = NewCore();
        RunFor(core, 10);
        float factor = s.Volume; // manual is 1.0

        s.Volume = 0.5f * factor; // user halves the app in the Windows mixer
        var snap = RunFor(core, Dt * 3);

        Assert.Equal(0.5f, snap.Apps.Single().ManualVolume, 2);
    }

    [Fact]
    public void Manual_volume_and_mute_are_applied_immediately()
    {
        var s = _source.Add("s1", Player, peak: 0f);
        using var core = NewCore(new AppSettings { LevelingEnabled = false });
        RunFor(core, 0.5);

        Assert.True(core.SetManualVolume(Player, 0.3f));
        Assert.Equal(0.3f, s.Volume, 4);
        Assert.True(core.SetMuted(Player, true));
        Assert.True(s.Muted);
        var snap = RunFor(core, Dt);
        Assert.True(snap.Apps.Single().Muted);
        Assert.Equal(0.3f, snap.Apps.Single().ManualVolume, 4);
        Assert.False(core.SetManualVolume(@"C:\not\running.exe", 0.1f));
    }

    [Fact]
    public void Excluded_app_is_never_written()
    {
        var s = _source.Add("s1", Player, peak: (float)Lin(-3), volume: 0.7f);
        var settings = new AppSettings().WithRule(new AppRule { AppKey = Player, Excluded = true });
        using var core = NewCore(settings);
        RunFor(core, 10);
        Assert.Empty(s.Writes);
        Assert.False(core.SetManualVolume(Player, 0.1f));
        Assert.False(core.SetMuted(Player, true));
        core.ReleaseAll();
        Assert.Empty(s.Writes);
        Assert.Equal(0.7f, s.Volume);
    }

    [Fact]
    public void Excluding_an_app_returns_it_gently_then_leaves_it_alone()
    {
        var s = _source.Add("s1", Player, peak: (float)Lin(-3), volume: 0.9f);
        using var core = NewCore();
        RunFor(core, 10);
        Assert.True(s.Volume < 0.5f);

        core.ApplySettings(new AppSettings().WithRule(new AppRule { AppKey = Player, Excluded = true }));
        Assert.True(s.Volume < 0.5f); // no instant jump
        RunFor(core, 0.5);
        Assert.True(s.Volume > 0.2f && s.Volume < 0.89f);
        RunFor(core, 0.6);
        Assert.Equal(0.9f, s.Volume, 4);
        int writes = s.Writes.Count;
        RunFor(core, 5);
        Assert.Equal(writes, s.Writes.Count);
        Assert.Equal(0, _journal.Count);
    }

    [Fact]
    public void Disabling_leveling_globally_returns_volumes_gently_over_a_second()
    {
        var s = _source.Add("s1", Player, peak: (float)Lin(-3), volume: 0.9f);
        using var core = NewCore();
        RunFor(core, 10);
        float reduced = s.Volume;
        core.ApplySettings(new AppSettings { LevelingEnabled = false });
        RunFor(core, Dt);
        Assert.True(s.Volume < 0.5f * (reduced + 0.9f)); // one tick moves only a little
        Assert.Equal(1, _journal.Count); // still below manual: the journal entry stays
        RunFor(core, 0.5);
        Assert.True(s.Volume > reduced && s.Volume < 0.89f);
        RunFor(core, 0.6);
        Assert.Equal(0.9f, s.Volume, 5);
        Assert.Equal(0, _journal.Count);
    }

    [Fact]
    public void ReleaseAll_restores_every_app_and_releases_every_handle()
    {
        var a = _source.Add("s1", Player, peak: (float)Lin(-3), volume: 0.9f, pid: 1);
        var b = _source.Add("s2", Chat, peak: (float)Lin(-2), volume: 0.4f, pid: 2);
        var core = NewCore();
        RunFor(core, 10);
        Assert.True(a.Volume < 0.9f && b.Volume < 0.4f);

        core.ApplySettings(new AppSettings { LevelingEnabled = false });
        core.Dispose(); // instant, even with a gentle return pending

        Assert.Equal(0.9f, a.Volume, 4);
        Assert.Equal(0.4f, b.Volume, 4);
        Assert.Equal(0, _source.LiveHandles);
        Assert.Equal(0, _journal.Count);
        core.Dispose(); // idempotent
    }

    [Fact]
    public void Journal_records_manual_volume_before_the_first_reduction()
    {
        var s = _source.Add("s1", Player, peak: (float)Lin(-3), volume: 0.8f);
        bool checkedOnce = false;
        s.BeforeWrite = v =>
        {
            if (v >= 0.8f - 1e-4 || checkedOnce) return;
            checkedOnce = true;
            Assert.True(_journal.TryGet(_source.DeviceId, Player, out float recorded), "journal must be written before reducing");
            Assert.Equal(0.8f, recorded, 4);
            Assert.False(_journal.IsDirty, "the journal must already be saved to disk");
        };
        using var core = NewCore();
        RunFor(core, 3);
        Assert.True(checkedOnce);
    }

    [Fact]
    public void Leftover_reduction_from_a_crashed_run_is_restored_from_the_journal()
    {
        _journal.Set(_source.DeviceId, Player, 0.9f);
        var s = _source.Add("s1", Player, peak: 0f, volume: 0.2f); // we left it at 0.2 when we crashed
        s.State = SessionState.Inactive;
        using var core = NewCore();
        var snap = RunFor(core, 2);
        Assert.Equal(0.9f, snap.Apps.Single().ManualVolume, 4);
        Assert.Equal(0.9f, s.Volume, 4);
        Assert.Equal(0, _journal.Count);
    }

    [Fact]
    public void Journal_entry_is_ignored_when_the_user_raised_the_volume_meanwhile()
    {
        _journal.Set(_source.DeviceId, Player, 0.5f);
        var s = _source.Add("s1", Player, peak: 0f, volume: 0.8f);
        s.State = SessionState.Inactive;
        using var core = NewCore();
        var snap = RunFor(core, 2);
        Assert.Equal(0.8f, snap.Apps.Single().ManualVolume, 4);
        Assert.Equal(0.8f, s.Volume, 4);
        Assert.Equal(0, _journal.Count);
    }

    [Fact]
    public void Journal_entries_are_per_device()
    {
        _journal.Set("other-device", Player, 0.9f);
        var s = _source.Add("s1", Player, peak: 0f, volume: 0.2f);
        s.State = SessionState.Inactive;
        using var core = NewCore();
        var snap = RunFor(core, 1);
        Assert.Equal(0.2f, snap.Apps.Single().ManualVolume, 4);
        Assert.True(_journal.TryGet("other-device", Player, out _));
    }

    [Fact]
    public void App_that_closes_while_reduced_keeps_its_journal_entry()
    {
        var s = _source.Add("s1", Player, peak: (float)Lin(-3), volume: 0.8f);
        using var core = NewCore();
        RunFor(core, 5);
        _source.Sessions.Remove(s); // app vanished abruptly while being turned down
        core.RequestRefresh();
        RunFor(core, 2);
        Assert.True(_journal.TryGet(_source.DeviceId, Player, out float v));
        Assert.Equal(0.8f, v, 4);

        // It comes back with Windows' remembered (reduced) volume → manual volume is recovered.
        var again = _source.Add("s1b", Player, peak: 0f, volume: s.Volume);
        again.State = SessionState.Inactive;
        core.RequestRefresh();
        var snap = RunFor(core, 3);
        Assert.Equal(0.8f, snap.Apps.Single().ManualVolume, 4);
        Assert.Equal(0.8f, again.Volume, 4);
    }

    [Fact]
    public void Repeated_enumeration_does_not_leak_handles()
    {
        _source.Add("s1", Player, pid: 1);
        _source.Add("s2", Chat, pid: 2);
        using var core = NewCore();
        for (int i = 0; i < 50; i++)
        {
            core.RequestRefresh();
            core.Tick(_clock.Advance(Dt));
        }
        Assert.True(_source.EnumerationCount >= 50);
        Assert.Equal(2, _source.LiveHandles); // exactly one per tracked session
    }

    [Fact]
    public void Duplicate_session_ids_in_one_enumeration_are_ignored()
    {
        var a = _source.Add("dup", Player, pid: 1);
        _source.Sessions.Add(a); // the same session reported twice
        using var core = NewCore();
        RunFor(core, 1);
        Assert.Equal(1, core.SessionCount);
        Assert.Equal(1, _source.LiveHandles);
    }

    [Fact]
    public void Enumeration_failure_is_survived()
    {
        _source.Add("s1", Player);
        using var core = NewCore();
        RunFor(core, 1);
        _source.EnumerationFailure = new COMException("device gone");
        var snap = RunFor(core, 3);
        Assert.Single(snap.Apps);
        Assert.Contains(_log, l => l.Contains("enumeration failed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Post_volume_meters_are_compensated_without_runaway()
    {
        _source.MeterIncludesSessionVolume = true;
        var s = _source.Add("s1", Player, volume: 1f);
        const double sourcePeak = 0.7; // the app's own level (-3 dBFS)
        using var core = NewCore();
        for (int i = 0; i < 30 * 30; i++)
        {
            s.Peak = (float)(sourcePeak * s.Volume); // meter shows level after volume
            core.Tick(_clock.Advance(Dt));
        }
        // Same result as with a pre-volume meter: -21 dB.
        Assert.Equal(-21, Db(s.Volume), 0);
    }

    [Fact]
    public void Exited_inactive_processes_are_hidden_but_restored()
    {
        var s = _source.Add("s1", Player, peak: (float)Lin(-3));
        using var core = NewCore();
        RunFor(core, 5);
        s.State = SessionState.Inactive;
        s.ProcessAlive = false;
        var snap = RunFor(core, 3);
        Assert.Empty(snap.Apps);
        Assert.Equal(1f, s.Volume, 4);
    }

    [Fact]
    public void System_sounds_are_not_leveled_by_default()
    {
        var s = new FakeSessionState("sys", null, 0) { IsSystemSounds = true, Peak = 1f, DisplayName = "System Sounds" };
        _source.Sessions.Add(s);
        using var core = NewCore();
        var snap = RunFor(core, 5);
        var app = snap.Apps.Single();
        Assert.Equal(AppKeys.SystemSounds, app.Key);
        Assert.False(app.IsLeveling);
        Assert.Empty(s.Writes);
    }

    [Fact]
    public void Unicode_paths_are_handled_end_to_end()
    {
        const string path = @"C:\Users\Łucja\Música\Ŝtudio 音楽\Żółć.exe";
        var s = _source.Add("s1", path, peak: (float)Lin(-3));
        var settings = new AppSettings().WithRule(new AppRule { AppKey = path, Mode = LevelingMode.VoiceChat });
        using var core = NewCore(settings);
        var snap = RunFor(core, 3);
        var app = snap.Apps.Single();
        Assert.Equal(path, app.Key);
        Assert.Equal(LevelingMode.VoiceChat, app.Rule.Mode);
        Assert.Equal("Żółć.exe", AppKeys.FileNameOf(app.Key));
        Assert.True(s.Volume < 0.5f);
    }

    [Fact]
    public void Process_without_a_path_falls_back_to_its_name()
    {
        var s = _source.Add("s1", null);
        s.ProcessName = "protected";
        using var core = NewCore();
        var snap = RunFor(core, 1);
        Assert.Equal("#process:protected", snap.Apps.Single().Key);
    }

    [Fact]
    public void Gain_is_remembered_when_an_app_restarts_its_stream()
    {
        var s = _source.Add("s1", Player, peak: (float)Lin(-3));
        using var core = NewCore();
        RunFor(core, 15);
        float leveled = s.Volume;
        _source.Sessions.Clear();
        core.RequestRefresh();
        RunFor(core, 1);

        var again = _source.Add("s2", Player, peak: (float)Lin(-3), volume: 1f);
        core.RequestRefresh();
        RunFor(core, Dt * 2);
        Assert.Equal(leveled, again.Volume, 2);
    }

    [Fact]
    public void Device_switch_restores_old_device_and_starts_fresh_on_new_one()
    {
        var oldSession = _source.Add("s1", Player, peak: (float)Lin(-3), volume: 0.9f);
        var core = NewCore();
        RunFor(core, 5);

        var other = new FakeSessionSource("device-2");
        var newSession = other.Add("s1", Player, peak: (float)Lin(-3), volume: 0.7f);
        core.ReleaseAll(); // what the worker does before opening the new device
        core.Dispose();
        using var core2 = NewCore(source: other);
        RunFor(core2, 5);

        Assert.Equal(0.9f, oldSession.Volume, 4);
        Assert.Equal(0, _source.LiveHandles);
        Assert.True(newSession.Volume < 0.7f);
        Assert.True(_journal.TryGet("device-2", Player, out float v) && Math.Abs(v - 0.7f) < 1e-4);
        Assert.False(_journal.TryGet("device-1", Player, out _));
    }

    [Fact]
    public void Muted_app_with_post_volume_meter_holds_its_gain()
    {
        _source.MeterIncludesSessionVolume = true;
        var s = _source.Add("s1", Player, peak: (float)Lin(-3));
        using var core = NewCore();
        RunFor(core, 10);
        float before = s.Volume;
        s.Muted = true;
        s.Peak = 0;
        RunFor(core, 10);
        Assert.Equal(before, s.Volume, 3);
    }

    [Fact]
    public void Crash_leftover_is_restored_even_for_an_excluded_app()
    {
        _journal.Set(_source.DeviceId, Player, 0.9f);
        var s = _source.Add("s1", Player, peak: (float)Lin(-3), volume: 0.2f);
        using var core = NewCore(new AppSettings().WithRule(new AppRule { AppKey = Player, Excluded = true }));
        RunFor(core, 1);
        Assert.Equal(0.9f, s.Volume, 4);
        Assert.Equal(0, _journal.Count);
        int writes = s.Writes.Count;
        RunFor(core, 5);
        Assert.Equal(writes, s.Writes.Count); // and then left alone
    }

    [Fact]
    public void Steady_state_does_not_spam_volume_writes()
    {
        var loud = _source.Add("s1", Player, peak: (float)Lin(-3), pid: 1);
        var quiet = _source.Add("s2", Chat, peak: (float)Lin(-40), pid: 2);
        using var core = NewCore();
        RunFor(core, 60);
        int a = loud.Writes.Count, b = quiet.Writes.Count;
        RunFor(core, 30);
        Assert.True(loud.Writes.Count - a <= 2, $"{loud.Writes.Count - a} writes in steady state");
        Assert.Equal(b, quiet.Writes.Count);
        Assert.Equal(1f, quiet.Volume); // quiet app sits exactly at its manual volume
    }

    [Fact]
    public void Different_session_volumes_within_one_app_keep_their_balance_and_are_restored()
    {
        var voice = _source.Add("s1", Chat, peak: (float)Lin(-3), volume: 1.0f, pid: 1);
        var notify = _source.Add("s2", Chat, peak: (float)Lin(-3), volume: 0.3f, pid: 1);
        var core = NewCore();
        var snap = RunFor(core, 10);
        Assert.Equal(1.0f, snap.Apps.Single().ManualVolume, 4);
        Assert.True(voice.Volume < 0.5f);
        Assert.Equal(0.3, notify.Volume / voice.Volume, 2); // balance kept while leveling

        core.Dispose();
        Assert.Equal(1.0f, voice.Volume, 4);
        Assert.Equal(0.3f, notify.Volume, 4);
    }

    [Fact]
    public void External_change_to_one_of_several_sessions_changes_only_that_session()
    {
        var a = _source.Add("s1", Chat, peak: (float)Lin(-3), volume: 1.0f, pid: 1);
        var b = _source.Add("s2", Chat, peak: (float)Lin(-3), volume: 1.0f, pid: 1);
        var core = NewCore();
        RunFor(core, 10);
        b.Volume *= 0.5f; // the user halves one stream in the Windows mixer
        var snap = RunFor(core, 1);
        Assert.Equal(1.0f, snap.Apps.Single().ManualVolume, 3);
        Assert.Equal(0.5, b.Volume / a.Volume, 2);
        core.Dispose();
        Assert.Equal(1.0f, a.Volume, 3);
        Assert.Equal(0.5f, b.Volume, 3);
    }

    [Fact]
    public void App_that_has_only_played_silence_is_not_touched()
    {
        var s = _source.Add("s1", Player, peak: 0f, volume: 0.8f);
        using var core = NewCore();
        var snap = RunFor(core, 10);
        Assert.Empty(s.Writes);
        Assert.Equal(0, snap.Apps.Single().GainReductionDb, 6);
    }

    [Fact]
    public void First_loud_audio_is_turned_down_immediately_not_after_the_attack_time()
    {
        var s = _source.Add("s1", Player, peak: (float)Lin(-3));
        using var core = NewCore();
        RunFor(core, Dt * 3);
        Assert.Equal(-21, Db(s.Volume), 0);
    }

    [Fact]
    public void Raising_the_manual_volume_while_held_down_is_journaled_immediately()
    {
        var s = _source.Add("s1", Player, peak: (float)Lin(-3), volume: 0.5f);
        using var core = NewCore();
        RunFor(core, 3);
        Assert.True(_journal.TryGet(_source.DeviceId, Player, out float v) && Math.Abs(v - 0.5f) < 1e-4);
        core.SetManualVolume(Player, 0.9f);
        Assert.True(_journal.TryGet(_source.DeviceId, Player, out v));
        Assert.Equal(0.9f, v, 4);
        Assert.False(_journal.IsDirty, "a raised manual volume must reach disk before the louder volume is written");
        Assert.True(s.Volume < 0.9f);
    }

    [Fact]
    public void A_session_that_keeps_failing_is_backed_off_instead_of_retried_every_tick()
    {
        var s = _source.Add("s1", Player, peak: (float)Lin(-3));
        using var core = NewCore();
        RunFor(core, 1);
        s.BeforeWrite = _ => throw new COMException("access denied");
        s.Peak = (float)Lin(-25);
        _log.Clear();
        RunFor(core, 10);
        int failures = _log.Count(l => l.Contains("unusable", StringComparison.Ordinal));
        Assert.InRange(failures, 1, 3); // ~ once per back-off period, not 300 times
        Assert.Equal(_source.LiveHandles, core.SessionCount);
    }

    [Fact]
    public void Calls_after_dispose_throw()
    {
        var core = NewCore();
        core.Dispose();
        Assert.Throws<ObjectDisposedException>(() => core.Tick(1));
    }
}

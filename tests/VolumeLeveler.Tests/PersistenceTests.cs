using VolumeLeveler.Core.Leveling;
using VolumeLeveler.Core.Model;
using VolumeLeveler.Core.Persistence;

namespace VolumeLeveler.Tests;

/// <summary>Each test gets its own temp folder whose name contains non-ASCII characters (like "Łucja").</summary>
public sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "VolumeLeveler-tests", "Łucja ąęś 音 " + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
    }
}

public class SettingsStoreTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Missing_file_gives_defaults()
    {
        var s = new SettingsStore(_dir.File("settings.json")).Load();
        Assert.Equal(new AppSettings().TargetDb, s.TargetDb);
        Assert.True(s.LevelingEnabled);
        Assert.Empty(s.Rules);
    }

    [Fact]
    public void Pause_and_volume_sound_survive_a_restart()
    {
        // 1.2: a pause lasts until the user resumes, also across restarts; the volume sound can be turned off.
        var store = new SettingsStore(_dir.File("settings.json"));
        Assert.True(store.Load().VolumeSound);
        store.Save(new AppSettings { LevelingEnabled = false, VolumeSound = false });
        var loaded = new SettingsStore(_dir.File("settings.json")).Load();
        Assert.False(loaded.LevelingEnabled);
        Assert.False(loaded.VolumeSound);
    }

    [Fact]
    public void Settings_from_1_1_turn_the_volume_sound_on()
    {
        File.WriteAllText(_dir.File("settings.json"), """{ "Version": 1, "LevelingEnabled": true }""");
        Assert.True(new SettingsStore(_dir.File("settings.json")).Load().VolumeSound);
    }

    [Fact]
    public void Round_trip_preserves_rules_and_unicode_paths()
    {
        const string path = @"C:\Users\Łucja\Programy\Gra Żółw\gra.exe";
        var store = new SettingsStore(_dir.File("settings.json"));
        var settings = new AppSettings { TargetDb = -22, MaxBoostDb = 4, DeviceId = "{0.0.0}.{abc}", LevelingEnabled = false }
            .WithRule(new AppRule { AppKey = path, DisplayName = "Gra Żółw", Mode = LevelingMode.VoiceChat, TargetDb = -20 })
            .WithRule(new AppRule { AppKey = @"C:\x\excluded.exe", Excluded = true, LevelingEnabled = false });

        store.Save(settings);
        var loaded = new SettingsStore(_dir.File("settings.json")).Load();

        Assert.Equal(-22, loaded.TargetDb);
        Assert.Equal(4, loaded.MaxBoostDb);
        Assert.False(loaded.LevelingEnabled);
        Assert.Equal("{0.0.0}.{abc}", loaded.DeviceId);
        var rule = loaded.FindRule(path.ToUpperInvariant())!; // lookup is case-insensitive
        Assert.Equal("Gra Żółw", rule.DisplayName);
        Assert.Equal(LevelingMode.VoiceChat, rule.Mode);
        Assert.Equal(-20, rule.TargetDb);
        Assert.True(loaded.FindRule(@"C:\X\EXCLUDED.EXE")!.Excluded);

        string text = File.ReadAllText(_dir.File("settings.json"));
        Assert.Contains("Łucja", text, StringComparison.Ordinal); // readable, not \u-escaped
        Assert.Contains("\"VoiceChat\"", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Corrupt_file_gives_defaults_and_keeps_a_backup()
    {
        string file = _dir.File("settings.json");
        File.WriteAllText(file, "{ this is not json");
        var log = new List<string>();
        var s = new SettingsStore(file, log.Add).Load();
        Assert.Equal(new AppSettings().TargetDb, s.TargetDb);
        Assert.True(File.Exists(file + ".corrupt"));
        Assert.Single(log);
    }

    [Fact]
    public void Out_of_range_values_are_sanitized_on_load()
    {
        string file = _dir.File("settings.json");
        File.WriteAllText(file, """
        {
          "targetDb": 25, "gateDb": -500, "maxBoostDb": -3, "maxCutDb": 9999, "deviceId": "  ",
          "rules": [
            { "appKey": "C:\\a.exe", "targetDb": -999, "mode": "VoiceChat" },
            { "appKey": "c:\\A.EXE", "excluded": true },
            { "appKey": "" },
            null
          ]
        }
        """);
        var s = new SettingsStore(file).Load();
        Assert.Equal(LevelerParameters.MaxTargetDb, s.TargetDb);
        Assert.Equal(LevelerParameters.MinGateDb, s.GateDb);
        Assert.Equal(0, s.MaxBoostDb);
        Assert.Equal(LevelerParameters.MaxCutLimitDb, s.MaxCutDb);
        Assert.Null(s.DeviceId);
        var rule = Assert.Single(s.Rules); // duplicate (case-insensitive), empty and null dropped
        Assert.Equal(LevelerParameters.MinTargetDb, rule.TargetDb);
        Assert.False(rule.Excluded); // first one wins
    }

    [Fact]
    public void Unknown_enum_value_falls_back_instead_of_failing()
    {
        string file = _dir.File("settings.json");
        File.WriteAllText(file, """{ "rules": [ { "appKey": "C:\\a.exe", "mode": 7 } ] }""");
        var s = new SettingsStore(file).Load();
        Assert.Equal(LevelingMode.Normal, s.Rules.Single().Mode);
    }

    [Fact]
    public void Save_creates_missing_directories_and_leaves_no_temp_files()
    {
        string file = Path.Combine(_dir.Path, "nested ł", "deeper", "settings.json");
        new SettingsStore(file).Save(new AppSettings());
        Assert.True(File.Exists(file));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(file)!, "*.tmp"));
    }
}

public class AppSettingsTests
{
    [Fact]
    public void WithRule_replaces_case_insensitively_and_WithoutRule_removes()
    {
        var s = new AppSettings()
            .WithRule(new AppRule { AppKey = @"C:\A\app.exe", Mode = LevelingMode.VoiceChat })
            .WithRule(new AppRule { AppKey = @"c:\a\APP.EXE", Mode = LevelingMode.Normal });
        var r = Assert.Single(s.Rules);
        Assert.Equal(LevelingMode.Normal, r.Mode);
        Assert.Empty(s.WithoutRule(@"C:\a\app.exe").Rules);
    }

    [Fact]
    public void ParametersFor_applies_mode_and_target_override()
    {
        var s = new AppSettings { TargetDb = -20 };
        var normal = s.ParametersFor(new AppRule { AppKey = "x" });
        var voice = s.ParametersFor(new AppRule { AppKey = "x", Mode = LevelingMode.VoiceChat, TargetDb = -14 });
        Assert.Equal(-20, normal.TargetDb);
        Assert.Equal(LevelerProfile.Normal, normal.Profile);
        Assert.Equal(-14, voice.TargetDb);
        Assert.Equal(LevelerProfile.VoiceChat, voice.Profile);
    }

    [Theory]
    [InlineData(@"C:\Users\Łucja\AppData\Local\Discord\app-1.0.9\Discord.exe", LevelingMode.VoiceChat)]
    [InlineData(@"C:\Program Files\WindowsApps\MSTeams_1.0\ms-teams.exe", LevelingMode.VoiceChat)]
    [InlineData(@"C:\Program Files\Zoom\bin\Zoom.exe", LevelingMode.VoiceChat)]
    [InlineData(@"C:\Program Files\Spotify\Spotify.exe", LevelingMode.Normal)]
    public void Known_call_apps_default_to_voice_chat_mode(string path, LevelingMode expected)
    {
        Assert.Equal(expected, new AppSettings().RuleFor(path).Mode);
    }

    [Fact]
    public void Default_rules_respect_level_new_apps_and_system_sounds()
    {
        Assert.True(new AppSettings().RuleFor(@"C:\a.exe").LevelingEnabled);
        Assert.False(new AppSettings { LevelNewApps = false }.RuleFor(@"C:\a.exe").LevelingEnabled);
        Assert.False(new AppSettings().RuleFor(AppKeys.SystemSounds).LevelingEnabled);
    }

    [Fact]
    public void Stored_rule_wins_over_defaults()
    {
        var s = new AppSettings { LevelNewApps = false }.WithRule(new AppRule { AppKey = @"C:\a.exe", LevelingEnabled = true });
        Assert.True(s.RuleFor(@"C:\A.EXE").LevelingEnabled);
    }
}

public class AppKeysTests
{
    [Theory]
    [InlineData(@"\\?\C:\Program Files\App\app.exe", @"C:\Program Files\App\app.exe")]
    [InlineData("\"C:\\Program Files\\App\\app.exe\"", @"C:\Program Files\App\app.exe")]
    [InlineData(@"  C:\Users\Łucja\app.exe  ", @"C:\Users\Łucja\app.exe")]
    [InlineData(@"\\?\UNC\server\share\app.exe", @"\\server\share\app.exe")]
    public void Executable_paths_are_normalized(string input, string expected)
    {
        Assert.Equal(expected, AppKeys.ForExecutable(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\"\"")]
    public void Unusable_paths_give_null(string? input) => Assert.Null(AppKeys.ForExecutable(input));

    [Fact]
    public void Keys_compare_case_insensitively()
    {
        Assert.True(AppKeys.Comparer.Equals(@"C:\Users\ŁUCJA\A.EXE", @"c:\users\łucja\a.exe"));
    }

    [Theory]
    [InlineData(@"C:\Users\Ł\AppData\Local\Discord\app-1.0.9187\Discord.exe", @"C:\Users\Ł\AppData\Local\Discord\app-*\Discord.exe")]
    [InlineData(@"C:\Users\Ł\AppData\Local\slack\app-4.41.105\slack.exe", @"C:\Users\Ł\AppData\Local\slack\app-*\slack.exe")]
    [InlineData(@"C:\Program Files\WindowsApps\MSTeams_24295.605.3225.8804_x64__8wekyb3d8bbwe\ms-teams.exe", @"C:\Program Files\WindowsApps\MSTeams_8wekyb3d8bbwe\ms-teams.exe")]
    [InlineData(@"C:\Program Files\WindowsApps\5319275A.WhatsAppDesktop_2.2450.6.0_x64__cv1g1gvanyjgm\WhatsApp.exe", @"C:\Program Files\WindowsApps\5319275A.WhatsAppDesktop_cv1g1gvanyjgm\WhatsApp.exe")]
    [InlineData(@"C:\Program Files\app-store\app.exe", @"C:\Program Files\app-store\app.exe")]
    [InlineData(@"C:\Games\app-1\game.exe", @"C:\Games\app-1\game.exe")]
    [InlineData(@"C:\Tools\WindowsApps_like\x.exe", @"C:\Tools\WindowsApps_like\x.exe")]
    [InlineData(@"C:\Program Files\Spotify\app-1.2.3.exe", @"C:\Program Files\Spotify\app-1.2.3.exe")]
    public void Version_folders_are_replaced_so_updates_keep_rules(string path, string expected)
    {
        Assert.Equal(expected, AppKeys.StripVersion(path));
        Assert.Equal(expected, AppKeys.Normalize(path));
    }

    [Fact]
    public void Pseudo_keys_are_not_normalized()
    {
        Assert.Equal("#process:app-1.2", AppKeys.Normalize("#process:app-1.2"));
        Assert.Equal(AppKeys.SystemSounds, AppKeys.Normalize(AppKeys.SystemSounds));
    }

    [Fact]
    public void Old_rules_are_migrated_and_the_newest_wins()
    {
        var s = new AppSettings
        {
            Rules =
            [
                new AppRule { AppKey = @"C:\U\Discord\app-1.0.1\Discord.exe", Mode = LevelingMode.Normal },
                new AppRule { AppKey = @"C:\U\Spotify\Spotify.exe", Excluded = true },
                new AppRule { AppKey = @"C:\U\Discord\app-1.0.2\Discord.exe", Excluded = true },
            ],
        }.Sanitized();

        Assert.Equal(2, s.Rules.Count);
        Assert.Equal(@"C:\U\Spotify\Spotify.exe", s.Rules[0].AppKey);
        var discord = s.Rules[1];
        Assert.Equal(@"C:\U\Discord\app-*\Discord.exe", discord.AppKey);
        Assert.True(discord.Excluded);
        Assert.True(s.FindRule(@"C:\U\Discord\app-*\Discord.exe")!.Excluded);
    }

    [Fact]
    public void Session_key_selection()
    {
        Assert.Equal(AppKeys.SystemSounds, AppKeys.For(true, @"C:\x.exe", "x"));
        Assert.Equal(@"C:\x.exe", AppKeys.For(false, @"C:\x.exe", "x"));
        Assert.Equal("#process:x", AppKeys.For(false, null, "x"));
        Assert.Equal("#process:unknown", AppKeys.For(false, null, null));
        Assert.Equal("x", AppKeys.FileNameOf("#process:x"));
        Assert.Equal("app.exe", AppKeys.FileNameOf(@"C:\dir\app.exe"));
    }
}

public class VolumeJournalTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Set_reports_new_entries_and_tracks_dirtiness()
    {
        var j = new VolumeJournal(null);
        Assert.True(j.Set("d", "a", 0.5f));
        Assert.False(j.Set("d", "a", 0.6f));
        Assert.True(j.IsDirty);
        Assert.True(j.TryGet("d", "A", out float v)); // app keys are case-insensitive
        Assert.Equal(0.6f, v);
        j.Save();
        Assert.False(j.IsDirty);
        j.Set("d", "a", 0.6f);
        Assert.False(j.IsDirty); // unchanged value
        j.Remove("d", "a");
        Assert.True(j.IsDirty);
        Assert.Equal(0, j.Count);
    }

    [Fact]
    public void Values_are_clamped()
    {
        var j = new VolumeJournal(null);
        j.Set("d", "a", 7f);
        j.Set("d", "b", float.NaN);
        j.TryGet("d", "a", out float a);
        j.TryGet("d", "b", out float b);
        Assert.Equal(1f, a);
        Assert.Equal(1f, b);
    }

    [Fact]
    public void Round_trip_and_empty_journal_deletes_the_file()
    {
        string file = _dir.File("journal.json");
        var j = new VolumeJournal(file);
        j.Set("{dev}", @"C:\Users\Łucja\a.exe", 0.42f);
        Assert.True(j.Save());

        var k = new VolumeJournal(file);
        k.Load();
        Assert.True(k.TryGet("{dev}", @"c:\users\łucja\A.exe", out float v));
        Assert.Equal(0.42f, v, 5);

        k.Remove("{dev}", @"C:\Users\Łucja\a.exe");
        k.Save();
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Corrupt_journal_loads_empty_and_logs()
    {
        string file = _dir.File("journal.json");
        File.WriteAllText(file, "[1,2,");
        var log = new List<string>();
        var j = new VolumeJournal(file, log.Add);
        j.Load();
        Assert.Equal(0, j.Count);
        Assert.Single(log);
    }

    [Fact]
    public void Journal_keys_from_older_versions_are_normalized_on_load()
    {
        string path = Path.Combine(_dir.Path, "journal.json");
        File.WriteAllText(path, "{ \"dev|C:\\\\U\\\\Discord\\\\app-1.0.1\\\\Discord.exe\": 0.8 }");
        var j = new VolumeJournal(path);
        j.Load();
        Assert.True(j.TryGet("dev", @"C:\U\Discord\app-*\Discord.exe", out float v));
        Assert.Equal(0.8f, v, 4);
    }

    [Fact]
    public void Journal_survives_a_simulated_crash()
    {
        string file = _dir.File("journal.json");
        var source = new FakeSessionSource();
        var s = source.Add("s1", @"C:\Users\Łucja\gra.exe", peak: 0.9f, volume: 0.75f);
        var clock = new FakeClock();
        var journal = new VolumeJournal(file);
        var core = new VolumeLeveler.Core.Mixer.MixerCore(source, new AppSettings(), journal);
        for (int i = 0; i < 60; i++) core.Tick(clock.Advance(1.0 / 30));
        Assert.True(s.Volume < 0.5f);
        // "Crash": the core is abandoned without ReleaseAll. A new process starts.
        var journal2 = new VolumeJournal(file);
        journal2.Load();
        var source2 = new FakeSessionSource();
        var s2 = source2.Add("s1", @"C:\Users\Łucja\gra.exe", peak: 0f, volume: s.Volume);
        s2.State = VolumeLeveler.Core.Mixer.SessionState.Inactive;
        using var core2 = new VolumeLeveler.Core.Mixer.MixerCore(source2, new AppSettings(), journal2);
        for (int i = 0; i < 60; i++) core2.Tick(clock.Advance(1.0 / 30));
        Assert.Equal(0.75f, s2.Volume, 4);
    }
}

public class DisplayNamesTests
{
    [Theory]
    [InlineData("Spotify", "Spotify")]
    [InlineData("  Discord \t\n Canary ", "Discord Canary")]
    [InlineData("Zoom‮exe.txt", "Zoomexe.txt")]
    [InlineData("A​B\u0000C", "ABC")]
    [InlineData("Łucja 音楽 🎵", "Łucja 音楽 🎵")]
    [InlineData("‮​ ", null)]
    [InlineData(null, null)]
    public void Names_are_cleaned(string? input, string? expected) => Assert.Equal(expected, DisplayNames.Clean(input));

    [Fact]
    public void Long_names_are_capped()
    {
        var name = DisplayNames.Clean(new string('x', 500));
        Assert.Equal(DisplayNames.MaxLength, name!.Length);
        Assert.EndsWith("…", name);
        var emoji = DisplayNames.Clean(string.Concat(Enumerable.Repeat("🎵", 100)));
        Assert.True(emoji!.Length <= DisplayNames.MaxLength);
        Assert.False(char.IsHighSurrogate(emoji[^2]));
    }
}

using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using VolumeLeveler.Core.Localization;
using VolumeLeveler.Core.Model;
using VolumeLeveler.Core.Persistence;
using VolumeLeveler.Core.Updates;

namespace VolumeLeveler.Tests;

public class DataLocationTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Override_wins_over_everything()
    {
        var location = DataLocation.Resolve(_dir.File("custom"), _dir.Path, isPackaged: true, @"X:\profile", _ => true);
        Assert.Equal(Path.GetFullPath(_dir.File("custom")), location.Directory);
        Assert.False(location.IsPortable);
    }

    [Fact]
    public void Writable_exe_folder_is_portable()
    {
        var location = DataLocation.Resolve(null, _dir.Path, isPackaged: false, @"X:\profile", _ => true);
        Assert.Equal(Path.Combine(_dir.Path, "Data"), location.Directory);
        Assert.True(location.IsPortable);
        Assert.Equal(Path.Combine(_dir.Path, "Data", "settings.json"), location.SettingsFile);
        Assert.Equal(Path.Combine(_dir.Path, "Data", "log.txt"), location.LogFile);
    }

    [Fact]
    public void Read_only_exe_folder_falls_back_to_profile()
    {
        var location = DataLocation.Resolve(null, _dir.Path, isPackaged: false, @"X:\profile", _ => false);
        Assert.Equal(@"X:\profile", location.Directory);
        Assert.False(location.IsPortable);
    }

    [Fact]
    public void Existing_data_folder_is_the_one_probed()
    {
        Directory.CreateDirectory(_dir.File("Data"));
        var probed = new List<string>();
        DataLocation.Resolve(null, _dir.Path, isPackaged: false, @"X:\profile", d => { probed.Add(d); return true; });
        Assert.Equal([_dir.File("Data")], probed);
    }

    [Fact]
    public void Packaged_build_always_uses_profile()
    {
        var location = DataLocation.Resolve("  ", _dir.Path, isPackaged: true, @"X:\profile", _ => true);
        Assert.Equal(@"X:\profile", location.Directory);
    }

    [Fact]
    public void CanWrite_detects_a_writable_folder_and_leaves_nothing_behind()
    {
        Assert.True(DataLocation.CanWrite(_dir.Path));
        Assert.Empty(Directory.GetFiles(_dir.Path));
        Assert.False(DataLocation.CanWrite(_dir.File("missing")));
    }

    [Fact]
    public void Migration_copies_settings_and_journal_once_without_overwriting()
    {
        var profile = _dir.File("profile");
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "settings.json"), "old-settings");
        File.WriteAllText(Path.Combine(profile, "volume-journal.json"), "old-journal");
        var portable = new DataLocation(_dir.File("Data"), IsPortable: true);

        Assert.True(portable.MigrateFrom(profile));
        Assert.Equal("old-settings", File.ReadAllText(portable.SettingsFile));
        Assert.Equal("old-journal", File.ReadAllText(portable.JournalFile));

        File.WriteAllText(portable.SettingsFile, "new");
        Assert.False(portable.MigrateFrom(profile));
        Assert.Equal("new", File.ReadAllText(portable.SettingsFile));
        Assert.True(File.Exists(Path.Combine(profile, "settings.json")));
    }

    [Fact]
    public void Non_portable_location_never_migrates()
    {
        var profile = _dir.File("profile");
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "settings.json"), "x");
        Assert.False(new DataLocation(_dir.File("other"), IsPortable: false).MigrateFrom(profile));
        Assert.False(Directory.Exists(_dir.File("other")));
    }
}

public class LocalizationTests
{
    private static readonly Regex Placeholder = new(@"\{\d+(:[^}]*)?\}", RegexOptions.CultureInvariant);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VolumeLeveler.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static Dictionary<string, string> ReadResx(string language)
    {
        var name = language == "en" ? "Strings.resx" : $"Strings.{language}.resx";
        var path = Path.Combine(RepoRoot(), "src", "VolumeLeveler.Core", "Localization", name);
        return XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(e => (string)e.Attribute("name")!, e => (string?)e.Element("value") ?? string.Empty, StringComparer.Ordinal);
    }

    public static TheoryData<string> Translations() => new(Strings.SupportedLanguages.Where(l => l != "en"));

    [Theory]
    [MemberData(nameof(Translations))]
    public void Every_translation_has_every_key_with_the_same_placeholders(string language)
    {
        var english = ReadResx("en");
        var translated = ReadResx(language);
        Assert.Equal(english.Keys.Order(StringComparer.Ordinal), translated.Keys.Order(StringComparer.Ordinal));
        foreach (var (key, value) in english)
        {
            Assert.False(string.IsNullOrWhiteSpace(translated[key]), $"{language}:{key} is empty");
            var expected = Placeholder.Matches(value).Select(m => m.Value).Order(StringComparer.Ordinal);
            var actual = Placeholder.Matches(translated[key]).Select(m => m.Value).Order(StringComparer.Ordinal);
            Assert.True(expected.SequenceEqual(actual), $"{language}:{key} has different placeholders");
        }
    }

    [Fact]
    public void Every_key_used_in_the_code_exists()
    {
        var keys = ReadResx("en").Keys.ToHashSet(StringComparer.Ordinal);
        var src = Path.Combine(RepoRoot(), "src");
        var literal = new Regex("\"([A-Z][A-Za-z]*_[A-Za-z0-9_]+)\"", RegexOptions.CultureInvariant);
        var markup = new Regex(@"svc:Tr ([A-Za-z0-9_]+)", RegexOptions.CultureInvariant);
        var notKeys = new HashSet<string>(StringComparer.Ordinal) { "PART_ContentHost", "PART_Track", DataLocation.OverrideVariable };
        var missing = new List<string>();
        foreach (var file in Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".xaml", StringComparison.Ordinal))
                                 && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                 && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in literal.Matches(text).Concat(markup.Matches(text)))
            {
                var key = m.Groups[1].Value;
                if (!notKeys.Contains(key) && !keys.Contains(key))
                {
                    missing.Add($"{Path.GetFileName(file)}: {key}");
                }
            }
        }

        Assert.Empty(missing);
    }

    [Fact]
    public void Resolve_prefers_the_setting_then_windows_then_english()
    {
        Assert.Equal("de", Strings.Resolve("DE", CultureInfo.GetCultureInfo("pl-PL")).Name);
        Assert.Equal("pl", Strings.Resolve("", CultureInfo.GetCultureInfo("pl-PL")).Name);
        Assert.Equal("en", Strings.Resolve("xx", CultureInfo.GetCultureInfo("ja-JP")).Name);
        Assert.Equal(string.Empty, Strings.Normalize("klingon"));
        Assert.Equal("it", Strings.Normalize(" It "));
    }

    [Fact]
    public void Native_names_are_capitalised()
    {
        Assert.Equal("Deutsch", Strings.NativeName("de"));
        Assert.StartsWith("P", Strings.NativeName("pl"), StringComparison.Ordinal);
    }
}

public class UpdateCheckerTests
{
    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly DateTimeOffset Noon = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private AppSettings _settings = new();

    private UpdateChecker Checker(Func<CancellationToken, Task<string?>> fetch, FakeTime? time = null) =>
        new(fetch, () => _settings, f => _settings = f(_settings), new Version(1, 0, 0), time ?? new FakeTime(Noon));

    private static Func<CancellationToken, Task<string?>> Release(string tag, bool prerelease = false) =>
        _ => Task.FromResult<string?>($$"""{"tag_name":"{{tag}}","html_url":"https://github.com/kindtools-app/volume-leveler/releases/tag/{{tag}}","draft":false,"prerelease":{{(prerelease ? "true" : "false")}}}""");

    [Fact]
    public async Task Newer_release_is_reported_and_the_check_is_recorded()
    {
        var result = await Checker(Release("v1.2.0")).CheckAsync();
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(new Version(1, 2, 0), result.Update!.Version);
        Assert.Equal("https://github.com/kindtools-app/volume-leveler/releases/tag/v1.2.0", result.Update.PageUrl);
        Assert.Equal(Noon, _settings.LastUpdateCheck);
    }

    [Theory]
    [InlineData("v1.0.0")]
    [InlineData("0.9")]
    [InlineData("nonsense")]
    public async Task Same_older_or_odd_release_is_up_to_date(string tag)
    {
        Assert.Equal(UpdateCheckStatus.UpToDate, (await Checker(Release(tag)).CheckAsync()).Status);
    }

    [Fact]
    public async Task Prerelease_and_missing_release_are_ignored()
    {
        Assert.Equal(UpdateCheckStatus.UpToDate, (await Checker(Release("v2.0.0", prerelease: true)).CheckAsync()).Status);
        Assert.Equal(UpdateCheckStatus.UpToDate, (await Checker(_ => Task.FromResult<string?>(null)).CheckAsync()).Status);
    }

    [Fact]
    public async Task Network_failure_is_reported_and_still_recorded()
    {
        var result = await Checker(_ => throw new HttpRequestException("offline")).CheckAsync();
        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.NotNull(_settings.LastUpdateCheck);
    }

    [Fact]
    public async Task Skipped_version_is_hidden_from_automatic_but_not_manual_checks()
    {
        var checker = Checker(Release("v1.1"));
        var found = await checker.CheckAsync();
        checker.Skip(found.Update!);
        Assert.Equal("1.1.0", _settings.SkippedVersion);
        Assert.Equal(UpdateCheckStatus.UpToDate, (await checker.CheckAsync()).Status);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, (await checker.CheckAsync(includeSkipped: true)).Status);
    }

    [Fact]
    public void Due_once_a_day_and_never_when_disabled()
    {
        var time = new FakeTime(Noon);
        var checker = Checker(Release("v1.0.0"), time);
        Assert.True(checker.IsDue());

        _settings = _settings with { LastUpdateCheck = Noon };
        time.Now = Noon.AddHours(23);
        Assert.False(checker.IsDue());
        time.Now = Noon.AddHours(24);
        Assert.True(checker.IsDue());
        time.Now = Noon.AddDays(-2); // clock moved back
        Assert.True(checker.IsDue());

        _settings = _settings with { CheckForUpdates = false };
        Assert.False(checker.IsDue());
    }

    [Theory]
    [InlineData("https://gist.github.com/x")]
    [InlineData("https://github.com/someone-else/volume-leveler/releases/tag/v3")]
    [InlineData("https://github.com/kindtools-app/volume-leveler/issues/1")]
    [InlineData("https://user@github.com/kindtools-app/volume-leveler/releases/tag/v3")]
    [InlineData("https://github.com:8443/kindtools-app/volume-leveler/releases/tag/v3")]
    [InlineData("http://github.com/kindtools-app/volume-leveler/releases/tag/v3")]
    public void Release_page_outside_this_repository_falls_back_to_the_releases_list(string url)
    {
        var info = UpdateChecker.Parse($$"""{"tag_name":"v3","html_url":"{{url}}"}""");
        Assert.NotNull(info);
        Assert.Equal(UpdateChecker.ReleasesPage, info!.PageUrl);
    }

    [Fact]
    public void Odd_release_page_falls_back_to_the_releases_list()
    {
        var info = UpdateChecker.Parse("""{"tag_name":"v3","html_url":"https://evil.example/x"}""");
        Assert.Equal(new Version(3, 0, 0), info!.Version);
        Assert.Equal(UpdateChecker.ReleasesPage, info.PageUrl);
        Assert.Null(UpdateChecker.Parse("not json"));
        Assert.Null(UpdateChecker.Parse("""{"tag_name":"v3","draft":true}"""));
    }
}

public class KindtoolsSettingsTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Language_theme_and_update_settings_survive_a_round_trip()
    {
        var store = new SettingsStore(_dir.File("settings.json"));
        var checkedAt = new DateTimeOffset(2026, 12, 1, 8, 30, 0, TimeSpan.Zero);
        store.Save(new AppSettings() with
        {
            Language = "fr",
            Theme = ThemeMode.Dark,
            CheckForUpdates = false,
            LastUpdateCheck = checkedAt,
            SkippedVersion = "1.1.0",
        });

        var loaded = new SettingsStore(_dir.File("settings.json")).Load();
        Assert.Equal("fr", loaded.Language);
        Assert.Equal(ThemeMode.Dark, loaded.Theme);
        Assert.False(loaded.CheckForUpdates);
        Assert.Equal(checkedAt, loaded.LastUpdateCheck);
        Assert.Equal("1.1.0", loaded.SkippedVersion);
    }

    [Fact]
    public void Defaults_follow_windows_and_check_for_updates()
    {
        var d = new AppSettings();
        Assert.Equal(string.Empty, d.Language);
        Assert.Equal(ThemeMode.System, d.Theme);
        Assert.True(d.CheckForUpdates);
        Assert.Null(d.LastUpdateCheck);
    }

    [Fact]
    public void Unknown_language_is_sanitized_away()
    {
        Assert.Equal(string.Empty, (new AppSettings() with { Language = "xx" }).Sanitized().Language);
        Assert.Equal("pl", (new AppSettings() with { Language = "PL" }).Sanitized().Language);
    }
}

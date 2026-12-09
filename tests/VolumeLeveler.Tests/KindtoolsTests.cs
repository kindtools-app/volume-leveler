using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using VolumeLeveler.Core.Localization;
using VolumeLeveler.Core.Model;
using VolumeLeveler.Core.Persistence;

namespace VolumeLeveler.Tests;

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
    public void Keys_asked_for_by_Kindtools_Common_exist()
    {
        // Kindtools.Common.Windows.Startup looks these up through Strings.Get.
        var keys = ReadResx("en").Keys.ToHashSet(StringComparer.Ordinal);
        Assert.Subset(keys, new HashSet<string>(StringComparer.Ordinal) { "Error_Startup", "Startup_TaskMissing", "Startup_ByPolicy", "Startup_DisabledByUser" });
    }

    [Fact]
    public void Every_key_used_in_the_code_exists()
    {
        var keys = ReadResx("en").Keys.ToHashSet(StringComparer.Ordinal);
        var src = Path.Combine(RepoRoot(), "src");
        var literal = new Regex("\"([A-Z][A-Za-z]*_[A-Za-z0-9_]+)\"", RegexOptions.CultureInvariant);
        var markup = new Regex(@"svc:Tr ([A-Za-z0-9_]+)", RegexOptions.CultureInvariant);
        var notKeys = new HashSet<string>(StringComparer.Ordinal) { "PART_ContentHost", "PART_Track", "PART_Indicator", "KINDTOOLS_UPDATE_TEST_URL", DataFiles.OverrideVariable };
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

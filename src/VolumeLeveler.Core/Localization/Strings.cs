using System.Globalization;
using System.Resources;

namespace VolumeLeveler.Core.Localization;

/// <summary>
/// User-visible texts from Strings.resx (English) and its translations (Strings.pl.resx, …), generated from
/// tools/strings/strings_table.py. The language is chosen at start-up from the setting (empty = Windows display
/// language) and can be changed at runtime: <see cref="CultureChanged"/> lets windows and view-models refresh.
/// Until <see cref="Culture"/> is set (e.g. in tests) English is used.
/// </summary>
public static class Strings
{
    /// <summary>Languages with a translation, in the order shown in Settings. "en" is the neutral resource.</summary>
    public static IReadOnlyList<string> SupportedLanguages { get; } = ["en", "pl", "de", "fr", "es", "it"];

    private static readonly ResourceManager Resources = new("VolumeLeveler.Core.Localization.Strings", typeof(Strings).Assembly);
    private static CultureInfo _culture = CultureInfo.InvariantCulture;

    public static event EventHandler? CultureChanged;

    public static CultureInfo Culture
    {
        get => _culture;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!Equals(_culture, value))
            {
                _culture = value;
                CultureChanged?.Invoke(null, EventArgs.Empty);
            }
        }
    }

    /// <summary>Two-letter code of the language in use ("en" for the neutral resources).</summary>
    public static string Language => string.IsNullOrEmpty(_culture.Name) ? "en" : _culture.TwoLetterISOLanguageName;

    public static string Get(string key) => Resources.GetString(key, _culture) ?? key;

    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>
    /// The culture for a language setting: a supported code wins; empty/unknown follows the Windows display language,
    /// falling back to English.
    /// </summary>
    public static CultureInfo Resolve(string? setting, CultureInfo systemUiCulture)
    {
        ArgumentNullException.ThrowIfNull(systemUiCulture);
        if (Normalize(setting) is { Length: > 0 } code)
        {
            return CultureInfo.GetCultureInfo(code);
        }

        var language = systemUiCulture.TwoLetterISOLanguageName;
        return SupportedLanguages.Contains(language) ? CultureInfo.GetCultureInfo(language) : CultureInfo.GetCultureInfo("en");
    }

    /// <summary>A supported language code in lower case, or "" (follow Windows).</summary>
    public static string Normalize(string? setting)
    {
        var code = setting?.Trim().ToLowerInvariant() ?? string.Empty;
        return SupportedLanguages.Contains(code) ? code : string.Empty;
    }

    /// <summary>Name of a language in that language, e.g. "Deutsch", for the language picker.</summary>
    public static string NativeName(string code)
    {
        var culture = CultureInfo.GetCultureInfo(code);
        var name = culture.NativeName;
        return name.Length > 0 ? char.ToUpper(name[0], culture) + name[1..] : code;
    }
}

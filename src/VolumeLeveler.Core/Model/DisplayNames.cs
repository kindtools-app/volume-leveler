using System.Globalization;
using System.Text;

namespace VolumeLeveler.Core.Model;

/// <summary>
/// App names come from other programs (an audio session can be given any name), so they are cleaned before they are
/// shown or saved: control and invisible formatting characters (e.g. right-to-left overrides that make a name read
/// as something else) are removed and the length is capped.
/// </summary>
public static class DisplayNames
{
    public const int MaxLength = 64;

    /// <summary>The cleaned name, or null when nothing readable is left.</summary>
    public static string? Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var sb = new StringBuilder(Math.Min(name.Length, MaxLength + 1));
        bool space = false;
        foreach (var rune in name.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate
                or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                continue;
            }

            if (Rune.IsWhiteSpace(rune))
            {
                space = sb.Length > 0;
                continue;
            }

            if (space) sb.Append(' ');
            space = false;
            sb.Append(rune.ToString());
            if (sb.Length > MaxLength) break;
        }

        if (sb.Length == 0) return null;
        if (sb.Length <= MaxLength) return sb.ToString();
        int cut = MaxLength - 1;
        if (char.IsLowSurrogate(sb[cut])) cut--;
        return sb.ToString(0, cut).TrimEnd() + "…";
    }
}

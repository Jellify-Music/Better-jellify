using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.BetterJellify.Popular;

/// <summary>Reduces a name to a key, so that spellings of the same song or artist compare equal.</summary>
public static partial class TitleKey
{
    /// <summary>Gets the key. Live versions and remixes keep their own keys; remasters and guest credits don't.</summary>
    public static string For(string name)
    {
        var trimmed = DashSuffix().Replace(BracketedExtra().Replace(name, string.Empty), string.Empty);
        var key = new StringBuilder(trimmed.Length);
        foreach (var c in trimmed.Replace("&", "and", StringComparison.Ordinal).Normalize(NormalizationForm.FormKD))
        {
            if (char.IsLetterOrDigit(c))
            {
                key.Append(char.ToLower(c, CultureInfo.InvariantCulture));
            }
        }

        // A name made only of punctuation, such as "!!!", is its own key.
        return key.Length > 0 ? key.ToString() : name.Trim();
    }

    [GeneratedRegex(@"\s*[\(\[][^\)\]]*\b(remaster(ed)?|feat\.?|ft\.?|featuring|mono|stereo|single version|album version|explicit)(?![a-z])[^\)\]]*[\)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex BracketedExtra();

    [GeneratedRegex(@"\s+-\s+((\d{4}\s+)?remaster(ed)?(\s+\d{4})?|single version|album version|mono|stereo)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex DashSuffix();
}

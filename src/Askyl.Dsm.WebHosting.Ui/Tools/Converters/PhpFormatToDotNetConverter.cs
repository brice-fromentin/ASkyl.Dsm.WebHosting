using System.Collections.Immutable;
using System.Text;

namespace Askyl.Dsm.WebHosting.Ui.Tools.Converters;

/// <summary>
/// Converts DSM's PHP date/time formats to .NET ones, such as <c>"Y/m/d"</c> → <c>"yyyy/MM/dd"</c>.
/// </summary>
/// <remarks>
/// References: https://www.php.net/manual/en/datetime.format.php and
/// https://learn.microsoft.com/en-us/dotnet/standard/base-types/custom-date-and-time-format-strings
/// </remarks>
public static class PhpFormatToDotNetConverter
{
    #region Constants

    /// <summary>
    /// PHP date/time format tokens and their .NET custom format equivalents. Left unmapped, having no .NET equivalent:
    /// e, T, O, I, Z, w, N, S and the compounds c, r, u.
    /// </summary>
    private static readonly ImmutableDictionary<char, string> Tokens = new Dictionary<char, string>()
    {
        // Year
        ['Y'] = "yyyy",
        ['y'] = "yy",

        // Month
        ['m'] = "MM",
        ['n'] = "M",
        ['M'] = "MMM",
        ['F'] = "MMMM",

        // Day
        ['d'] = "dd",
        ['j'] = "d",
        ['l'] = "dddd",
        ['D'] = "ddd",

        // Day of year — PHP 'z' (0-365) vs .NET %j (1-366) — offset differs by 1
        ['z'] = "%j",

        // 24-hour
        ['H'] = "HH",
        ['G'] = "H",

        // 12-hour
        ['h'] = "hh",
        ['g'] = "h",

        // Minutes / Seconds
        ['i'] = "mm",
        ['s'] = "ss",

        // AM/PM
        ['a'] = "tt",
        ['A'] = "tt",

        // Timezone
        ['P'] = "zzz",
    }.ToImmutableDictionary();

    #endregion

    /// <summary>
    /// The .NET format, or null for a blank one.
    /// </summary>
    public static string? Convert(string? phpFormat)
    {
        if (String.IsNullOrWhiteSpace(phpFormat))
        {
            return null;
        }

        var result = new StringBuilder(phpFormat.Length * 2);

        for (var i = 0; i < phpFormat.Length; i++)
        {
            var ch = phpFormat[i];

            // PHP's \x is a literal x
            if (ch == '\\')
            {
                if (i + 1 < phpFormat.Length)
                {
                    result.Append(phpFormat[++i]);
                }

                continue;
            }

            if (Tokens.TryGetValue(ch, out var replacement))
            {
                result.Append(replacement);
            }
            else
            {
                result.Append(ch);
            }
        }

        return result.ToString();
    }
}

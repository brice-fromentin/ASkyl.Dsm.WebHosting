using System.Text;
using Askyl.Dsm.WebHosting.Constants.DSM.API;

namespace Askyl.Dsm.WebHosting.Tools.Converters;

/// <summary>
/// Converts DSM's PHP date/time formats to .NET ones, such as <c>"Y/m/d"</c> → <c>"yyyy/MM/dd"</c>.
/// </summary>
/// <remarks>
/// References: https://www.php.net/manual/en/datetime.format.php and
/// https://learn.microsoft.com/en-us/dotnet/standard/base-types/custom-date-and-time-format-strings
/// </remarks>
public static class PhpFormatToDotNetConverter
{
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

            if (PhpDotNetFormatTokens.All.TryGetValue(ch, out var replacement))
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

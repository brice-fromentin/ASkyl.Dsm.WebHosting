using Askyl.Dsm.WebHosting.Constants.DSM.System;

namespace Askyl.Dsm.WebHosting.Tools.Converters;

/// <summary>
/// Converts DSM's three-letter language codes, such as <c>enu</c>, to .NET culture names, such as <c>en-US</c>.
/// </summary>
public static class DsmLanguageToCultureConverter
{
    /// <summary>
    /// The culture name, or null for <c>def</c> (the browser's language), a blank or an unknown code.
    /// </summary>
    public static string? Convert(string? languageCode)
    {
        if (String.IsNullOrWhiteSpace(languageCode) || String.Equals(languageCode, DsmLanguageCodes.DefaultBrowser, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return DsmLanguageCodes.All.TryGetValue(languageCode.Trim(), out var cultureName) ? cultureName : null;
    }
}

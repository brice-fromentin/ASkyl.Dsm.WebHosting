using System.Collections.Immutable;
using Askyl.Dsm.WebHosting.Ui.Constants.DSM.System;

namespace Askyl.Dsm.WebHosting.Ui.Tools.Converters;

/// <summary>
/// Converts DSM's three-letter language codes, such as <c>enu</c>, to .NET culture names, such as <c>en-US</c>.
/// </summary>
public static class DsmLanguageToCultureConverter
{
    #region Constants

    /// <summary>
    /// DSM language codes, user ("fra") and supplang ("fre") variants alike, mapped to .NET culture names.
    /// </summary>
    private static readonly ImmutableDictionary<string, string> Cultures = new Dictionary<string, string>()
    {
        { "ces", "cs-CZ" },
        { "chs", "zh-CN" },
        { "cht", "zh-TW" },
        { "csy", "cs-CZ" },
        { "dan", "da-DK" },
        { "deu", "de-DE" },
        { "enu", "en-US" },
        { "fra", "fr-FR" },
        { "fre", "fr-FR" },
        { "ger", "de-DE" },
        { "heb", "he-IL" },
        { "hun", "hu-HU" },
        { "ita", "it-IT" },
        { "jpn", "ja-JP" },
        { "kor", "ko-KR" },
        { "krn", "ko-KR" },
        { "nld", "nl-NL" },
        { "nor", "nb-NO" },
        { "pol", "pl-PL" },
        { "plk", "pl-PL" },
        { "ptb", "pt-BR" },
        { "ptg", "pt-PT" },
        { "rus", "ru-RU" },
        { "spa", "es-ES" },
        { "spn", "es-ES" },
        { "sve", "sv-SE" },
        { "swe", "sv-SE" },
        { "tha", "th-TH" },
        { "trk", "tr-TR" },
        { "tur", "tr-TR" },
        { "ukr", "uk-UA" },
        { "zhs", "zh-CN" },
        { "zht", "zh-TW" },
        { "zhcn", "zh-CN" },
        { "zhtw", "zh-TW" },
    }.ToImmutableDictionary(StringComparer.OrdinalIgnoreCase);

    #endregion

    /// <summary>
    /// The culture name, or null for <c>def</c> (the browser's language), a blank or an unknown code.
    /// </summary>
    public static string? Convert(string? languageCode)
    {
        if (String.IsNullOrWhiteSpace(languageCode) || String.Equals(languageCode, SystemDefaults.DefaultLanguage, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return Cultures.TryGetValue(languageCode.Trim(), out var cultureName) ? cultureName : null;
    }
}

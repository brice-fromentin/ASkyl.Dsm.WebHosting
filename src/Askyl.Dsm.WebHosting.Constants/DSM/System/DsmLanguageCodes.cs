using System.Collections.Immutable;

namespace Askyl.Dsm.WebHosting.Constants.DSM.System;

/// <summary>
/// DSM language codes, user ("fra") and supplang ("fre") variants alike, mapped to .NET culture names.
/// </summary>
public static class DsmLanguageCodes
{
    /// <summary>
    /// DSM follows the browser's language.
    /// </summary>
    public const string DefaultBrowser = "def";

    public static readonly ImmutableDictionary<string, string> All = new Dictionary<string, string>()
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
        { "ptb", "pt-PT" },
        { "ptg", "pt-BR" },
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
}

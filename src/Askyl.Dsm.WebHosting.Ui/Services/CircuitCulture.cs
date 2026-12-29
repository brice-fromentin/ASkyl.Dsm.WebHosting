using System.Globalization;
using Askyl.Dsm.WebHosting.Ui.Constants.Globalization;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Askyl.Dsm.WebHosting.Ui.Tools.Converters;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// The culture one circuit or request renders in, resolved once: the DSM user's language and formats, then DSM's
/// system language, then the browser's first language. A change of language reloads the page, hence a new circuit.
/// </summary>
public sealed partial class CircuitCulture(SessionContext sessionContext, SessionStore store, IGlobalizationSettings settings, ILogger<CircuitCulture> logger)
{
    #region Constants

    static readonly CultureInfo[] NeutralCultures = CultureInfo.GetCultures(CultureTypes.NeutralCultures);

    #endregion

    CultureInfo? _current;

    /// <summary>
    /// This scope's culture; never the process-wide default, which every administrator shares.
    /// </summary>
    public CultureInfo Current => _current ??= Resolve();

    CultureInfo Resolve()
    {
        var entry = store.Find(sessionContext.SessionId);
        var culture = ResolveUserCulture(entry?.UserLanguage) ?? FindSupported(settings.SystemCulture) ?? ResolveBrowserCulture() ?? GlobalizationConstants.DefaultCultureInfo;

        return entry is null ? culture : WithDsmFormats(culture, entry);
    }

    CultureInfo? ResolveUserCulture(string? dsmLanguage)
    {
        var name = DsmLanguageToCultureConverter.Convert(dsmLanguage);

        if (name is null)
        {
            return null;
        }

        var match = FindSupported(name);

        if (match is null)
        {
            LogUserCultureUnsupported(name, FindSupported(settings.SystemCulture)?.Name ?? GlobalizationConstants.DefaultCultureInfo.Name);
        }

        return match;
    }

    // The first tag's language subtag: "fr-CH" is French, matched to the supported "fr-FR", else the neutral "fr"
    CultureInfo? ResolveBrowserCulture()
    {
        var language = sessionContext.AcceptLanguage?.Split(',')[0].Split(';')[0].Split('-')[0].Trim();

        if (String.IsNullOrEmpty(language))
        {
            return null;
        }

        return FindSupported(language)
            ?? NeutralCultures.FirstOrDefault(c => String.Equals(c.TwoLetterISOLanguageName, language, StringComparison.OrdinalIgnoreCase));
    }

    CultureInfo? FindSupported(string? name)
    {
        if (String.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var language = name.Split('-')[0];

        return settings.SupportedCultures.FirstOrDefault(c => String.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? settings.SupportedCultures.FirstOrDefault(c => String.Equals(c.TwoLetterISOLanguageName, language, StringComparison.OrdinalIgnoreCase));
    }

    // DSM has one date and one time format: both patterns take each, on a clone, never on the shared CultureInfo
    CultureInfo WithDsmFormats(CultureInfo culture, SessionEntry entry)
    {
        var dateFormat = PhpFormatToDotNetConverter.Convert(entry.UserDateFormat);
        var timeFormat = PhpFormatToDotNetConverter.Convert(entry.UserTimeFormat);

        if (String.IsNullOrWhiteSpace(dateFormat) && String.IsNullOrWhiteSpace(timeFormat))
        {
            return culture;
        }

        var clone = (CultureInfo)culture.Clone();

        if (!String.IsNullOrWhiteSpace(dateFormat))
        {
            clone.DateTimeFormat.ShortDatePattern = dateFormat;
            clone.DateTimeFormat.LongDatePattern = dateFormat;
        }

        if (!String.IsNullOrWhiteSpace(timeFormat))
        {
            clone.DateTimeFormat.ShortTimePattern = timeFormat;
            clone.DateTimeFormat.LongTimePattern = timeFormat;
        }

        return clone;
    }

    #region Logging

    /// <summary>
    /// Logs that the user's culture from login was not supported and fell back to system resolution.
    /// </summary>
    [LoggerMessage(EventId = 7600006, Level = LogLevel.Warning, Message = "User culture '{UserCulture}' not supported, falling back to '{FallbackCulture}'")]
    private partial void LogUserCultureUnsupported(string userCulture, string fallbackCulture);

    #endregion
}

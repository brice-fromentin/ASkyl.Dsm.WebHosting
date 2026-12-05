using System.Globalization;
using System.Text.Json;
using Askyl.Dsm.WebHosting.Constants.Globalization;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Globalization.Extensions;
using Askyl.Dsm.WebHosting.Logging;
using Microsoft.JSInterop;

namespace Askyl.Dsm.WebHosting.Ui.Client.Services;

/// <summary>
/// Culture from DSM's system language until login, then the user's preference; never chosen in the UI.
/// </summary>
public class CultureManager(IJSRuntime jsRuntime, ILogger<ILogCultureManager> logger) : ICultureManager
{
    #region Static Fields

    /// <summary>
    /// Supported cultures, from the environment variable the server injects.
    /// </summary>
    internal static CultureInfo[] SupportedCultures { get; } = SafeParseSupportedCultures();

    /// <summary>
    /// Captured at class load, before any override: the WASM runtime sets it from the browser's Accept-Language.
    /// </summary>
    internal static CultureInfo BrowserCulture { get; } = SafeGetBrowserCulture();

    /// <summary>
    /// DSM's system culture, injected by the server; null when DSM's language is "def" (browser default).
    /// </summary>
    internal static CultureInfo? SystemCulture { get; } = SafeResolveSystemCultureFromEnv();

    #endregion

    #region Properties

    /// <summary>
    /// DSM's system culture until login, then the user's preference.
    /// </summary>
    public CultureInfo CurrentCulture { get; private set; } = ResolveInitialCulture();

    public CultureInfo CurrentUICulture => CurrentCulture;

    #endregion

    #region ICultureManager Implementation

    /// <inheritdoc/>
    public void InitializeFromLogin(string? culture, string? dateFormat, string? timeFormat)
    {
        CultureInfo targetCulture;

        if (!String.IsNullOrWhiteSpace(culture))
        {
            try
            {
                var cultureInfo = new CultureInfo(culture);
                var match = FindMatchingCulture(cultureInfo);

                if (match is not null)
                {
                    logger.CultureResolvedFromLogin(match.Name);
                    targetCulture = match;
                }
                else
                {
                    targetCulture = ResolveSystemCulture();
                    logger.UserCultureUnsupported(culture, targetCulture.Name);
                }
            }
            catch (CultureNotFoundException)
            {
                targetCulture = ResolveSystemCulture();
                logger.UserCultureUnsupported(culture, targetCulture.Name);
            }
            catch (ArgumentException)
            {
                targetCulture = ResolveSystemCulture();
                logger.UserCultureUnsupported(culture, targetCulture.Name);
            }
        }
        else
        {
            targetCulture = ResolveSystemCulture();
        }

        if (!String.IsNullOrWhiteSpace(dateFormat) || !String.IsNullOrWhiteSpace(timeFormat))
        {
            targetCulture = CloneCultureWithFormats(targetCulture, dateFormat, timeFormat);
        }

        ApplyCulture(targetCulture);
    }

    /// <inheritdoc/>
    public void ResetToSystem()
    {
        var culture = ResolveSystemCulture();
        ApplyCulture(culture);
        logger.CultureResetToSystem(culture.Name);
    }

    #endregion

    #region Construction Helpers

    private static CultureInfo ResolveInitialCulture()
    {
        var culture = ResolveSystemCulture();
        ApplyCultureToThread(culture);
        return culture;
    }

    private static void ApplyCultureToThread(CultureInfo culture)
    {
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;
        Thread.CurrentThread.CurrentCulture = culture;
    }

    #endregion

    #region Culture Resolution

    /// <summary>
    /// DSM's system culture, else the browser's.
    /// </summary>
    private static CultureInfo ResolveSystemCulture()
    {
        if (SystemCulture is not null)
        {
            return SystemCulture;
        }

        // The browser may send a neutral language ("fr"): match it to a supported culture ("fr-FR")
        var matched = FindMatchingCulture(BrowserCulture);

        return matched ?? BrowserCulture;
    }

    /// <summary>
    /// Finds a matching culture in <see cref="SupportedCultures"/> by exact name or parent language.
    /// </summary>
    private static CultureInfo? FindMatchingCulture(CultureInfo culture)
    {
        var match = SupportedCultures.FirstOrDefault(c => c.Equals(culture));

        if (match is not null)
        {
            return match;
        }

        return SupportedCultures.FirstOrDefault(c => String.Equals(c.TwoLetterISOLanguageName, culture.TwoLetterISOLanguageName, StringComparison.Ordinal));
    }

    private static CultureInfo? ResolveSystemCultureFromEnv()
    {
        var name = Environment.GetEnvironmentVariable(GlobalizationConstants.SystemCultureEnvironmentVariable);

        if (String.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return FindMatchingCulture(new CultureInfo(name));
    }

    #endregion

    #region Environment Parsing

    private static CultureInfo[] SafeParseSupportedCultures()
    {
        try
        {
            return ParseSupportedCultures();
        }
        catch (JsonException)
        {
            return [GlobalizationConstants.DefaultCultureInfo];
        }
        catch (CultureNotFoundException)
        {
            return [GlobalizationConstants.DefaultCultureInfo];
        }
        catch (ArgumentException)
        {
            return [GlobalizationConstants.DefaultCultureInfo];
        }
    }

    private static CultureInfo[] ParseSupportedCultures()
    {
        var json = Environment.GetEnvironmentVariable(GlobalizationConstants.SupportedCulturesEnvironmentVariable);

        if (String.IsNullOrWhiteSpace(json))
        {
            return [GlobalizationConstants.DefaultCultureInfo];
        }

        var names = JsonSerializer.Deserialize<string[]>(json);

        if (names is null or { Length: 0 })
        {
            return [GlobalizationConstants.DefaultCultureInfo];
        }

        return [.. names.Select(n => new CultureInfo(n))];
    }

    private static CultureInfo SafeGetBrowserCulture()
    {
        try
        {
            return new(CultureInfo.CurrentUICulture.Name);
        }
        catch (CultureNotFoundException)
        {
            return GlobalizationConstants.DefaultCultureInfo;
        }
        catch (ArgumentException)
        {
            return GlobalizationConstants.DefaultCultureInfo;
        }
    }

    private static CultureInfo? SafeResolveSystemCultureFromEnv()
    {
        try
        {
            return ResolveSystemCultureFromEnv();
        }
        catch (CultureNotFoundException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    #endregion

    #region Private Helpers

    private void ApplyCulture(CultureInfo culture)
    {
        ApplyCultureToThread(culture);
        CurrentCulture = culture;

        // Not awaited: nothing waits on two DOM attributes. A Task, not async void, so an unhandled exception
        // is dropped instead of taking the WebAssembly application down.
        _ = UpdateHtmlLangAndDirAsync(culture);

        logger.CultureApplied(culture.Name);
    }

    private async Task UpdateHtmlLangAndDirAsync(CultureInfo culture)
    {
        try
        {
            await jsRuntime.InvokeVoidAsync("document.documentElement.setAttribute", "lang", culture.Name);
            await jsRuntime.InvokeVoidAsync("document.documentElement.setAttribute", "dir", culture.GetTextDirection());
        }
        catch (JSException)
        {
            // Early startup, before the DOM is ready: harmless
        }
        catch (Exception exception)
        {
            // Refused interop, disposed circuit, cancelled call: never worth losing the application over
            logger.HtmlLangAndDirUpdateFailed(exception);
        }
    }

    private CultureInfo CloneCultureWithFormats(CultureInfo culture, string? dateFormat, string? timeFormat)
    {
        // Never modify the shared CultureInfo
        var cloned = (CultureInfo)culture.Clone();
        var dtfi = cloned.DateTimeFormat;

        if (!String.IsNullOrWhiteSpace(dateFormat))
        {
            // DSM has only a short date format: apply it to the long one too, which "D" uses
            try
            {
                dtfi.ShortDatePattern = dateFormat;
                dtfi.LongDatePattern = dateFormat;
            }
            catch (FormatException)
            {
                logger.InvalidDateFormatIgnored(dateFormat);
            }
            catch (NotSupportedException)
            {
                logger.InvalidDateFormatIgnored(dateFormat);
            }
        }

        if (!String.IsNullOrWhiteSpace(timeFormat))
        {
            // Likewise, DSM has no long time format
            try
            {
                dtfi.ShortTimePattern = timeFormat;
                dtfi.LongTimePattern = timeFormat;
            }
            catch (FormatException)
            {
                logger.InvalidTimeFormatIgnored(timeFormat);
            }
            catch (NotSupportedException)
            {
                logger.InvalidTimeFormatIgnored(timeFormat);
            }
        }

        return cloned;
    }

    #endregion
}

using System.Globalization;

namespace Askyl.Dsm.WebHosting.Constants.Globalization;

public static class GlobalizationConstants
{
    #region Default Culture

    public const string DefaultCulture = "en-US";

    public static readonly CultureInfo DefaultCultureInfo = new(DefaultCulture);

    #endregion

    #region FluentUI

    /// <summary>
    /// SharedResource's <c>FluentUI_MessageBox_Error</c> translates FluentUI's own <c>MessageBox_Error</c>.
    /// </summary>
    public const string FluentUIResourcePrefix = "FluentUI_";

    #endregion

    #region Text Direction

    public const string TextDirectionLtr = "ltr";

    public const string TextDirectionRtl = "rtl";

    #endregion

    #region Environment Variables

    /// <summary>
    /// Passed from the server to the WASM client through <c>Blazor.start()</c>.
    /// </summary>
    public const string SupportedCulturesEnvironmentVariable = "ADWH_SUPPORTED_CULTURES";

    /// <summary>
    /// DSM's system culture, passed from the server to the WASM client through <c>Blazor.start()</c>.
    /// </summary>
    public const string SystemCultureEnvironmentVariable = "ADWH_SYSTEM_CULTURE";

    #endregion

    #region HTTP Headers

    public const string AcceptLanguageHeader = "Accept-Language";

    #endregion
}

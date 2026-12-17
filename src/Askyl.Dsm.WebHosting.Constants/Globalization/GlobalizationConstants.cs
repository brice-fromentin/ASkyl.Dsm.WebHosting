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

    #region HTTP Headers

    public const string AcceptLanguageHeader = "Accept-Language";

    #endregion
}

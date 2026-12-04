namespace Askyl.Dsm.WebHosting.Constants.DSM.API;

public static class DsmConstants
{
    public const string AuthFormatCookie = "cookie";

    /// <summary>
    /// Returned by any API when the SID is invalid or expired.
    /// </summary>
    public const int ErrorCodeAuthenticationFailed = -4;

    /// <summary>
    /// Returned by administrator-only APIs, such as SYNO.Core.User, to a non-administrator.
    /// </summary>
    public const int ErrorCodePermissionDenied = 105;
}

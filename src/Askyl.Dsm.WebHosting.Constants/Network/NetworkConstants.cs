
namespace Askyl.Dsm.WebHosting.Constants.Network;

public static class NetworkConstants
{
    public const string Localhost = "localhost";

    public const string CookieHeader = "Cookie";

    /// <summary>
    /// DSM's session cookie.
    /// </summary>
    public const string SsidCookiePrefix = "_SSID=";

    /// <summary>
    /// DSM's device token cookie: Account Protection trusts a client by the did it gave it.
    /// </summary>
    public const string DeviceTokenCookiePrefix = "did=";

    public const string CookieSeparator = "; ";

    public const string ApplicationJson = "application/json";

    public const string ApplicationFormUrlEncoded = "application/x-www-form-urlencoded";
}

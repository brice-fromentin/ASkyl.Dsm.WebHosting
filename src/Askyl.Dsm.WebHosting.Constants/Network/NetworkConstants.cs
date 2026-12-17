
namespace Askyl.Dsm.WebHosting.Constants.Network;

public static class NetworkConstants
{
    public const string Localhost = "localhost";

    public const string CookieHeader = "Cookie";

    /// <summary>
    /// DSM's session cookie, the one its login sets. Measured on DSM 7.2.2: a SID sent as a _SSID cookie, as this
    /// application long did, is ignored (error 119); its calls worked only through the id cookie the HTTP client
    /// kept from the last login, whichever browser made it.
    /// </summary>
    public const string SessionCookiePrefix = "id=";

    /// <summary>
    /// DSM's device token cookie: Account Protection trusts a client by the did it gave it.
    /// </summary>
    public const string DeviceTokenCookiePrefix = "did=";

    public const string CookieSeparator = "; ";

    public const string ApplicationJson = "application/json";

    public const string ApplicationFormUrlEncoded = "application/x-www-form-urlencoded";
}

namespace Askyl.Dsm.WebHosting.Constants.DSM.API;

public static class ReverseProxyConstants
{
    /// <summary>
    /// Marks the rules this package manages.
    /// </summary>
    public const string DescriptionPrefix = "ADWH - ";

    /// <summary>
    /// For connect, read and send alike.
    /// </summary>
    public const int DefaultProxyTimeoutSeconds = 60;

    /// <summary>
    /// 1 means HTTP/1.1.
    /// </summary>
    public const int DefaultProxyHttpVersion = 1;

    /// <summary>
    /// DSM's WebSocket pair, as its rule editor adds it (this and the next three); DSM's nginx.conf maps
    /// $connection_upgrade to "close" for a request asking for no upgrade.
    /// </summary>
    public const string UpgradeHeaderName = "Upgrade";

    public const string UpgradeHeaderValue = "$http_upgrade";

    public const string ConnectionHeaderName = "Connection";

    public const string ConnectionHeaderValue = "$connection_upgrade";

    #region Error Codes

    public const int ErrorCodeNotFound = 404;

    public const int ErrorCodeGenericNotFound = -4;

    public const int ErrorCodeResourceNotFound = 4004;

    #endregion
}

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

    #region Error Codes

    public const int ErrorCodeNotFound = 404;

    public const int ErrorCodeGenericNotFound = -4;

    public const int ErrorCodeResourceNotFound = 4004;

    #endregion
}

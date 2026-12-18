namespace Askyl.Dsm.WebHosting.Tools.Network;

public static partial class DsmApiClientLog
{
    /// <summary>
    /// Logs a DSM API request with method, URL, and duration.
    /// </summary>
    [LoggerMessage(EventId = 2000001, Level = LogLevel.Debug, Message = "DSM API request: {Method} {Url} - Status {StatusCode} ({Duration}ms)")]
    public static partial void ApiRequest(this ILogger<DsmApiClient> logger, string method, string url, int statusCode, long duration);

    /// <summary>
    /// Logs a DSM refusal at Debug: each caller logs the outcome at its own level, as a wrong password is no error.
    /// </summary>
    [LoggerMessage(EventId = 2000002, Level = LogLevel.Debug, Message = "DSM API {ApiName} refused the call with code {ErrorCode}: {ErrorMessage}")]
    public static partial void ApiError(this ILogger<DsmApiClient> logger, string apiName, int? errorCode, string errorMessage);

    /// <summary>
    /// Logs successful handshake with the DSM API.
    /// </summary>
    [LoggerMessage(EventId = 2000003, Level = LogLevel.Debug, Message = "DSM API handshake completed successfully")]
    public static partial void HandshakeSuccess(this ILogger<DsmApiClient> logger);

    /// <summary>
    /// Logs failed handshake with the DSM API.
    /// </summary>
    [LoggerMessage(EventId = 2000004, Level = LogLevel.Warning, Message = "DSM API handshake failed")]
    public static partial void HandshakeFailure(this ILogger<DsmApiClient> logger);
}

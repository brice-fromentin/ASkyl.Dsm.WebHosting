using System.Net.Security;
using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Logging;

/// <summary>Category marker for ILogger&lt;T&gt; — no implementation required.</summary>
public interface ILogDsmConnectionDiagnosticService { }

public static partial class DsmConnectionDiagnosticLoggingExtensions
{
    /// <summary>
    /// Logs that every check of the DSM connection passed.
    /// </summary>
    [LoggerMessage(EventId = 3100001, Level = LogLevel.Information, Message = "DSM connection healthy: {Host}:{Port}")]
    public static partial void DsmConnectionHealthy(this ILogger<ILogDsmConnectionDiagnosticService> logger, string host, int port);

    /// <summary>
    /// Logs the first failing check of the DSM connection and why it failed.
    /// </summary>
    [LoggerMessage(EventId = 3100002, Level = LogLevel.Warning, Message = "DSM connection check {Check} failed ({Failure}, HTTP status {HttpStatus}) for {Host}:{Port}")]
    public static partial void DsmConnectionFailed(this ILogger<ILogDsmConnectionDiagnosticService> logger, string check, string failure, int? httpStatus, string host, int port);

    /// <summary>
    /// Logs a check that threw instead of reporting a failure.
    /// </summary>
    [LoggerMessage(EventId = 3100003, Level = LogLevel.Error, Message = "DSM connection check {Check} threw")]
    public static partial void DsmConnectionCheckThrew(this ILogger<ILogDsmConnectionDiagnosticService> logger, string check, Exception exception);

    /// <summary>
    /// Logs why the certificate policy refused DSM's connection, which the report itself does not carry.
    /// </summary>
    [LoggerMessage(EventId = 3100004, Level = LogLevel.Warning, Message = "DSM connection not trusted on {Host}:{Port}: {SslPolicyErrors}")]
    public static partial void DsmConnectionNotTrusted(this ILogger<ILogDsmConnectionDiagnosticService> logger, string host, int port, SslPolicyErrors sslPolicyErrors);

    /// <summary>
    /// Logs the exception behind a failed API probe or TLS handshake, which the failure kind alone cannot tell apart.
    /// </summary>
    [LoggerMessage(EventId = 3100005, Level = LogLevel.Debug, Message = "DSM connection check {Check} failed on")]
    public static partial void DsmConnectionCheckCause(this ILogger<ILogDsmConnectionDiagnosticService> logger, string check, Exception exception);

    /// <summary>
    /// Logs a login-page re-check refused because its client address re-checked too often.
    /// </summary>
    [LoggerMessage(EventId = 3100006, Level = LogLevel.Warning, Message = "DSM re-check throttled for client {ClientAddress}")]
    public static partial void DiagnosticRecheckThrottled(this ILogger<ILogDsmConnectionDiagnosticService> logger, string clientAddress);
}

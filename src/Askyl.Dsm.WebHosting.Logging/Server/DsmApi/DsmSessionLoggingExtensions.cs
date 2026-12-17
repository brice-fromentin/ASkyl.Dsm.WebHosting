using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Logging;

/// <summary>Category marker for ILogger&lt;T&gt; — no implementation required.</summary>
public interface ILogDsmSession { }

public static partial class DsmSessionLoggingExtensions
{
    /// <summary>
    /// Logs that authentication succeeded for the given login.
    /// </summary>
    [LoggerMessage(EventId = 2900001, Level = LogLevel.Information, Message = "Authentication successful: {Login}")]
    public static partial void AuthenticationSuccess(this ILogger<ILogDsmSession> logger, string login);

    /// <summary>
    /// Logs that authentication failed with an error message.
    /// </summary>
    [LoggerMessage(EventId = 2900002, Level = LogLevel.Warning, Message = "Authentication failed: {ErrorMessage}")]
    public static partial void AuthenticationFailed(this ILogger<ILogDsmSession> logger, string errorMessage);

    /// <summary>
    /// Logs that fetching user preferences failed.
    /// </summary>
    [LoggerMessage(EventId = 2900003, Level = LogLevel.Debug, Message = "Failed to fetch user preferences")]
    public static partial void FetchUserPreferencesFailed(this ILogger<ILogDsmSession> logger, Exception exception);

    /// <summary>
    /// Logs that a user authenticated against DSM but lacks administrator rights.
    /// </summary>
    [LoggerMessage(EventId = 2900004, Level = LogLevel.Warning, Message = "Login rejected, not a DSM administrator: {Login}")]
    public static partial void NotAnAdministrator(this ILogger<ILogDsmSession> logger, string login);

    /// <summary>
    /// Logs that the DSM session was revoked server-side, so the SID is no longer usable on the NAS.
    /// </summary>
    [LoggerMessage(EventId = 2900005, Level = LogLevel.Information, Message = "DSM session revoked")]
    public static partial void SessionRevoked(this ILogger<ILogDsmSession> logger);

    /// <summary>
    /// Logs that DSM refused the logout call, leaving the SID valid on the NAS until it expires.
    /// </summary>
    [LoggerMessage(EventId = 2900006, Level = LogLevel.Warning, Message = "DSM refused the session revocation (error {ErrorCode}); the SID stays valid on the NAS until it expires")]
    public static partial void SessionRevocationRefused(this ILogger<ILogDsmSession> logger, int errorCode);

    /// <summary>
    /// Logs that the logout call could not be made at all, for example because the NAS was unreachable.
    /// </summary>
    [LoggerMessage(EventId = 2900007, Level = LogLevel.Warning, Message = "DSM session revocation call failed; the SID stays valid on the NAS until it expires")]
    public static partial void SessionRevocationFailed(this ILogger<ILogDsmSession> logger, Exception exception);

    /// <summary>
    /// Logs a session validated by an actual call to DSM, as opposed to one served from the cache.
    /// </summary>
    [LoggerMessage(EventId = 2900008, Level = LogLevel.Debug, Message = "DSM session validated against SYNO.Core.User and cached for {TtlMinutes} minutes")]
    public static partial void SessionValidatedAgainstDsm(this ILogger<ILogDsmSession> logger, int ttlMinutes);

    /// <summary>
    /// A sign-in ticket redeemed: the browser now holds a fresh session identifier.
    /// </summary>
    [LoggerMessage(EventId = 2900010, Level = LogLevel.Information, Message = "Session opened for client {ClientAddress}")]
    public static partial void SessionOpened(this ILogger<ILogDsmSession> logger, string clientAddress);

    /// <summary>
    /// A ticket presented to the rotation endpoint was unknown, replayed or expired.
    /// </summary>
    [LoggerMessage(EventId = 2900011, Level = LogLevel.Warning, Message = "Sign-in ticket refused for client {ClientAddress}")]
    public static partial void SessionTicketRefused(this ILogger<ILogDsmSession> logger, string clientAddress);

    /// <summary>
    /// A circuit's activity refused: no session DSM still confirms, outside the public pages.
    /// </summary>
    [LoggerMessage(EventId = 2900012, Level = LogLevel.Warning, Message = "Circuit activity refused for client {ClientAddress}: no valid session")]
    public static partial void CircuitActivityRefused(this ILogger<ILogDsmSession> logger, string clientAddress);

    /// <summary>
    /// A circuit opened without the connection's HttpContext: it carries no session, so every protected page refuses it.
    /// </summary>
    [LoggerMessage(EventId = 2900013, Level = LogLevel.Warning, Message = "Circuit opened without its connection's HttpContext; it has no session")]
    public static partial void CircuitOpenedWithoutHttpContext(this ILogger<ILogDsmSession> logger);

    /// <summary>
    /// A circuit's session check failed instead of answering: the activity is refused, as for an invalid session.
    /// </summary>
    [LoggerMessage(EventId = 2900014, Level = LogLevel.Warning, Message = "Circuit session check failed; the activity is refused")]
    public static partial void CircuitSessionCheckFailed(this ILogger<ILogDsmSession> logger, Exception exception);
}

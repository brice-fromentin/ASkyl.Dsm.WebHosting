using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Logging;

/// <summary>Category marker for ILogger&lt;T&gt; — no implementation required.</summary>
public interface ILogAuthenticationService { }

public static partial class AuthenticationLoggingExtensions
{
    /// <summary>
    /// Logs a login failure and the client that tried. Never what was typed as the account: it may be a password.
    /// </summary>
    [LoggerMessage(EventId = 1000001, Level = LogLevel.Warning, Message = "Login failed from {ClientAddress}")]
    public static partial void LoginFailed(this ILogger<ILogAuthenticationService> logger, string? clientAddress);

    /// <summary>
    /// Logs a successful login event for the specified user.
    /// </summary>
    [LoggerMessage(EventId = 1000002, Level = LogLevel.Information, Message = "Login successful for user: {Login} - SID stored")]
    public static partial void LoginSuccessful(this ILogger<ILogAuthenticationService> logger, string login);

    /// <summary>
    /// Logs a user logout event.
    /// </summary>
    [LoggerMessage(EventId = 1000003, Level = LogLevel.Information, Message = "User logged out")]
    public static partial void UserLoggedOut(this ILogger<ILogAuthenticationService> logger);

    /// <summary>
    /// Logs that the DSM session was validated successfully against the server.
    /// </summary>
    [LoggerMessage(EventId = 1000004, Level = LogLevel.Debug, Message = "DSM session is valid")]
    public static partial void SessionValidationSuccess(this ILogger<ILogAuthenticationService> logger);

    /// <summary>
    /// Logs that the DSM session validation failed — session is expired or invalid on the server.
    /// </summary>
    [LoggerMessage(EventId = 1000005, Level = LogLevel.Warning, Message = "DSM session validation failed — session expired or invalid on server")]
    public static partial void SessionValidationFailed(this ILogger<ILogAuthenticationService> logger);

    /// <summary>
    /// Logs that an invalid DSM session was detected and cleared from the local session store.
    /// </summary>
    [LoggerMessage(EventId = 1000006, Level = LogLevel.Information, Message = "Invalid DSM session detected — cleared from local session")]
    public static partial void SessionInvalidated(this ILogger<ILogAuthenticationService> logger);

    /// <summary>
    /// Logs a login that failed before DSM answered, and the client that tried; never what was typed as the account.
    /// </summary>
    [LoggerMessage(EventId = 1000007, Level = LogLevel.Warning, Message = "Login from {ClientAddress} failed before DSM answered")]
    public static partial void LoginTransportFailed(this ILogger<ILogAuthenticationService> logger, string? clientAddress, Exception exception);

    /// <summary>
    /// Logs a session validation that failed before DSM answered.
    /// </summary>
    [LoggerMessage(EventId = 1000008, Level = LogLevel.Warning, Message = "Session validation failed before DSM answered")]
    public static partial void SessionValidationTransportFailed(this ILogger<ILogAuthenticationService> logger, Exception exception);

    /// <summary>
    /// A sign-in refused before reaching DSM: the client address used up its attempts for the window.
    /// </summary>
    [LoggerMessage(EventId = 1000009, Level = LogLevel.Warning, Message = "Sign-in throttled for client {ClientAddress}")]
    public static partial void LoginThrottled(this ILogger<ILogAuthenticationService> logger, string clientAddress);
}

using System.ComponentModel.DataAnnotations;
using System.Threading.RateLimiting;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Authentication;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Globalization.Validators;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Sessions;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// IAuthenticationService over DsmSession.
/// </summary>
/// <param name="diagnosticService">Decides whether a failed login means DSM is unreachable.</param>
/// <param name="timeProvider">Times the session check's DSM budget; DsmSession times the sign-in's calls.</param>
public partial class AuthenticationService(
    IDsmSession dsmSession,
    IDsmConnectionDiagnosticService diagnosticService,
    SessionContext sessionContext,
    [FromKeyedServices(ApplicationConstants.RateLimitPolicyLogin)] PartitionedRateLimiter<string> loginLimiter,
    [FromKeyedServices(ApplicationConstants.RateLimitPolicyLoginFailures)] PartitionedRateLimiter<string> failedLoginLimiter,
    PartitionedRateLimiter<(LoginRateLimitPolicy.Window Window, string ClientAddress)> throttles,
    TimeProvider timeProvider,
    ILogger<AuthenticationService> logger,
    ILocalizer localizer) : IAuthenticationService
{
    #region Constants

    /// <summary>
    /// A fixed window asked for no permit only tells whether one is left, spending none.
    /// </summary>
    private const int CheckOnly = 0;

    static readonly TimeSpan DsmTimeout = TimeSpan.FromSeconds(ApplicationConstants.DsmLoginTimeoutSeconds);

    #endregion

    /// <inheritdoc/>
    public async Task<ApiResult<string>> LoginAsync(string login, string password, string? otpCode, CancellationToken cancellationToken = default)
    {
        // Failures log who tried, never what was typed as the account: a password lands there by mistake
        var clientAddress = sessionContext.ClientAddress;

        // Per client address, twenty failures an hour and five attempts a minute: the form signs in from its circuit, no
        // middleware sees it. The hour is only checked here; a failure spends one of it below
        using var hourLease = failedLoginLimiter.AttemptAcquire(clientAddress, CheckOnly);

        if (!hourLease.IsAcquired)
        {
            LogThrottled(clientAddress);
            return ApiResult<string>.CreateFailure(localizer[LK.Error.LoginBlockedForTheHour]);
        }

        using var minuteLease = loginLimiter.AttemptAcquire(clientAddress);

        if (!minuteLease.IsAcquired)
        {
            LogThrottled(clientAddress);
            return ApiResult<string>.CreateFailure(localizer[LK.Error.RateLimitExceeded]);
        }

        var signedIn = false;

        try
        {
            var result = await SignInAsync(new(login, password, otpCode), clientAddress, cancellationToken);
            signedIn = result.Success;
            return result;
        }
        finally
        {
            // Every attempt that did not sign in spends one of the hour, a timeout or a cancellation too: only a success
            // leaves it untouched, so an administrator who signs in often never locks themself out
            if (!signedIn)
            {
                failedLoginLimiter.AttemptAcquire(clientAddress).Dispose();
            }
        }
    }

    // The login page is public: one throttle refusal line per client address and window, whatever their number
    private void LogThrottled(string clientAddress)
    {
        if (LoginRateLimitPolicy.MayLog(throttles, LoginRateLimitPolicy.Window.LoginThrottledLog, clientAddress))
        {
            LogLoginThrottled(clientAddress);
        }
    }

    private async Task<ApiResult<string>> SignInAsync(LoginCredentials model, string clientAddress, CancellationToken cancellationToken)
    {
        // Validated here, not by a filter, so a rejection is a localized failure result rather than a 400
        List<ValidationResult> refusals = [];

        if (!Validator.TryValidateObject(model, new(model), refusals))
        {
            LogLoginFailed(clientAddress);
            return ApiResult<string>.CreateFailure(refusals.ToMessage());
        }

        ApiResult<string> connection;

        try
        {
            // Each of its DSM calls is bounded there, so a DSM that hangs still ends on the diagnostic below
            connection = await dsmSession.ConnectAsync(model, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Whatever broke on the way to DSM, the diagnostic decides whether DSM itself is the problem
            LogLoginTransportFailed(clientAddress, ex);

            var report = await diagnosticService.RecheckAsync(CancellationToken.None);

            return report.Value is { IsHealthy: false }
                ? ApiResult<string>.CreateFailure(localizer[LK.Diagnostic.DsmUnreachable], ApiErrorCode.DsmUnreachable)
                : ApiResult<string>.CreateFailure(localizer[LK.Error.AuthenticationFailed]);
        }

        if (!connection.Success)
        {
            LogLoginFailed(clientAddress);

            var reason = connection.ErrorCode == ApiErrorCode.Forbidden
                ? LK.Error.AdministratorRequired
                : LK.Error.AuthenticationFailed;

            return ApiResult<string>.CreateFailure(localizer[reason]);
        }

        LogLoginSuccessful(model.Login);
        return ApiResult<string>.CreateSuccess(connection.Value!);
    }

    /// <inheritdoc/>
    public async Task<ApiResult> LogoutAsync(CancellationToken cancellationToken = default)
    {
        // Revoked on the NAS too: a captured SID would otherwise stay usable until DSM expires it
        await dsmSession.DisconnectAsync(cancellationToken);

        LogUserLoggedOut();

        return ApiResult.CreateSuccess(localizer[LK.Success.LogoutSuccessful]);
    }

    /// <inheritdoc/>
    public async Task<ApiResult<bool>> IsAuthenticatedAsync(CancellationToken cancellationToken = default)
    {
        // Captured before validating: a caller who never signed in has no failed session to report
        var hadSession = dsmSession.HasSession;
        bool isValid;

        try
        {
            // Bounded like the login: a DSM that accepts connections but never answers would hold every navigation
            using var timeout = new CancellationTokenSource(DsmTimeout, timeProvider);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            isValid = await dsmSession.ValidateSessionAsync(linked.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Fails closed; the refreshed report sends the login page straight to the diagnostic. The session stays: DSM never
            // said it was dead, and removing it would sign every tab out and leave its SID live on DSM
            LogSessionValidationTransportFailed(ex);
            await diagnosticService.RecheckAsync(CancellationToken.None);
            return ApiResult<bool>.CreateSuccess(false, localizer[LK.Error.SessionExpired]);
        }

        if (!isValid)
        {
            if (hadSession)
            {
                LogSessionValidationFailed();
                dsmSession.Disconnect();
                LogSessionInvalidated();
            }

            return ApiResult<bool>.CreateSuccess(false, localizer[LK.Error.SessionExpired]);
        }

        LogSessionValidationSuccess();
        return ApiResult<bool>.CreateSuccess(true);
    }

    #region Logging

    /// <summary>
    /// Logs a login failure and the client that tried. Never what was typed as the account: it may be a password.
    /// </summary>
    [LoggerMessage(EventId = 1000001, Level = LogLevel.Warning, Message = "Login failed from {ClientAddress}")]
    private partial void LogLoginFailed(string? clientAddress);

    /// <summary>
    /// Logs a successful login event for the specified user.
    /// </summary>
    [LoggerMessage(EventId = 1000002, Level = LogLevel.Information, Message = "Login successful for user: {Login} - SID stored")]
    private partial void LogLoginSuccessful(string login);

    /// <summary>
    /// Logs a user logout event.
    /// </summary>
    [LoggerMessage(EventId = 1000003, Level = LogLevel.Information, Message = "User logged out")]
    private partial void LogUserLoggedOut();

    /// <summary>
    /// Logs that the DSM session was validated successfully against the server.
    /// </summary>
    [LoggerMessage(EventId = 1000004, Level = LogLevel.Debug, Message = "DSM session is valid")]
    private partial void LogSessionValidationSuccess();

    /// <summary>
    /// Logs that the DSM session validation failed — session is expired or invalid on the server.
    /// </summary>
    [LoggerMessage(EventId = 1000005, Level = LogLevel.Warning, Message = "DSM session validation failed — session expired or invalid on server")]
    private partial void LogSessionValidationFailed();

    /// <summary>
    /// Logs that an invalid DSM session was detected and cleared from the local session store.
    /// </summary>
    [LoggerMessage(EventId = 1000006, Level = LogLevel.Information, Message = "Invalid DSM session detected — cleared from local session")]
    private partial void LogSessionInvalidated();

    /// <summary>
    /// Logs a login that failed before DSM answered, and the client that tried; never what was typed as the account.
    /// </summary>
    [LoggerMessage(EventId = 1000007, Level = LogLevel.Warning, Message = "Login from {ClientAddress} failed before DSM answered")]
    private partial void LogLoginTransportFailed(string? clientAddress, Exception exception);

    /// <summary>
    /// Logs a session validation that failed before DSM answered.
    /// </summary>
    [LoggerMessage(EventId = 1000008, Level = LogLevel.Warning, Message = "Session validation failed before DSM answered")]
    private partial void LogSessionValidationTransportFailed(Exception exception);

    /// <summary>
    /// A sign-in refused before reaching DSM: the client address used up its attempts for the window; at most one line per
    /// client address and window.
    /// </summary>
    [LoggerMessage(EventId = 1000009, Level = LogLevel.Warning, Message = "Sign-in throttled for client {ClientAddress}")]
    private partial void LogLoginThrottled(string clientAddress);

    #endregion
}

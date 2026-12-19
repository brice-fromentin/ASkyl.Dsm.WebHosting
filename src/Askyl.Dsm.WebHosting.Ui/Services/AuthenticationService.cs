using System.Threading.RateLimiting;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Authentication;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Globalization.Validators;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using FluentValidation;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// IAuthenticationService over DsmSession.
/// </summary>
/// <param name="diagnosticService">Decides whether a failed login means DSM is unreachable.</param>
/// <param name="timeProvider">Times the login's DSM budget.</param>
public partial class AuthenticationService(
    IDsmSession dsmSession,
    IDsmConnectionDiagnosticService diagnosticService,
    IValidator<LoginCredentials> credentialsValidator,
    SessionContext sessionContext,
    [FromKeyedServices(ApplicationConstants.RateLimitPolicyLogin)] PartitionedRateLimiter<string> loginLimiter,
    TimeProvider timeProvider,
    ILogger<AuthenticationService> logger,
    ILocalizer localizer) : IAuthenticationService
{
    #region Constants

    static readonly TimeSpan DsmTimeout = TimeSpan.FromSeconds(ApplicationConstants.DsmLoginTimeoutSeconds);

    #endregion

    /// <inheritdoc/>
    public async Task<ApiResult<string>> LoginAsync(string login, string password, string? otpCode, CancellationToken cancellationToken = default)
    {
        var model = new LoginCredentials(login, password, otpCode);

        // Failures log who tried, never what was typed as the account: a password lands there by mistake
        var clientAddress = sessionContext.ClientAddress;

        // Five attempts a minute per client address, as the login route had: the form now signs in from its circuit
        using var lease = loginLimiter.AttemptAcquire(clientAddress);

        if (!lease.IsAcquired)
        {
            LogLoginThrottled(clientAddress);
            return ApiResult<string>.CreateFailure(localizer[LK.Error.RateLimitExceeded]);
        }

        // Validated here, not by a filter, so a rejection is a localized failure result rather than a 400
        var validation = await credentialsValidator.ValidateAsync(model, cancellationToken);

        if (!validation.IsValid)
        {
            LogLoginFailed(clientAddress);
            return ApiResult<string>.CreateFailure(validation.ToMessage());
        }

        ApiResult<string> connection;

        try
        {
            // Bounded, so the diagnostic below still answers before the browser stops waiting
            using var timeout = new CancellationTokenSource(DsmTimeout, timeProvider);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

            connection = await dsmSession.ConnectAsync(model, linked.Token);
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

        LogLoginSuccessful(login);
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
    /// A sign-in refused before reaching DSM: the client address used up its attempts for the window.
    /// </summary>
    [LoggerMessage(EventId = 1000009, Level = LogLevel.Warning, Message = "Sign-in throttled for client {ClientAddress}")]
    private partial void LogLoginThrottled(string clientAddress);

    #endregion
}

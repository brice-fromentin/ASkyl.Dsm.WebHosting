using System.Threading.RateLimiting;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Authentication;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Globalization.Validators;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using FluentValidation;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// IAuthenticationService over DsmSession.
/// </summary>
/// <param name="diagnosticService">Decides whether a failed login means DSM is unreachable.</param>
/// <param name="timeProvider">Times the login's DSM budget.</param>
public class AuthenticationService(
    IDsmSession dsmSession,
    IDsmConnectionDiagnosticService diagnosticService,
    IValidator<LoginCredentials> credentialsValidator,
    SessionContext sessionContext,
    [FromKeyedServices(ApplicationConstants.RateLimitPolicyLogin)] PartitionedRateLimiter<string> loginLimiter,
    TimeProvider timeProvider,
    ILogger<ILogAuthenticationService> logger,
    ILocalizer localizer) : IAuthenticationService
{
    static readonly TimeSpan DsmTimeout = TimeSpan.FromSeconds(ApplicationConstants.DsmLoginTimeoutSeconds);

    /// <inheritdoc/>
    public async Task<AuthenticationResult> LoginAsync(string login, string password, string? otpCode, CancellationToken cancellationToken = default)
    {
        var model = new LoginCredentials(login, password, otpCode);

        // Failures log who tried, never what was typed as the account: a password lands there by mistake
        var clientAddress = sessionContext.ClientAddress;

        // Five attempts a minute per client address, as the login route had: the form now signs in from its circuit
        using var lease = loginLimiter.AttemptAcquire(clientAddress);

        if (!lease.IsAcquired)
        {
            logger.LoginThrottled(clientAddress);
            return AuthenticationResult.CreateNotAuthenticated(localizer[LK.Error.RateLimitExceeded]);
        }

        // Validated here, not by a filter, so a rejection is a localized failure result rather than a 400
        var validation = await credentialsValidator.ValidateAsync(model, cancellationToken);

        if (!validation.IsValid)
        {
            logger.LoginFailed(clientAddress);
            return AuthenticationResult.CreateNotAuthenticated(validation.ToMessage());
        }

        SessionTicketResult connection;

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
            logger.LoginTransportFailed(clientAddress, ex);

            var report = await diagnosticService.RecheckAsync(CancellationToken.None);

            return report.Value is { IsHealthy: false }
                ? AuthenticationResult.CreateDsmUnreachable(localizer[LK.Diagnostic.DsmUnreachable])
                : AuthenticationResult.CreateNotAuthenticated(localizer[LK.Error.AuthenticationFailed]);
        }

        if (!connection.Success)
        {
            logger.LoginFailed(clientAddress);

            var reason = connection.ErrorCode == ApiErrorCode.Forbidden
                ? LK.Error.AdministratorRequired
                : LK.Error.AuthenticationFailed;

            return AuthenticationResult.CreateNotAuthenticated(localizer[reason]);
        }

        logger.LoginSuccessful(login);
        return AuthenticationResult.CreateAuthenticated(connection.Value!);
    }

    /// <inheritdoc/>
    public async Task<ApiResult> LogoutAsync(CancellationToken cancellationToken = default)
    {
        // Revoked on the NAS too: a captured SID would otherwise stay usable until DSM expires it
        await dsmSession.DisconnectAsync(cancellationToken);

        logger.UserLoggedOut();

        return ApiResult.CreateSuccess(localizer[LK.Success.LogoutSuccessful]);
    }

    /// <inheritdoc/>
    public async Task<ApiResultBool> IsAuthenticatedAsync(CancellationToken cancellationToken = default)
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
            // Fails closed; the refreshed report sends the login page straight to the diagnostic
            logger.SessionValidationTransportFailed(ex);
            await diagnosticService.RecheckAsync(CancellationToken.None);
            isValid = false;
        }

        if (!isValid)
        {
            if (hadSession)
            {
                logger.SessionValidationFailed();
                dsmSession.Disconnect();
                logger.SessionInvalidated();
            }

            return ApiResultBool.CreateSuccess(false, localizer[LK.Error.SessionExpired]);
        }

        logger.SessionValidationSuccess();
        return ApiResultBool.CreateSuccess(true);
    }
}

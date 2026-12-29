using System.Threading.RateLimiting;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Diagnostics;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Sessions;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// The login page's DSM re-check, throttled per client address in its own bucket, as its route was: anyone can reach
/// the login page, and each re-check opens connections to DSM.
/// </summary>
public sealed partial class DiagnosticRecheck(
    IDsmConnectionDiagnosticService diagnosticService,
    SessionContext sessionContext,
    [FromKeyedServices(ApplicationConstants.RateLimitPolicyDiagnostic)] PartitionedRateLimiter<string> limiter,
    PartitionedRateLimiter<(LoginRateLimitPolicy.Window Window, string ClientAddress)> throttles,
    ILogger<DiagnosticRecheck> logger,
    ILocalizer localizer)
{
    /// <summary>
    /// Re-checks the connection, unless this client address re-checked too often; a refusal keeps any earlier report.
    /// </summary>
    public async Task<ApiResult<DsmConnectionReport>> RecheckAsync(CancellationToken cancellationToken = default)
    {
        using var lease = limiter.AttemptAcquire(sessionContext.ClientAddress);

        if (!lease.IsAcquired)
        {
            // The login page is public: one refusal line per client address and window, whatever their number
            if (LoginRateLimitPolicy.MayLog(throttles, LoginRateLimitPolicy.Window.DiagnosticRecheckLog, sessionContext.ClientAddress))
            {
                LogDiagnosticRecheckThrottled(sessionContext.ClientAddress);
            }

            return ApiResult<DsmConnectionReport>.CreateFailure(localizer[LK.Error.RateLimitExceeded]);
        }

        return await diagnosticService.RecheckAsync(cancellationToken);
    }

    #region Logging

    /// <summary>
    /// Logs a login-page re-check refused because its client address re-checked too often; at most one line per client
    /// address and window.
    /// </summary>
    [LoggerMessage(EventId = 3100006, Level = LogLevel.Warning, Message = "DSM re-check throttled for client {ClientAddress}")]
    private partial void LogDiagnosticRecheckThrottled(string clientAddress);

    #endregion
}

using System.Globalization;
using System.Threading.RateLimiting;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Constants.UI;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.JSInterop;

namespace Askyl.Dsm.WebHosting.Ui.Authorization;

/// <summary>
/// A circuit's entry point. When it opens, copies the browser's session cookies from the connection, which is valid
/// then and only then; on every inbound activity (first render, browser event, JS call, navigation), refuses any page
/// but the public ones without a session DSM still confirms, as the session filter of the former Web API refused every request. A refusal
/// tears the circuit down: fail closed.
/// </summary>
public sealed partial class CircuitActivityGate(
    SessionContext sessionContext,
    CircuitCulture circuitCulture,
    IDsmSession dsmSession,
    NavigationManager navigation,
    IJSRuntime jsRuntime,
    IHttpContextAccessor httpContextAccessor,
    TimeProvider timeProvider,
    PartitionedRateLimiter<(LoginRateLimitPolicy.Window Window, string ClientAddress)> throttles,
    ILogger<CircuitActivityGate> logger) : CircuitHandler
{
    // Whether this circuit, signed out by its user, already sent the browser to the login page itself
    private bool _signedOutRedirectSent;

    /// <inheritdoc/>
    public override Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        // Called before the first render reaches the inbound activity handler (CircuitHost.UpdateRootComponents)
        if (httpContextAccessor.HttpContext is { } context)
        {
            sessionContext.Capture(context);
        }
        else
        {
            LogCircuitOpenedWithoutHttpContext();
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// The session check of every protected entry point, a circuit's activities and the log archive's download alike:
    /// DSM's confirmation within a login's budget. Fails closed: no session, DSM's refusal, no answer in time and a failed
    /// check all refuse, the last two reported to <paramref name="logFailure"/>; a refusal, never an error bar.
    /// </summary>
    internal static async Task<bool> IsSessionValidAsync(IDsmSession dsmSession, TimeProvider timeProvider, Action<Exception> logFailure)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(ApplicationConstants.DsmLoginTimeoutSeconds), timeProvider);

            return await dsmSession.ValidateSessionAsync(timeout.Token);
        }
        catch (Exception exception)
        {
            logFailure(exception);

            return false;
        }
    }

    // Not awaited: the browser's answer would be one more inbound activity
    private void SendBrowserToLogin()
        => _ = jsRuntime.InvokeVoidAsync(JsFunctions.LocationReplace, navigation.ToAbsoluteUri(ApplicationConstants.LoginPagePath).ToString()).AsTask();

    /// <inheritdoc/>
    public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(Func<CircuitInboundActivityContext, Task> next)
        => async activity =>
        {
            // The circuit's own culture for everything this activity runs, renders and starts (timers included, through
            // the execution context); never the process default, which every administrator shares
            CultureInfo.CurrentCulture = circuitCulture.Current;
            CultureInfo.CurrentUICulture = circuitCulture.Current;

            if (PageAccess.IsPublic(navigation) || await IsSessionValidAsync(dsmSession, timeProvider, LogCircuitSessionCheckFailed))
            {
                await next(activity);
                return;
            }

            // Signed out by its user, the reload already asked for: what still arrives (that reload's interop answer, a
            // render acknowledgement) runs nothing, and is no refusal to log or tear down with an exception. One request
            // to leave, should that reload have been lost with the connection; not more, or each answer would bring another
            if (sessionContext.SignedOut)
            {
                if (!_signedOutRedirectSent)
                {
                    _signedOutRedirectSent = true;
                    SendBrowserToLogin();
                }

                return;
            }

            // Anyone can open circuit after circuit on a protected page: one refusal line per client address and window
            if (LoginRateLimitPolicy.MayLog(throttles, LoginRateLimitPolicy.Window.CircuitActivityLog, sessionContext.ClientAddress))
            {
                LogCircuitActivityRefused(sessionContext.ClientAddress);
            }

            // Its answer would be refused in turn. Sent before the exception tears the circuit down, so the browser leaves
            // for the login page instead of an error bar
            SendBrowserToLogin();

            throw new UnauthorizedAccessException("The circuit has no valid DSM session.");
        };

    #region Logging

    /// <summary>
    /// A circuit's activity refused: no session DSM still confirms, outside the public pages; at most one line per client
    /// address and window.
    /// </summary>
    [LoggerMessage(EventId = 2900012, Level = LogLevel.Warning, Message = "Circuit activity refused for client {ClientAddress}: no valid session")]
    private partial void LogCircuitActivityRefused(string clientAddress);

    /// <summary>
    /// A circuit opened without the connection's HttpContext: it carries no session, so every protected page refuses it.
    /// </summary>
    [LoggerMessage(EventId = 2900013, Level = LogLevel.Warning, Message = "Circuit opened without its connection's HttpContext; it has no session")]
    private partial void LogCircuitOpenedWithoutHttpContext();

    /// <summary>
    /// A circuit's session check failed instead of answering: the activity is refused, as for an invalid session.
    /// </summary>
    [LoggerMessage(EventId = 2900014, Level = LogLevel.Warning, Message = "Circuit session check failed; the activity is refused")]
    private partial void LogCircuitSessionCheckFailed(Exception exception);

    #endregion
}

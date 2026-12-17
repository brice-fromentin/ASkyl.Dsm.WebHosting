using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.UI;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.JSInterop;

namespace Askyl.Dsm.WebHosting.Ui.Authorization;

/// <summary>
/// A circuit's entry point. When it opens, copies the browser's session cookies from the connection, which is valid
/// then and only then; on every inbound activity (first render, browser event, JS call, navigation), refuses any page
/// but the public ones without a session DSM still confirms, as [AuthorizeSession] refused every request. A refusal
/// tears the circuit down: fail closed.
/// </summary>
public sealed class CircuitActivityGate(
    SessionContext sessionContext,
    IDsmSession dsmSession,
    NavigationManager navigation,
    IJSRuntime jsRuntime,
    IHttpContextAccessor httpContextAccessor,
    ILogger<ILogDsmSession> logger) : CircuitHandler
{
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
            logger.CircuitOpenedWithoutHttpContext();
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(Func<CircuitInboundActivityContext, Task> next)
        => async activity =>
        {
            if (PageAccess.IsPublic(navigation) || await dsmSession.ValidateSessionAsync())
            {
                await next(activity);
                return;
            }

            logger.CircuitActivityRefused(sessionContext.ClientAddress);

            // Not awaited: the browser's answer would be one more inbound activity, refused in turn. Sent before the
            // exception tears the circuit down, so the browser leaves for the login page instead of an error bar
            _ = jsRuntime.InvokeVoidAsync(JsFunctions.LocationReplace, navigation.ToAbsoluteUri(ApplicationConstants.LoginPagePath).ToString()).AsTask();

            throw new UnauthorizedAccessException("The circuit has no valid DSM session.");
        };
}

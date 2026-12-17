using Microsoft.AspNetCore.Components.Routing;

namespace Askyl.Dsm.WebHosting.Ui.Contracts;

/// <summary>
/// Intercepts Blazor navigation to enforce authentication before any component renders.
/// </summary>
public interface INavigationGuard
{
    /// <summary>
    /// Called by the Blazor Router before any component renders for the target URL; false once it has sent the
    /// browser to the login page, and the router must then render nothing: on the server a forced reload cancels
    /// nothing, so the refused page would still render and reach a client that ignores the reload.
    /// </summary>
    Task<bool> OnNavigateAsync(NavigationContext context);
}

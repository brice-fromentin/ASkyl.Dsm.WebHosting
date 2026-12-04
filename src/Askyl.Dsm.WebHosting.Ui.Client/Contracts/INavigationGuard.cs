using Microsoft.AspNetCore.Components.Routing;

namespace Askyl.Dsm.WebHosting.Ui.Client.Contracts;

/// <summary>
/// Intercepts Blazor navigation to enforce authentication before any component renders.
/// </summary>
public interface INavigationGuard
{
    /// <summary>
    /// Called by the Blazor Router before any component renders for the target URL.
    /// </summary>
    Task OnNavigateAsync(NavigationContext context);

    /// <summary>
    /// Synchronous navigation is not supported — authentication requires an async HTTP call.
    /// </summary>
    void OnNavigate(NavigationContext context);
}

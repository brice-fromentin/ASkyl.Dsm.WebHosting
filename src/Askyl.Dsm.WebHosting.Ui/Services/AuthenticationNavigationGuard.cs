using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Authorization;
using Askyl.Dsm.WebHosting.Ui.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Checks authentication before any component renders, so protected content never flashes.
/// </summary>
public class AuthenticationNavigationGuard(IAuthenticationService authService, NavigationManager navigation) : INavigationGuard
{
    /// <summary>
    /// Called by the Blazor Router before any component renders for the target URL.
    /// </summary>
    public async Task OnNavigateAsync(NavigationContext context)
    {
        if (PageAccess.IsPublic(context.Path))
        {
            return;
        }

        if (!await IsSignedInAsync())
        {
            navigation.NavigateTo(ApplicationConstants.LoginPagePath, forceLoad: false);
        }
    }

    // Denies on any failure: uncaught, it reads as a cancelled navigation and Blazor renders the page anyway
    private async Task<bool> IsSignedInAsync()
    {
        try
        {
            var result = await authService.IsAuthenticatedAsync();
            return result.Success && result.Value == true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Synchronous navigation is not supported — authentication requires an async HTTP call.
    /// </summary>
    public void OnNavigate(NavigationContext _)
    {
        throw new NotSupportedException("Synchronous navigation cannot enforce authentication. Use OnNavigateAsync instead.");
    }
}

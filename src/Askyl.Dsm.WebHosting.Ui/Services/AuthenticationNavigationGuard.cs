using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Authorization;
using Askyl.Dsm.WebHosting.Ui.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Checks authentication before any component renders; the router renders nothing for a navigation it refuses.
/// </summary>
public class AuthenticationNavigationGuard(IAuthenticationService authService, NavigationManager navigation) : INavigationGuard
{
    /// <summary>
    /// Called by the Blazor Router before any component renders for the target URL; false once it has sent the
    /// browser to the login page.
    /// </summary>
    public async Task<bool> OnNavigateAsync(NavigationContext context)
    {
        if (PageAccess.IsPublic(context.Path) || await IsSignedInAsync())
        {
            return true;
        }

        navigation.NavigateTo(ApplicationConstants.LoginPagePath, forceLoad: true);
        return false;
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
}

using Askyl.Dsm.WebHosting.Ui.Authorization;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;

namespace Askyl.Dsm.WebHosting.Ui.Components;

public partial class Routes(ILocalizer localizer, IAuthenticationService authService, NavigationManager navigation)
{
    // The location the guard last allowed: a superseded navigation's render shows the next location before that one's
    // guard has run, so an answer counts only for the location it was given for. And when two navigations wait behind
    // a cancelled one, the later never cancels the earlier, whose answer can then arrive while a newer location is current
    private string? _allowedPath;

    private bool IsAllowed => String.Equals(_allowedPath, navigation.ToBaseRelativePath(navigation.Uri), StringComparison.Ordinal);

    // The guard asks the server who is signed in before any page renders; until then the previous page stays as it was
    private async Task OnNavigateAsync(NavigationContext context)
    {
        using var worker = this.CreateWorkingState(localizer[LK.Loading.Page]);
        var allowed = await IsAllowedAsync(context.Path);

        // A navigation the router has cancelled since is not the one being rendered
        if (!context.CancellationToken.IsCancellationRequested)
        {
            _allowedPath = allowed ? context.Path : null;
        }
    }

    // False once it has sent the browser to the login page, and the router must then render nothing: on the server a
    // forced reload cancels nothing, so the refused page would still render and reach a client that ignores the reload
    private async Task<bool> IsAllowedAsync(string path)
    {
        if (PageAccess.IsPublic(path) || await IsSignedInAsync())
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

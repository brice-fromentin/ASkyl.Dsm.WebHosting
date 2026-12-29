using Askyl.Dsm.WebHosting.Ui.Authorization;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Askyl.Dsm.WebHosting.Ui.Components;

public partial class App(CircuitCulture culture, IAuthenticationService authService, NavigationManager navigation)
{
    #region Constants

    internal const string TextDirectionLtr = "ltr";

    internal const string TextDirectionRtl = "rtl";

    // No prerendering, as before: no page runs twice
    private static readonly IComponentRenderMode ServerRenderMode = new InteractiveServerRenderMode(prerender: false);

    #endregion

    // The first check, in HTTP before any circuit: where the session check can still remove a dead session
    protected override async Task OnInitializedAsync()
    {
        if (PageAccess.IsPublic(navigation))
        {
            return;
        }

        var result = await authService.IsAuthenticatedAsync();

        if (!(result.Success && result.Value == true))
        {
            navigation.NavigateTo(ApplicationConstants.LoginPagePath);
        }
    }
}

using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Globalization;
using Microsoft.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Components.Pages;

public partial class NotFound(ILocalizer localizer, NavigationManager navigation)
{
    private void GoHome()
    {
        navigation.NavigateTo(ApplicationConstants.HomePagePath);
    }
}

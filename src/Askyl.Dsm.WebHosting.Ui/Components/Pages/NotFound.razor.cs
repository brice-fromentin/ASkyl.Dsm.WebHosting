using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Microsoft.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Components.Pages;

public partial class NotFound(ILocalizer localizer, NavigationManager navigation)
{
    private void GoHome()
    {
        navigation.NavigateTo(ApplicationConstants.HomePagePath);
    }
}

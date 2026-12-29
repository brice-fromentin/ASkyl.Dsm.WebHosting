using Askyl.Dsm.WebHosting.Ui.Globalization;
using Microsoft.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Components.Controls;

public partial class InsecureConnectionPanel(ILocalizer localizer, NavigationManager navigation)
{
    /// <summary>The HTTPS version of the page the user is on.</summary>
    [Parameter, EditorRequired]
    public Uri SecureUri { get; set; } = default!;

    private void OpenSecureVersion() => navigation.NavigateTo(SecureUri.ToString(), forceLoad: true);
}

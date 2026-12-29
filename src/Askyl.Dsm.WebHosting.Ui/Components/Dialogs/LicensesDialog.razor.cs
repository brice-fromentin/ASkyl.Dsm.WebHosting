using Askyl.Dsm.WebHosting.Ui.Data.Domain.Licensing;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Interfaces;
using Microsoft.AspNetCore.Components;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Components.Dialogs;

public partial class LicensesDialog(ILicenseService licenseService, ILocalizer localizer)
{
    #region Constants

    /// <summary>
    /// A fluent-tab reserves its bold label width from it, filled on connect before Blazor inserts the label: left empty,
    /// selecting the widest tab widens the tab list.
    /// </summary>
    internal const string TabLabelProperty = "--textContent";

    #endregion

    [CascadingParameter]
    public IDialogInstance Dialog { get; set; } = default!;

    private IReadOnlyList<LicenseInfo>? _licenses;

    protected override async Task OnInitializedAsync()
    {
        using var worker = this.CreateWorkingState(localizer[LK.Licenses.Loading]);

        _licenses = await licenseService.GetLicensesAsync();
    }

    private async Task CancelAsync() => await Dialog.CancelAsync();
}

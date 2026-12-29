using System.Collections.Immutable;
using Askyl.Dsm.WebHosting.Ui.Constants.Runtime;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.FluentUI.AspNetCore.Components;
using IconsRegular16 = Askyl.Dsm.WebHosting.Ui.Icons.Regular.Size16;

namespace Askyl.Dsm.WebHosting.Ui.Components.Dialogs;

public partial class DotnetVersionsDialog(RuntimeService runtimeService, ILocalizer localizer)
{
    #region Constants

    private static readonly ImmutableDictionary<string, Icon> FrameworkIcons = new Dictionary<string, Icon>(StringComparer.Ordinal)
    {
        { DotNetFrameworkTypes.AspNetCore, new IconsRegular16.Globe() },
        { DotNetFrameworkTypes.Runtime, new IconsRegular16.Play() }
    }.ToImmutableDictionary();

    private static readonly Icon DefaultIcon = new IconsRegular16.Code();

    #endregion

    [CascadingParameter]
    public IDialogInstance Dialog { get; set; } = default!;

    private bool IsLoading { get; set; } = false;
    private List<FrameworkInfo>? DotnetVersions { get; set; }
    private string? ErrorMessage { get; set; }

    protected override async Task OnParametersSetAsync()
        => await LoadDotnetVersions();

    private async Task CancelAsync()
        => await Dialog.CancelAsync();

    private async Task LoadDotnetVersions()
    {
        IsLoading = true;
        ErrorMessage = null;

        try
        {
            var versionsResult = await runtimeService.GetInstalledVersionsAsync();

            if (!versionsResult.Success)
            {
                ErrorMessage = versionsResult.Message ?? localizer[LK.DotnetVersions.FailedToLoad];
                DotnetVersions = [];
                return;
            }

            DotnetVersions = versionsResult.Value ?? [];
        }
        catch (Exception ex)
        {
            ErrorMessage = localizer[LK.DotnetVersions.ErrorSearching, ex.Message];
            DotnetVersions = [];
        }
        finally
        {
            IsLoading = false;
        }
    }

    private Icon GetFrameworkIcon(string frameworkType)
    {
        return FrameworkIcons.GetValueOrDefault(frameworkType, DefaultIcon);
    }
}

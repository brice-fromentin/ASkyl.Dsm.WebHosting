using System.Globalization;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.UI;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Ui.Components.Dialogs;
using Askyl.Dsm.WebHosting.Ui.Extensions;
using Microsoft.AspNetCore.Components;
using Microsoft.FluentUI.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Askyl.Dsm.WebHosting.Ui.Components.Pages;

public partial class Home(
    IDialogService dialogService,
    IAuthenticationService authService,
    IWebSiteHostingService websiteHostingService,
    IReverseProxyManagerService reverseProxy,
    NavigationManager navigation,
    INotificationService toastService,
    ILocalizer localizer,
    ILogDownloadService logDownloadService,
    IJSRuntime jsRuntime)
{
    #region Constants

    /// <summary>
    /// The site form: FluentUI 5's dialog is 600px at most, widened just enough for two columns of fields with their help.
    /// A share of the window stretched short values such as a port across the whole screen.
    /// </summary>
    private const string WidthWebsite = "640px";

    /// <summary>
    /// Fits the preformatted license texts (82 columns at most) beside the tab list; measured with no horizontal scroll.
    /// </summary>
    private const string WidthLicenses = "820px";

    /// <summary>
    /// Saves a streamed file under a name (files.js).
    /// </summary>
    internal const string SaveStream = "adwhFiles.save";

    /// <summary>
    /// The log archive's file name, formatted with the local time of the download.
    /// </summary>
    private const string ArchiveFileNameFormat = "adwh-logs-{0:yyyy-MM-dd_HHmmss}.zip";

    #endregion

    private List<WebSiteInstance> Instances { get; set; } = [];

    private WebSiteInstance? SelectedInstance { get; set; }

    private IQueryable<WebSiteInstance> GridInstances => Instances.AsQueryable();

    protected override async Task OnInitializedAsync()
    {
        await LoadInstancesAsync();
        await base.OnInitializedAsync();
    }

    private async Task LoadInstancesAsync()
    {
        using var worker = this.CreateWorkingState(localizer[LK.Home.LoadingWebsites]);

        try
        {
            var result = await websiteHostingService.GetAllWebsitesAsync();

            if (!result.Success || result.Value is null)
            {
                Instances = [];
                await ShowSafeErrorToast($"{localizer[LK.Error.FailedToLoadWebsites]}: {result.Message}");
                return;
            }

            Instances = result.Value;
        }
        catch (Exception ex)
        {
            Instances = [];
            await ShowSafeErrorToast($"{localizer[LK.Error.FailedToLoadWebsites]}: {ex.Message}");
        }
        finally
        {
            // Re-selected from the new list even on failure, or Edit would open the site as it was
            SelectedInstance = Instances.Find(instance => instance.Id == SelectedInstance?.Id);
        }
    }

    private async Task HandleInstanceDoubleClicked(WebSiteInstance instance)
    {
        SelectedInstance = instance;

        // AutoDataGrid awaits OnRowDoubleClick, so a failure reaches the component instead of being dropped
        await ShowWebSiteConfigurationDialogAsync(instance);
    }

    private async Task AddWebSite() => await ShowWebSiteConfigurationDialogAsync(new WebSiteInstance());

    private async Task EditWebSite() => await ShowWebSiteConfigurationDialogAsync(SelectedInstance);

    private void HandleInstanceSelected(WebSiteInstance instance) => SelectedInstance = instance;

    private string GetFrameworkDisplay(WebSiteInstance instance)
    {
        if (String.IsNullOrEmpty(instance.RequiredFramework))
        {
            return localizer[LK.Common.Dash];
        }

        return instance.RequiredFramework;
    }

    private async Task DeleteWebSite()
    {
        if (SelectedInstance is null)
        {
            return;
        }

        var selectedId = SelectedInstance.Id;
        var selectedName = SelectedInstance.Configuration.Name;

        var confirmationMessage = localizer[LK.Home.DeleteConfirmation, selectedName];
        var result = await dialogService.ShowConfirmationTextAsync(confirmationMessage);

        if (result.Cancelled)
        {
            return;
        }

        try
        {
            ApiResult deleteResult;

            // Ends before the message box, which the overlay would cover once its counter shows
            using (this.CreateWorkingState(localizer[LK.Loading.DeletingWebsite, selectedName]))
            {
                deleteResult = await websiteHostingService.RemoveWebsiteAsync(selectedId, reverseProxy);
            }

            if (!deleteResult.Success)
            {
                await ShowSafeErrorToast(deleteResult.Message ?? localizer[LK.Error.FailedToDeleteWebsite]);
                return;
            }

            Instances.RemoveAll(i => i.Id == selectedId);
            SelectedInstance = null;

            // A success says something only when DSM kept the site's rule: the administrator must delete it there
            if (deleteResult.Message is not null)
            {
                await dialogService.ShowWarningTextAsync(deleteResult.Message);
            }
        }
        catch (Exception ex)
        {
            await ShowSafeErrorToast(localizer[LK.Home.ErrorDeleting, ex.Message]);
        }
    }

    private async Task ShowWebSiteConfigurationDialogAsync(WebSiteInstance? instance)
    {
        if (instance is null)
        {
            return;
        }

        var options = CreateDialogOptions(WidthWebsite);
        options.Parameters[nameof(WebSiteConfigurationDialog.Content)] = instance;
        var result = await dialogService.ShowDialogAsync<WebSiteConfigurationDialog>(options);

        if (result.Cancelled)
        {
            return;
        }

        await LoadInstancesAsync();
    }

    private async Task StartSelectedInstance()
    {
        if (SelectedInstance is null)
        {
            return;
        }

        var selectedId = SelectedInstance.Id;
        var selectedName = SelectedInstance.Configuration.Name;

        using var worker = this.CreateWorkingState(localizer[LK.Loading.StartingWebsite, selectedName]);

        try
        {
            var result = await websiteHostingService.StartWebsiteAsync(selectedId);

            if (!result.Success)
            {
                await ShowSafeErrorToast(result.Message ?? localizer[LK.Error.FailedToStartWebsite]);
                return;
            }

            await LoadInstancesAsync();
        }
        catch (Exception ex)
        {
            await ShowSafeErrorToast(localizer[LK.Home.ErrorStarting, ex.Message]);
        }
    }

    private async Task StopSelectedInstance()
    {
        if (SelectedInstance is null)
        {
            return;
        }

        var selectedId = SelectedInstance.Id;
        var selectedName = SelectedInstance.Configuration.Name;

        using var worker = this.CreateWorkingState(localizer[LK.Loading.StoppingWebsite, selectedName]);

        try
        {
            var result = await websiteHostingService.StopWebsiteAsync(selectedId);

            if (!result.Success)
            {
                await ShowSafeErrorToast(result.Message ?? localizer[LK.Error.FailedToStopWebsite]);
                return;
            }

            await LoadInstancesAsync();
        }
        catch (Exception ex)
        {
            await ShowSafeErrorToast(localizer[LK.Home.ErrorStopping, ex.Message]);
        }
    }

    private async Task ShowDotnetVersionsDialog() => await ShowDialogAsync<DotnetVersionsDialog>(null);

    private async Task ShowAspNetReleasesDialog() => await ShowDialogAsync<AspNetReleasesDialog>(DialogConstants.WidthReleases);

    private async Task ShowLicensesDialog() => await ShowDialogAsync<LicensesDialog>(WidthLicenses);

    private async Task DownloadLogs()
    {
        try
        {
            // Through the circuit, past the same session check as every other action
            using var archive = new DotNetStreamReference(await logDownloadService.CreateLogZipStreamAsync());
            await jsRuntime.InvokeVoidAsync(SaveStream, String.Format(CultureInfo.InvariantCulture, ArchiveFileNameFormat, DateTime.Now), archive);
        }
        catch (Exception ex)
        {
            await ShowSafeErrorToast(ex.Message);
        }
    }

    private async Task Logout()
    {
        // Signing out revokes the SID on DSM, which may take as long as any other DSM call
        using var worker = this.CreateWorkingState(localizer[LK.Loading.LoggingOut]);

        try
        {
            var result = await authService.LogoutAsync();

            if (!result.Success)
            {
                await ShowSafeErrorToast(result.Message ?? localizer[LK.Error.FailedToLogout]);
                return;
            }

            // A reload: the ended session leaves this circuit nothing to show, and the login page opens a fresh one. Asked
            // directly, not with NavigateTo: the signed-out circuit drops the browser's answer, which the framework's
            // navigation would wait on and, the circuit still kept a minute later, report as an error; this call,
            // unobserved, expires silently. A replace also keeps the ended page out of the history
            _ = jsRuntime.InvokeVoidAsync(JsFunctions.LocationReplace, navigation.ToAbsoluteUri(ApplicationConstants.LoginPagePath).ToString()).AsTask();
        }
        catch (Exception ex)
        {
            await ShowSafeErrorToast(localizer[LK.Home.ErrorLoggingOut, ex.Message]);
        }
    }

    #region Security Helpers

    /// <summary>
    /// Displays an error toast; Blazor HTML-encodes its text, so no manual encoding is needed.
    /// </summary>
    private async Task ShowSafeErrorToast(string message)
    {
        await toastService.ShowErrorToastAsync(message);
    }

    #endregion

    #region Dialog Helpers

    private async Task ShowDialogAsync<TComponent>(string? width) where TComponent : ComponentBase
        => await dialogService.ShowDialogAsync<TComponent>(CreateDialogOptions(width));

    // Modal renders type="alert", which ignores overlay clicks.
    // No width keeps FluentUI 5's 600px: "auto" filled the screen, the dialog being position: fixed
    private static DialogOptions CreateDialogOptions(string? width) => new()
    {
        Width = width,
        Modal = true,
        Header = { CloseAction = { Visible = true } }
    };

    #endregion
}

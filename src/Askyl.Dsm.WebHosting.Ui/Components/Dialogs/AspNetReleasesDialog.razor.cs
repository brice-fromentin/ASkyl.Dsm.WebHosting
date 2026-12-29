using Askyl.Dsm.WebHosting.Ui.Components.Controls;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Extensions;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Components.Dialogs;

public partial class AspNetReleasesDialog(IDialogService dialogService, RuntimeService runtimeService, IWebSiteHostingService hostingService, ILocalizer localizer)
{
    #region Constants

    private const string SiteNameSeparator = ", ";

    #endregion

    [CascadingParameter]
    public IDialogInstance Dialog { get; set; } = default!;

    /// <summary>
    /// Product version of the channel to pre-select (e.g. "9.0").
    /// </summary>
    [Parameter]
    public string? Content { get; set; }

    private List<AspNetCoreReleaseInfo> Channels { get; set; } = [];

    private IQueryable<AspNetRelease> Releases { get; set; } = AutoDataGrid<AspNetRelease>.Empty();

    private AspNetCoreReleaseInfo? SelectedChannel { get; set; }

    private AspNetRelease? SelectedItem { get; set; }

    private bool _channelsLoaded;

    #region Computed Properties

    private bool IsSelectedVersionInstalled => SelectedItem?.IsInstalled == true;

    private bool CanProcessSelected => !IsWorking && SelectedItem != null;

    private bool CanInstallSelected => !IsWorking && SelectedItem != null && !SelectedItem.IsInstalled;

    private string GetActionButtonText()
    {
        if (SelectedItem == null)
        {
            return localizer[LK.AspNetReleases.SelectVersion];
        }

        return IsSelectedVersionInstalled
            ? localizer[LK.AspNetReleases.UninstallVersion, SelectedItem.Version]
            : localizer[LK.AspNetReleases.InstallVersion, SelectedItem.Version];
    }

    #endregion

    protected override async Task OnParametersSetAsync()
    {
        if (_channelsLoaded)
        {
            return;
        }

        _channelsLoaded = true;
        await LoadChannelsAsync();
    }

    private void OnReleaseSelected(AspNetRelease release)
    {
        SelectedItem = release;
        StateHasChanged();
    }

    private async Task OnChannelChanged(AspNetCoreReleaseInfo? channel)
    {
        SelectedChannel = channel;
        await LoadReleasesAsync(channel);
    }

    private async Task CancelAsync() => await Dialog.CancelAsync();

    private async Task LoadChannelsAsync()
    {
        try
        {
            ApiResult<List<AspNetCoreReleaseInfo>> channelsResult;

            // Ends before any message box, which waits for its OK: the dialog would stay busy, its Close disabled, behind
            // it. The releases' own load runs after it too, with its own working state
            using (this.CreateWorkingState(localizer[LK.Loading.Channels]))
            {
                channelsResult = await runtimeService.GetChannelsAsync();
            }

            if (!channelsResult.Success)
            {
                ClearChannels();
                await ShowErrorAsync(channelsResult.Message ?? localizer[LK.Error.FailedToLoadChannels]);
                return;
            }

            Channels = channelsResult.Value ?? [];

            // Found again by its version: each load brings new objects, and the list shows nothing for one it does not hold
            var channel = SelectedChannel?.ProductVersion ?? Content;

            await OnChannelChanged(Channels.Find(c => c.ProductVersion == channel) ?? Channels.FirstOrDefault());
        }
        catch (Exception ex)
        {
            ClearChannels();
            await ShowErrorAsync(ex.Message);
        }
    }

    /// <summary>
    /// After a failed load: the releases and the selection go with their channel, or the grid and its action would stay
    /// on a channel no longer listed.
    /// </summary>
    private void ClearChannels()
    {
        Channels.Clear();
        SelectedChannel = null;
        SelectedItem = null;
        Releases = AutoDataGrid<AspNetRelease>.Empty();
    }

    /// <summary>
    /// The selected release stays selected if the channel has it: after its installation or its removal, for instance.
    /// </summary>
    private async Task LoadReleasesAsync(AspNetCoreReleaseInfo? channel)
    {
        var version = SelectedItem?.Version;
        SelectedItem = null;

        if (channel == null)
        {
            Releases = AutoDataGrid<AspNetRelease>.Empty();
            return;
        }

        try
        {
            ApiResult<List<AspNetRelease>> releasesResult;

            // Ends before the message box, for the same reason as the channels'
            using (this.CreateWorkingState(localizer[LK.Loading.Releases]))
            {
                releasesResult = await runtimeService.GetReleasesWithStatusAsync(channel.ProductVersion);
            }

            if (!releasesResult.Success)
            {
                await ShowErrorAsync(releasesResult.Message ?? localizer[LK.Error.FailedToLoadReleases]);
                Releases = AutoDataGrid<AspNetRelease>.Empty();
                return;
            }

            var releases = releasesResult.Value ?? [];
            Releases = releases.AsQueryable();
            SelectedItem = releases.Find(release => release.Version == version);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(ex.Message);
            Releases = AutoDataGrid<AspNetRelease>.Empty();
        }
        finally
        {
            await InvokeAsync(StateHasChanged);
        }
    }

    private async Task Refresh() => await LoadChannelsAsync();

    private async Task ReloadReleases() => await LoadReleasesAsync(SelectedChannel);

    private async Task ShowErrorAsync(string error) => await dialogService.ShowErrorTextAsync(error);

    private async Task InstallSelectedFramework()
    {
        if (!CanInstallSelected || SelectedItem == null)
        {
            return;
        }

        try
        {
            ApiResult result;

            // Ends before the message box, which the overlay would cover once its counter shows
            using (this.CreateWorkingState(localizer[LK.Loading.Installing]))
            {
                result = await runtimeService.InstallFrameworkAsync(SelectedItem.Version, SelectedChannel?.ProductVersion ?? String.Empty);
            }

            if (result.Success)
            {
                await dialogService.ShowInfoTextAsync(result.Message ?? localizer[LK.Success.InstallationCompleted]);
                await Refresh();
            }
            else
            {
                await dialogService.ShowErrorTextAsync(result.Message ?? localizer[LK.Error.InstallationFailed]);
            }
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorTextAsync(localizer[LK.AspNetReleases.InstallationError, ex.Message]);
        }
    }

    private async Task UninstallSelectedFramework()
    {
        if (!IsSelectedVersionInstalled || SelectedItem == null)
        {
            return;
        }

        try
        {
            var confirmation = await dialogService.ShowConfirmationTextAsync(await GetUninstallConfirmationAsync(SelectedItem.Version));

            if (confirmation.Cancelled)
            {
                return;
            }

            ApiResult uninstallResult;

            // Ends before the message box, as for an installation
            using (this.CreateWorkingState(localizer[LK.Loading.Uninstalling]))
            {
                uninstallResult = await runtimeService.UninstallFrameworkAsync(SelectedItem.Version);
            }

            if (uninstallResult.Success)
            {
                await dialogService.ShowInfoTextAsync(uninstallResult.Message ?? localizer[LK.Success.UninstallationCompleted]);
                await Refresh();
            }
            else
            {
                await dialogService.ShowErrorTextAsync(uninstallResult.Message ?? localizer[LK.Error.UninstallationFailed]);
            }
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorTextAsync(localizer[LK.AspNetReleases.UninstallationError, ex.Message]);
        }
    }

    /// <summary>
    /// The uninstall's question, after the sites that need the channel when no other release of it stays installed:
    /// they would not start again.
    /// </summary>
    private async Task<string> GetUninstallConfirmationAsync(string version)
    {
        var confirmation = localizer[LK.AspNetReleases.UninstallConfirmation, version];

        if (SelectedChannel?.ProductVersion is not { } channel || runtimeService.HasOtherReleaseOfChannel(version, channel))
        {
            return confirmation;
        }

        var sites = await hostingService.GetAllWebsitesAsync();
        var names = sites.Value?.Where(site => String.Equals(site.RequiredFramework, channel, StringComparison.Ordinal)).Select(site => site.Configuration.Name).ToList() ?? [];

        return names.Count == 0 ? confirmation : $"{localizer[LK.AspNetReleases.UninstallSitesNeedChannel, channel, String.Join(SiteNameSeparator, names)]} {confirmation}";
    }
}

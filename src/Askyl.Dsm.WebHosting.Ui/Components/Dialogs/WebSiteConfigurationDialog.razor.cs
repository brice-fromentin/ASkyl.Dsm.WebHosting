using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Constants.DSM.FileStation;
using Askyl.Dsm.WebHosting.Ui.Constants.Network;
using Askyl.Dsm.WebHosting.Ui.Constants.UI;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.FileSystem;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Extensions;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Components.Dialogs;

public partial class WebSiteConfigurationDialog(
    IDialogService dialogService,
    IWebSiteHostingService hostingService,
    IReverseProxyManagerService reverseProxy,
    IFileSystemService fileSystemService,
    ILocalizer localizer)
{
    #region Constants

    private const string WidthLarge = "80%";

    /// <summary>
    /// Between a label placed apart and its field: the gap a FluentUI field keeps between its own label and input.
    /// </summary>
    private const string LabelGap = "var(--spacingVerticalXXS)";

    /// <summary>
    /// Between the two columns: wider than between two fields of a row, which would read as four columns.
    /// </summary>
    private const string ColumnGap = "var(--spacingHorizontalXXXL)";

    /// <summary>
    /// The public port proposed for HTTP, as <see cref="WebSiteConstants.DefaultPublicPort"/> is for HTTPS.
    /// </summary>
    internal const int DefaultHttpPublicPort = 80;

    #endregion

    #region Parameters

    [CascadingParameter]
    public IDialogInstance Dialog { get; set; } = default!;

    [Parameter]
    public WebSiteInstance Content { get; set; } = default!;

    #endregion

    #region Properties and Fields

    private WebSiteConfiguration Configuration { get; set; } = default!;

    private EditContext _editContext = default!;

    /// <summary>
    /// A server refusal tied to a field, shown under it beside the validator's messages.
    /// </summary>
    private ValidationMessageStore _serverMessages = default!;

    private bool IsEditMode => Content?.Configuration?.Id != Guid.Empty;

    private string ProtocolProxy
    {
        get => ((int)Configuration.Protocol).ToString();
        set
        {
            var protocol = Enum.Parse<ProtocolType>(value);

            // The other protocol's default port follows the switch; a port the user chose stays
            if (Configuration.PublicPort == DefaultPort(Configuration.Protocol))
            {
                Configuration.PublicPort = DefaultPort(protocol);
            }

            Configuration.Protocol = protocol;
            ClearServerMessage(nameof(WebSiteConfiguration.HostName));
        }
    }

    /// <summary>
    /// Unticked over HTTP, where HSTS means nothing and the server sends none; the choice comes back with HTTPS.
    /// </summary>
    private bool HstsShown
    {
        get => Configuration.EnableHSTS && Configuration.Protocol == ProtocolType.HTTPS;
        set => Configuration.EnableHSTS = value;
    }

    /// <summary>
    /// Null until DSM has listed them, and for good when it does not.
    /// </summary>
    private SiteCertificates? _certificates;

    private bool _certificatesUnreadable;

    /// <summary>
    /// The selection the dialog opened on: only another one is sent to DSM.
    /// </summary>
    private string? _proposedCertificateId;

    private string? SelectedCertificateId { get; set; }

    /// <summary>
    /// What visitors will open, the protocol's default port left out; null while the host name is empty.
    /// </summary>
    private string? PublicAddress => String.IsNullOrWhiteSpace(Configuration.HostName)
        ? null
        : $"{(Configuration.Protocol == ProtocolType.HTTP ? Uri.UriSchemeHttp : Uri.UriSchemeHttps)}{Uri.SchemeDelimiter}{Configuration.HostName}"
            + (Configuration.PublicPort == DefaultPort(Configuration.Protocol) ? String.Empty : $":{Configuration.PublicPort}");

    #endregion

    #region Lifecycle

    protected override void OnInitialized()
    {
        // A copy, or what Cancel abandons here would go out with the next save
        Configuration = Content?.Configuration?.Clone() ?? new();
        _editContext = new(Configuration);
        _serverMessages = new(_editContext);

        // A refusal shown under the address goes as soon as the host name is typed in or the protocol changed, and once a
        // changed public port is left; one under the name, as soon as the name is typed in. The next submit clears it too,
        // the server judging again
        _editContext.OnFieldChanged += (_, args) =>
        {
            if (args.FieldIdentifier.FieldName is nameof(WebSiteConfiguration.HostName) or nameof(WebSiteConfiguration.PublicPort))
            {
                ClearServerMessage(nameof(WebSiteConfiguration.HostName));
            }
            else if (args.FieldIdentifier.FieldName is nameof(WebSiteConfiguration.Name))
            {
                ClearServerMessage(nameof(WebSiteConfiguration.Name));
            }
        };

        // Before the validator runs: kept, a refusal counted as an error and blocked a submit the server would now accept
        _editContext.OnValidationRequested += (_, _) => _serverMessages.Clear();
    }

    protected override async Task OnInitializedAsync()
    {
        try
        {
            // The site as DSM knows it: its rule is found by the address saved, not by the one being typed
            _certificates = await reverseProxy.GetCertificatesAsync(IsEditMode ? Content.Configuration : null);

            // Without a binding, DSM gives a rule its default certificate
            _proposedCertificateId = _certificates?.BoundId ?? _certificates?.Certificates.FirstOrDefault(certificate => certificate.IsDefault)?.Id;
            SelectedCertificateId = _proposedCertificateId;
        }
        catch (Exception)
        {
            // The rest of the dialog does not need them, and the service has logged why
            _certificatesUnreadable = true;
        }
    }

    private string CertificateText(DsmCertificate certificate)
    {
        var name = certificate.IsDefault ? localizer[LK.WebsiteConfig.CertificateDefault, certificate.Name] : certificate.Name;

        return certificate.ValidTill is DateTime validTill ? localizer[LK.WebsiteConfig.CertificateExpires, name, validTill] : name;
    }

    private static int DefaultPort(ProtocolType protocol)
        => protocol == ProtocolType.HTTP ? DefaultHttpPublicPort : WebSiteConstants.DefaultPublicPort;

    private void ClearServerMessage(string fieldName)
    {
        _serverMessages.Clear(_editContext.Field(fieldName));
        _editContext.NotifyValidationStateChanged();
    }

    #endregion

    #region Dialog Actions

    private async Task SelectApplicationPath()
    {
        var options = new DialogOptions { Width = WidthLarge, Modal = true, Header = { CloseAction = { Visible = true } } };
        var result = await dialogService.ShowDialogAsync<FileSelectionDialog>(options);

        if (result.Cancelled || result.Value is not FsEntry selectedFile)
        {
            return;
        }

        Configuration.ApplicationPath = selectedFile.Path;
        Configuration.ApplicationRealPath = selectedFile.RealPath;

        // Read-only, the field never tells the form itself: its "required" message would stay after the choice
        _editContext.NotifyFieldChanged(_editContext.Field(nameof(WebSiteConfiguration.ApplicationPath)));
    }

    private async Task ConfirmAsync()
    {
        try
        {
            if (String.IsNullOrEmpty(Configuration.ApplicationRealPath))
            {
                await dialogService.ShowErrorTextAsync(localizer[LK.Error.ApplicationPathRequired]);
                return;
            }

            var result = await SaveAsync();

            // Unreadable: offer once the least access the site needs, then retry; otherwise the refusal below shows
            if (result.ErrorCode == ApiErrorCode.ApplicationNotReadable)
            {
                var granted = await OfferSiteAccessAsync();

                if (granted is { Success: false })
                {
                    await dialogService.ShowErrorTextAsync(granted.Message ?? localizer[LK.Error.OperationFailed]);
                    return;
                }

                if (granted is not null)
                {
                    result = await SaveAsync();
                }
            }

            // Another site has this name or this address: said under it, where it is changed
            var refusedField = result.ErrorCode switch
            {
                ApiErrorCode.NameInUse => nameof(WebSiteConfiguration.Name),
                ApiErrorCode.AddressInUse => nameof(WebSiteConfiguration.HostName),
                _ => null
            };

            if (refusedField is not null)
            {
                _serverMessages.Add(_editContext.Field(refusedField), result.Message ?? localizer[LK.Error.OperationFailed]);
                _editContext.NotifyValidationStateChanged();
                return;
            }

            // The server's message says what failed: a generic "see the logs" before it only delayed it
            if (!result.Success)
            {
                await dialogService.ShowErrorTextAsync(result.Message ?? localizer[LK.Error.OperationFailed]);
                return;
            }

            await AssignCertificateAsync();

            if (result.Value?.RuntimeWarning == RuntimeWarning.FrameworkMissing && result.Value.Instance.RequiredFramework is string channel)
            {
                var confirmMessage = localizer[LK.WebsiteConfig.FrameworkNotInstalled, channel];
                var confirmResult = await dialogService.ShowConfirmationTextAsync(confirmMessage);

                if (!confirmResult.Cancelled)
                {
                    await ShowAspNetReleasesDialogAsync(channel);
                    await StartSavedSiteAsync(result.Value.Instance);
                }
            }
            else if (result.Value?.RuntimeWarning == RuntimeWarning.DetectionFailed)
            {
                await dialogService.ShowWarningTextAsync(localizer[LK.WebsiteConfig.RuntimeUndetectable]);
            }

            await Dialog.CloseAsync();
        }
        catch (Exception ex)
        {
            var action = localizer[IsEditMode ? LK.WebsiteConfig.ActionUpdating : LK.WebsiteConfig.ActionCreating];
            await dialogService.ShowErrorTextAsync(localizer[LK.WebsiteConfig.ErrorModifying, action, ex.Message]);
        }
    }

    private async Task CancelAsync() => await Dialog.CancelAsync();

    private async Task<ApiResult<SavedWebSite>> SaveAsync()
    {
        // Ends before any message box, which the overlay would cover once its counter shows
        using (this.CreateWorkingState(localizer[IsEditMode ? LK.Loading.UpdatingWebsite : LK.Loading.CreatingWebsite, Configuration.Name]))
        {
            return IsEditMode
                ? await hostingService.UpdateWebsiteAsync(Configuration, reverseProxy)
                : await hostingService.AddWebsiteAsync(Configuration, reverseProxy);
        }
    }

    /// <summary>
    /// After the save, which creates or moves the rule the certificate is bound to. A list left as it was sends nothing: DSM
    /// gives a new rule its default, and one an uninstall left, or changed in DSM meanwhile, keeps its own certificate.
    /// </summary>
    private async Task AssignCertificateAsync()
    {
        if (Configuration.Protocol != ProtocolType.HTTPS || SelectedCertificateId is not string chosen || chosen == _proposedCertificateId)
        {
            return;
        }

        try
        {
            // Ends before the message box, as for the save
            using (this.CreateWorkingState(localizer[LK.Loading.AssigningCertificate]))
            {
                await reverseProxy.AssignCertificateAsync(Configuration, chosen);
            }
        }
        catch (Exception)
        {
            // The site is saved and served with the certificate DSM gave it: this must not read as a failed save
            await dialogService.ShowWarningTextAsync(localizer[LK.WebsiteConfig.CertificateNotAssigned]);
        }
    }

    /// <summary>
    /// Asks before touching a shared folder's permissions. Null when the user declines, otherwise DSM's outcome.
    /// </summary>
    private async Task<ApiResult?> OfferSiteAccessAsync()
    {
        var folders = Configuration.ApplicationPath.Split(FileStationDefaults.PathSeparator, StringSplitOptions.RemoveEmptyEntries)[..^1];

        // Nothing narrow to offer for a dll at its share's root; and the grant needs the real path to end with the share
        // path, which a home folder (/volume1/homes/<user>) or a USB share does not: the refusal says what to do by hand
        if (folders.Length < 2 || !Configuration.ApplicationRealPath.EndsWith(Configuration.ApplicationPath, StringComparison.Ordinal))
        {
            return null;
        }

        var siteFolder = FileStationDefaults.PathSeparator + String.Join(FileStationDefaults.PathSeparator, folders);
        var question = localizer[LK.WebsiteConfig.GrantAccessQuestion, Configuration.ApplicationPath, siteFolder, folders[0]];
        var answer = await dialogService.ShowConfirmationTextAsync(question);

        if (answer.Cancelled)
        {
            return null;
        }

        using (this.CreateWorkingState(localizer[LK.Loading.GrantingAccess]))
        {
            return await fileSystemService.GrantSiteAccessAsync(new(Configuration.ApplicationPath, Configuration.ApplicationRealPath));
        }
    }

    /// <summary>
    /// The save tried to start the site and could not without its framework: once the framework dialog closes, the same
    /// start runs again. A refusal says why the site stays stopped, the framework still missing included.
    /// </summary>
    private async Task StartSavedSiteAsync(WebSiteInstance site)
    {
        // The server's rule after a save: enabled, and running before the edit or started automatically
        if (site.IsRunning || !site.Configuration.IsEnabled || !(Content is { IsRunning: true } || site.Configuration.AutoStart))
        {
            return;
        }

        ApiResult started;

        // Ends before the message box, as for the save
        using (this.CreateWorkingState(localizer[LK.Loading.StartingWebsite, site.Configuration.Name]))
        {
            try
            {
                started = await hostingService.StartWebsiteAsync(site.Id);
            }
            catch (Exception)
            {
                // The site is saved: an unanswered request must not read as a failed save, which also keeps the dialog open
                started = ApiResult.CreateFailure(localizer[LK.Error.FailedToStartWebsite]);
            }
        }

        if (!started.Success)
        {
            await dialogService.ShowErrorTextAsync(started.Message ?? localizer[LK.Error.FailedToStartWebsite]);
        }
    }

    private async Task ShowAspNetReleasesDialogAsync(string channel)
    {
        var options = new DialogOptions { Width = DialogConstants.WidthReleases, Modal = true, Header = { CloseAction = { Visible = true } } };
        options.Parameters[nameof(AspNetReleasesDialog.Content)] = channel;
        // Returns when the releases dialog closes, so this one stays open behind it until then
        await dialogService.ShowDialogAsync<AspNetReleasesDialog>(options);
    }

    #endregion
}

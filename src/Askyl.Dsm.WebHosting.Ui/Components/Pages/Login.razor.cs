using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Authentication;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Diagnostics;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.FluentUI.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Askyl.Dsm.WebHosting.Ui.Components.Pages;

public partial class Login(
    IAuthenticationService authService,
    INotificationService toastService,
    NavigationManager navigation,
    IJSRuntime jsRuntime,
    IDsmConnectionDiagnosticService diagnosticService,
    DiagnosticRecheck diagnosticRecheck,
    ILocalizer localizer,
    DsmHttpsEndpoint httpsEndpoint)
{
    #region Constants

    /// <summary>
    /// Posts a sign-in ticket to the rotation endpoint (session.js).
    /// </summary>
    internal const string SessionRotate = "adwhSession.rotate";

    #endregion

    private LoginCredentials _model = new();

    // Null until read or when reading failed: the form then shows
    private DsmConnectionReport? _report;

    // Set when the page was opened over plain HTTP: the browser would drop the session cookies, so nothing else can work
    private Uri? _secureUri;

    // False until the initial check ends: a form shown earlier loses keystrokes to the overlay opening over it
    private bool _checked;

    protected override async Task OnInitializedAsync()
    {
        var pageUri = new Uri(navigation.Uri);

        if (httpsEndpoint.IsInsecure(pageUri))
        {
            _secureUri = httpsEndpoint.ToHttps(pageUri);
            return;
        }

        // The overlay covers the form until the report is known, so it cannot flash under a user who started typing
        using var worker = this.CreateWorkingState(localizer[LK.Diagnostic.Checking]);

        try
        {
            _report = (await diagnosticService.GetReportAsync()).Value;

            // The server keeps its last report, maybe stale: re-check once; if throttled, the kept report stays
            if (_report is { IsHealthy: false } && await diagnosticRecheck.RecheckAsync() is { Success: true, Value: { } current })
            {
                _report = current;
            }

            // Not asked of a DSM judged unreachable: a hanging one would cost the page a second full timeout
            if (_report is not { IsHealthy: false })
            {
                var isAuthenticatedResult = await authService.IsAuthenticatedAsync();

                if (isAuthenticatedResult.Success && isAuthenticatedResult.Value == true)
                {
                    navigation.NavigateTo(ApplicationConstants.HomePagePath);
                    return;
                }

                // A check that never reached DSM refreshed the report
                _report = (await diagnosticService.GetReportAsync()).Value;
            }
        }
        finally
        {
            _checked = true;
        }
    }

    private async Task Authenticate(EditContext context)
    {
        if (IsWorking)
        {
            return;
        }

        var worker = this.CreateWorkingState(localizer[LK.Login.Authenticating]);
        var redirecting = false;

        try
        {
            var result = await authService.LoginAsync(_model.Login, _model.Password, _model.OtpCode);

            if (!result.Success)
            {
                if (result.ErrorCode == ApiErrorCode.DsmUnreachable)
                {
                    // The server re-ran the checks before answering; the panel says more than a toast
                    _report = (await diagnosticService.GetReportAsync()).Value;

                    if (_report is { IsHealthy: false })
                    {
                        return;
                    }
                }

                var errorMessage = result.Message?.Trim() ?? localizer[LK.Error.AuthenticationFailed];
                await toastService.ShowErrorToastAsync(errorMessage);
                return;
            }

            // A circuit cannot set a cookie: the browser redeems the ticket over HTTP, which also reloads the page in the
            // user's language
            await jsRuntime.InvokeVoidAsync(SessionRotate, ApplicationConstants.SessionRotateRoute, ApplicationConstants.SessionTicketFormField, result.Value);
            redirecting = true;
        }
        finally
        {
            // After a successful sign-in the overlay stays until the browser leaves the page: no second submit meanwhile
            if (!redirecting)
            {
                worker.Dispose();
            }
        }
    }

    private async Task Recheck()
    {
        if (IsWorking)
        {
            return;
        }

        using var worker = this.CreateWorkingState(localizer[LK.Diagnostic.Checking]);

        var result = await diagnosticRecheck.RecheckAsync();

        if (!result.Success)
        {
            await toastService.ShowErrorToastAsync(result.Message ?? localizer[LK.Diagnostic.Unavailable]);
            return;
        }

        _report = result.Value;
    }
}

using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using AngleSharp.Dom;
using Askyl.Dsm.WebHosting.Ui.Components;
using Askyl.Dsm.WebHosting.Ui.Components.Controls;
using Askyl.Dsm.WebHosting.Ui.Components.Dialogs;
using Askyl.Dsm.WebHosting.Ui.Components.Pages;
using Askyl.Dsm.WebHosting.Ui.Components.Patterns.WorkingState;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Constants.Runtime;
using Askyl.Dsm.WebHosting.Ui.Constants.UI;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Diagnostics;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.FileSystem;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Extensions;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Interfaces;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.FluentUI.AspNetCore.Components;
using Microsoft.JSInterop;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// Renders the pages and dialogs with the real FluentUI services, to catch what only shows at runtime.
/// </summary>
/// <remarks>
/// JavaScript interop runs in loose mode, so it returns defaults, but every call is recorded.
/// </remarks>
public partial class ComponentRenderingTests : IAsyncLifetime
{
    #region Constants

    /// <summary>
    /// The message System.Text.Json raises for an HTML body, measured; it reaches error dialogs through
    /// <c>ex.Message</c> whenever a 2xx response carries a page instead of JSON.
    /// </summary>
    const string HtmlBodyJsonError = "'<' is an invalid start of a value. Path: $ | LineNumber: 0 | BytePositionInLine: 0.";

    /// <summary>
    /// The JavaScript namespace whose number and pattern masks load IMask from unpkg.com.
    /// </summary>
    const string CdnBackedMaskInterop = "TextMasked";

    /// <summary>
    /// Where FluentMessageBox renders its text (FluentMessageBox.razor at v5.0.1).
    /// </summary>
    const string MessageBoxTextSelector = ".fluent-message-box .message";

    // The site dialog's one multi-line field
    const string EnvironmentVariablesField = "fluent-textarea";

    const string SiteName = "alpha-site";

    /// <summary>
    /// FluentDataGrid's header cells, whichever of its display modes rendered them.
    /// </summary>
    const string ColumnHeaderSelector = "th, [role=columnheader]";

    const string EnglishCulture = "en-US";

    /// <summary>
    /// FluentUI's key for the title of an error message box.
    /// </summary>
    const string MessageBoxErrorKey = "MessageBox_Error";

    const string MessageBoxYesKey = "MessageBox_ButtonYes";

    const string MessageBoxNoKey = "MessageBox_ButtonNo";

    const string MessageBoxOkKey = "MessageBox_ButtonOk";

    const string FrenchCulture = "fr-FR";

    const int DsmPort = 5001;

    /// <summary>
    /// A DSM HTTPS port moved off the default, so the HTTPS link can only be right if it uses the configured one.
    /// </summary>
    const int MovedDsmHttpsPort = 5443;

    const string MissingChannel = "9.0";

    static readonly DsmCertificate DefaultCertificate = new("sys001", "synology", new DateTime(2027, 10, 27, 14, 45, 29, DateTimeKind.Utc), true);

    static readonly DsmCertificate ImportedCertificate = new("imp001", "Example", null, false);

    // Order of the dialog's text fields: name, application path, environment, shutdown timeout, host name, public port
    const int NameField = 0, PathField = 1, HostField = 4, PublicPortField = 5;

    #endregion

    readonly BunitContext _ctx = new();
    readonly Mock<IAuthenticationService> _authService = new();
    readonly Mock<IWebSiteHostingService> _hostingService = new();
    readonly Mock<IReverseProxyManagerService> _reverseProxy = new();
    readonly Mock<IFileSystemService> _fileSystemService = new();
    readonly Mock<ILicenseService> _licenseService = new();
    readonly Mock<IDsmConnectionDiagnosticService> _diagnosticService = new();
    readonly Mock<IDownloaderService> _downloader = new();
    readonly PartitionedRateLimiter<(LoginRateLimitPolicy.Window Window, string ClientAddress)> _throttles = LoginRateLimitPolicy.CreateLimiter();
    readonly ManualTimeProvider _time = new();
    readonly ILocalizer _localizer;

    public ComponentRenderingTests()
    {
        AddServices(_ctx);

        // No channel: the releases dialog opens on an empty list, without an error box keeping it busy
        _downloader.Setup(downloader => downloader.GetAspNetCoreChannelsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _authService.Setup(service => service.IsAuthenticatedAsync(It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult<bool>.CreateSuccess(false));
        _diagnosticService.Setup(service => service.GetReportAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Report(isHealthy: true));
        _hostingService.Setup(service => service.GetAllWebsitesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<WebSiteInstance>>.CreateSuccess([new() { Configuration = new() { Name = SiteName } }]));

        _localizer = _ctx.Services.GetRequiredService<ILocalizer>();
    }

    // Every service the pages and dialogs use, so a test that must replace a framework service can build its own context
    void AddServices(BunitContext ctx)
    {
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddFluentUIComponentsWithDefaults();
        ctx.Services.AddSingleton<ILocalizer, Localizer>();
        ctx.Services.AddSingleton(_authService.Object);
        ctx.Services.AddSingleton(_hostingService.Object);
        ctx.Services.AddSingleton(_reverseProxy.Object);
        ctx.Services.AddSingleton(Mock.Of<ISiteAccountService>());
        ctx.Services.AddSingleton(_fileSystemService.Object);
        ctx.Services.AddSingleton(_licenseService.Object);
        ctx.Services.AddSingleton(_diagnosticService.Object);
        ctx.Services.AddSingleton(new DiagnosticRecheck(
            _diagnosticService.Object,
            new SessionContext(),
            LoginRateLimitPolicy.For(_throttles, LoginRateLimitPolicy.Window.DiagnosticRecheck),
            _throttles,
            NullLogger<DiagnosticRecheck>.Instance,
            new Localizer()));
        // The framework dialog the site dialog opens
        ctx.Services.AddSingleton(new RuntimeService(NullLogger<RuntimeService>.Instance, new Localizer(), new ConfigurationBuilder().Build(), _downloader.Object));
        ctx.Services.AddSingleton(new DsmHttpsEndpoint(MovedDsmHttpsPort));
        ctx.Services.AddSingleton<TimeProvider>(_time);
        // The file dialog's tree
        ctx.Services.AddSingleton<TreeContentService>();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    // FluentUI registers services that only implement IAsyncDisposable
    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        _throttles.Dispose();
    }

    [Fact]
    public void Stacks_KeepTheGapFluentUi4AppliedByDefault()
    {
        var cut = _ctx.Render<NotFound>();

        // NotFound sets no gap of its own, so every gap here comes from the registered defaults
        var gaps = cut.FindAll("[style*='column-gap']");

        Assert.Equal(2, gaps.Count);
        Assert.All(gaps, stack => Assert.Contains($"column-gap: {FluentUIServiceCollectionExtensions.StackGap}", stack.GetAttribute("style"), StringComparison.Ordinal));
    }

    // Every margin utility FluentUI ships starts with one of these, whatever its size, breakpoint or sign
    [GeneratedRegex(@"(^|\s)m[abelrstxy]-")]
    private static partial Regex MarginClass();

    [Fact]
    public async Task EveryForm_LeavesTheSpacingToTheStacks()
    {
        // FluentUI's own field margin, added to the stack gap around fields only, spaced the rows unevenly. Any margin
        // class and any inline margin is refused, each form checked on its own so neither can pass on the other's fields
        var loginFields = _ctx.Render<Login>().FindAll("fluent-field");
        var dialogFields = (await OpenWebsiteDialogAsync(ValidSite())).FindAll("fluent-field");

        Assert.Equal(3, loginFields.Count);
        Assert.NotEmpty(dialogFields);
        Assert.All(loginFields.Concat(dialogFields), field =>
        {
            Assert.DoesNotMatch(MarginClass(), field.ClassName ?? String.Empty);
            Assert.DoesNotContain("margin", field.GetAttribute("style") ?? String.Empty, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Login_RendersItsThreeCredentialFields()
    {
        var cut = _ctx.Render<Login>();

        Assert.Single(cut.FindAll("[name=username]"));
        Assert.Single(cut.FindAll("[name=password]"));
        Assert.Single(cut.FindAll("[name=otp]"));
        // A healthy report needs no second opinion: re-checking on every load would cost a run per visitor
        _diagnosticService.Verify(service => service.RecheckAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void Login_HidesTheForm_UntilItsInitialCheckEnds()
    {
        var pending = new TaskCompletionSource<ApiResult<DsmConnectionReport>>();

        _diagnosticService.Setup(service => service.GetReportAsync(It.IsAny<CancellationToken>())).Returns(pending.Task);

        var cut = _ctx.Render<Login>();

        Assert.Empty(cut.FindAll("[name=username]"));

        pending.SetResult(Report(isHealthy: true));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[name=username]")));
    }

    [Fact]
    public void Login_OverPlainHttp_OffersTheHttpsVersion_InsteadOfTheForm()
    {
        var navigation = _ctx.Services.GetRequiredService<NavigationManager>();

        navigation.NavigateTo("http://nas.test:5000/adwh/login");

        var cut = _ctx.Render<Login>();

        Assert.Contains(_localizer[LK.Login.InsecureTitle], WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll("[name=username]"));
        _authService.Verify(service => service.IsAuthenticatedAsync(It.IsAny<CancellationToken>()), Times.Never);
        _diagnosticService.Verify(service => service.GetReportAsync(It.IsAny<CancellationToken>()), Times.Never);

        cut.Find("fluent-button[appearance=primary]").Click();

        Assert.Equal($"https://nas.test:{MovedDsmHttpsPort}/adwh/login", navigation.Uri);
    }

    [Fact]
    public void Login_ShowsTheDiagnostic_InsteadOfTheForm_WhenDsmIsUnreachable()
    {
        _diagnosticService.Setup(service => service.GetReportAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Report(isHealthy: false));

        var cut = _ctx.Render<Login>();

        cut.WaitForAssertion(() => Assert.Contains(_localizer[LK.Diagnostic.FailurePortRefused, DsmPort], WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal));
        Assert.Empty(cut.FindAll("[name=username]"));
        // Asked of a DSM that hangs, the session check would cost the page a second full timeout
        _authService.Verify(service => service.IsAuthenticatedAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void Login_SendsABrowserStillSignedInHome()
    {
        var navigation = _ctx.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo(ApplicationConstants.LoginPagePath);
        _authService.Setup(service => service.IsAuthenticatedAsync(It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult<bool>.CreateSuccess(true));

        _ctx.Render<Login>();

        Assert.Equal(navigation.ToAbsoluteUri(ApplicationConstants.HomePagePath).ToString(), navigation.Uri);
    }

    [Fact]
    public void Login_ShowsTheDiagnostic_WhenTheSessionCheckFindsDsmUnreachable()
    {
        // A session check that never reached DSM refreshed the report the page read before it
        _diagnosticService.SetupSequence(service => service.GetReportAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Report(isHealthy: true))
            .ReturnsAsync(Report(isHealthy: false));

        var cut = _ctx.Render<Login>();

        cut.WaitForAssertion(() => Assert.Contains(_localizer[LK.Diagnostic.FailurePortRefused, DsmPort], WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal));
        Assert.Empty(cut.FindAll("[name=username]"));
    }

    [Fact]
    public void Login_SwitchesToTheDiagnostic_WhenTheLoginFindsDsmUnreachable()
    {
        // Read before and after the session check, then after the failed login
        _diagnosticService.SetupSequence(service => service.GetReportAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Report(isHealthy: true))
            .ReturnsAsync(Report(isHealthy: true))
            .ReturnsAsync(Report(isHealthy: false));
        _authService.Setup(service => service.LoginAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<string>.CreateFailure("unreachable", ApiErrorCode.DsmUnreachable));

        var cut = _ctx.Render<Login>();

        cut.Find("[name=username]").Input("admin");
        cut.Find("[name=password]").Input("password123");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains(_localizer[LK.Diagnostic.FailurePortRefused, DsmPort], WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal));
        Assert.Empty(cut.FindAll("[name=username]"));
        _authService.Verify(service => service.LoginAsync("admin", "password123", It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void Login_AfterASuccessfulSignIn_PostsTheTicketToTheRotationEndpoint()
    {
        _authService.Setup(service => service.LoginAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<string>.CreateSuccess("ticket"));

        var cut = _ctx.Render<Login>();

        cut.Find("[name=username]").Input("admin");
        cut.Find("[name=password]").Input("password123");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains(_ctx.JSInterop.Invocations, i => i.Identifier == Login.SessionRotate && (string?)i.Arguments[2] == "ticket"));
        Assert.True(cut.Instance.IsWorking);
    }

    [Fact]
    public void Login_AnEmptySubmit_SaysWhatIsMissing_WithoutSigningIn()
    {
        var cut = _ctx.Render<Login>();

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains(_localizer[LK.LoginCredentials.LoginRequired], WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal));
        Assert.Contains(_localizer[LK.LoginCredentials.PasswordRequired], WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal);
        _authService.Verify(service => service.LoginAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void Login_ReChecksAFailureKeptFromEarlier_AndShowsTheFormOnceDsmIsBack()
    {
        // The server keeps the last report, so a failure seen during an earlier login outlives DSM's recovery; the
        // re-check's report is then the one kept
        _diagnosticService.SetupSequence(service => service.GetReportAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Report(isHealthy: false))
            .ReturnsAsync(Report(isHealthy: true));
        _diagnosticService.Setup(service => service.RecheckAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Report(isHealthy: true));

        var cut = _ctx.Render<Login>();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[name=username]")));
    }

    [Fact]
    public void Login_KeepsTheFailureKeptFromEarlier_WhenItsReCheckIsRefused()
    {
        _diagnosticService.Setup(service => service.GetReportAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Report(isHealthy: false));
        _diagnosticService.Setup(service => service.RecheckAsync(It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult<DsmConnectionReport>.CreateFailure("throttled"));

        var cut = _ctx.Render<Login>();

        cut.WaitForAssertion(() => Assert.Contains(_localizer[LK.Diagnostic.FailurePortRefused, DsmPort], WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal));
        Assert.Empty(cut.FindAll("[name=username]"));
    }

    [Fact]
    public void Login_ReCheckFindingDsmBack_BringsTheFormBack()
    {
        _diagnosticService.Setup(service => service.GetReportAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Report(isHealthy: false));
        // Still down when the page opens, back by the time the button is pressed
        _diagnosticService.SetupSequence(service => service.RecheckAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Report(isHealthy: false))
            .ReturnsAsync(Report(isHealthy: true));

        var cut = _ctx.Render<Login>();

        // The panel's only way out
        cut.WaitForAssertion(() => cut.Find("fluent-button[appearance=primary]").Click());

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[name=username]")));
    }

    /// <summary>
    /// Renders where FluentUI shows its toasts, so a test can see what the user was told. Moq cannot stand in for
    /// INotificationService: it has a setter Castle cannot implement.
    /// </summary>
    IRenderedComponent<FluentToastProvider> CaptureToasts() => _ctx.Render<FluentToastProvider>();

    [Fact]
    public void DsmDiagnosticPanel_ListsTheThreeChecks()
    {
        var cut = _ctx.Render<DsmDiagnosticPanel>(parameters => parameters.Add(panel => panel.Report, Report(isHealthy: false).Value!));

        var text = WebUtility.HtmlDecode(cut.Markup);
        List<int> positions = [.. new[] { LK.Diagnostic.CheckPortAnswers, LK.Diagnostic.CheckConnectionTrusted, LK.Diagnostic.CheckApiAnswers }
            .Select(key => text.IndexOf(_localizer[key], StringComparison.Ordinal))];

        Assert.DoesNotContain(-1, positions);
        Assert.Equal(positions.Order(), positions);
    }

    [Fact]
    public void DsmDiagnosticPanel_ReCheck_RaisesTheCallback()
    {
        var rechecked = false;

        var cut = _ctx.Render<DsmDiagnosticPanel>(parameters => parameters
            .Add(panel => panel.Report, Report(isHealthy: false).Value!)
            .Add(panel => panel.OnRecheck, () => rechecked = true));

        // The message bar's dismiss button is a fluent-button too; the re-check one is the primary
        cut.Find("fluent-button[appearance=primary]").Click();

        Assert.True(rechecked);
    }

    [Fact]
    public void DsmDiagnosticPanel_AnUntrustedConnection_NamesThePort()
    {
        var report = new DsmConnectionReport(false, DateTimeOffset.UtcNow, DsmPort,
        [
            new(DsmConnectionCheck.PortAnswers, DsmCheckStatus.Passed),
            new(DsmConnectionCheck.ConnectionTrusted, DsmCheckStatus.Failed, DsmCheckFailure.NotTrusted),
            new(DsmConnectionCheck.ApiAnswers, DsmCheckStatus.Skipped)
        ]);

        var cut = _ctx.Render<DsmDiagnosticPanel>(parameters => parameters.Add(panel => panel.Report, report));

        // Decoded, since the markup writes > as &gt;
        Assert.Contains(_localizer[LK.Diagnostic.FailureNotTrusted, DsmPort], WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal);
    }

    [Fact]
    public void DsmDiagnosticPanel_FailureBar_CannotBeDismissed()
    {
        // The bar holds the only remedy on the page; FluentMessageBar offers a dismiss button by default
        var cut = _ctx.Render<DsmDiagnosticPanel>(parameters => parameters.Add(panel => panel.Report, Report(isHealthy: false).Value!));

        Assert.Single(cut.FindAll("fluent-message-bar"));
        Assert.Empty(cut.FindAll("fluent-message-bar fluent-button"));
        Assert.Single(cut.FindAll("fluent-button[appearance=primary]"));
    }

    static ApiResult<DsmConnectionReport> Report(bool isHealthy)
        => ApiResult<DsmConnectionReport>.CreateSuccess(isHealthy
            ? new DsmConnectionReport(true, DateTimeOffset.UtcNow, 0, [])
            : new DsmConnectionReport(false, DateTimeOffset.UtcNow, DsmPort,
            [
                new(DsmConnectionCheck.PortAnswers, DsmCheckStatus.Failed, DsmCheckFailure.PortRefused),
                .. Enum.GetValues<DsmConnectionCheck>().Skip(1).Select(check => new DsmConnectionCheckResult(check, DsmCheckStatus.Skipped))
            ]));

    [Fact]
    public void Home_TheLogButton_DownloadsTheArchiveFromItsEndpoint()
    {
        // A full browser navigation, not Blazor's router: the endpoint answers with an attachment, so the page stays
        var cut = _ctx.Render<Home>();
        cut.WaitForAssertion(() => Assert.Contains(SiteName, cut.Markup, StringComparison.Ordinal));

        var button = cut.FindAll("fluent-anchor-button").Single(b => b.TextContent.Contains(_localizer[LK.Home.DownloadLogsButton], StringComparison.Ordinal));

        Assert.Equal(ApplicationConstants.LogArchiveRoute, button.GetAttribute("href"));
        Assert.Equal("true", button.GetAttribute("force-load"));
    }

    [Fact]
    public void Home_ListsTheWebsitesAndNamesItsIconOnlyButtons()
    {
        var cut = _ctx.Render<Home>();

        cut.WaitForAssertion(() => Assert.Contains(SiteName, cut.Markup, StringComparison.Ordinal));

        var names = cut.FindAll("[aria-label]").Select(element => element.GetAttribute("aria-label")).ToHashSet();

        Assert.Contains(_localizer[LK.Home.StartButton], names);
        Assert.Contains(_localizer[LK.Home.StopButton], names);
    }

    [Fact]
    public void Home_Logout_CoversThePageUntilTheServerAnswers()
    {
        var logout = new TaskCompletionSource<ApiResult>();
        _authService.Setup(service => service.LogoutAsync(It.IsAny<CancellationToken>())).Returns(logout.Task);
        // Never answered, as the signed-out circuit's gate drops the answer: a sign-out awaiting it would hang
        _ctx.JSInterop.SetupVoid(JsFunctions.LocationReplace, _ => true);

        var cut = _ctx.Render<Home>();
        cut.WaitForAssertion(() => Assert.Contains(SiteName, cut.Markup, StringComparison.Ordinal));

        cut.FindAll("fluent-button").Single(button => button.TextContent.Contains(_localizer[LK.Home.LogoutButton], StringComparison.Ordinal)).Click();

        Assert.True(cut.Instance.IsWorking);
        OpenOverlay(cut);
        Assert.Contains(_localizer[LK.Loading.LoggingOut], WebUtility.HtmlDecode(cut.Find("fluent-overlay").TextContent), StringComparison.Ordinal);

        logout.SetResult(ApiResult.CreateSuccess());

        cut.WaitForAssertion(() => Assert.False(cut.Instance.IsWorking));

        // The browser reloads by itself: the signed-out circuit drops its answer, which a framework navigation would wait
        // on until it failed as an error, should the circuit still be kept a minute later
        var replace = Assert.Single(_ctx.JSInterop.Invocations, invocation => invocation.Identifier == JsFunctions.LocationReplace);
        Assert.EndsWith($"/{ApplicationConstants.LoginPagePath}", (string?)replace.Arguments[0], StringComparison.Ordinal);
        Assert.Empty(((BunitNavigationManager)_ctx.Services.GetRequiredService<NavigationManager>()).History);
    }

    [Fact]
    public void Routes_CoversThePageUntilTheServerSaysWhoIsSignedIn()
    {
        // The guard asks the server before any page renders: the overlay must cover that wait
        var check = new TaskCompletionSource<ApiResult<bool>>();
        _authService.Setup(service => service.IsAuthenticatedAsync(It.IsAny<CancellationToken>())).Returns(check.Task);
        var navigation = (BunitNavigationManager)_ctx.Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("notfound");

        var cut = _ctx.Render<Routes>();

        // The overlay re-renders the Router on every change of its working state: the page must still wait
        Assert.DoesNotContain(_localizer[LK.NotFound.Content], WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal);
        Assert.True(cut.Instance.IsWorking);
        OpenOverlay(cut);
        Assert.Contains(_localizer[LK.Loading.Page], WebUtility.HtmlDecode(cut.Find("fluent-overlay").TextContent), StringComparison.Ordinal);

        check.SetResult(ApiResult<bool>.CreateSuccess(true));

        cut.WaitForAssertion(() => Assert.Contains(_localizer[LK.NotFound.Content], WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal));
        Assert.False(cut.Instance.IsWorking);
        Assert.DoesNotContain(navigation.History, entry => entry.Options.ForceLoad);
    }

    [Fact]
    public async Task Routes_LetsThePublicPageThrough_WithoutAskingTheServer()
    {
        // The login page's own check is the only one: the guard lets the public page through, whatever its case
        var navigation = new BrowserNavigationManager();
        await using var ctx = new BunitContext();
        var cut = RenderRoutesOnTheLoginPage(ctx, navigation);

        await cut.InvokeAsync(() => navigation.BrowserNavigatesTo(ApplicationConstants.LoginPagePath.ToUpperInvariant()));
        cut.Render();

        Assert.Single(cut.FindAll("[name=username]"));
        Assert.Empty(navigation.Requests);
        _authService.Verify(service => service.IsAuthenticatedAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// Every answer the guard must take as a refusal.
    /// </summary>
    public enum Refusal
    {
        SignedOut,
        CheckFailed,
        NoAnswer,
        Unreachable,
        AnyException,
    }

    static Task<ApiResult<bool>> Answer(Refusal refusal) => refusal switch
    {
        Refusal.SignedOut => Task.FromResult(ApiResult<bool>.CreateSuccess(false)),
        Refusal.CheckFailed => Task.FromResult(ApiResult<bool>.CreateFailure("Session expired")),
        // Uncaught, Blazor would read the timeout as a cancelled navigation and render the page anyway
        Refusal.NoAnswer => Task.FromException<ApiResult<bool>>(new TaskCanceledException(null, new TimeoutException())),
        Refusal.Unreachable => Task.FromException<ApiResult<bool>>(new HttpRequestException()),
        _ => Task.FromException<ApiResult<bool>>(new InvalidOperationException()),
    };

    [Theory]
    [InlineData(Refusal.SignedOut)]
    [InlineData(Refusal.CheckFailed)]
    [InlineData(Refusal.NoAnswer)]
    [InlineData(Refusal.Unreachable)]
    [InlineData(Refusal.AnyException)]
    public async Task Routes_RendersNoPage_ForANavigationTheGuardRefused(Refusal refusal)
    {
        // A circuit opened on the login page asks for the home page in-circuit (Blazor.navigateTo, or any SignalR
        // client). On the server the guard's forced reload only asks the browser, so nothing cancels the navigation, and a
        // client that ignores the reload would get whatever the router renders. bUnit's own manager raises
        // LocationChanged even for a forced load, which cancels the refused navigation and hides exactly that
        _authService.SetupSequence(service => service.IsAuthenticatedAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<bool>.CreateSuccess(false))
            .Returns(Answer(refusal));
        var navigation = new BrowserNavigationManager();
        await using var ctx = new BunitContext();
        var cut = RenderRoutesOnTheLoginPage(ctx, navigation);

        await cut.InvokeAsync(() => navigation.BrowserNavigatesTo(ApplicationConstants.HomePagePath));

        // The login page leaves on the render that follows the guard's answer, whatever that render shows instead
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[name=username]")));
        Assert.Contains((ApplicationConstants.LoginPagePath, true), navigation.Requests);
        Assert.Empty(cut.FindComponents<Home>());
        _hostingService.Verify(service => service.GetAllWebsitesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Routes_RendersNoPage_ForANavigationSupersededMidCheck()
    {
        // A newer navigation cancels the pending one, and the router then renders the new location before that one's
        // guard has run: the login page's own answer must not count for it, nor the cancelled check's, however late
        var first = new TaskCompletionSource<ApiResult<bool>>();
        var second = new TaskCompletionSource<ApiResult<bool>>();
        _authService.SetupSequence(service => service.IsAuthenticatedAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<bool>.CreateSuccess(false))
            .Returns(first.Task)
            .Returns(second.Task);
        var navigation = new BrowserNavigationManager();
        await using var ctx = new BunitContext();
        var cut = RenderRoutesOnTheLoginPage(ctx, navigation);

        await cut.InvokeAsync(() => navigation.BrowserNavigatesTo(ApplicationConstants.HomePagePath));
        await cut.InvokeAsync(() => navigation.BrowserNavigatesTo(ApplicationConstants.HomePagePath));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[name=username]")));
        Assert.Empty(cut.FindComponents<Home>());

        await cut.InvokeAsync(() => second.SetResult(ApiResult<bool>.CreateSuccess(false)));
        await cut.InvokeAsync(() => first.SetResult(ApiResult<bool>.CreateSuccess(true)));
        cut.Render();

        Assert.Empty(cut.FindComponents<Home>());
        _hostingService.Verify(service => service.GetAllWebsitesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Routes_RendersNoPage_ForANavigationQueuedBehindACancelledOne()
    {
        // Two navigations arriving while a first one waits on its guard both queue behind it, then both run: the last one's
        // cancellation went to the first one's source, not to the second's, so the public page's answer still counts while
        // the home page is the current location. An answer remembered as a yes/no would let the home page render for it
        var first = new TaskCompletionSource<ApiResult<bool>>();
        var last = new TaskCompletionSource<ApiResult<bool>>();
        _authService.SetupSequence(service => service.IsAuthenticatedAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<bool>.CreateSuccess(false))
            .Returns(first.Task)
            .Returns(last.Task);
        var navigation = new BrowserNavigationManager();
        await using var ctx = new BunitContext();
        var cut = RenderRoutesOnTheLoginPage(ctx, navigation);

        await cut.InvokeAsync(() =>
        {
            navigation.BrowserNavigatesTo(ApplicationConstants.HomePagePath);
            navigation.BrowserNavigatesTo(ApplicationConstants.LoginPagePath);
            navigation.BrowserNavigatesTo(ApplicationConstants.HomePagePath);
        });
        await cut.InvokeAsync(() => first.SetResult(ApiResult<bool>.CreateSuccess(false)));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[name=username]")));
        Assert.Empty(cut.FindComponents<Home>());
        _hostingService.Verify(service => service.GetAllWebsitesAsync(It.IsAny<CancellationToken>()), Times.Never);

        await cut.InvokeAsync(() => last.SetResult(ApiResult<bool>.CreateSuccess(false)));
        cut.Render();

        Assert.Empty(cut.FindComponents<Home>());
        _hostingService.Verify(service => service.GetAllWebsitesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // The router over a manager that navigates as the server's does, which a context of its own must replace
    IRenderedComponent<Routes> RenderRoutesOnTheLoginPage(BunitContext ctx, BrowserNavigationManager navigation)
    {
        AddServices(ctx);
        ctx.Services.AddSingleton<NavigationManager>(navigation);

        var cut = ctx.Render<Routes>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[name=username]")));
        return cut;
    }

    [Fact]
    public void LoadingOverlay_CountsTheSecondsOutLoud_OnceTheWaitGetsLong()
    {
        const int threshold = LoadingOverlay.LoadingElapsedThresholdSeconds;
        var worker = new Worker { IsWorking = true, Message = SiteName };
        var cut = _ctx.Render<LoadingOverlay>(parameters => parameters.Add(overlay => overlay.WorkingState, worker));

        // One second short of the threshold, the counter must stay hidden: render once more, whatever the ticks did
        _time.Advance(TimeSpan.FromSeconds(threshold - 1));
        cut.Render();

        Assert.DoesNotContain(_localizer[LK.Loading.StillWorking, threshold - 1], WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal);

        _time.Advance(TimeSpan.FromSeconds(8));

        cut.WaitForAssertion(() => Assert.Contains(_localizer[LK.Loading.StillWorking, threshold + 7], WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal));
    }

    [Fact]
    public void LoadingOverlay_CountsEachWaitFromItsOwnStart()
    {
        var worker = new Worker { IsWorking = true, Message = SiteName };
        var cut = _ctx.Render<LoadingOverlay>(parameters => parameters.Add(overlay => overlay.WorkingState, worker));

        _time.Advance(TimeSpan.FromSeconds(30));
        worker.IsWorking = false;
        cut.Render();
        worker.IsWorking = true;
        cut.Render();
        _time.Advance(TimeSpan.FromSeconds(6));

        cut.WaitForAssertion(() => Assert.Contains(_localizer[LK.Loading.StillWorking, 6], WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal));
    }

    [Fact]
    public async Task LoadingOverlay_LeavesNoTimerBehind()
    {
        // Including when its page goes away mid-wait, as the login page does once signed in
        var worker = new Worker { IsWorking = true, Message = SiteName };
        var cut = _ctx.Render<LoadingOverlay>(parameters => parameters.Add(overlay => overlay.WorkingState, worker));

        // Guard: a clock that never saw the timer would pass both checks below
        Assert.Equal(1, _time.ActiveTimers);

        worker.IsWorking = false;
        cut.Render();

        Assert.Equal(0, _time.ActiveTimers);

        worker.IsWorking = true;
        cut.Render();
        await _ctx.DisposeComponentsAsync();

        Assert.Equal(0, _time.ActiveTimers);
    }

    [Fact]
    public void LoadingOverlay_IsFullScreen()
    {
        // Otherwise FluentUI 5 positions the loader from its parent's box, inside a dialog 0x0 at the viewport's bottom-left
        var cut = _ctx.Render<Home>();

        Assert.True(cut.Find("fluent-overlay").HasAttribute("fullscreen"));
    }

    [Fact]
    public void LoadingOverlay_TextTakesTheThemeForeground()
    {
        // The overlay's native dialog sets the browser's own text colour, black on the dark theme, unless the text sets one
        var cut = _ctx.Render<LoadingOverlay>(parameters => parameters.Add(overlay => overlay.WorkingState, new Worker { IsWorking = true }));

        Assert.Contains("var(--colorNeutralForeground1)", cut.Find("fluent-overlay fluent-text").GetAttribute("style"), StringComparison.Ordinal);
    }

    [Fact]
    public void LoadingOverlay_DimsThePageAtTheTokensFullStrength()
    {
        // At 40 % a dialog and the page around it differed by 1.18:1 on the dark theme, and the form stayed sharp under the
        // loading message. FluentUI 5.1.0's web component drops any background it is given, which bUnit cannot see (it
        // runs no script): the dimming comes from the component's scoped stylesheet, which App.razor links, so it already
        // applies to the router's overlay on the first navigation, before MainLayout links app.css
        var cut = _ctx.Render<LoadingOverlay>(parameters => parameters.Add(overlay => overlay.WorkingState, new Worker { IsWorking = true }));
        var ui = Path.Combine(UiSourceAuditTests.SourceRoot(), "Askyl.Dsm.WebHosting.Ui");
        var scoped = File.ReadAllText(Path.Combine(ui, "Components", "Controls", "LoadingOverlay.razor.css"));
        var anchor = cut.Find(".loading-overlay");

        // ::deep reaches the overlay and the card from an element the component renders, the one carrying its scope
        Assert.Contains(anchor.Attributes, attribute => attribute.Name.StartsWith("b-", StringComparison.Ordinal));
        Assert.NotNull(anchor.QuerySelector("fluent-overlay .loading-card"));
        Assert.Matches(@"\.loading-overlay\s+::deep\s+fluent-overlay\s*\{\s*--overlayBackground:\s*var\(--colorBackgroundOverlay\)\s*!important;", scoped);
        Assert.Matches(@"\.loading-overlay\s+::deep\s+\.loading-card\s*\{", scoped);
        Assert.DoesNotContain("loading-", File.ReadAllText(Path.Combine(ui, "wwwroot", "css", "app.css")), StringComparison.Ordinal);
    }

    [Fact]
    public void LoadingOverlay_ShowsItsContentOnACard_OnlyWhileWorking()
    {
        // The card's opaque surface keeps the message off the labels and checkboxes of the form beneath
        var worker = new Worker { IsWorking = true, Message = SiteName };
        var cut = _ctx.Render<LoadingOverlay>(parameters => parameters.Add(overlay => overlay.WorkingState, worker));
        var card = cut.Find("fluent-overlay .fluent-card");

        Assert.NotNull(card.QuerySelector("fluent-spinner"));
        Assert.NotNull(card.QuerySelector("fluent-text"));

        worker.IsWorking = false;
        cut.Render();

        Assert.Empty(cut.FindAll(".fluent-card"));
    }

    [Fact]
    public void LoadingOverlay_AnnouncesItsMessage_OnceItsDialogIsOpen()
    {
        // The overlay's native dialog hides its content until it opens, and a live region shown together with its text is
        // often not announced: the region is in place, empty, when the message enters it
        var cut = _ctx.Render<LoadingOverlay>(parameters => parameters.Add(overlay => overlay.WorkingState, new Worker { IsWorking = true, Message = SiteName }));
        var status = cut.Find("[role=status]");

        Assert.Equal("polite", status.GetAttribute("aria-live"));
        Assert.False(String.IsNullOrEmpty(status.Id));
        Assert.Equal(status.Id, cut.Find("fluent-spinner").GetAttribute("aria-labelledby"));
        Assert.Equal(String.Empty, status.TextContent.Trim());

        OpenOverlay(cut);

        Assert.Equal(SiteName, cut.Find("[role=status]").TextContent.Trim());
    }

    [Fact]
    public void LoadingOverlay_ShowsItsMessageATickLater_WithoutTheToggleEvent()
    {
        // Browsers before Chrome and Edge 132, Firefox 133 and Safari 26 fire no toggle event at a dialog: the message never
        // showed there, nor was it announced. A tick into the wait, the dialog has long been open with its region empty
        var cut = _ctx.Render<LoadingOverlay>(parameters => parameters.Add(overlay => overlay.WorkingState, new Worker { IsWorking = true, Message = SiteName }));

        Assert.Equal(String.Empty, cut.Find("[role=status]").TextContent.Trim());

        _time.Advance(LoadingOverlay.Tick);

        cut.WaitForAssertion(() => Assert.Equal(SiteName, cut.Find("[role=status]").TextContent.Trim()));
    }

    [Fact]
    public void LoadingOverlay_StaysClosed_WhenItsOpenEventArrivesAfterTheWork()
    {
        // The dialog's open event can reach the server once the wait has ended: FluentOverlay then sets its own Visible from
        // it, and nothing dismisses a manual overlay. Only the re-render on VisibleChanged hands it IsWorking back
        var worker = new Worker { IsWorking = true, Message = SiteName };
        var cut = _ctx.Render<LoadingOverlay>(parameters => parameters.Add(overlay => overlay.WorkingState, worker));

        worker.IsWorking = false;
        cut.Render();
        OpenOverlay(cut);

        Assert.False(cut.Find("fluent-overlay").HasAttribute("visible"));
    }

    [Fact]
    public void LoadingOverlay_KeepsItsCounterOutOfTheLiveRegion()
    {
        // A counter inside the region would be read out every second
        var cut = _ctx.Render<LoadingOverlay>(parameters => parameters.Add(overlay => overlay.WorkingState, new Worker { IsWorking = true, Message = SiteName }));
        OpenOverlay(cut);
        var counter = _localizer[LK.Loading.StillWorking, LoadingOverlay.LoadingElapsedThresholdSeconds + 1];

        _time.Advance(TimeSpan.FromSeconds(LoadingOverlay.LoadingElapsedThresholdSeconds + 1));

        cut.WaitForAssertion(() => Assert.Contains(counter, WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal));
        Assert.DoesNotContain(counter, cut.Find("[role=status]").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadingOverlay_CannotBeDismissed_AndClosesWhenTheWorkEnds()
    {
        // A wait stands for an operation that a click or Escape does not cancel. With close-mode "manual" the web component
        // ignores clicks and marks its dialog closedby="none" (FluentUI 5.1.0), so only the end of the work closes it
        var worker = new Worker { IsWorking = true, Message = SiteName };
        var cut = _ctx.Render<LoadingOverlay>(parameters => parameters.Add(overlay => overlay.WorkingState, worker));
        var overlay = cut.Find("fluent-overlay");

        Assert.Equal("manual", overlay.GetAttribute("close-mode"));
        Assert.True(overlay.HasAttribute("visible"));

        worker.IsWorking = false;
        cut.Render();

        Assert.False(cut.Find("fluent-overlay").HasAttribute("visible"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FileSelectionDialog_EndsItsWait_BeforeShowingTheSharedFoldersError(bool throws)
    {
        // Nothing dismisses the overlay: had it opened over the message box, as from a hidden tab where it opens only once
        // shown again, the box's OK could never be reached
        var setup = _fileSystemService.Setup(service => service.GetSharedFoldersAsync(It.IsAny<CancellationToken>()));

        if (throws)
        {
            setup.ThrowsAsync(new InvalidOperationException(SiteName));
        }
        else
        {
            setup.ReturnsAsync(ApiResult<List<FsEntry>>.CreateFailure(SiteName));
        }

        var cut = _ctx.Render<FluentDialogProvider>();
        var dialogService = _ctx.Services.GetRequiredService<IDialogService>();

        await cut.InvokeAsync(() => { _ = dialogService.ShowDialogAsync<FileSelectionDialog>(options => { }); });

        cut.WaitForAssertion(() => Assert.Contains(SiteName, cut.Find(MessageBoxTextSelector).TextContent, StringComparison.Ordinal));
        Assert.False(cut.FindComponent<FileSelectionDialog>().Instance.IsWorking);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FileSelectionDialog_EndsItsWait_BeforeShowingTheDirectoryError(bool throws)
    {
        const string folder = "/web";
        _fileSystemService.Setup(service => service.GetSharedFoldersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<FsEntry>>.CreateSuccess([new(folder, SiteName, true, folder, null, DateTime.UnixEpoch)]));
        var setup = _fileSystemService.Setup(service => service.GetDirectoryContentsAsync(folder, false, It.IsAny<CancellationToken>()));

        if (throws)
        {
            setup.ThrowsAsync(new InvalidOperationException(SiteName));
        }
        else
        {
            setup.ReturnsAsync(ApiResult<List<FsEntry>>.CreateFailure(SiteName));
        }

        var cut = _ctx.Render<FluentDialogProvider>();
        var dialogService = _ctx.Services.GetRequiredService<IDialogService>();

        await cut.InvokeAsync(() => { _ = dialogService.ShowDialogAsync<FileSelectionDialog>(options => { }); });
        cut.WaitForAssertion(() => Assert.Single(cut.FindComponents<FluentTreeItem>()));
        var tree = cut.FindComponent<FluentTreeView>().Instance;
        var item = cut.FindComponent<FluentTreeItem>().Instance;

        // Started, not awaited: the selection waits on the message box's OK
        await cut.InvokeAsync(() => { _ = tree.OnSelectedChanged.InvokeAsync(item); });

        cut.WaitForAssertion(() => Assert.Contains(SiteName, cut.Find(MessageBoxTextSelector).TextContent, StringComparison.Ordinal));
        Assert.False(cut.FindComponent<FileSelectionDialog>().Instance.IsWorking);
    }

    // What the overlay's web component reports once its native dialog has opened, which no script does under bUnit
    static void OpenOverlay<TComponent>(IRenderedComponent<TComponent> cut) where TComponent : IComponent
    {
        var overlay = cut.Find("fluent-overlay");

        overlay.TriggerEvent("ondialogtoggle", new DialogToggleEventArgs { Id = overlay.Id, NewState = "open" });
    }

    [Fact]
    public async Task LicenseTabs_GiveFluentUITheirLabel()
    {
        // fluent-tab reads its label before Blazor inserts it, so its bold-width reserve stayed empty and selecting the
        // widest license name shifted the license text sideways
        _licenseService.Setup(service => service.GetLicensesAsync()).ReturnsAsync([new(SiteName, SiteName)]);

        var provider = _ctx.Render<FluentDialogProvider>();
        var dialogService = _ctx.Services.GetRequiredService<IDialogService>();

        await provider.InvokeAsync(() => { _ = dialogService.ShowDialogAsync<LicensesDialog>(options => { }); });

        provider.WaitForAssertion(() => Assert.Contains($"{LicensesDialog.TabLabelProperty}: '{SiteName}'", provider.Find("fluent-tab").GetAttribute("style"), StringComparison.Ordinal));
    }

    [Fact]
    public void HomeGrid_KeepsItsColumnOrderWhenTheCultureChanges()
    {
        // FluentUI 5 remembers column order by key, the title without ColumnId: once the titles were translated, the one
        // still matching its old key jumped to the front.
        string[] keys = [LK.Home.GridColumnName, LK.Home.GridColumnPath, LK.Home.GridColumnFramework, LK.Home.GridColumnInternalPort, LK.Home.GridColumnState];
        var original = CultureInfo.CurrentUICulture;

        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(EnglishCulture);
            var cut = _ctx.Render<Home>();
            cut.WaitForAssertion(() => Assert.Contains(SiteName, cut.Markup, StringComparison.Ordinal));

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(FrenchCulture);
            cut.Render();

            string[] expected = [.. keys.Select(key => _localizer[key])];
            string[] headers = [.. cut.FindAll(ColumnHeaderSelector).Select(header => header.TextContent.Trim())];

            Assert.Equal(expected, headers);
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }

    [Fact]
    public async Task ErrorDialog_DisplaysAMessageContainingAnAngleBracket()
    {
        var cut = _ctx.Render<FluentDialogProvider>();
        var dialogService = _ctx.Services.GetRequiredService<IDialogService>();

        // A dialog's task completes when it closes: a statement lambda keeps InvokeAsync from awaiting it
        Task<DialogResult>? shown = null;
        await cut.InvokeAsync(() => { shown = dialogService.ShowErrorTextAsync(HtmlBodyJsonError); });

        // Text content, not markup: an encoding rendered as text would show "&lt;" instead of the bracket
        Assert.False(shown!.IsFaulted, shown.Exception?.ToString());
        cut.WaitForAssertion(() => Assert.Contains(HtmlBodyJsonError, cut.Find(MessageBoxTextSelector).TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Confirmation_ButtonsFollowTheUICulture()
    {
        // FluentUI's default buttons are an English "Yes" and "No"; FluentUILocalizer translates them
        var original = CultureInfo.CurrentUICulture;

        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(FrenchCulture);
            string?[] expected = [.. new[] { MessageBoxYesKey, MessageBoxNoKey }.Select(key => Localizer.SharedResource.GetString(FluentUILocalizer.FluentUIResourcePrefix + key, CultureInfo.CurrentUICulture))];

            var cut = _ctx.Render<FluentDialogProvider>();
            var dialogService = _ctx.Services.GetRequiredService<IDialogService>();

            Task<DialogResult>? shown = null;
            await cut.InvokeAsync(() => { shown = dialogService.ShowConfirmationTextAsync(SiteName); });

            Assert.False(shown!.IsFaulted, shown.Exception?.ToString());
            Assert.All(expected, Assert.NotNull);
            cut.WaitForAssertion(() => Assert.Equal(expected, cut.FindAll("fluent-button").Select(button => button.TextContent.Trim()).Where(text => text.Length > 0)));
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }

    [Fact]
    public async Task EveryFluentUIStringTheScreensAskFor_HasAFrenchTranslation()
    {
        // FluentUI 5 ships English only: a key it asks for that the resources lack shows English in a French UI
        var recorder = new RecordingFluentLocalizer();
        _ctx.Services.GetRequiredService<LibraryConfiguration>().Localizer = recorder;

        _ctx.Render<Login>();
        _ctx.Render<NotFound>();
        var home = _ctx.Render<Home>();
        home.WaitForAssertion(() => Assert.Contains(SiteName, home.Markup, StringComparison.Ordinal));

        // A toast too: FluentUI 5.1 names its close button, which read "Close" in a French UI
        var toasts = CaptureToasts();
        var provider = _ctx.Render<FluentDialogProvider>();
        var dialogService = _ctx.Services.GetRequiredService<IDialogService>();
        var notifications = _ctx.Services.GetRequiredService<INotificationService>();

        await provider.InvokeAsync(() =>
        {
            _ = notifications.ShowErrorToastAsync(SiteName);
            _ = dialogService.ShowErrorTextAsync(SiteName);
            _ = dialogService.ShowInfoTextAsync(SiteName);
            _ = dialogService.ShowWarningTextAsync(SiteName);
            _ = dialogService.ShowConfirmationTextAsync(SiteName);
            _ = dialogService.ShowDialogAsync<WebSiteConfigurationDialog>(options => options.Parameters[nameof(WebSiteConfigurationDialog.Content)] = new WebSiteInstance());
        });

        provider.WaitForAssertion(() => Assert.Contains(_localizer[LK.WebsiteConfig.ShutdownTimeoutLabel], provider.Markup, StringComparison.Ordinal));
        toasts.WaitForAssertion(() => Assert.Contains(SiteName, toasts.Markup, StringComparison.Ordinal));

        var french = Localizer.SharedResource.GetResourceSet(CultureInfo.GetCultureInfo(FrenchCulture), createIfNotExists: true, tryParents: false)!;
        string[] untranslated = [.. recorder.Keys.Where(key => french.GetString(FluentUILocalizer.FluentUIResourcePrefix + key) is null).Order(StringComparer.Ordinal)];

        // Guard: a recorder that was never called would pass in green
        Assert.NotEmpty(recorder.Keys);
        Assert.True(untranslated.Length == 0, String.Join(Environment.NewLine, untranslated));
    }

    [Fact]
    public async Task ErrorDialog_TitleFollowsTheUICulture()
    {
        var original = CultureInfo.CurrentUICulture;

        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(FrenchCulture);
            var expected = Localizer.SharedResource.GetString(FluentUILocalizer.FluentUIResourcePrefix + MessageBoxErrorKey, CultureInfo.CurrentUICulture);

            var cut = _ctx.Render<FluentDialogProvider>();
            var dialogService = _ctx.Services.GetRequiredService<IDialogService>();
            await cut.InvokeAsync(() => { _ = dialogService.ShowErrorTextAsync(SiteName); });

            Assert.NotNull(expected);
            cut.WaitForAssertion(() => Assert.Contains(expected, cut.Markup, StringComparison.Ordinal));
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }

    /// <summary>
    /// Records every FluentUI string key a render asks for, and answers with the application's localizer.
    /// </summary>
    sealed class RecordingFluentLocalizer : IFluentLocalizer
    {
        readonly FluentUILocalizer _inner = new();
        readonly Lock _lock = new();
        readonly HashSet<string> _keys = [];

        public IReadOnlyCollection<string> Keys
        {
            get
            {
                lock (_lock)
                {
                    return [.. _keys];
                }
            }
        }

        public string this[string key, params object[] arguments]
        {
            get
            {
                lock (_lock)
                {
                    _keys.Add(key);
                }

                return _inner[key, arguments];
            }
        }
    }

    /// <summary>
    /// Navigates as the server's own manager does: a navigation only asks the browser, and the location changes when the
    /// browser reports one, so a forced load raises nothing here.
    /// </summary>
    sealed class BrowserNavigationManager : NavigationManager
    {
        #region Constants

        const string AppBaseUri = "https://nas.test/adwh/";

        #endregion

        public BrowserNavigationManager() => Initialize(AppBaseUri, AppBaseUri + ApplicationConstants.LoginPagePath);

        public List<(string Uri, bool ForceLoad)> Requests { get; } = [];

        // What the circuit does when the browser reports an in-page navigation
        public void BrowserNavigatesTo(string relativeUri)
        {
            Uri = ToAbsoluteUri(relativeUri).ToString();
            NotifyLocationChanged(isInterceptedLink: false);
        }

        protected override void NavigateToCore(string uri, NavigationOptions options) => Requests.Add((uri, options.ForceLoad));
    }

    /// <summary>
    /// The state a page hands its loading overlay, without the page.
    /// </summary>
    sealed class Worker : WorkingStateBase;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WebsiteDialog_SaysASiteGetsAnAccountOfItsOwn_WhenOneIsAdded(bool edit)
    {
        // Said where the decision is made: an account appears in DSM, and the site reaches its own folder only
        var site = new WebSiteInstance(new WebSiteConfiguration { Id = edit ? Guid.NewGuid() : Guid.Empty, Name = SiteName });
        var cut = _ctx.Render<FluentDialogProvider>();
        var dialogService = _ctx.Services.GetRequiredService<IDialogService>();

        await cut.InvokeAsync(() => { _ = dialogService.ShowDialogAsync<WebSiteConfigurationDialog>(options => options.Parameters[nameof(WebSiteConfigurationDialog.Content)] = site); });
        cut.WaitForAssertion(() => Assert.Contains(_localizer[LK.WebsiteConfig.ShutdownTimeoutLabel], cut.Markup, StringComparison.Ordinal));
        var notices = cut.FindComponents<FluentMessageBar>()
            .Where(bar => WebUtility.HtmlDecode(bar.Markup).Contains(_localizer[LK.WebsiteConfig.HostedSiteRightsNotice], StringComparison.Ordinal));

        if (edit)
        {
            Assert.Empty(notices);
        }
        else
        {
            Assert.Equal(MessageBarIntent.Info, Assert.Single(notices).Instance.Intent);
        }
    }

    [Fact]
    public async Task WebsiteDialog_EndsItsWait_BeforeAskingToInstallTheMissingFramework()
    {
        // Kept up, the dialog's overlay covered this question once its counter showed, and nothing could be clicked
        _hostingService.Setup(service => service.AddWebsiteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<SavedWebSite>.CreateSuccess(new(new WebSiteInstance { RequiredFramework = MissingChannel }, RuntimeWarning.FrameworkMissing)));
        var site = new WebSiteInstance(new WebSiteConfiguration
        {
            Name = SiteName,
            ApplicationPath = "/web/site/App.dll",
            ApplicationRealPath = "/volume1/web/site/App.dll",
            InternalPort = 18110,
            HostName = "site.example"
        });
        var cut = _ctx.Render<FluentDialogProvider>();
        var dialogService = _ctx.Services.GetRequiredService<IDialogService>();

        await cut.InvokeAsync(() => { _ = dialogService.ShowDialogAsync<WebSiteConfigurationDialog>(options => options.Parameters[nameof(WebSiteConfigurationDialog.Content)] = site); });
        cut.WaitForAssertion(() => cut.Find("form").Submit());

        cut.WaitForAssertion(() => Assert.Contains(_localizer[LK.WebsiteConfig.FrameworkNotInstalled, MissingChannel], WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal));
        Assert.False(cut.FindComponent<WebSiteConfigurationDialog>().Instance.IsWorking);
    }

    [Theory]
    [InlineData(false, true, false, 1)]
    [InlineData(false, false, false, 0)]
    [InlineData(true, false, true, 1)]
    [InlineData(true, false, false, 0)]
    public async Task WebsiteDialog_StartsTheSite_AfterTheFrameworkDialog(bool edit, bool autoStart, bool wasRunning, int starts)
    {
        // The save could not start it without its framework; nothing else starts it once the framework is installed. Same
        // rule as the server's after a save: enabled, and running before the edit or started automatically
        _hostingService.Setup(service => service.StartWebsiteAsync(It.IsAny<Guid>(), It.IsAny<ISiteAccountService>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.CreateSuccess());

        var (cut, id) = await SaveThroughTheFrameworkDialogAsync(edit, autoStart, wasRunning);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindComponents<WebSiteConfigurationDialog>()));
        _hostingService.Verify(service => service.StartWebsiteAsync(id, It.IsAny<ISiteAccountService>(), It.IsAny<CancellationToken>()), Times.Exactly(starts));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WebsiteDialog_SaysWhy_WhenTheSiteStillCannotStart(bool unanswered)
    {
        // Closing the releases dialog without installing leaves the framework missing: the site stays stopped, and says so.
        // An unanswered request says the start failed, not the save: the site is saved
        const string refusal = "The framework is still missing";
        var start = _hostingService.Setup(service => service.StartWebsiteAsync(It.IsAny<Guid>(), It.IsAny<ISiteAccountService>(), It.IsAny<CancellationToken>()));

        if (unanswered)
        {
            start.ThrowsAsync(new HttpRequestException());
        }
        else
        {
            start.ReturnsAsync(ApiResult.CreateFailure(refusal));
        }

        var expected = unanswered ? _localizer[LK.Error.FailedToStartWebsite] : refusal;

        var (cut, _) = await SaveThroughTheFrameworkDialogAsync(edit: false, autoStart: true, wasRunning: false);

        cut.WaitForAssertion(() => Assert.Contains(expected, WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal));
        Assert.False(cut.FindComponent<WebSiteConfigurationDialog>().Instance.IsWorking);
    }

    /// <summary>
    /// Saves a site whose framework is missing, accepts the installation offer and closes the releases dialog.
    /// </summary>
    async Task<(IRenderedComponent<FluentDialogProvider> Cut, Guid Id)> SaveThroughTheFrameworkDialogAsync(bool edit, bool autoStart, bool wasRunning)
    {
        var id = Guid.NewGuid();
        var saved = new WebSiteInstance(new WebSiteConfiguration { Id = id, Name = SiteName, AutoStart = autoStart }) { RequiredFramework = MissingChannel };
        _hostingService.Setup(service => service.AddWebsiteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<SavedWebSite>.CreateSuccess(new(saved, RuntimeWarning.FrameworkMissing)));
        _hostingService.Setup(service => service.UpdateWebsiteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<SavedWebSite>.CreateSuccess(new(saved, RuntimeWarning.FrameworkMissing)));
        var site = new WebSiteInstance(new WebSiteConfiguration
        {
            Id = edit ? id : Guid.Empty,
            Name = SiteName,
            ApplicationPath = "/web/site/App.dll",
            ApplicationRealPath = "/volume1/web/site/App.dll",
            InternalPort = 18110,
            HostName = "site.example",
            AutoStart = autoStart
        })
        { IsRunning = wasRunning };
        var cut = _ctx.Render<FluentDialogProvider>();
        var dialogService = _ctx.Services.GetRequiredService<IDialogService>();

        await cut.InvokeAsync(() => { _ = dialogService.ShowDialogAsync<WebSiteConfigurationDialog>(options => options.Parameters[nameof(WebSiteConfigurationDialog.Content)] = site); });
        cut.WaitForAssertion(() => cut.Find("form").Submit());
        cut.WaitForAssertion(() => cut.FindAll("fluent-button").Single(button => button.TextContent.Trim() == MessageBoxButton(MessageBoxYesKey)).Click());
        cut.WaitForAssertion(() => cut.FindComponent<AspNetReleasesDialog>().FindAll("fluent-button").Single(button => button.TextContent.Trim() == _localizer[LK.Common.Close]).Click());

        return (cut, id);
    }

    [Fact]
    public async Task ReleasesDialog_CanBeClosed_WhileItsChannelsErrorShows()
    {
        // The error box waits for its OK: the dialog behind it must not stay busy meanwhile, or its Close stays disabled
        _downloader.Setup(downloader => downloader.GetAspNetCoreChannelsAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException());
        var cut = await OpenReleasesDialogAsync();

        cut.WaitForAssertion(() =>
        {
            Assert.NotEmpty(cut.FindAll(MessageBoxTextSelector));
            Assert.False(ReleasesDialogClose(cut).HasAttribute("disabled"));
        });
    }

    [Fact]
    public async Task ReleasesDialog_CanBeClosed_WhileItsReleasesErrorShows()
    {
        // The releases' load ends its working state before its own error box as well
        _downloader.Setup(downloader => downloader.GetAspNetCoreChannelsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([AspNetCoreReleaseInfo.CreateChannel(MissingChannel, true, AspNetCoreReleaseType.LTS)]);
        _downloader.Setup(downloader => downloader.GetAspNetCoreReleasesAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException());
        var cut = await OpenReleasesDialogAsync();

        cut.WaitForAssertion(() =>
        {
            Assert.NotEmpty(cut.FindAll(MessageBoxTextSelector));
            Assert.False(ReleasesDialogClose(cut).HasAttribute("disabled"));
        });
    }

    [Fact]
    public async Task ReleasesDialog_ShowsNoChannel_AfterARefreshFails()
    {
        // The channels a first load listed must not outlive a refresh that failed, once its error box is closed
        _downloader.SetupSequence(downloader => downloader.GetAspNetCoreChannelsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([AspNetCoreReleaseInfo.CreateChannel(MissingChannel, true, AspNetCoreReleaseType.LTS)])
            .ThrowsAsync(new HttpRequestException());
        _downloader.Setup(downloader => downloader.GetAspNetCoreReleasesAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var cut = await OpenReleasesDialogAsync();
        var dialog = cut.FindComponent<AspNetReleasesDialog>();

        // The first load shows its channel: an empty list here would make the last check prove nothing
        cut.WaitForAssertion(() => Assert.NotEmpty(dialog.FindAll("fluent-option")));
        dialog.FindAll("fluent-button").Single(button => button.GetAttribute("title") == _localizer[LK.Common.Refresh]).Click();
        cut.WaitForAssertion(() => cut.FindAll("fluent-button").Single(button => button.TextContent.Trim() == MessageBoxButton(MessageBoxOkKey)).Click());

        cut.WaitForAssertion(() => Assert.Empty(dialog.FindAll("fluent-option")));
    }

    [Fact]
    public async Task ReleasesDialog_ShowsNoRelease_AfterARefreshFails()
    {
        // The releases of a channel the failed refresh no longer lists must go with it, its grid and its action alike
        var listed = $"{MissingChannel}.4";
        _downloader.SetupSequence(downloader => downloader.GetAspNetCoreChannelsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([AspNetCoreReleaseInfo.CreateChannel(MissingChannel, true, AspNetCoreReleaseType.LTS)])
            .ThrowsAsync(new HttpRequestException());
        _downloader.Setup(downloader => downloader.GetAspNetCoreReleasesAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new AspNetCoreReleaseInfo(listed, MissingChannel)]);
        var cut = await OpenReleasesDialogAsync();
        var dialog = cut.FindComponent<AspNetReleasesDialog>();

        // The first load shows the release: without it the last check would prove nothing
        cut.WaitForAssertion(() => Assert.Contains(listed, dialog.Markup, StringComparison.Ordinal));
        dialog.FindAll("fluent-button").Single(button => button.GetAttribute("title") == _localizer[LK.Common.Refresh]).Click();

        // Gone while the error box is open already, not once it is closed
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("fluent-button"), button => button.TextContent.Trim() == MessageBoxButton(MessageBoxOkKey)));
        Assert.DoesNotContain(listed, dialog.Markup, StringComparison.Ordinal);
        cut.FindAll("fluent-button").Single(button => button.TextContent.Trim() == MessageBoxButton(MessageBoxOkKey)).Click();

        cut.WaitForAssertion(() => Assert.DoesNotContain(listed, dialog.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReleasesDialog_KeepsItsCells_WhenAReleaseIsClicked()
    {
        // The grid rendered for the click and again for the dialog that shows the selection: FluentDataGrid then made every
        // cell anew, and the browser took the list back to its top. Its header's cells are the ones that are components
        _downloader.Setup(downloader => downloader.GetAspNetCoreChannelsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([AspNetCoreReleaseInfo.CreateChannel(MissingChannel, false, AspNetCoreReleaseType.STS)]);
        _downloader.Setup(downloader => downloader.GetAspNetCoreReleasesAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? channel, CancellationToken _) => [new($"{channel}.4", channel!), new($"{channel}.3", channel!)]);
        var cut = await OpenReleasesDialogAsync();
        var dialog = cut.FindComponent<AspNetReleasesDialog>();
        cut.WaitForAssertion(() => Assert.Contains($"{MissingChannel}.3", dialog.Markup, StringComparison.Ordinal));
        var before = Cells();

        dialog.FindAll("tr").Single(row => row.TextContent.Contains($"{MissingChannel}.3", StringComparison.Ordinal)).Click();

        cut.WaitForAssertion(() => Assert.Contains($"{MissingChannel}.3", dialog.Find("tr.selected-row").TextContent, StringComparison.Ordinal));
        Assert.NotEmpty(before);
        Assert.Equal(before, Cells());

        List<FluentDataGridCell<AspNetRelease>> Cells() => [.. dialog.FindComponents<FluentDataGridCell<AspNetRelease>>().Select(cell => cell.Instance)];
    }

    [Fact]
    public async Task ReleasesDialog_KeepsItsChannelAndItsRelease_WhenItsListsAreReadAgain()
    {
        // As after an installation: the lists come back as new objects. The channel showed empty, on another one's releases
        // when the dialog had opened on it, and nothing told which release had just been installed
        const string chosen = "10.0";
        _downloader.Setup(downloader => downloader.GetAspNetCoreChannelsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => [AspNetCoreReleaseInfo.CreateChannel(MissingChannel, false, AspNetCoreReleaseType.STS), AspNetCoreReleaseInfo.CreateChannel(chosen, true, AspNetCoreReleaseType.LTS)]);
        _downloader.Setup(downloader => downloader.GetAspNetCoreReleasesAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string? channel, CancellationToken _) => [new($"{channel}.4", channel!), new($"{channel}.3", channel!)]);
        var cut = await OpenReleasesDialogAsync();
        var dialog = cut.FindComponent<AspNetReleasesDialog>();
        var channels = dialog.FindComponent<FluentSelect<AspNetCoreReleaseInfo, AspNetCoreReleaseInfo>>();
        cut.WaitForAssertion(() => Assert.Contains($"{MissingChannel}.3", dialog.Markup, StringComparison.Ordinal));
        await cut.InvokeAsync(() => channels.Instance.ValueChanged.InvokeAsync(channels.Instance.Items!.Single(channel => channel.ProductVersion == chosen)));
        cut.WaitForAssertion(() => dialog.FindAll("tr").Single(row => row.TextContent.Contains($"{chosen}.3", StringComparison.Ordinal)).Click());
        var before = channels.Instance.Items;
        var rows = Rows();

        dialog.FindAll("fluent-button").Single(button => button.GetAttribute("title") == _localizer[LK.Common.Refresh]).Click();

        cut.WaitForAssertion(() =>
        {
            Assert.NotSame(before, channels.Instance.Items);
            Assert.Equal(chosen, channels.Instance.Value?.ProductVersion);
            Assert.Contains(channels.Instance.Value, channels.Instance.Items!);
            Assert.Contains($"{chosen}.3", dialog.Find("tr.selected-row").TextContent, StringComparison.Ordinal);
            Assert.Contains(dialog.FindAll("fluent-button"), button => button.TextContent.Trim() == _localizer[LK.AspNetReleases.InstallVersion, $"{chosen}.3"]);
        });

        // The rows too, or the browser takes the list back to its top, away from the release
        Assert.Equal(rows, Rows());

        List<FluentDataGridRow<AspNetRelease>> Rows() => [.. dialog.FindComponents<FluentDataGridRow<AspNetRelease>>().Select(row => row.Instance)];
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReleasesDialog_UninstallingAChannelsLastRelease_NamesTheSitesThatNeedIt(bool anotherReleaseInstalled)
    {
        // The only 9.0 removed under a 9.0 site broke it at its next start, after a question that said nothing of it
        const string otherSite = "beta-site";
        var installed = $"{MissingChannel}.4";
        var work = Directory.CreateTempSubdirectory("adwh-releases-").FullName;

        try
        {
            var aspNetCore = Path.Combine(work, "runtimes", RuntimeService.SharedFrameworksFolder, RuntimeService.AspNetCoreFrameworkName);
            Directory.CreateDirectory(Path.Combine(aspNetCore, installed));

            if (anotherReleaseInstalled)
            {
                Directory.CreateDirectory(Path.Combine(aspNetCore, $"{MissingChannel}.3"));
            }

            await using var ctx = new BunitContext();
            AddServices(ctx);
            ctx.Services.AddSingleton(new RuntimeService(NullLogger<RuntimeService>.Instance, new Localizer(), new ConfigurationBuilder().Build(), _downloader.Object)
            {
                ApplicationDirectory = Path.Combine(work, "app")
            });
            _downloader.Setup(downloader => downloader.GetAspNetCoreChannelsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync([AspNetCoreReleaseInfo.CreateChannel(MissingChannel, true, AspNetCoreReleaseType.LTS)]);
            _downloader.Setup(downloader => downloader.GetAspNetCoreReleasesAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([new AspNetCoreReleaseInfo(installed, MissingChannel)]);
            _hostingService.Setup(service => service.GetAllWebsitesAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(ApiResult<List<WebSiteInstance>>.CreateSuccess(
                [
                    new(new WebSiteConfiguration { Name = SiteName }) { RequiredFramework = MissingChannel },
                    new(new WebSiteConfiguration { Name = otherSite }) { RequiredFramework = "8.0" }
                ]));
            var cut = ctx.Render<FluentDialogProvider>();

            await cut.InvokeAsync(() => { _ = ctx.Services.GetRequiredService<IDialogService>().ShowDialogAsync<AspNetReleasesDialog>(options => options.Parameters[nameof(AspNetReleasesDialog.Content)] = MissingChannel); });
            cut.WaitForAssertion(() => cut.FindComponent<AspNetReleasesDialog>().FindAll("tr").Single(row => row.TextContent.Contains(installed, StringComparison.Ordinal)).Click());
            cut.WaitForAssertion(() => cut.FindComponent<AspNetReleasesDialog>().FindAll("fluent-button").Single(button => button.TextContent.Trim() == _localizer[LK.AspNetReleases.UninstallVersion, installed]).Click());

            var question = _localizer[LK.AspNetReleases.UninstallConfirmation, installed];
            var expected = anotherReleaseInstalled ? question : $"{_localizer[LK.AspNetReleases.UninstallSitesNeedChannel, MissingChannel, SiteName]} {question}";
            cut.WaitForAssertion(() => Assert.Equal(expected, cut.Find(MessageBoxTextSelector).TextContent.Trim()));
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    async Task<IRenderedComponent<FluentDialogProvider>> OpenReleasesDialogAsync()
    {
        var cut = _ctx.Render<FluentDialogProvider>();
        var dialogService = _ctx.Services.GetRequiredService<IDialogService>();

        await cut.InvokeAsync(() => { _ = dialogService.ShowDialogAsync<AspNetReleasesDialog>(options => options.Parameters[nameof(AspNetReleasesDialog.Content)] = MissingChannel); });

        return cut;
    }

    IElement ReleasesDialogClose(IRenderedComponent<FluentDialogProvider> cut)
        => cut.FindComponent<AspNetReleasesDialog>().FindAll("fluent-button").Single(button => button.TextContent.Trim() == _localizer[LK.Common.Close]);

    [Fact]
    public async Task DotnetVersionsDialog_ListsTheInstalledFrameworks_EachWithItsIcon()
    {
        await WithRuntimesAsync(["Microsoft.NETCore.App/10.0.1", "Microsoft.AspNetCore.App/10.0.1", "Microsoft.AspNetCore.App/9.0.5"], async ctx =>
        {
            var cut = await OpenDotnetVersionsDialogAsync(ctx);

            cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindComponents<FluentCard>()));
            var dialog = cut.FindComponent<DotnetVersionsDialog>();

            // One row per framework, in the listing's order: its icon, then its type and version
            Assert.Equal(
                [$"{DotNetFrameworkTypes.Runtime}: 10.0.1", $"{DotNetFrameworkTypes.AspNetCore}: 10.0.1", $"{DotNetFrameworkTypes.AspNetCore}: 9.0.5"],
                dialog.FindAll(".fluent-card .fluent-stack-horizontal").Select(row => String.Join(' ', row.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))));
            Assert.Equal(["Play", "Globe", "Globe"], dialog.FindComponents<FluentIcon<Icon>>().Select(icon => icon.Instance.Value.Name));
        });
    }

    [Fact]
    public async Task DotnetVersionsDialog_WithNoRuntimeInstalled_SaysSo()
    {
        await WithRuntimesAsync([], async ctx =>
        {
            var cut = await OpenDotnetVersionsDialogAsync(ctx);

            cut.WaitForAssertion(() => Assert.Contains(_localizer[LK.DotnetVersions.NotFound], cut.FindComponent<DotnetVersionsDialog>().Markup, StringComparison.Ordinal));
            Assert.Empty(cut.FindComponents<FluentCard>());
        });
    }

    /// <summary>
    /// Runs <paramref name="test"/> in a context whose runtimes folder holds the <c>framework/version</c> folders given.
    /// </summary>
    async Task WithRuntimesAsync(string[] installed, Func<BunitContext, Task> test)
    {
        var work = Directory.CreateTempSubdirectory("adwh-versions-").FullName;

        try
        {
            foreach (var framework in installed)
            {
                Directory.CreateDirectory(Path.Combine(work, "runtimes", RuntimeService.SharedFrameworksFolder, framework));
            }

            await using var ctx = new BunitContext();
            AddServices(ctx);
            ctx.Services.AddSingleton(new RuntimeService(NullLogger<RuntimeService>.Instance, new Localizer(), new ConfigurationBuilder().Build(), _downloader.Object)
            {
                ApplicationDirectory = Path.Combine(work, "app")
            });

            await test(ctx);
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
    }

    static async Task<IRenderedComponent<FluentDialogProvider>> OpenDotnetVersionsDialogAsync(BunitContext ctx)
    {
        var cut = ctx.Render<FluentDialogProvider>();

        await cut.InvokeAsync(() => { _ = ctx.Services.GetRequiredService<IDialogService>().ShowDialogAsync<DotnetVersionsDialog>(options => { }); });

        return cut;
    }

    [Theory]
    [InlineData(null, LK.WebsiteConfig.RuntimeUndetectable)]
    // The reason a start gave says more than the doubt about its runtime
    [InlineData("no keeper", LK.WebsiteConfig.SavedNotStarted)]
    public async Task WebsiteDialog_Warns_WhenTheRuntimeCannotBeDetected_OrTheSiteDidNotStart(string? startFailure, string expected)
    {
        // Saved, but not running, or with nothing to check its runtime before a start: said once, instead of closing without a word
        var saved = new WebSiteInstance(new WebSiteConfiguration { Id = Guid.NewGuid(), Name = SiteName });
        _hostingService.Setup(service => service.AddWebsiteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<SavedWebSite>.CreateSuccess(new(saved, RuntimeWarning.DetectionFailed, startFailure)));
        var site = new WebSiteInstance(new WebSiteConfiguration
        {
            Name = SiteName,
            ApplicationPath = "/web/site/App.dll",
            ApplicationRealPath = "/volume1/web/site/App.dll",
            InternalPort = 18110,
            HostName = "site.example"
        });
        var cut = _ctx.Render<FluentDialogProvider>();
        var dialogService = _ctx.Services.GetRequiredService<IDialogService>();

        await cut.InvokeAsync(() => { _ = dialogService.ShowDialogAsync<WebSiteConfigurationDialog>(options => options.Parameters[nameof(WebSiteConfigurationDialog.Content)] = site); });
        cut.WaitForAssertion(() => cut.Find("form").Submit());

        cut.WaitForAssertion(() => Assert.Contains(_localizer[expected, startFailure ?? String.Empty], WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal));
        Assert.False(cut.FindComponent<WebSiteConfigurationDialog>().Instance.IsWorking);
        _hostingService.Verify(service => service.StartWebsiteAsync(It.IsAny<Guid>(), It.IsAny<ISiteAccountService>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task WebsiteDialog_Cancelled_LeavesTheSiteAsItWas()
    {
        // The dialog must not edit the list's own object: an abandoned host name would go out with the next save
        var site = new WebSiteInstance(new WebSiteConfiguration { Id = Guid.NewGuid(), Name = SiteName, HostName = "before.example" });
        var cut = _ctx.Render<FluentDialogProvider>();
        var dialogService = _ctx.Services.GetRequiredService<IDialogService>();

        await cut.InvokeAsync(() => { _ = dialogService.ShowDialogAsync<WebSiteConfigurationDialog>(options => options.Parameters[nameof(WebSiteConfigurationDialog.Content)] = site); });
        cut.WaitForAssertion(() => cut.FindAll("fluent-text-input").Single(input => input.GetAttribute("value") == "before.example").Input("abandoned.example"));
        cut.FindAll("fluent-button").Single(button => button.TextContent.Trim() == _localizer[LK.Common.Cancel]).Click();

        Assert.Equal("before.example", site.Configuration.HostName);
    }

    [Fact]
    public async Task Home_EditsTheSiteAsReloaded()
    {
        // The selection must not keep the previous list's object, or Edit after a reload opens the site as it was before
        var id = Guid.NewGuid();
        WebSiteInstance Site(string hostName) => new(new WebSiteConfiguration { Id = id, Name = SiteName, HostName = hostName });
        _hostingService.SetupSequence(service => service.GetAllWebsitesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<WebSiteInstance>>.CreateSuccess([Site("before.example")]))
            .ReturnsAsync(ApiResult<List<WebSiteInstance>>.CreateSuccess([Site("after.example")]));
        var provider = _ctx.Render<FluentDialogProvider>();
        var home = _ctx.Render<Home>();

        home.WaitForAssertion(() => Assert.Contains(SiteName, home.Markup, StringComparison.Ordinal));
        await home.InvokeAsync(() => home.FindAll("tr").Single(row => row.TextContent.Contains(SiteName, StringComparison.Ordinal)).Click());
        home.Find($"fluent-button[aria-label='{_localizer[LK.Common.Refresh]}']").Click();
        home.WaitForAssertion(() => _hostingService.Verify(service => service.GetAllWebsitesAsync(It.IsAny<CancellationToken>()), Times.Exactly(2)));
        home.FindAll("fluent-button").Single(button => button.TextContent.Contains(_localizer[LK.Home.EditButton], StringComparison.Ordinal)).Click();

        provider.WaitForAssertion(() => Assert.Contains("after.example", provider.Markup, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Home_AfterAFailedReload_HasNothingToEdit()
    {
        // A failed reload must still update the selection, or Edit stays on the site as it was before
        _hostingService.SetupSequence(service => service.GetAllWebsitesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<WebSiteInstance>>.CreateSuccess([new(new WebSiteConfiguration { Id = Guid.NewGuid(), Name = SiteName })]))
            .ReturnsAsync(ApiResult<List<WebSiteInstance>>.CreateFailure(SiteName));
        CaptureToasts();
        var home = _ctx.Render<Home>();

        home.WaitForAssertion(() => Assert.Contains(SiteName, home.Markup, StringComparison.Ordinal));
        await home.InvokeAsync(() => home.FindAll("tr").Single(row => row.TextContent.Contains(SiteName, StringComparison.Ordinal)).Click());
        home.Find($"fluent-button[aria-label='{_localizer[LK.Common.Refresh]}']").Click();

        home.WaitForAssertion(() => Assert.True(home.FindAll("fluent-button").Single(button => button.TextContent.Contains(_localizer[LK.Home.EditButton], StringComparison.Ordinal)).HasAttribute("disabled")));
    }

    [Fact]
    public async Task Home_ADeletion_ShowsItsStep_ThenTheSiteAsItIsNowWhenRefused()
    {
        // The deletion stops the site before DSM or the site's own processes make it fail: it went on showing as running
        var id = Guid.NewGuid();
        _hostingService.Setup(service => service.GetAllWebsitesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<List<WebSiteInstance>>.CreateSuccess([new(new WebSiteConfiguration { Id = id, Name = SiteName })]));
        TaskCompletionSource<ApiResult> deleting = new();
        IProgress<string>? progress = null;
        _hostingService.Setup(service => service.RemoveWebsiteAsync(id, It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, IReverseProxyManagerService _, ISiteAccountService _, IProgress<string>? told, CancellationToken _) => progress = told)
            .Returns(deleting.Task);
        CaptureToasts();
        var provider = _ctx.Render<FluentDialogProvider>();
        var home = _ctx.Render<Home>();

        home.WaitForAssertion(() => Assert.Contains(SiteName, home.Markup, StringComparison.Ordinal));
        await home.InvokeAsync(() => home.FindAll("tr").Single(row => row.TextContent.Contains(SiteName, StringComparison.Ordinal)).Click());
        home.FindAll("fluent-button").Single(button => button.TextContent.Contains(_localizer[LK.Common.Delete], StringComparison.Ordinal)).Click();
        provider.WaitForAssertion(() => Assert.NotEmpty(provider.FindAll("fluent-button")));
        provider.FindAll("fluent-button").Single(button => button.TextContent.Trim() == MessageBoxButton(MessageBoxYesKey)).Click();
        home.WaitForAssertion(() => Assert.NotNull(progress));
        progress!.Report("the rule");
        home.WaitForAssertion(() => Assert.Equal("the rule", home.FindComponent<LoadingOverlay>().Instance.WorkingState.Message));
        deleting.SetResult(ApiResult.CreateFailure(SiteName));

        home.WaitForAssertion(() => _hostingService.Verify(service => service.GetAllWebsitesAsync(It.IsAny<CancellationToken>()), Times.Exactly(2)));
    }

    static string MessageBoxButton(string key)
        => Localizer.SharedResource.GetString(FluentUILocalizer.FluentUIResourcePrefix + key, CultureInfo.CurrentUICulture)!;

    [Fact]
    public async Task WebsiteDialog_ShowsTheStepUnderWay_WhileItSaves()
    {
        // DSM can take a quarter of a minute over one: the same words all along read as frozen
        TaskCompletionSource<ApiResult<SavedWebSite>> saving = new();
        IProgress<string>? progress = null;
        _hostingService.Setup(service => service.AddWebsiteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>()))
            .Callback((WebSiteConfiguration _, IReverseProxyManagerService _, ISiteAccountService _, IProgress<string>? told, CancellationToken _) => progress = told)
            .Returns(saving.Task);
        var cut = await OpenWebsiteDialogAsync(ValidSite());
        cut.WaitForAssertion(() => cut.Find("form").Submit());
        var overlay = cut.FindComponent<WebSiteConfigurationDialog>().FindComponent<LoadingOverlay>();
        cut.WaitForAssertion(() => Assert.Equal(_localizer[LK.Loading.CreatingWebsite, SiteName], overlay.Instance.WorkingState.Message));

        progress!.Report("the rule");

        cut.WaitForAssertion(() => Assert.Equal("the rule", overlay.Instance.WorkingState.Message));
        Assert.True(overlay.Instance.WorkingState.IsWorking);
        saving.SetResult(ApiResult<SavedWebSite>.CreateFailure("over"));
        cut.WaitForAssertion(() => Assert.False(overlay.Instance.WorkingState.IsWorking));
    }

    [Fact]
    public async Task WebsiteDialog_ShowsWhyTheSitesAccountCouldNotBeMade()
    {
        var refusal = _localizer[LK.Error.SiteFolderUnsuitable, "/web/App.dll"];
        _hostingService.Setup(service => service.AddWebsiteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<SavedWebSite>.CreateFailure(refusal));
        var cut = await OpenWebsiteDialogAsync(ValidSite());

        cut.WaitForAssertion(() => cut.Find("form").Submit());

        cut.WaitForAssertion(() => Assert.Contains(refusal, WebUtility.HtmlDecode(cut.Markup), StringComparison.Ordinal));
        Assert.False(cut.FindComponent<WebSiteConfigurationDialog>().Instance.IsWorking);
    }

    [Fact]
    public async Task WebsiteDialog_OpensWithoutLoadingAMaskScript()
    {
        var cut = _ctx.Render<FluentDialogProvider>();
        var dialogService = _ctx.Services.GetRequiredService<IDialogService>();

        Task<DialogResult>? shown = null;
        await cut.InvokeAsync(() => { shown = dialogService.ShowDialogAsync<WebSiteConfigurationDialog>(options => options.Parameters[nameof(WebSiteConfigurationDialog.Content)] = new WebSiteInstance()); });

        Assert.False(shown!.IsFaulted, shown.Exception?.ToString());
        cut.WaitForAssertion(() => Assert.Contains(_localizer[LK.WebsiteConfig.ShutdownTimeoutLabel], cut.Markup, StringComparison.Ordinal));
        Assert.DoesNotContain(_ctx.JSInterop.Invocations, invocation => invocation.Identifier.Contains(CdnBackedMaskInterop, StringComparison.Ordinal));
    }

    #region Website dialog, ergonomics

    static WebSiteInstance ValidSite(Guid? id = null) => new(new WebSiteConfiguration
    {
        Id = id ?? Guid.Empty,
        Name = SiteName,
        ApplicationPath = "/web/site/App.dll",
        ApplicationRealPath = "/volume1/web/site/App.dll",
        HostName = "site.example"
    });

    async Task<IRenderedComponent<FluentDialogProvider>> OpenWebsiteDialogAsync(WebSiteInstance site)
    {
        var cut = _ctx.Render<FluentDialogProvider>();
        var dialogService = _ctx.Services.GetRequiredService<IDialogService>();

        await cut.InvokeAsync(() => { _ = dialogService.ShowDialogAsync<WebSiteConfigurationDialog>(options => options.Parameters[nameof(WebSiteConfigurationDialog.Content)] = site); });
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindComponents<WebSiteConfigurationDialog>()));

        return cut;
    }

    static string Decoded(IRenderedComponent<FluentDialogProvider> cut) => WebUtility.HtmlDecode(cut.Markup);

    [Fact]
    public async Task WebsiteDialog_AnErrorShown_GoesOnceTheFieldIsRight()
    {
        // Shown after a submit, it stayed until the next one, even under a name typed since
        var cut = await OpenWebsiteDialogAsync(new WebSiteInstance());
        var required = _localizer[LK.WebSiteConfiguration.NameRequired];

        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains(required, Decoded(cut), StringComparison.Ordinal));

        cut.FindAll("fluent-text-input")[NameField].Input(SiteName);

        cut.WaitForAssertion(() => Assert.DoesNotContain(required, Decoded(cut), StringComparison.Ordinal));
    }

    [Fact]
    public async Task WebsiteDialog_ShowsOneMessagePerField()
    {
        // An empty name also failed the length rule: two messages for one mistake
        var cut = await OpenWebsiteDialogAsync(new WebSiteInstance());

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains(_localizer[LK.WebSiteConfiguration.NameRequired], Decoded(cut), StringComparison.Ordinal));
        Assert.DoesNotContain(_localizer[LK.WebSiteConfiguration.NameLength], Decoded(cut), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WebsiteDialog_TheApplicationPath_IsChosenThroughALabelledButton()
    {
        // A typed path has no real path behind it and was refused on saving; the icon-only button had no accessible name
        var cut = await OpenWebsiteDialogAsync(new WebSiteInstance());

        Assert.True(cut.FindAll("fluent-text-input")[PathField].HasAttribute("readonly"));
        Assert.Equal(_localizer[LK.WebsiteConfig.AppPathLabel], cut.FindAll("fluent-text-input")[PathField].GetAttribute("aria-label"));
        Assert.Contains(cut.FindAll("fluent-button"), button => button.TextContent.Trim() == _localizer[LK.WebsiteConfig.BrowseButton]);
    }

    [Theory]
    [InlineData(Askyl.Dsm.WebHosting.Ui.Constants.Network.ProtocolType.HTTP, true)]
    [InlineData(Askyl.Dsm.WebHosting.Ui.Constants.Network.ProtocolType.HTTPS, false)]
    public async Task WebsiteDialog_GreysOutTheOptionsThatCannotApply(Askyl.Dsm.WebHosting.Ui.Constants.Network.ProtocolType protocol, bool enabled)
    {
        // HSTS means nothing over HTTP, and a disabled site never starts automatically; crossed cases tell the two apart
        var site = ValidSite();
        site.Configuration.Protocol = protocol;
        site.Configuration.IsEnabled = enabled;

        var cut = await OpenWebsiteDialogAsync(site);
        var checkboxes = cut.FindAll("fluent-checkbox");

        Assert.False(checkboxes[0].HasAttribute("disabled"));
        Assert.Equal(!enabled, checkboxes[1].HasAttribute("disabled"));
        Assert.Equal(protocol == Askyl.Dsm.WebHosting.Ui.Constants.Network.ProtocolType.HTTP, checkboxes[2].HasAttribute("disabled"));
    }

    [Fact]
    public async Task WebsiteDialog_HstsShowsUntickedOverHttp_AndComesBackWithHttps()
    {
        var cut = await OpenWebsiteDialogAsync(ValidSite());
        var select = cut.FindComponent<FluentSelect<string, string>>();
        bool HstsTicked() => cut.FindComponents<FluentCheckbox>()[2].Instance.Value;

        Assert.True(HstsTicked());

        await cut.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync(((int)Askyl.Dsm.WebHosting.Ui.Constants.Network.ProtocolType.HTTP).ToString()));
        cut.WaitForAssertion(() => Assert.False(HstsTicked()));

        await cut.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync(((int)Askyl.Dsm.WebHosting.Ui.Constants.Network.ProtocolType.HTTPS).ToString()));
        cut.WaitForAssertion(() => Assert.True(HstsTicked()));
    }

    [Fact]
    public async Task WebsiteDialog_OffersDsmsCertificates_OverHttpsOnly()
    {
        SetupCertificates(ImportedCertificate.Id);
        var cut = await OpenWebsiteDialogAsync(ValidSite());

        cut.WaitForAssertion(() => Assert.False(CertificateSelect(cut).Instance.Disabled));
        Assert.Equal(ImportedCertificate.Id, CertificateSelect(cut).Instance.Value);
        Assert.Equal(
            [
                _localizer[LK.WebsiteConfig.CertificateExpires, _localizer[LK.WebsiteConfig.CertificateDefault, DefaultCertificate.Name], DefaultCertificate.ValidTill!],
                ImportedCertificate.Name
            ],
            CertificateSelect(cut).FindAll("fluent-option").Select(option => option.TextContent.Trim()));

        // Greyed out over HTTP as HSTS is, the choice kept for a switch back
        await SwitchProtocolAsync(cut, Askyl.Dsm.WebHosting.Ui.Constants.Network.ProtocolType.HTTP);
        cut.WaitForAssertion(() => Assert.True(CertificateSelect(cut).Instance.Disabled));

        await SwitchProtocolAsync(cut, Askyl.Dsm.WebHosting.Ui.Constants.Network.ProtocolType.HTTPS);
        cut.WaitForAssertion(() => Assert.False(CertificateSelect(cut).Instance.Disabled));
        Assert.Equal(ImportedCertificate.Id, CertificateSelect(cut).Instance.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WebsiteDialog_ProposesDsmsDefaultCertificate_WithoutABinding(bool edit)
    {
        SetupCertificates(boundId: null);
        var site = ValidSite(edit ? Guid.NewGuid() : null);

        if (edit)
        {
            // Saved over HTTP: the service refuses an HTTPS site without a binding
            site.Configuration.Protocol = Askyl.Dsm.WebHosting.Ui.Constants.Network.ProtocolType.HTTP;
        }

        var cut = await OpenWebsiteDialogAsync(site);

        cut.WaitForAssertion(() => Assert.Equal(DefaultCertificate.Id, CertificateSelect(cut).Instance.Value));

        // A site not added yet has no rule to look for
        _reverseProxy.Verify(service => service.GetCertificatesAsync(edit ? site.Configuration : null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task WebsiteDialog_SaysTheCertificatesCouldNotBeRead_AndStillSaves()
    {
        _reverseProxy.Setup(service => service.GetCertificatesAsync(It.IsAny<WebSiteConfiguration?>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException());
        var cut = await OpenWebsiteDialogAsync(ValidSite());

        cut.WaitForAssertion(() => Assert.Equal(_localizer[LK.WebsiteConfig.CertificatesUnreadable], CertificateSelect(cut).Instance.Message));
        Assert.True(CertificateSelect(cut).Instance.Disabled);

        SetupSave();
        cut.WaitForAssertion(() => cut.Find("form").Submit());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindComponents<WebSiteConfigurationDialog>()));
        _reverseProxy.Verify(service => service.AssignCertificateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true, false, false, 1)]  // Another certificate chosen
    [InlineData(true, true, false, 0)]   // The bound one kept: a change made in DSM meanwhile stays
    [InlineData(false, false, false, 1)] // Another one than the default DSM gives
    [InlineData(false, true, false, 0)]  // The default kept: a rule an uninstall left keeps the certificate it has
    [InlineData(true, false, true, 0)]   // Chosen, then saved over HTTP: no certificate to assign
    public async Task WebsiteDialog_AssignsTheCertificate_OnceTheSiteIsSaved(bool bound, bool keepChoice, bool http, int assignments)
    {
        SetupCertificates(bound ? DefaultCertificate.Id : null);
        SetupSave();
        var cut = await OpenWebsiteDialogAsync(ValidSite());
        cut.WaitForAssertion(() => Assert.False(CertificateSelect(cut).Instance.Disabled));
        var chosen = keepChoice ? DefaultCertificate.Id : ImportedCertificate.Id;

        await cut.InvokeAsync(() => CertificateSelect(cut).Instance.ValueChanged.InvokeAsync(chosen));

        if (http)
        {
            await SwitchProtocolAsync(cut, Askyl.Dsm.WebHosting.Ui.Constants.Network.ProtocolType.HTTP);
        }

        cut.WaitForAssertion(() => cut.Find("form").Submit());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindComponents<WebSiteConfigurationDialog>()));
        VerifyAssigned(chosen, Times.Exactly(assignments));
    }

    [Fact]
    public async Task WebsiteDialog_SaysTheSiteIsSaved_WhenDsmDoesNotAssignTheCertificate()
    {
        SetupCertificates(DefaultCertificate.Id);
        SetupSave();
        _reverseProxy.Setup(service => service.AssignCertificateAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException());
        var cut = await OpenWebsiteDialogAsync(ValidSite());
        cut.WaitForAssertion(() => Assert.False(CertificateSelect(cut).Instance.Disabled));

        await cut.InvokeAsync(() => CertificateSelect(cut).Instance.ValueChanged.InvokeAsync(ImportedCertificate.Id));
        cut.WaitForAssertion(() => cut.Find("form").Submit());

        cut.WaitForAssertion(() => Assert.Equal(_localizer[LK.WebsiteConfig.CertificateNotAssigned], cut.Find(MessageBoxTextSelector).TextContent.Trim()));
        Assert.False(cut.FindComponent<WebSiteConfigurationDialog>().Instance.IsWorking);
    }

    static IRenderedComponent<FluentSelect<string, string>> CertificateSelect(IRenderedComponent<FluentDialogProvider> cut)
        => cut.FindComponents<FluentSelect<string, string>>()[1];

    static Task SwitchProtocolAsync(IRenderedComponent<FluentDialogProvider> cut, Askyl.Dsm.WebHosting.Ui.Constants.Network.ProtocolType protocol)
        => cut.InvokeAsync(() => cut.FindComponent<FluentSelect<string, string>>().Instance.ValueChanged.InvokeAsync(((int)protocol).ToString()));

    void SetupCertificates(string? boundId)
        => _reverseProxy.Setup(service => service.GetCertificatesAsync(It.IsAny<WebSiteConfiguration?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SiteCertificates([DefaultCertificate, ImportedCertificate], boundId));

    void SetupSave()
    {
        var saved = ApiResult<SavedWebSite>.CreateSuccess(new(new WebSiteInstance(), RuntimeWarning.None));
        _hostingService.Setup(service => service.AddWebsiteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>())).ReturnsAsync(saved);
        _hostingService.Setup(service => service.UpdateWebsiteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>())).ReturnsAsync(saved);
    }

    void VerifyAssigned(string certificateId, Times times)
        => _reverseProxy.Verify(service => service.AssignCertificateAsync(It.IsAny<WebSiteConfiguration>(), certificateId, It.IsAny<CancellationToken>()), times);

    [Fact]
    public async Task WebsiteDialog_ValidatesAFieldWhenItIsLeft_NotWhileTyping()
    {
        // Before any submit, a new error waits for the field to be left
        var cut = await OpenWebsiteDialogAsync(new WebSiteInstance());
        var invalid = _localizer[LK.WebSiteConfiguration.InvalidHostName];
        var host = cut.FindAll("fluent-text-input")[HostField];

        host.Input("bl_og");
        Assert.DoesNotContain(invalid, Decoded(cut), StringComparison.Ordinal);

        cut.FindAll("fluent-text-input")[HostField].Change("bl_og");
        cut.WaitForAssertion(() => Assert.Contains(invalid, Decoded(cut), StringComparison.Ordinal));
    }

    [Fact]
    public async Task WebsiteDialog_ANameClearedAndLeft_SaysItIsRequired()
    {
        // A browser fires change only when the value differs from the one on focus: an untouched field stays quiet
        var cut = await OpenWebsiteDialogAsync(ValidSite());
        var required = _localizer[LK.WebSiteConfiguration.NameRequired];

        cut.FindAll("fluent-text-input")[NameField].Input(String.Empty);
        Assert.DoesNotContain(required, Decoded(cut), StringComparison.Ordinal);

        cut.FindAll("fluent-text-input")[NameField].Change(String.Empty);
        cut.WaitForAssertion(() => Assert.Contains(required, Decoded(cut), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(WebSiteConstants.DefaultPublicPort, WebSiteConfigurationDialog.DefaultHttpPublicPort)]
    [InlineData(8443, 8443)]
    public async Task WebsiteDialog_SwitchingToHttp_MovesOnlyTheDefaultPort(int before, int after)
    {
        var site = ValidSite();
        site.Configuration.PublicPort = before;
        var cut = await OpenWebsiteDialogAsync(site);
        var select = cut.FindComponent<FluentSelect<string, string>>();

        await cut.InvokeAsync(() => select.Instance.ValueChanged.InvokeAsync(((int)Askyl.Dsm.WebHosting.Ui.Constants.Network.ProtocolType.HTTP).ToString()));

        cut.WaitForAssertion(() => Assert.Equal(after.ToString(CultureInfo.InvariantCulture), cut.FindAll("fluent-text-input")[PublicPortField].GetAttribute("value")));
    }

    [Fact]
    public async Task WebsiteDialog_AnotherSitesAddress_IsSaidUnderTheHostName_UntilItChanges()
    {
        const string taken = "Site 'beta' has the same address";
        _hostingService.Setup(service => service.AddWebsiteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<SavedWebSite>.CreateFailure(taken, ApiErrorCode.AddressInUse));
        var cut = await OpenWebsiteDialogAsync(ValidSite());

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains(taken, Decoded(cut), StringComparison.Ordinal));
        Assert.Empty(cut.FindAll(MessageBoxTextSelector));

        cut.FindAll("fluent-text-input")[HostField].Input("other.example");

        cut.WaitForAssertion(() => Assert.DoesNotContain(taken, Decoded(cut), StringComparison.Ordinal));
    }

    [Fact]
    public async Task WebsiteDialog_AnotherSitesName_IsSaidUnderTheName_UntilItChanges()
    {
        var taken = _localizer[LK.Error.SiteNameInUse];
        _hostingService.Setup(service => service.AddWebsiteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<SavedWebSite>.CreateFailure(taken, ApiErrorCode.NameInUse));
        var cut = await OpenWebsiteDialogAsync(ValidSite());
        var editContext = cut.FindComponent<EditForm>().Instance.EditContext!;
        var nameField = editContext.Field(nameof(WebSiteConfiguration.Name));

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal([taken], editContext.GetValidationMessages(nameField)));
        Assert.Contains(taken, Decoded(cut), StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(MessageBoxTextSelector));

        // A host name changed and left keeps it: only the name was judged
        cut.FindAll("fluent-text-input")[HostField].Change("other.example");
        Assert.Contains(taken, Decoded(cut), StringComparison.Ordinal);

        cut.FindAll("fluent-text-input")[NameField].Input("Other site");

        cut.WaitForAssertion(() => Assert.DoesNotContain(taken, Decoded(cut), StringComparison.Ordinal));
    }

    [Fact]
    public async Task WebsiteDialog_AnotherSitesAddress_GoesOnceAChangedPortIsLeft()
    {
        const string taken = "Site 'beta' has the same address";
        _hostingService.Setup(service => service.AddWebsiteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<SavedWebSite>.CreateFailure(taken, ApiErrorCode.AddressInUse));
        var cut = await OpenWebsiteDialogAsync(ValidSite());

        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains(taken, Decoded(cut), StringComparison.Ordinal));

        cut.FindAll("fluent-text-input")[PublicPortField].Change("8443");

        cut.WaitForAssertion(() => Assert.DoesNotContain(taken, Decoded(cut), StringComparison.Ordinal));
    }

    [Fact]
    public async Task WebsiteDialog_AnotherSitesAddress_DoesNotBlockTheNextSubmit()
    {
        // The other site may be gone since: the server judges the address again, the refusal coming back if it still holds
        _hostingService.Setup(service => service.AddWebsiteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<SavedWebSite>.CreateFailure("taken", ApiErrorCode.AddressInUse));
        var cut = await OpenWebsiteDialogAsync(ValidSite());

        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Contains("taken", Decoded(cut), StringComparison.Ordinal));

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => _hostingService.Verify(service => service.AddWebsiteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>()), Times.Exactly(2)));
    }

    [Fact]
    public async Task WebsiteDialog_AServerRefusal_SaysItsReasonAlone()
    {
        // "Operation failed, see the logs" before the reason only delayed it
        const string reason = "Every port from 64001 to 64099 is taken";
        _hostingService.Setup(service => service.AddWebsiteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<SavedWebSite>.CreateFailure(reason));
        var cut = await OpenWebsiteDialogAsync(ValidSite());

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(reason, WebUtility.HtmlDecode(cut.Find(MessageBoxTextSelector).TextContent.Trim())));
    }

    [Fact]
    public async Task WebsiteDialog_EditsTheEnvironmentVariables_OnePerLine()
    {
        var site = ValidSite();
        site.Configuration.AdditionalEnvironmentVariables = new() { ["ZETA"] = "1", ["ALPHA"] = "a=b" };
        WebSiteConfiguration? saved = null;
        _hostingService.Setup(service => service.AddWebsiteAsync(It.IsAny<WebSiteConfiguration>(), It.IsAny<IReverseProxyManagerService>(), It.IsAny<ISiteAccountService>(), It.IsAny<IProgress<string>>(), It.IsAny<CancellationToken>()))
            .Callback((WebSiteConfiguration configuration, IReverseProxyManagerService _, ISiteAccountService _, IProgress<string>? _, CancellationToken _) => saved = configuration.Clone())
            .ReturnsAsync(ApiResult<SavedWebSite>.CreateSuccess(new(new WebSiteInstance(), RuntimeWarning.None)));
        var cut = await OpenWebsiteDialogAsync(site);

        // Shown in their order, each as it is written to the process
        Assert.Equal("ZETA=1\nALPHA=a=b", cut.Find(EnvironmentVariablesField).GetAttribute("value"));

        // A blank line is skipped, everything after the first '=' is the value
        cut.Find(EnvironmentVariablesField).Input("ZETA=1\n\nBETA= two words \n");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.NotNull(saved));
        Assert.Equal([new("ZETA", "1"), new("BETA", " two words ")], saved!.AdditionalEnvironmentVariables.ToList());
    }

    [Fact]
    public async Task WebsiteDialog_AVariableRefused_IsSaidUnderTheField_UntilItIsRight()
    {
        var cut = await OpenWebsiteDialogAsync(ValidSite());
        var editContext = cut.FindComponent<EditForm>().Instance.EditContext!;
        var field = editContext.Field(nameof(WebSiteConfiguration.AdditionalEnvironmentVariables));
        var required = _localizer[LK.Validation.EnvVarKeyRequired];

        // As the other fields: a new error waits for the field to be left, then follows the typing
        cut.Find(EnvironmentVariablesField).Input("=value");
        Assert.Empty(editContext.GetValidationMessages(field));

        cut.Find(EnvironmentVariablesField).Change("=value");
        cut.WaitForAssertion(() => Assert.Equal([required], editContext.GetValidationMessages(field)));
        Assert.Contains(required, Decoded(cut), StringComparison.Ordinal);

        cut.Find(EnvironmentVariablesField).Input("NAME=value");

        cut.WaitForAssertion(() => Assert.Empty(editContext.GetValidationMessages(field)));
        Assert.DoesNotContain(required, Decoded(cut), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WebsiteDialog_ShowsTheAssignedPortAndThePublicAddress()
    {
        var site = ValidSite(Guid.NewGuid());
        site.Configuration.InternalPort = WebSiteHostingService.FirstSitePort;
        site.Configuration.PublicPort = 8443;

        var cut = await OpenWebsiteDialogAsync(site);

        Assert.Contains(_localizer[LK.WebsiteConfig.InternalPortInfo, WebSiteHostingService.FirstSitePort], Decoded(cut), StringComparison.Ordinal);
        Assert.Contains(_localizer[LK.WebsiteConfig.PublicAddressInfo, "https://site.example:8443"], Decoded(cut), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WebsiteDialog_ShowsHelpUnderTheFields()
    {
        var cut = await OpenWebsiteDialogAsync(new WebSiteInstance());

        foreach (var help in new[] { LK.WebsiteConfig.AllFieldsRequired, LK.WebsiteConfig.EnvironmentHelp, LK.WebsiteConfig.EnvironmentVariablesHelp, LK.WebsiteConfig.ShutdownTimeoutHelp, LK.WebsiteConfig.HostnameHelp, LK.WebsiteConfig.PublicPortHelp })
        {
            Assert.Contains(_localizer[help], Decoded(cut), StringComparison.Ordinal);
        }
    }

    #endregion
}

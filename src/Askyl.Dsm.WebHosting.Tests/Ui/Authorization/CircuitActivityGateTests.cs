using System.Globalization;
using System.Threading.RateLimiting;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.UI;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Tools.Network;
using Askyl.Dsm.WebHosting.Ui.Authorization;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Authorization;

public sealed class CircuitActivityGateTests : IDisposable
{
    #region Constants

    const string BaseUri = "https://nas.example/adwh/";

    // Guards a refusal that never comes: a session check left without its budget would hang the test, not fail it
    static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(15);

    #endregion

    readonly Mock<IDsmSession> _dsmSession = new();
    readonly Mock<IJSRuntime> _jsRuntime = new();
    readonly Mock<IHttpContextAccessor> _httpContextAccessor = new();
    readonly CapturingLogger<CircuitActivityGate> _logger = new();
    readonly SessionContext _sessionContext = new();
    readonly PartitionedRateLimiter<(LoginRateLimitPolicy.Window Window, string ClientAddress)> _throttles = LoginRateLimitPolicy.CreateLimiter();

    // A partitioned limiter keeps an idle-sweep timer until disposed
    public void Dispose() => _throttles.Dispose();

    CircuitActivityGate CreateGate(string page, string? culture = null)
    {
        var settings = Mock.Of<IGlobalizationSettings>(s => s.SupportedCultures == new[] { CultureInfo.GetCultureInfo("en-US"), CultureInfo.GetCultureInfo("fr-FR") } && s.SystemCulture == culture);
        var store = new SessionStore(new MemoryCache(new MemoryCacheOptions()), TimeProvider.System, new DsmApiClient(Mock.Of<IHttpClientFactory>(), FakeDsmSettings.Create(), NullLogger<DsmApiClient>.Instance), NullLogger<SessionStore>.Instance);
        var circuitCulture = new CircuitCulture(_sessionContext, store, settings, NullLogger<CircuitCulture>.Instance);

        return new(
            _sessionContext,
            circuitCulture,
            _dsmSession.Object,
            new FixedNavigationManager(BaseUri, page),
            _jsRuntime.Object,
            _httpContextAccessor.Object,
            TimeProvider.System,
            LoginRateLimitPolicy.For(_throttles, LoginRateLimitPolicy.Window.CircuitActivityLog),
            _logger);
    }

    static async Task<bool> RunAsync(CircuitActivityGate gate)
    {
        var ran = false;
        await gate.CreateInboundActivityHandler(_ => { ran = true; return Task.CompletedTask; })(null!);
        return ran;
    }

    [Fact]
    public async Task ProtectedPage_WithoutSession_NeverRunsTheActivity_AndSendsTheBrowserToLogin()
    {
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var ran = false;
        var handler = CreateGate(ApplicationConstants.HomePagePath).CreateInboundActivityHandler(_ => { ran = true; return Task.CompletedTask; });

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => handler(null!));

        Assert.False(ran);
        _jsRuntime.Verify(js => js.InvokeAsync<IJSVoidResult>(JsFunctions.LocationReplace, It.Is<object?[]>(a => (string?)a[0] == BaseUri + ApplicationConstants.LoginPagePath)), Times.Once);
    }

    [Fact]
    public async Task ProtectedPage_WhenTheSessionCheckThrows_RefusesAndSendsTheBrowserToLogin()
    {
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException());
        var ran = false;
        var handler = CreateGate(ApplicationConstants.HomePagePath).CreateInboundActivityHandler(_ => { ran = true; return Task.CompletedTask; });

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => handler(null!));

        Assert.False(ran);
        _jsRuntime.Verify(js => js.InvokeAsync<IJSVoidResult>(JsFunctions.LocationReplace, It.IsAny<object?[]>()), Times.Once);
    }

    [Fact]
    public async Task RefusedCircuits_FromOneClientAddress_AreLoggedOncePerWindow_NotOncePerCircuit()
    {
        // Anyone can open circuit after circuit on a protected page: a line per refusal let a script fill the log
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);

        for (var circuit = 0; circuit < 10; circuit++)
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RunAsync(CreateGate(ApplicationConstants.HomePagePath)));
        }

        Assert.Single(_logger.Entries, entry => entry.EventId == 2900012);
    }

    [Fact]
    public async Task ProtectedPage_AfterTheUserSignedOut_RunsNothing_WithoutRefusing()
    {
        // Signing out asks the browser to reload, and its answer to that request reaches the circuit after the session
        // is gone: still nothing runs, but it is no refusal, so neither the exception a debugger stops on nor the warning
        _sessionContext.MarkSignedOut();
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var gate = CreateGate(ApplicationConstants.HomePagePath);

        // Two activities after the sign-out, whatever they are: only the first sends the browser to login
        Assert.False(await RunAsync(gate));
        Assert.False(await RunAsync(gate));

        Assert.DoesNotContain(2900012, _logger.EventIds);
        // One request to leave, not one per activity: each answer would bring another
        _jsRuntime.Verify(js => js.InvokeAsync<IJSVoidResult>(JsFunctions.LocationReplace, It.Is<object?[]>(a => (string?)a[0] == BaseUri + ApplicationConstants.LoginPagePath)), Times.Once);
    }

    [Fact]
    public async Task EveryActivity_RunsInTheCircuitsCulture_WithoutTouchingTheProcessDefault()
    {
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var processDefault = CultureInfo.DefaultThreadCurrentUICulture;
        string? seen = null;
        var gate = CreateGate(ApplicationConstants.HomePagePath, culture: "fr-FR");

        await gate.CreateInboundActivityHandler(_ => { seen = CultureInfo.CurrentUICulture.Name; return Task.CompletedTask; })(null!);

        Assert.Equal("fr-FR", seen);
        Assert.Equal(processDefault, CultureInfo.DefaultThreadCurrentUICulture);
    }

    [Fact]
    public async Task LoginPage_WithoutSession_RunsTheActivity()
    {
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);

        Assert.True(await RunAsync(CreateGate(ApplicationConstants.LoginPagePath)));
    }

    [Fact]
    public async Task ProtectedPage_WithAValidSession_RunsTheActivity()
    {
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);

        Assert.True(await RunAsync(CreateGate(ApplicationConstants.HomePagePath)));
    }

    [Fact]
    public async Task OpeningTheCircuit_CapturesTheConnectionsSessionCookie()
    {
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = System.Net.IPAddress.Parse("192.0.2.9");
        http.Request.Headers.Cookie = $"{ApplicationConstants.SessionCookieName}=abc";
        _httpContextAccessor.Setup(a => a.HttpContext).Returns(http);

        await CreateGate(ApplicationConstants.HomePagePath).OnCircuitOpenedAsync(null!, CancellationToken.None);

        Assert.Equal("abc", _sessionContext.SessionId);
        Assert.Equal("192.0.2.9", _sessionContext.ClientAddress);
    }

    [Fact]
    public async Task OpeningTheCircuit_WithoutHttpContext_LeavesItWithoutSession()
    {
        await CreateGate(ApplicationConstants.HomePagePath).OnCircuitOpenedAsync(null!, CancellationToken.None);

        Assert.Null(_sessionContext.SessionId);
        Assert.Contains(2900013, _logger.EventIds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SessionCheck_IsDsmsAnswer(bool dsmAnswer)
    {
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(dsmAnswer);
        List<Exception> failures = [];

        Assert.Equal(dsmAnswer, await CircuitActivityGate.IsSessionValidAsync(_dsmSession.Object, TimeProvider.System, failures.Add));
        Assert.Empty(failures);
    }

    [Fact]
    public async Task SessionCheck_ThatFails_Refuses_AndReportsWhy()
    {
        var failure = new HttpRequestException("DSM restarting");
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ThrowsAsync(failure);
        List<Exception> failures = [];

        Assert.False(await CircuitActivityGate.IsSessionValidAsync(_dsmSession.Object, TimeProvider.System, failures.Add));
        Assert.Equal([failure], failures);
    }

    [Fact]
    public async Task SessionCheck_DsmNeverAnswers_RefusesOnceTheLoginBudgetRunsOut()
    {
        var time = new ManualTimeProvider();
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).Returns<CancellationToken>(async cancellationToken =>
        {
            checking.SetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return true;
        });
        List<Exception> failures = [];

        var check = CircuitActivityGate.IsSessionValidAsync(_dsmSession.Object, time, failures.Add);
        await checking.Task.WaitAsync(HangGuard);
        time.Advance(TimeSpan.FromSeconds(ApplicationConstants.DsmLoginTimeoutSeconds));

        Assert.False(await check.WaitAsync(HangGuard));
        Assert.IsAssignableFrom<OperationCanceledException>(Assert.Single(failures));
    }

    sealed class FixedNavigationManager : NavigationManager
    {
        public FixedNavigationManager(string baseUri, string page) => Initialize(baseUri, baseUri + page);
    }
}

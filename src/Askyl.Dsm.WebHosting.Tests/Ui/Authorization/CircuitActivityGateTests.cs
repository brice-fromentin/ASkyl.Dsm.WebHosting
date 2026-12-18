using System.Globalization;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.UI;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Authorization;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Authorization;

public class CircuitActivityGateTests
{
    const string BaseUri = "https://nas.example/adwh/";

    readonly Mock<IDsmSession> _dsmSession = new();
    readonly Mock<IJSRuntime> _jsRuntime = new();
    readonly Mock<IHttpContextAccessor> _httpContextAccessor = new();
    readonly RecordingLogger _logger = new();
    readonly SessionContext _sessionContext = new();
    readonly SessionContextAccessor _sessionContextAccessor = new();

    CircuitActivityGate CreateGate(string page, string? culture = null)
    {
        var settings = Mock.Of<IGlobalizationSettings>(s => s.SupportedCultures == new[] { CultureInfo.GetCultureInfo("en-US"), CultureInfo.GetCultureInfo("fr-FR") } && s.SystemCulture == culture);
        var store = new SessionStore(new MemoryCache(new MemoryCacheOptions()), TimeProvider.System);
        var circuitCulture = new CircuitCulture(_sessionContext, store, settings, Mock.Of<ILogger<ILogCultureManager>>());

        return new(_sessionContext, _sessionContextAccessor, circuitCulture, _dsmSession.Object, new FixedNavigationManager(BaseUri, page), _jsRuntime.Object, _httpContextAccessor.Object, TimeProvider.System, _logger);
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

    [Theory]
    [InlineData(ApplicationConstants.HomePagePath)]
    [InlineData(ApplicationConstants.LoginPagePath)]
    public async Task EveryActivity_RunsWithTheCircuitsSessionAmbient(string page)
    {
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        SessionContext? seen = null;

        await CreateGate(page).CreateInboundActivityHandler(_ => { seen = _sessionContextAccessor.Current; return Task.CompletedTask; })(null!);

        Assert.Same(_sessionContext, seen);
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

    sealed class RecordingLogger : ILogger<ILogDsmSession>
    {
        public List<int> EventIds { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => EventIds.Add(eventId.Id);
    }

    sealed class FixedNavigationManager : NavigationManager
    {
        public FixedNavigationManager(string baseUri, string page) => Initialize(baseUri, baseUri + page);
    }
}

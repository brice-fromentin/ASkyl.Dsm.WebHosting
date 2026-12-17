using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.UI;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Authorization;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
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
    readonly SessionContext _sessionContext = new();

    CircuitActivityGate CreateGate(string page)
        => new(_sessionContext, _dsmSession.Object, new FixedNavigationManager(BaseUri, page), _jsRuntime.Object, _httpContextAccessor.Object, Mock.Of<ILogger<ILogDsmSession>>());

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
    }

    sealed class FixedNavigationManager : NavigationManager
    {
        public FixedNavigationManager(string baseUri, string page) => Initialize(baseUri, baseUri + page);
    }
}

using System.Net;
using Askyl.Dsm.WebHosting.Ui.Authorization;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// The first access check, in HTTP before any circuit: a protected page without a valid session sends the browser to
/// the login page. DSM's validation itself is tested in DsmSessionTests; here a valid SID is pre-cached.
/// </summary>
public class AppRedirectTests(ApplicationHostFactory factory) : IClassFixture<ApplicationHostFactory>
{
    #region Constants

    // As DSM's nginx forwards a browser's request: its Host, port included, over plain HTTP, the scheme in X-Forwarded-Proto
    const string ProxiedBaseAddress = "http://nas.example.test:5001";

    static readonly string Home = $"{ApplicationConstants.ApplicationUrlSubPath}/";
    static readonly string Login = $"{ApplicationConstants.ApplicationUrlSubPath}/{ApplicationConstants.LoginPagePath}";

    // DSM's HTTPS port is rarely 443: the absolute redirect must keep the one the browser used
    static readonly string LoginAsTheBrowserSeesIt = $"https://nas.example.test:5001{Login}";

    #endregion

    async Task<HttpResponseMessage> GetAsync(string url, string? sessionId)
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false, BaseAddress = new(ProxiedBaseAddress) });
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add(ForwardedHeadersDefaults.XForwardedProtoHeaderName, Uri.UriSchemeHttps);

        if (sessionId is not null)
        {
            request.Headers.Add(HeaderNames.Cookie, $"{ApplicationConstants.SessionCookieName}={sessionId}");
        }

        return await client.SendAsync(request);
    }

    [Fact]
    public async Task ProtectedPage_WithoutCookie_RedirectsToLogin()
    {
        using var response = await GetAsync(Home, null);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(LoginAsTheBrowserSeesIt, response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task ProtectedPage_WithAnUnknownIdentifier_RedirectsToLogin()
    {
        using var response = await GetAsync(Home, "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(LoginAsTheBrowserSeesIt, response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task ProtectedPage_WithAValidSession_IsServed()
    {
        var store = factory.Services.GetRequiredService<SessionStore>();
        var sessionId = store.Redeem(store.IssueTicket(new("sid-app", "admin", null, null, null), null))!.SessionId;
        factory.Services.GetRequiredService<IMemoryCache>().Set(DsmSession.SessionValidationCacheKeyPrefix + "sid-app", true);

        using var response = await GetAsync(Home, sessionId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task LoginPage_WithoutCookie_IsServed()
    {
        using var response = await GetAsync(Login, null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task TheCircuitGate_IsRegisteredForEveryCircuit()
    {
        await using var scope = factory.Services.CreateAsyncScope();

        Assert.Contains(scope.ServiceProvider.GetServices<CircuitHandler>(), h => h is CircuitActivityGate);
    }
}

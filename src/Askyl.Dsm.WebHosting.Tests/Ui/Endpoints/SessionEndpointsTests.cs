using System.Net;
using Askyl.Dsm.WebHosting.Ui.Components;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Endpoints;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Endpoints;

public class SessionEndpointsTests(ApplicationHostFactory factory) : IClassFixture<ApplicationHostFactory>
{
    #region Constants

    static readonly string RotateUrl = $"{ApplicationConstants.ApplicationUrlSubPath}/{ApplicationConstants.SessionRotateRoute}";

    #endregion

    SessionStore Store => factory.Services.GetRequiredService<SessionStore>();

    HttpClient CreateClient() => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    static FormUrlEncodedContent TicketForm(string ticket) => new([new(ApplicationConstants.SessionTicketFormField, ticket)]);

    static SetCookieHeaderValue? SessionCookie(HttpResponseMessage response)
        => response.Headers.TryGetValues(HeaderNames.SetCookie, out var values)
            ? SetCookieHeaderValue.ParseList([.. values]).SingleOrDefault(c => c.Name == ApplicationConstants.SessionCookieName)
            : null;

    [Fact]
    public async Task ValidTicket_SetsAFreshSessionCookie_AndGoesHome()
    {
        var ticket = Store.IssueTicket(new("sid-1", "admin", null, null, null), null);
        using var client = CreateClient();

        using var response = await client.PostAsync(RotateUrl, TicketForm(ticket));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"{ApplicationConstants.ApplicationUrlSubPath}/", response.Headers.Location?.OriginalString);
        var cookie = SessionCookie(response);
        Assert.NotNull(cookie);
        Assert.True(cookie.HttpOnly);
        Assert.True(cookie.Secure);
        Assert.Equal(SameSiteMode.Strict, cookie.SameSite);
        Assert.Equal("/", cookie.Path.ToString());
        Assert.Null(cookie.Expires);
        Assert.Null(cookie.Domain.Value);
        Assert.NotEqual(ticket, cookie.Value.ToString());
        Assert.Equal("sid-1", Store.Find(cookie.Value.ToString())?.Sid);
    }

    [Fact]
    public async Task ReplayedTicket_IsRefused_AndSentToTheLoginPage()
    {
        var ticket = Store.IssueTicket(new("sid-2", "admin", null, null, null), null);
        using var client = CreateClient();
        using var first = await client.PostAsync(RotateUrl, TicketForm(ticket));
        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        Assert.Equal($"{ApplicationConstants.ApplicationUrlSubPath}/", first.Headers.Location?.OriginalString);
        Assert.NotNull(SessionCookie(first));

        using var replay = await client.PostAsync(RotateUrl, TicketForm(ticket));

        Assert.Equal(HttpStatusCode.Redirect, replay.StatusCode);
        Assert.Equal($"{ApplicationConstants.ApplicationUrlSubPath}/{ApplicationConstants.LoginPagePath}", replay.Headers.Location?.OriginalString);
        Assert.Null(SessionCookie(replay));
    }

    [Fact]
    public async Task APlantedSessionCookie_IsOverwrittenWithAFreshIdentifier()
    {
        const string planted = "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789";
        var ticket = Store.IssueTicket(new("sid-3", "admin", null, null, null), null);
        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, RotateUrl) { Content = TicketForm(ticket) };
        request.Headers.Add(HeaderNames.Cookie, $"{ApplicationConstants.SessionCookieName}={planted}");

        using var response = await client.SendAsync(request);

        Assert.NotNull(SessionCookie(response));
        Assert.NotEqual(planted, SessionCookie(response)?.Value.ToString());
        Assert.Null(Store.Find(planted));
    }

    [Fact]
    public async Task TheDeviceTokenDsmGave_IsKeptAsItsOwnCookie()
    {
        var ticket = Store.IssueTicket(new("sid-4", "admin", null, null, null), "device-token");
        using var client = CreateClient();

        using var response = await client.PostAsync(RotateUrl, TicketForm(ticket));

        var device = SetCookieHeaderValue.ParseList([.. response.Headers.GetValues(HeaderNames.SetCookie)])
            .Single(c => c.Name == ApplicationConstants.DeviceTokenCookieName);
        Assert.Equal("device-token", device.Value.ToString());
        Assert.True(device.HttpOnly);
        Assert.True(device.Secure);
        Assert.Equal(SameSiteMode.Strict, device.SameSite);
        Assert.True(device.Expires > DateTimeOffset.UtcNow.AddDays(SessionEndpoints.DeviceTokenCookieDays - 1));
    }

    /// <summary>
    /// A host of the test's own, so its throttle and log start empty, logging the store's category to <paramref name="log"/>.
    /// </summary>
    WebApplicationFactory<App> IsolatedHost(CapturingLogger<SessionStore> log)
        => factory.WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddSingleton<ILogger<SessionStore>>(log)));

    /// <summary>
    /// Posts <paramref name="content"/> as a browser at <paramref name="clientAddress"/> would, behind DSM's nginx.
    /// </summary>
    static async Task<HttpResponseMessage> PostFromAsync(HttpClient client, string clientAddress, HttpContent? content)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, RotateUrl) { Content = content };
        request.Headers.Add(ForwardedHeadersDefaults.XForwardedForHeaderName, clientAddress);

        return await client.SendAsync(request);
    }

    [Fact]
    public async Task OneAddressPostingTooOften_IsRefusedEvenAValidTicket_AndAnotherAddressIsNot()
    {
        using var host = IsolatedHost(new());
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var ticket = host.Services.GetRequiredService<SessionStore>().IssueTicket(new("sid-5", "admin", null, null, null), null);

        for (var i = 0; i < LoginRateLimitPolicy.SessionRotatePermitLimit; i++)
        {
            using var junk = await PostFromAsync(client, "192.0.2.10", TicketForm("junk"));
        }

        using var throttled = await PostFromAsync(client, "192.0.2.10", TicketForm(ticket));
        using var other = await PostFromAsync(client, "192.0.2.11", TicketForm(ticket));

        Assert.Equal($"{ApplicationConstants.ApplicationUrlSubPath}/{ApplicationConstants.LoginPagePath}", throttled.Headers.Location?.OriginalString);
        Assert.Null(SessionCookie(throttled));

        // Refused before the form was read: the ticket is still the browser's to redeem
        Assert.NotNull(SessionCookie(other));
    }

    [Fact]
    public async Task RefusalsFromOneAddress_AreLoggedOncePerWindow_NotOncePerRequest()
    {
        // Anonymous: a script posting junk here once filled the log a line per request, rotating away the sign-ins
        var log = new CapturingLogger<SessionStore>();
        using var host = IsolatedHost(log);
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        for (var i = 0; i < 2 * LoginRateLimitPolicy.SessionRotatePermitLimit; i++)
        {
            using var junk = await PostFromAsync(client, "192.0.2.12", TicketForm("junk"));
        }

        Assert.Single(log.Entries, entry => entry.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task AThrottledAddress_IsLoggedOnce_ThoughNoTicketItPostedWasRefused()
    {
        var log = new CapturingLogger<SessionStore>();
        using var host = IsolatedHost(log);
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var store = host.Services.GetRequiredService<SessionStore>();

        for (var i = 0; i <= 2 * LoginRateLimitPolicy.SessionRotatePermitLimit; i++)
        {
            using var response = await PostFromAsync(client, "192.0.2.13", TicketForm(store.IssueTicket(new("sid-6", "admin", null, null, null), null)));
        }

        Assert.Equal([2900015], [.. log.Entries.Where(entry => entry.Level >= LogLevel.Warning).Select(entry => entry.EventId)]);
    }

    [Fact]
    public async Task APostWithoutTicket_IsSentToTheLoginPage()
    {
        using var client = CreateClient();

        using var response = await client.PostAsync(RotateUrl, null);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"{ApplicationConstants.ApplicationUrlSubPath}/{ApplicationConstants.LoginPagePath}", response.Headers.Location?.OriginalString);
        Assert.Null(SessionCookie(response));
    }
}

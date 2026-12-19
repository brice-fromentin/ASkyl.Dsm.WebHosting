using System.Net;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Endpoints;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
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

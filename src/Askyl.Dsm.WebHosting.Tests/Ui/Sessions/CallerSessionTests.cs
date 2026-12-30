using System.Collections.Concurrent;
using System.Net;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Askyl.Dsm.WebHosting.Ui.Tools.Network;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Sessions;

/// <summary>
/// The registrations of the real host: the singleton hosting service reaches DSM with the session of the circuit that
/// called it, passed explicitly, and never with another one or none.
/// </summary>
public class CallerSessionTests(ApplicationHostFactory factory) : IClassFixture<ApplicationHostFactory>
{
    #region Constants

    static readonly Dictionary<string, ApiInformation> KnownApis = new()
    {
        { ApiConstants.Auth, new ApiInformation { Path = "entry.cgi", MinVersion = 1, MaxVersion = 7 } },
        { ApiConstants.AppPortalReverseProxy, new ApiInformation { Path = "entry.cgi", MinVersion = 1, MaxVersion = 7 } }
    };

    #endregion

    /// <summary>
    /// Records the DSM session cookie of every reverse proxy request, and refuses it: a save then stops at its first DSM
    /// call, persisting and starting nothing.
    /// </summary>
    sealed class RecordingDsmHandler : HttpMessageHandler
    {
        public ConcurrentQueue<string?> ReverseProxyCookies { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? String.Empty : await request.Content.ReadAsStringAsync(cancellationToken);

            if ($"{request.RequestUri}{body}".Contains(ApiConstants.AppPortalReverseProxy, StringComparison.Ordinal))
            {
                ReverseProxyCookies.Enqueue(request.Headers.TryGetValues(DsmApiClient.CookieHeader, out var cookies) ? cookies.Single() : null);
            }

            return new(HttpStatusCode.OK) { Content = new StringContent("""{"success":false,"error":{"code":105}}""") };
        }
    }

    /// <summary>
    /// A circuit's scope, its browser signed in to DSM under <paramref name="sid"/>, as the gate captures it when the
    /// circuit opens.
    /// </summary>
    static AsyncServiceScope OpenSignedInCircuit(IServiceProvider services, string sid)
    {
        var store = services.GetRequiredService<SessionStore>();
        var session = store.Redeem(store.IssueTicket(new(sid, "admin", null, null, null), null))!;
        var scope = services.CreateAsyncScope();
        var http = new DefaultHttpContext();
        http.Request.Headers.Cookie = $"{ApplicationConstants.SessionCookieName}={session.SessionId}";
        scope.ServiceProvider.GetRequiredService<SessionContext>().Capture(http);

        return scope;
    }

    static WebSiteConfiguration Site(string name)
        => new() { Name = name, ApplicationPath = "/volume1/web/" + name, HostName = name + ".example", IsEnabled = false };

    [Fact]
    public async Task SavingASite_ReachesDsmWithTheCallingCircuitsSession_AndNoOther()
    {
        var dsm = new RecordingDsmHandler();
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services
            => services.AddHttpClient(ApplicationConstants.DsmHttpClientName).ConfigurePrimaryHttpMessageHandler(() => dsm)));
        host.Services.GetRequiredService<DsmApiClient>().ApiInformations.Replace(KnownApis);
        var hosting = host.Services.GetRequiredService<IWebSiteHostingService>();
        await using var first = OpenSignedInCircuit(host.Services, "first-sid");
        await using var second = OpenSignedInCircuit(host.Services, "second-sid");

        // The later circuit first: a session kept from an earlier call would show
        var secondResult = await hosting.AddWebsiteAsync(Site("second"), second.ServiceProvider.GetRequiredService<IReverseProxyManagerService>(), second.ServiceProvider.GetRequiredService<ISiteAccountService>());
        var firstResult = await hosting.AddWebsiteAsync(Site("first"), first.ServiceProvider.GetRequiredService<IReverseProxyManagerService>(), first.ServiceProvider.GetRequiredService<ISiteAccountService>());

        Assert.False(secondResult.Success);
        Assert.False(firstResult.Success);
        Assert.Equal([DsmApiClient.SessionCookiePrefix + "second-sid", DsmApiClient.SessionCookiePrefix + "first-sid"], dsm.ReverseProxyCookies);
    }

    [Fact]
    public async Task AScopeCreatedOutsideAnyFlow_ResolvesAnUncapturedSession()
    {
        await using var scope = factory.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();

        Assert.Null(scope.ServiceProvider.GetRequiredService<SessionContext>().SessionId);
    }
}

using System.Net;
using System.Net.WebSockets;
using Askyl.Dsm.WebHosting.Ui.Components;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// The circuit runs over WebSockets only: long polling is refused at the hub's path, the paths below it stay reachable,
/// a stopping server refuses the hub, and the hub and its negotiation accept only the page's own origin.
/// </summary>
public class BlazorHubTransportTests(ApplicationHostFactory factory) : IClassFixture<ApplicationHostFactory>
{
    #region Constants

    static readonly string HubPath = ApplicationConstants.ApplicationUrlSubPath + Program.BlazorHubPath;

    static readonly string NegotiatePath = ApplicationConstants.ApplicationUrlSubPath + Program.BlazorHubNegotiatePath;

    const string ForeignOrigin = "http://evil.example";

    // The in-memory host answers on WebApplicationFactory's default address: a page it served has this origin
    static readonly string OwnOrigin = new WebApplicationFactoryClientOptions().BaseAddress.GetLeftPart(UriPartial.Authority);

    #endregion

    /// <summary>
    /// Origins the hub must refuse, the page it sees being HTTP: another host and another port, over either scheme, and
    /// none at all. HTTPS on its own host and port is the page behind a proxy that ends TLS, which it accepts.
    /// </summary>
    public static TheoryData<string?> ForeignOrigins => [ForeignOrigin, "http://localhost:5001", "https://evil.example", "https://localhost:5001", null];

    static HttpRequestMessage Negotiation(string? origin, string trailingSlash = "")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{NegotiatePath}{trailingSlash}?negotiateVersion=1");

        if (origin is not null)
        {
            request.Headers.Add(HeaderNames.Origin, origin);
        }

        return request;
    }

    async Task<WebSocket> ConnectAsync(string? origin, string trailingSlash = "")
    {
        // Starts the in-memory host, which Server alone does not
        _ = factory.CreateClient();
        var client = factory.Server.CreateWebSocketClient();
        var uri = new UriBuilder(factory.Server.BaseAddress) { Scheme = "ws", Path = HubPath + trailingSlash }.Uri;

        if (origin is not null)
        {
            client.ConfigureRequest = request => request.Headers.Origin = origin;
        }

        return await client.ConnectAsync(uri, CancellationToken.None);
    }

    // Routing matches the hub's path with a trailing slash as well
    [Theory]
    [InlineData("GET", "")]
    [InlineData("POST", "")]
    [InlineData("GET", "/")]
    [InlineData("POST", "/")]
    public async Task Hub_RefusesLongPolling(string method, string trailingSlash)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), $"{HubPath}{trailingSlash}?id=probe");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Hub_StillAnswersItsNegotiation()
    {
        using var client = factory.CreateClient();
        using var request = Negotiation(OwnOrigin);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [MemberData(nameof(ForeignOrigins))]
    public async Task Hub_RefusesItsNegotiation_FromAnotherOrigin(string? origin)
    {
        using var client = factory.CreateClient();
        using var request = Negotiation(origin);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Hub_AnswersItsNegotiation_FromThePageBehindNginx()
    {
        // The origin is compared as the application sees it after the forwarded headers: the browser's Host, port
        // included, and the scheme nginx reports
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new("http://nas.example.test:5001") });
        using var request = Negotiation("https://nas.example.test:5001");
        request.Headers.Add(ForwardedHeadersDefaults.XForwardedProtoHeaderName, Uri.UriSchemeHttps);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task OriginRefusals_AreLoggedOncePerClientAddressAndWindow_WithTheOriginCut()
    {
        // Anyone can post a negotiation with an Origin of their choosing: a line per request, carrying it whole, let a
        // script rotate the sign-ins out of the log. A host of the test's own, so its log buckets start empty
        var log = new CapturingLogger<App>();
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddSingleton<ILogger<App>>(log)));
        using var client = host.CreateClient();
        var longOrigin = "http://" + new string('a', 4096) + ".example";

        // Host is the caller's text too: the page's own origin the line prints is built from it. A valid host name, which
        // HttpClient insists on, well past the cut
        var longHost = String.Join('.', Enumerable.Repeat(new string('b', 63), 3)) + ".example";

        foreach (var clientAddress in Enumerable.Repeat("192.0.2.30", 20).Append("192.0.2.31"))
        {
            using var request = Negotiation(longOrigin);
            request.Headers.Add(ForwardedHeadersDefaults.XForwardedForHeaderName, clientAddress);
            request.Headers.Host = longHost;
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        var refusals = log.Entries.Where(entry => entry.EventId == 3000004).Select(entry => entry.Message).ToList();
        Assert.Equal(2, refusals.Count);

        foreach (var logged in new[] { longOrigin, $"{Uri.UriSchemeHttp}{Uri.SchemeDelimiter}{longHost}" })
        {
            Assert.All(refusals, message => Assert.Contains(logged[..Program.MaxLoggedOriginLength], message, StringComparison.Ordinal));
            Assert.All(refusals, message => Assert.DoesNotContain(logged[..(Program.MaxLoggedOriginLength + 1)], message, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Hub_AnswersItsNegotiation_FromTheHttpsPage_BehindAProxyEndingTls()
    {
        // A front proxy ends TLS and reaches DSM over HTTP: nginx reports http, the browser's page is https on the same
        // host and port, which only that proxy can serve
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new("http://dsm.example.test") });
        using var request = Negotiation("https://dsm.example.test");
        request.Headers.Add(ForwardedHeadersDefaults.XForwardedProtoHeaderName, Uri.UriSchemeHttp);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Hub_AcceptsAWebSocket_FromTheHttpsPage_OfItsOwnHostAndPort()
    {
        using var socket = await ConnectAsync("https://localhost");

        Assert.Equal(WebSocketState.Open, socket.State);
    }

    [Theory]
    [InlineData("https://dsm.example.test:8443")]
    [InlineData("https://other.example.test")]
    public async Task Hub_SeeingHttp_StillRefusesAnHttpsPage_OnAnotherHostOrPort(string origin)
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new("http://dsm.example.test") });
        using var request = Negotiation(origin);
        request.Headers.Add(ForwardedHeadersDefaults.XForwardedProtoHeaderName, Uri.UriSchemeHttp);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Hub_SeeingHttps_RefusesAnHttpPage_OfItsOwnHost()
    {
        // Never a downgrade: an HTTP page cannot open the circuit of an HTTPS one
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new("http://nas.example.test:5001") });
        using var request = Negotiation("http://nas.example.test:5001");
        request.Headers.Add(ForwardedHeadersDefaults.XForwardedProtoHeaderName, Uri.UriSchemeHttps);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Hub_RefusesItsNegotiation_OnceTheServerIsStopping()
    {
        // SignalR closes every circuit as a stop begins and the browser reconnects at once: a negotiation the stopping
        // server accepted ended in a refused WebSocket, which Blazor shows as its error bar. A host of its own, since a
        // stop disposes it. The request goes out while the stop runs its callbacks, before the host shuts down, as the
        // browser's does; on the thread pool, so the stopping thread only waits for it
        using var stopping = new ApplicationHostFactory();
        using var client = stopping.CreateClient();
        var lifetime = stopping.Services.GetRequiredService<IHostApplicationLifetime>();
        Task<HttpStatusCode>? negotiation = null;

        using (lifetime.ApplicationStopping.Register(() =>
        {
            negotiation = Task.Run(async () =>
            {
                using var request = Negotiation(OwnOrigin);
                using var response = await client.SendAsync(request);
                return response.StatusCode;
            });

            // Waited here, so the request runs while the stop does; WaitAny throws nothing, so a failed request reaches
            // the assertion with its own exception rather than a null the stop swallowed
            Task.WaitAny(negotiation);
        }))
        {
            lifetime.StopApplication();
        }

        Assert.NotNull(negotiation);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await negotiation);
    }

    [Fact]
    public async Task LoginPage_StartsBlazorOverWebSockets_KeepingTheNegotiation()
    {
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync($"{ApplicationConstants.ApplicationUrlSubPath}/{ApplicationConstants.LoginPagePath}");

        Assert.Contains($"transport: {(int)HttpTransportType.WebSockets}", html, StringComparison.Ordinal);
        Assert.DoesNotContain("skipNegotiation", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Hub_AcceptsAWebSocket_WithoutNegotiation()
    {
        using var socket = await ConnectAsync(OwnOrigin);

        Assert.Equal(WebSocketState.Open, socket.State);
    }

    [Theory]
    [MemberData(nameof(ForeignOrigins))]
    public async Task Hub_RefusesAWebSocket_FromAnotherOrigin(string? origin)
    {
        // Cookies ignore ports: a page on the NAS's own name and another port would otherwise open the circuit with the
        // administrator's session. The test server reports a refused handshake by its status code
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ConnectAsync(origin));

        Assert.EndsWith($" {(int)HttpStatusCode.Forbidden}", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hub_RefusesAnotherOrigin_WithATrailingSlash()
    {
        // Routing serves the hub and its negotiation with a trailing slash too: the check must not miss them there
        using var client = factory.CreateClient();
        using var request = Negotiation(ForeignOrigin, "/");

        using var negotiation = await client.SendAsync(request);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ConnectAsync(ForeignOrigin, "/"));

        Assert.Equal(HttpStatusCode.Forbidden, negotiation.StatusCode);
        Assert.EndsWith($" {(int)HttpStatusCode.Forbidden}", error.Message, StringComparison.Ordinal);
    }
}

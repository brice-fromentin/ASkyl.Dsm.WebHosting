using System.Net;
using System.Net.WebSockets;
using Askyl.Dsm.WebHosting.Constants.Application;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// The circuit runs over WebSockets only: long polling is refused at the hub's path, the paths below it stay reachable,
/// and a stopping server refuses the hub.
/// </summary>
public class BlazorHubTransportTests(ApplicationHostFactory factory) : IClassFixture<ApplicationHostFactory>
{
    #region Constants

    static readonly string HubPath = ApplicationConstants.ApplicationUrlSubPath + Program.BlazorHubPath;

    #endregion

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

        using var response = await client.PostAsync($"{HubPath}/negotiate?negotiateVersion=1", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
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
                using var response = await client.PostAsync($"{HubPath}/negotiate?negotiateVersion=1", null);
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
        // Starts the in-memory host, which Server alone does not
        _ = factory.CreateClient();
        var uri = new UriBuilder(factory.Server.BaseAddress) { Scheme = "ws", Path = HubPath }.Uri;

        using var socket = await factory.Server.CreateWebSocketClient().ConnectAsync(uri, CancellationToken.None);

        Assert.Equal(WebSocketState.Open, socket.State);
    }
}

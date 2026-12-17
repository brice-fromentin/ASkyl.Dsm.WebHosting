using System.Net;
using System.Net.WebSockets;
using Askyl.Dsm.WebHosting.Constants.Application;
using Microsoft.AspNetCore.Http.Connections;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// The circuit runs over WebSockets only: long polling is refused at the hub's path, the paths below it stay reachable.
/// </summary>
public class BlazorHubTransportTests(ApplicationHostFactory factory) : IClassFixture<ApplicationHostFactory>
{
    static readonly string HubPath = ApplicationConstants.ApplicationUrlSubPath + ApplicationConstants.BlazorHubPath;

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

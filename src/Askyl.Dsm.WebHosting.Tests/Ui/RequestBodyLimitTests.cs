using System.Net;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// The request body limit, which only Kestrel enforces: the in-memory server reads any body whole, so these run the real
/// host on Kestrel, on a loopback port of its own, for the duration of each test.
/// </summary>
public sealed class RequestBodyLimitTests : IAsyncLifetime
{
    #region Constants

    static readonly string RotatePath = $"{ApplicationConstants.ApplicationUrlSubPath}/{ApplicationConstants.SessionRotateRoute}";

    static readonly string DisconnectPath = $"{ApplicationConstants.ApplicationUrlSubPath}{Program.BlazorHubPath}/disconnect";

    static readonly string NegotiatePath = $"{ApplicationConstants.ApplicationUrlSubPath}{Program.BlazorHubNegotiatePath}?negotiateVersion=1";

    /// <summary>
    /// Blazor's beacon field, as blazor.web.js names it.
    /// </summary>
    const string CircuitIdField = "circuitId";

    /// <summary>
    /// A field no endpoint reads, carrying a body just past the limit.
    /// </summary>
    const string PaddingField = "padding";

    #endregion

    readonly ApplicationHostFactory _host = new();
    HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _host.UseKestrel(0);
        _host.StartServer();

        var address = _host.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses.First();

        // A client of its own: the factory's would follow redirects whatever its options say, once on Kestrel
        _client = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new(address) };

        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _host.DisposeAsync();
    }

    static string Padding() => new('a', (int)Program.MaxRequestBodyBytes);

    string IssueTicket() => _host.Services.GetRequiredService<SessionStore>().IssueTicket(new("sid-limit", "admin", null, null, null), null);

    static bool SetsASession(HttpResponseMessage response)
        => response.Headers.TryGetValues(HeaderNames.SetCookie, out var cookies) && cookies.Any(cookie => cookie.StartsWith(ApplicationConstants.SessionCookieName + "=", StringComparison.Ordinal));

    /// <summary>
    /// A circuit identifier as Blazor issues it, from its own internal factory: the beacon's real length, and one its
    /// middleware accepts.
    /// </summary>
    string RealCircuitId()
    {
        var factoryType = typeof(CircuitHandler).Assembly.GetType("Microsoft.AspNetCore.Components.Server.Circuits.CircuitIdFactory", throwOnError: true)!;
        var circuitId = factoryType.GetMethod("CreateCircuitId")!.Invoke(_host.Services.GetRequiredService(factoryType), null)!;

        return (string)circuitId.GetType().GetProperty("Secret")!.GetValue(circuitId)!;
    }

    [Fact]
    public async Task TheTicketsForm_IsRead_AndOnePastTheLimitIsRefused_WithoutAnUnhandledException()
    {
        using var form = new FormUrlEncodedContent([new(ApplicationConstants.SessionTicketFormField, IssueTicket())]);
        using var oversized = new FormUrlEncodedContent([new(ApplicationConstants.SessionTicketFormField, IssueTicket()), new(PaddingField, Padding())]);

        using var accepted = await _client.PostAsync(RotatePath, form);
        using var refused = await _client.PostAsync(RotatePath, oversized);

        Assert.True(SetsASession(accepted));

        // A valid ticket all the same, refused unread; an unhandled exception would have answered the error page's 405
        Assert.Equal(HttpStatusCode.Redirect, refused.StatusCode);
        Assert.Equal($"{ApplicationConstants.ApplicationUrlSubPath}/{ApplicationConstants.LoginPagePath}", refused.Headers.Location?.OriginalString);
        Assert.False(SetsASession(refused));
    }

    [Fact]
    public async Task BlazorsDisconnectBeacon_IsRead_AndOnePastTheLimitIsNot()
    {
        var circuitId = RealCircuitId();
        using var beacon = new MultipartFormDataContent { { new StringContent(circuitId), CircuitIdField } };
        using var oversized = new MultipartFormDataContent { { new StringContent(circuitId), CircuitIdField }, { new StringContent(Padding()), PaddingField } };

        using var accepted = await _client.PostAsync(DisconnectPath, beacon);
        using var refused = await _client.PostAsync(DisconnectPath, oversized);

        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, refused.StatusCode);
    }

    [Fact]
    public async Task TheHubsNegotiation_StillAnswers()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, NegotiatePath) { Content = new StringContent(String.Empty) };
        request.Headers.Add(HeaderNames.Origin, _client.BaseAddress!.GetLeftPart(UriPartial.Authority));

        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

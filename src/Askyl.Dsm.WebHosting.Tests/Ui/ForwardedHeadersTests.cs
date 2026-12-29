using System.Net;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// The forwarded-header trust that keys the login throttle, through the real pipeline: a looser trust lets a client choose
/// the address its attempts are counted under.
/// </summary>
public class ForwardedHeadersTests(ApplicationHostFactory factory) : IClassFixture<ApplicationHostFactory>
{
    #region Constants

    /// <summary>
    /// A client's own entry first, then the one DSM's nginx appends: the address it saw.
    /// </summary>
    const string ForwardedFor = "203.0.113.9, 198.51.100.7";

    const string AddressNginxSaw = "198.51.100.7";

    const string NonLoopbackPeer = "192.0.2.50";

    #endregion

    /// <summary>
    /// The address the login throttle keys on for one request made from <paramref name="peer"/>: the client address its
    /// scope captured, which the sign-in passes to the limiter.
    /// </summary>
    async Task<string?> ThrottleKeyFromAsync(IPAddress peer)
    {
        string? key = null;

        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services
            => services.AddSingleton<IStartupFilter>(new PeerAddressFilter(peer, observed => key = observed))));

        using var request = new HttpRequestMessage(HttpMethod.Get, ApplicationConstants.ApplicationUrlSubPath);
        request.Headers.Add(ForwardedHeadersDefaults.XForwardedForHeaderName, ForwardedFor);

        using var response = await host.CreateClient().SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return key;
    }

    [Fact]
    public async Task FromTheLoopbackProxy_TheAddressNginxAppended_KeysTheLoginThrottle()
        => Assert.Equal(AddressNginxSaw, await ThrottleKeyFromAsync(IPAddress.Loopback));

    [Fact]
    public async Task FromAnyOtherPeer_TheForwardedHeader_IsIgnored()
        => Assert.Equal(NonLoopbackPeer, await ThrottleKeyFromAsync(IPAddress.Parse(NonLoopbackPeer)));

    /// <summary>
    /// Gives every request the peer address the in-memory server leaves unset, ahead of the whole pipeline, and reports the
    /// client address the request's scope captured once the pipeline is done.
    /// </summary>
    sealed class PeerAddressFilter(IPAddress peer, Action<string> observe) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, pipeline) =>
            {
                context.Connection.RemoteIpAddress = peer;
                await pipeline(context);
                observe(context.RequestServices.GetRequiredService<SessionContext>().ClientAddress);
            });

            next(app);
        };
    }
}

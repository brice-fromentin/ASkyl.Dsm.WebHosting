using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.Network;
using Askyl.Dsm.WebHosting.Tests.Ui.Services;
using Askyl.Dsm.WebHosting.Tools.Network;
using Askyl.Dsm.WebHosting.Ui.Components;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// The channel that carries the DSM password, exercised through the real service registrations: the named
/// client must hold full validation for names and relax it only for a loopback literal root owns.
/// </summary>
public class DsmHttpClientWiringTests(ApplicationHostFactory factory) : IClassFixture<ApplicationHostFactory>
{
    sealed class FakeRootListenerProbe : IRootListenerProbe
    {
        public bool IsRootListening(IPAddress loopbackAddress, int port) => true;
    }

    WebApplicationFactory<App> WithRootListener() => factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
    {
        services.RemoveAll<IRootListenerProbe>();
        services.AddSingleton<IRootListenerProbe, FakeRootListenerProbe>();
    }));

    static async Task<Exception> GetFailureAsync(WebApplicationFactory<App> host, string address, int port)
    {
        var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(ApplicationConstants.DsmHttpClientName);

        return await Assert.ThrowsAnyAsync<Exception>(() => client.GetAsync($"https://{address}:{port}/"));
    }

    static bool HasInner<T>(Exception? exception) where T : Exception
        => exception is not null && (exception is T || HasInner<T>(exception.InnerException));

    [Fact]
    public async Task DsmClient_RejectsTheSelfSignedCertificate_ForAName()
    {
        using var host = WithRootListener();
        await using var server = LocalTlsServer.Start(TestCertificates.CreateCertificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)));

        var failure = await GetFailureAsync(host, NetworkConstants.Localhost, server.Port);

        Assert.True(HasInner<AuthenticationException>(failure), failure.ToString());
    }

    [Fact]
    public async Task DsmClient_RejectsTheSelfSignedCertificate_ForALoopbackLiteralNoRootProcessHolds()
    {
        // The registered probe, not a fake: the test's own listener belongs to an unprivileged user, so the one
        // relaxation the client allows must not apply to it
        await using var server = LocalTlsServer.Start(TestCertificates.CreateCertificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)));

        var failure = await GetFailureAsync(factory, IPAddress.Loopback.ToString(), server.Port);

        Assert.True(HasInner<AuthenticationException>(failure), failure.ToString());
    }

    [Fact]
    public async Task DsmClient_GetsPastTls_ForARootOwnedLoopbackLiteral()
    {
        using var host = WithRootListener();
        await using var server = LocalTlsServer.Start(TestCertificates.CreateCertificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)), answerHttp: true);

        var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(ApplicationConstants.DsmHttpClientName);

        // Short timeout so a regression fails instead of waiting out the 100 s default
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await client.GetAsync($"https://{IPAddress.Loopback}:{server.Port}/", cancellation.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task DsmClient_GetsPastTls_ForThePinnedCertificate()
    {
        var certificate = TestCertificates.CreateCertificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);

        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration)
            => configuration.AddInMemoryCollection([new(ApplicationConstants.DsmCertificateSha256EnvironmentVariable, pin)])));
        await using var server = LocalTlsServer.Start(certificate, answerHttp: true);

        var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(ApplicationConstants.DsmHttpClientName);

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await client.GetAsync($"https://{NetworkConstants.Localhost}:{server.Port}/", cancellation.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public void DsmClient_RegisteredHandler_UsesNoProxyFollowsNoRedirectAndKeepsNoCookie()
    {
        var handler = factory.Services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(ApplicationConstants.DsmHttpClientName);

        while (handler is DelegatingHandler delegating)
        {
            handler = delegating.InnerHandler!;
        }

        var primary = Assert.IsType<HttpClientHandler>(handler);

        Assert.False(primary.UseProxy);
        Assert.False(primary.AllowAutoRedirect);
        // One client serves every browser: kept, DSM's cookies from one login went with everyone's calls
        Assert.False(primary.UseCookies);
    }
}

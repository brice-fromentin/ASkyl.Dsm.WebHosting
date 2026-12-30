using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using Askyl.Dsm.WebHosting.Tests.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Components;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Tools.Network;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit.Sdk;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// The channel that carries the DSM password, exercised through the real service registrations: the named
/// client must hold full validation for names and relax it only for a loopback literal root owns.
/// </summary>
public class DsmHttpClientWiringTests(ApplicationHostFactory factory) : IClassFixture<ApplicationHostFactory>
{
    /// <summary>
    /// The client calling from the machine's network address: macOS drops what comes to 127.0.0.1 from there, Linux, DSM's
    /// included (measured), does not.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    sealed class FromTheNetworkAttribute : DataAttribute
    {
        public FromTheNetworkAttribute()
        {
            if (!OperatingSystem.IsLinux())
            {
                Skip = "Only Linux takes a call to 127.0.0.1 from the machine's own network address";
            }
        }

        public override IEnumerable<object[]> GetData(MethodInfo testMethod) => [[ApplicationConstants.DsmFromNetworkHttpClientName]];
    }

    sealed class FakeRootListenerProbe : IRootListenerProbe
    {
        public bool IsRootListening(IPAddress loopbackAddress, int port) => true;
    }

    WebApplicationFactory<App> WithRootListener() => factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
    {
        services.RemoveAll<IRootListenerProbe>();
        services.AddSingleton<IRootListenerProbe, FakeRootListenerProbe>();
    }));

    static async Task<Exception> GetFailureAsync(WebApplicationFactory<App> host, string clientName, string address, int port)
    {
        var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(clientName);

        return await Assert.ThrowsAnyAsync<Exception>(() => client.GetAsync($"https://{address}:{port}/"));
    }

    static bool HasInner<T>(Exception? exception) where T : Exception
        => exception is not null && (exception is T || HasInner<T>(exception.InnerException));

    [Theory]
    [InlineData(ApplicationConstants.DsmHttpClientName)]
    [FromTheNetwork]
    public async Task DsmClient_RejectsTheSelfSignedCertificate_ForAName(string clientName)
    {
        using var host = WithRootListener();
        await using var server = LocalTlsServer.Start(TestCertificates.CreateCertificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)));

        var failure = await GetFailureAsync(host, clientName, TestCertificates.HostName, server.Port);

        Assert.True(HasInner<AuthenticationException>(failure), failure.ToString());
    }

    [Theory]
    [InlineData(ApplicationConstants.DsmHttpClientName)]
    [FromTheNetwork]
    public async Task DsmClient_RejectsTheSelfSignedCertificate_ForALoopbackLiteralNoRootProcessHolds(string clientName)
    {
        // The registered probe, not a fake: the test's own listener belongs to an unprivileged user, so the one
        // relaxation the client allows must not apply to it
        await using var server = LocalTlsServer.Start(TestCertificates.CreateCertificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)));

        var failure = await GetFailureAsync(factory, clientName, IPAddress.Loopback.ToString(), server.Port);

        Assert.True(HasInner<AuthenticationException>(failure), failure.ToString());
    }

    [Theory]
    [InlineData(ApplicationConstants.DsmHttpClientName)]
    [FromTheNetwork]
    public async Task DsmClient_GetsPastTls_ForARootOwnedLoopbackLiteral(string clientName)
    {
        using var host = WithRootListener();
        await using var server = LocalTlsServer.Start(TestCertificates.CreateCertificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1)), answerHttp: true);

        var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(clientName);

        // Short timeout so a regression fails instead of waiting out the 100 s default
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await client.GetAsync($"https://{IPAddress.Loopback}:{server.Port}/", cancellation.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(ApplicationConstants.DsmHttpClientName)]
    [FromTheNetwork]
    public async Task DsmClient_GetsPastTls_ForThePinnedCertificate(string clientName)
    {
        var certificate = TestCertificates.CreateCertificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);

        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration)
            => configuration.AddInMemoryCollection([new(DsmCertificatePolicy.DsmCertificateSha256EnvironmentVariable, pin)])));
        await using var server = LocalTlsServer.Start(certificate, answerHttp: true);

        var client = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient(clientName);

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await client.GetAsync($"https://{TestCertificates.HostName}:{server.Port}/", cancellation.Token);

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

    [Fact]
    public void DsmClientFromTheNetwork_UsesNoProxyFollowsNoRedirectAndKeepsNoCookie()
    {
        var handler = factory.Services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(ApplicationConstants.DsmFromNetworkHttpClientName);

        while (handler is DelegatingHandler delegating)
        {
            handler = delegating.InnerHandler!;
        }

        var primary = Assert.IsType<SocketsHttpHandler>(handler);

        Assert.False(primary.UseProxy);
        Assert.False(primary.AllowAutoRedirect);
        Assert.False(primary.UseCookies);
    }

    [Theory]
    [FromTheNetwork]
    public async Task DsmClientFromTheNetwork_CallsFromAnotherAddressThanLoopback(string clientName)
    {
        // What DSM goes by: a session opened from 127.0.0.1 may not create accounts
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        try
        {
            var accepting = listener.AcceptTcpClientAsync();
            var client = factory.Services.GetRequiredService<IHttpClientFactory>().CreateClient(clientName);
            var call = client.GetAsync($"https://{IPAddress.Loopback}:{((IPEndPoint)listener.LocalEndpoint).Port}/");

            using var accepted = await accepting.WaitAsync(TimeSpan.FromSeconds(10));
            var caller = ((IPEndPoint)accepted.Client.RemoteEndPoint!).Address;
            accepted.Close();
            await Assert.ThrowsAnyAsync<Exception>(() => call);

            Assert.False(IPAddress.IsLoopback(caller));
        }
        finally
        {
            listener.Stop();
        }
    }
}

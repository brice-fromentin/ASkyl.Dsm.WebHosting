using System.Net;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using AngleSharp.Html.Parser;
using Askyl.Dsm.WebHosting.Ui.Components;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Diagnostics;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// The runtime gate: fails when the host cannot build its service graph, middleware pipeline or configuration,
/// which every syntactic gate lets through.
/// </summary>
public class ApplicationStartupTests(ApplicationHostFactory factory) : IClassFixture<ApplicationHostFactory>
{
    #region Constants

    const string BlazorBootScriptPrefix = "_framework/blazor.web.";

    const string MissingPathSegment = "definitely-not-a-real-page";

    /// <summary>
    /// Any host but localhost, which <c>HstsOptions.ExcludedHosts</c> skips by default: a header sent again would show.
    /// </summary>
    const string ProxiedBaseAddress = "http://nas.example.test";

    /// <summary>
    /// A reserved name that never resolves, so even a broken gate reaches nothing.
    /// </summary>
    const string DevelopersNasUrl = "https://nas.invalid:5001";

    #endregion

    [Fact]
    public void Host_GivesTheSitesTheirFullShutdownTimeout()
    {
        // The sites stop at once, each within its own timeout: the host's 30 s default cut the slower ones short
        var options = factory.Services.GetRequiredService<IOptions<HostOptions>>().Value;

        Assert.Equal(TimeSpan.FromSeconds(WebSiteConstants.MaxProcessTimeoutSeconds + Program.HostShutdownMarginSeconds), options.ShutdownTimeout);
    }

    [Fact]
    public async Task Host_KeepsTheSiteList_InTheVarFolder()
    {
        // Beside the binaries, the list went with target at every upgrade. A host of its own: a site added to the
        // fixture's would stay in its cache for the other tests
        await using var host = new ApplicationHostFactory();

        await host.Services.GetRequiredService<WebSitesConfigurationService>().AddSiteAsync(new WebSiteConfiguration { Name = nameof(Host_KeepsTheSiteList_InTheVarFolder) });

        Assert.Contains(nameof(Host_KeepsTheSiteList_InTheVarFolder), await File.ReadAllTextAsync(Path.Combine(host.StateDirectory, WebSitesConfigurationService.ConfigurationFileName)), StringComparison.Ordinal);
    }

    [Fact]
    public void Host_DrawsTheLoginAndTheRecheck_FromOneSharedLimiter_InBucketsOfTheirOwn()
    {
        // One partitioned limiter, so one replenishment timer; an address no other test uses, the fixture's host being shared
        const string clientAddress = "192.0.2.77";
        var throttles = factory.Services.GetRequiredService<PartitionedRateLimiter<(LoginRateLimitPolicy.Window Window, string ClientAddress)>>();
        var login = factory.Services.GetRequiredKeyedService<PartitionedRateLimiter<string>>(ApplicationConstants.RateLimitPolicyLogin);
        var recheck = factory.Services.GetRequiredKeyedService<PartitionedRateLimiter<string>>(ApplicationConstants.RateLimitPolicyDiagnostic);

        for (var i = 0; i < LoginRateLimitPolicy.LoginRateLimitPermitLimit; i++)
        {
            Assert.True(throttles.AttemptAcquire((LoginRateLimitPolicy.Window.LoginMinute, clientAddress)).IsAcquired);
        }

        Assert.False(login.AttemptAcquire(clientAddress).IsAcquired);
        Assert.True(recheck.AttemptAcquire(clientAddress).IsAcquired);
    }

    [Fact]
    public void Host_CountsTheLoginFailures_InTheSharedLimitersHour()
    {
        const string clientAddress = "192.0.2.78";
        var throttles = factory.Services.GetRequiredService<PartitionedRateLimiter<(LoginRateLimitPolicy.Window Window, string ClientAddress)>>();
        var failures = factory.Services.GetRequiredKeyedService<PartitionedRateLimiter<string>>(ApplicationConstants.RateLimitPolicyLoginFailures);

        for (var i = 0; i < LoginRateLimitPolicy.LoginHourlyPermitLimit; i++)
        {
            Assert.True(throttles.AttemptAcquire((LoginRateLimitPolicy.Window.LoginHour, clientAddress)).IsAcquired);
        }

        Assert.False(failures.AttemptAcquire(clientAddress, 0).IsAcquired);
    }

    [Fact]
    public async Task Application_StartsWithoutSynoInfoConf()
    {
        // A developer machine has no synoinfo.conf: the host must still resolve DsmSettingsService at startup.
        using var withoutSynoInfo = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { [ApplicationHostFactory.ConfigPathSettingKey] = Path.Combine(factory.StateDirectory, "missing-synoinfo.conf") })));

        var response = await withoutSynoInfo.CreateClient().GetAsync(ApplicationConstants.ApplicationUrlSubPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("fr-FR,fr;q=0.9,en;q=0.8", "fr-FR", App.TextDirectionLtr)]
    [InlineData("fr", "fr-FR", App.TextDirectionLtr)]
    [InlineData("de-CH", "de", App.TextDirectionLtr)]
    [InlineData("he-IL", "he", App.TextDirectionRtl)]
    public async Task Application_WithoutADsmLanguage_FollowsTheBrowsersLanguage_RegionQualifiedOrNot(string acceptLanguage, string expectedLang, string expectedDir)
    {
        // DSM's "def" or a missing synoinfo.conf: no system culture, so the page follows the browser's first language, matched to a supported culture when there is one
        using var withoutSynoInfo = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { [ApplicationHostFactory.ConfigPathSettingKey] = Path.Combine(factory.StateDirectory, "missing-synoinfo.conf") })));
        var client = withoutSynoInfo.CreateClient();
        client.DefaultRequestHeaders.Add(HeaderNames.AcceptLanguage, acceptLanguage);

        var document = await new HtmlParser().ParseDocumentAsync(await client.GetStringAsync(ApplicationConstants.ApplicationUrlSubPath));

        Assert.Equal(expectedLang, document.DocumentElement.GetAttribute("lang"));
        Assert.Equal(expectedDir, document.DocumentElement.GetAttribute("dir"));
    }

    [Fact]
    public void Application_IgnoresADevelopersDsmUrl_AndStaysOnLoopback()
    {
        // A developer's ADWH_DSM_URL names a real NAS, and the gate runs without approval only because it never
        // reaches one. Placed below every other source, as the environment sits below the factory's own.
        using var withDevelopersNas = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(configuration
            => configuration.Sources.Insert(0, new MemoryConfigurationSource { InitialData = [new(DsmSettingsService.DsmUrlEnvironmentVariable, DevelopersNasUrl)] })));

        var settings = withDevelopersNas.Services.GetRequiredService<IDsmSettingsService>();

        Assert.Equal(DsmSettingsService.LoopbackAddress, settings.Server);
    }

    /// <summary>
    /// A host whose DSM web configuration names a loopback port nothing listens on. Its configuration is
    /// added after the factory's own, so it wins.
    /// </summary>
    (WebApplicationFactory<App> Host, int Port) WithClosedLoopbackDsm()
    {
        var port = ClosedLoopbackPort.Value;

        Directory.CreateDirectory(factory.StateDirectory);

        var webConfigPath = Path.Combine(factory.StateDirectory, $"DSM-{port}.json");

        File.WriteAllText(webConfigPath, $"{{\"ssl\":{{\"port\":{port}}}}}");

        return (factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { [ApplicationHostFactory.WebConfigPathSettingKey] = webConfigPath }))), port);
    }

    [Fact]
    public async Task DsmDiagnostic_ReachesDsmOverLoopback()
    {
        var (host, port) = WithClosedLoopbackDsm();

        using var loopback = host;

        var result = await loopback.Services.GetRequiredService<IDsmConnectionDiagnosticService>().GetReportAsync();

        Assert.NotNull(result?.Value);
        Assert.False(result.Value.IsHealthy);
        // The report does not name the address: the host's own settings say where it checked
        Assert.Equal(DsmSettingsService.LoopbackAddress, loopback.Services.GetRequiredService<IDsmSettingsService>().Server);
        Assert.Equal(port, result.Value.Port);
        Assert.Equal(new DsmConnectionCheckResult(DsmConnectionCheck.PortAnswers, DsmCheckStatus.Failed, DsmCheckFailure.PortRefused), result.Value.Checks[0]);
        Assert.All(result.Value.Checks.Skip(1), check => Assert.Equal(DsmCheckStatus.Skipped, check.Status));
    }

    [Fact]
    public async Task Application_Starts_AndServesTheRootPage()
    {
        // Constructing the client is what builds the host: a broken registration, a captive dependency or
        // a missing configuration key throws here rather than at a deployment.
        var client = factory.CreateClient();

        var response = await client.GetAsync(ApplicationConstants.ApplicationUrlSubPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Application_HostPage_CarriesACspWithoutTheWebAssemblyGrant()
    {
        using var response = await factory.CreateClient().GetAsync(ApplicationConstants.ApplicationUrlSubPath);

        Assert.True(response.Headers.TryGetValues(Program.ContentSecurityPolicyName, out var values));
        Assert.DoesNotContain("wasm-unsafe-eval", String.Join(' ', values), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Application_ServesTheRealHostPage_NotJustSomeHtml()
    {
        // A 200 with text/html also fits an error page or an empty shell; these two markers cannot appear by accident.
        var client = factory.CreateClient();

        var document = await new HtmlParser().ParseDocumentAsync(await client.GetStringAsync(ApplicationConstants.ApplicationUrlSubPath));

        // The path base reached the rendered markup, so relative asset URLs resolve behind DSM's proxy.
        Assert.Equal($"{ApplicationConstants.ApplicationUrlSubPath}/", document.QuerySelector("base")?.GetAttribute("href"));

        // A fingerprinted boot script can only come from a static asset manifest that actually resolved:
        // the hash is emitted by MapStaticAssets at build time, never by a hand-written fallback page.
        var bootScript = document.QuerySelectorAll("script")
                                 .Select(element => element.GetAttribute("src"))
                                 .FirstOrDefault(source => source is not null && source.Contains(BlazorBootScriptPrefix, StringComparison.Ordinal));

        Assert.NotNull(bootScript);
        Assert.Matches($@"{Regex.Escape(BlazorBootScriptPrefix)}[a-z0-9]+\.js$", bootScript);
    }

    [Fact]
    public async Task Application_ServesTheRootPage_WithSecurityHeaders()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync(ApplicationConstants.ApplicationUrlSubPath);

        Assert.True(response.Headers.Contains(Program.ContentSecurityPolicyName));
        Assert.True(response.Headers.Contains(Program.XContentTypeOptionsName));
        Assert.True(response.Headers.Contains(Program.XFrameOptionsName));
    }

    [Fact]
    public async Task MissingPath_ServesTheNotFoundPage_NotAnEmptyBody()
    {
        // Status code re-execution is invisible to ErrorEndpointsTests, which calls the handler directly.
        // Only a request through the real pipeline shows whether the middleware ever reaches it.
        var client = factory.CreateClient();

        var response = await client.GetAsync($"{ApplicationConstants.ApplicationUrlSubPath}/{MissingPathSegment}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);

        // The requested path can only appear in the body through IStatusCodeReExecuteFeature, so this
        // also pins that the re-execution carried it rather than losing it to the rewritten request.
        Assert.Contains(MissingPathSegment, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Application_NeverSendsHsts_OverHttpOrHttps()
    {
        // /adwh shares DSM's host name, and HSTS covers that name on every port: one visit would turn DSM over HTTP and every
        // HTTP-only service of the NAS into HTTPS in that browser. DSM's own HSTS switch decides, not the package. Over
        // HTTPS as nginx reports it, the one case HstsMiddleware would answer, on a host it does not exclude
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new(ProxiedBaseAddress) });

        using var forwarded = new HttpRequestMessage(HttpMethod.Get, ApplicationConstants.ApplicationUrlSubPath);
        forwarded.Headers.Add(ForwardedHeadersDefaults.XForwardedProtoHeaderName, Uri.UriSchemeHttps);

        using var overHttps = await client.SendAsync(forwarded);
        using var overHttp = await client.GetAsync(ApplicationConstants.ApplicationUrlSubPath);

        Assert.Equal(HttpStatusCode.OK, overHttps.StatusCode);
        Assert.False(overHttps.Headers.Contains(HeaderNames.StrictTransportSecurity));
        Assert.False(overHttp.Headers.Contains(HeaderNames.StrictTransportSecurity));
    }
}

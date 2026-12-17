using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.DSM.System;
using Askyl.Dsm.WebHosting.Constants.JSON;
using Askyl.Dsm.WebHosting.Constants.WebApi;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Authentication;
using Askyl.Dsm.WebHosting.Data.Domain.Diagnostics;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Components;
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
    const string BlazorBootScriptPrefix = "_framework/blazor.web.";

    const string MissingPathSegment = "definitely-not-a-real-page";

    /// <summary>
    /// Any host but localhost, which <c>HstsOptions.ExcludedHosts</c> skips by default and would hide the header.
    /// </summary>
    const string ProxiedBaseAddress = "http://nas.example.test";

    /// <summary>
    /// A reserved name that never resolves, so even a broken gate reaches nothing.
    /// </summary>
    const string DevelopersNasUrl = "https://nas.invalid:5001";

    static readonly string ProtectedRoute = String.Join("/", ApplicationConstants.ApplicationUrlSubPath, FileManagementRoutes.SharedFoldersFullRoute);

    static readonly string DiagnosticReportRoute = String.Join("/", ApplicationConstants.ApplicationUrlSubPath, DsmDiagnosticRoutes.ReportFullRoute);

    static readonly string DiagnosticRecheckRoute = String.Join("/", ApplicationConstants.ApplicationUrlSubPath, DsmDiagnosticRoutes.RecheckFullRoute);

    static readonly string LoginRoute = String.Join("/", ApplicationConstants.ApplicationUrlSubPath, AuthenticationRoutes.LoginFullRoute);

    [Fact]
    public void Host_GivesTheSitesTheirFullShutdownTimeout()
    {
        // The sites stop at once, each within its own timeout: the host's 30 s default cut the slower ones short
        var options = factory.Services.GetRequiredService<IOptions<HostOptions>>().Value;

        Assert.Equal(TimeSpan.FromSeconds(WebSiteConstants.MaxProcessTimeoutSeconds + WebSiteConstants.HostShutdownMarginSeconds), options.ShutdownTimeout);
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
    [InlineData("fr-FR,fr;q=0.9,en;q=0.8", "fr")]
    [InlineData("fr", "fr")]
    [InlineData("de-CH", "de")]
    public async Task Application_WithoutADsmLanguage_FollowsTheBrowsersLanguage_RegionQualifiedOrNot(string acceptLanguage, string expectedLang)
    {
        // DSM's "def" or a missing synoinfo.conf: no system culture, so the page follows the browser's first language
        using var withoutSynoInfo = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { [ApplicationHostFactory.ConfigPathSettingKey] = Path.Combine(factory.StateDirectory, "missing-synoinfo.conf") })));
        var client = withoutSynoInfo.CreateClient();
        client.DefaultRequestHeaders.Add(HeaderNames.AcceptLanguage, acceptLanguage);

        var document = await new HtmlParser().ParseDocumentAsync(await client.GetStringAsync(ApplicationConstants.ApplicationUrlSubPath));

        Assert.Equal(expectedLang, document.DocumentElement.GetAttribute("lang"));
    }

    [Fact]
    public void Application_IgnoresADevelopersDsmUrl_AndStaysOnLoopback()
    {
        // A developer's ADWH_DSM_URL names a real NAS, and the gate runs without approval only because it never
        // reaches one. Placed below every other source, as the environment sits below the factory's own.
        using var withDevelopersNas = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(configuration
            => configuration.Sources.Insert(0, new MemoryConfigurationSource { InitialData = [new(ApplicationConstants.DsmUrlEnvironmentVariable, DevelopersNasUrl)] })));

        var settings = withDevelopersNas.Services.GetRequiredService<IDsmSettingsService>();

        Assert.Equal(SystemDefaults.LoopbackAddress, settings.Server);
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
    public async Task DsmDiagnostic_AnswersAnonymously_ReachingDsmOverLoopback()
    {
        var (host, port) = WithClosedLoopbackDsm();

        using var loopback = host;

        var result = await loopback.CreateClient().GetFromJsonAsync<DsmConnectionReportResult>(DiagnosticReportRoute, JsonOptionsCache.Options);

        Assert.NotNull(result?.Value);
        Assert.False(result.Value.IsHealthy);
        // The report does not name the address: the host's own settings say where it checked
        Assert.Equal(SystemDefaults.LoopbackAddress, loopback.Services.GetRequiredService<IDsmSettingsService>().Server);
        Assert.Equal(port, result.Value.Port);
        Assert.Equal(new DsmConnectionCheckResult(DsmConnectionCheck.PortAnswers, DsmCheckStatus.Failed, DsmCheckFailure.PortRefused), result.Value.Checks[0]);
        Assert.All(result.Value.Checks.Skip(1), check => Assert.Equal(DsmCheckStatus.Skipped, check.Status));
    }

    [Fact]
    public async Task DsmDiagnosticRecheck_IsThrottled_WithoutSpendingLoginAttempts()
    {
        using var loopback = WithClosedLoopbackDsm().Host;
        var client = loopback.CreateClient();

        for (var attempt = 0; attempt < ApplicationConstants.LoginRateLimitPermitLimit; attempt++)
        {
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(DiagnosticRecheckRoute, null)).StatusCode);
        }

        var throttled = await client.PostAsync(DiagnosticRecheckRoute, null);

        // Empty credentials fail validation before any DSM call, so only the throttle can refuse them
        var login = await client.PostAsJsonAsync(LoginRoute, new LoginCredentials(String.Empty, String.Empty, null));

        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, login.StatusCode);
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
    public async Task Application_HostPage_PassesDsmHttpsPortToTheClient()
    {
        // A port DSM.json names, never the default: the page must pass the one DSM really uses
        var (host, port) = WithClosedLoopbackDsm();

        using var loopback = host;

        var html = await loopback.CreateClient().GetStringAsync(ApplicationConstants.ApplicationUrlSubPath);

        Assert.NotEqual(SystemDefaults.DefaultHttpsPort, port);
        Assert.Contains(ApplicationConstants.DsmHttpsPortEnvironmentVariable, html, StringComparison.Ordinal);
        // The argument right after the name, never the same digits found elsewhere in the page
        var name = html.IndexOf($"'{ApplicationConstants.DsmHttpsPortEnvironmentVariable}'", StringComparison.Ordinal);
        Assert.StartsWith($"'{port}'", html[name..].Split(',', 3)[1].TrimStart(), StringComparison.Ordinal);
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

        Assert.True(response.Headers.Contains(SecurityHeaders.ContentSecurityPolicyName));
        Assert.True(response.Headers.Contains(SecurityHeaders.XContentTypeOptionsName));
        Assert.True(response.Headers.Contains(SecurityHeaders.XFrameOptionsName));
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
    public async Task Application_SendsHsts_OnlyWhenTheProxyReportsHttps()
    {
        // DSM's nginx forwards plain HTTP over loopback: unless X-Forwarded-Proto is honoured, Request.IsHttps is false and
        // HstsMiddleware sends HSTS to nobody, which no status code or body assertion can reveal.
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new(ProxiedBaseAddress) });

        var forwarded = new HttpRequestMessage(HttpMethod.Get, ApplicationConstants.ApplicationUrlSubPath);
        forwarded.Headers.Add(ForwardedHeadersDefaults.XForwardedProtoHeaderName, Uri.UriSchemeHttps);

        var overHttps = await client.SendAsync(forwarded);
        var overHttp = await client.GetAsync(ApplicationConstants.ApplicationUrlSubPath);

        Assert.True(overHttps.Headers.Contains(HeaderNames.StrictTransportSecurity));

        // The negative half matters as much: a header sent unconditionally would pass the assertion
        // above while telling a plain-HTTP client to never speak plain HTTP again.
        Assert.False(overHttp.Headers.Contains(HeaderNames.StrictTransportSecurity));
    }

    [Fact]
    public async Task ProtectedApi_WithoutSession_DoesNotSucceed()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync(ProtectedRoute);

        // Unauthorized rather than 500: ForbidResult wants an authentication scheme the application never registers.
        Assert.False(response.IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}

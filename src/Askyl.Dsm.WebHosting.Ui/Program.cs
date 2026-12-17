using System.Net;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Globalization.Extensions;
using Askyl.Dsm.WebHosting.Globalization.Resources;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Tools.Diagnostics;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Tools.Network;
using Askyl.Dsm.WebHosting.Tools.Runtime;
using Askyl.Dsm.WebHosting.Ui.Authorization;
using Askyl.Dsm.WebHosting.Ui.Components;
using Askyl.Dsm.WebHosting.Ui.Contracts;
using Askyl.Dsm.WebHosting.Ui.Endpoints;
using Askyl.Dsm.WebHosting.Ui.Extensions;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Interfaces;
using Askyl.Dsm.WebHosting.Ui.Middleware;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using FluentValidation;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

Log.Logger = new LoggerConfiguration().ReadFrom.Configuration(builder.Configuration).CreateLogger();
builder.Host.UseSerilog();

// The sites stop at once, each within its own timeout: the host's 30 s default cut the slower ones short
builder.Host.ConfigureHostOptions(options => options.ShutdownTimeout = TimeSpan.FromSeconds(WebSiteConstants.MaxProcessTimeoutSeconds + WebSiteConstants.HostShutdownMarginSeconds));

// Session store
builder.Services.AddDistributedMemoryCache();

// DSM session validation cache: shared, since a Scoped IDsmSession's fields reset every request
builder.Services.AddMemoryCache();

// Server-side sessions behind the opaque cookie, and the sign-in tickets that open them
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddScoped<SessionContext>();

// The login and the DSM re-check are throttled where they now run, in the circuit: one limiter each, per client address
builder.Services.AddKeyedSingleton(ApplicationConstants.RateLimitPolicyLogin, (_, _) => LoginRateLimitPolicy.CreateLimiter());
builder.Services.AddKeyedSingleton(ApplicationConstants.RateLimitPolicyDiagnostic, (_, _) => LoginRateLimitPolicy.CreateLimiter());

builder.Services.AddSession(options =>
{
    options.Cookie.Name = "ADWH.Session";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.IdleTimeout = TimeSpan.FromMinutes(ApplicationConstants.SessionTimeoutMinutes);
});

builder.Services.AddHttpClient();

// DSM gets its own client: only it may accept DSM's certificate, and only for a loopback IP literal whose port a root-owned listener holds
builder.Services.AddSingleton<IRootListenerProbe, ProcNetTcpRootListenerProbe>();
builder.Services.AddSingleton<DsmCertificatePolicy>();
builder.Services.AddHttpClient(ApplicationConstants.DsmHttpClientName).ConfigurePrimaryHttpMessageHandler(provider => provider.GetRequiredService<DsmCertificatePolicy>().CreateHandler());
builder.Services.AddFluentUIComponentsWithDefaults();

builder.Services.AddGlobalization();
builder.Services.AddSingleton<IGlobalizationSettings, GlobalizationSettings>();

builder.Services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();

builder.Services.AddControllers();

// Singleton: the validators are stateless and the Singleton WebSiteHostingService injects one. Called explicitly,
// not through the deprecated FluentValidation.AspNetCore, so failures stay in the Result pattern.
builder.Services.AddValidatorsFromAssemblyContaining<SharedResource>(lifetime: ServiceLifetime.Singleton);

builder.Services.AddRazorComponents()
                .AddInteractiveServerComponents();

builder.Services.AddSingleton<IFileReader, SystemFileReader>();

builder.Services.AddSingleton<IDsmSettingsService, DsmSettingsService>();
builder.Services.AddHostedService<DsmWebConfigurationWatcher>();

// The clock times the login's DSM budget
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<DsmApiClient>();
builder.Services.AddScoped<IDsmSession, DsmSession>();
builder.Services.AddScoped<IAuthenticationService, AuthenticationService>();

// The components run here: the UI-level services the WebAssembly client registered, one set per circuit
builder.Services.AddScoped<CircuitCulture>();
builder.Services.AddScoped<INavigationGuard, AuthenticationNavigationGuard>();
builder.Services.AddScoped<ITreeContentService, TreeContentService>();
builder.Services.AddSingleton<ILicenseService, LicenseFileService>();

// Per circuit, so a moved DSM port is followed by the next page
builder.Services.AddScoped(provider => new DsmHttpsEndpoint(provider.GetRequiredService<IDsmSettingsService>().Port));
builder.Services.AddScoped<CircuitHandler, CircuitActivityGate>();

// Singleton: caches the latest report for every visitor
builder.Services.AddSingleton<IDsmConnectionDiagnosticService, DsmConnectionDiagnosticService>();
builder.Services.AddScoped<DiagnosticRecheck>();

builder.Services.AddSingleton<PlatformInfoService>();

builder.Services.AddScoped<IFileManagerService>(sp => new FileManagerService(sp.GetRequiredService<ILogger<ILogFileManagerService>>(), ApplicationConstants.RuntimesRootPath));

builder.Services.AddScoped<IArchiveExtractorService, ArchiveExtractorService>();

builder.Services.AddScoped<IDownloaderService, DownloaderService>();

// Singleton: caches the costly dotnet --info output
builder.Services.AddSingleton<IVersionsDetectorService, VersionsDetectorService>();

builder.Services.AddSingleton<IAssemblyRuntimeDetector, AssemblyRuntimeDetector>();

builder.Services.AddSingleton<IProcessRunner, SystemProcessRunner>();

builder.Services.AddScoped<IDotnetVersionService, DotnetVersionService>();
builder.Services.AddScoped<IFrameworkManagementService, FrameworkManagementService>();

builder.Services.AddScoped<IFileSystemService, FileSystemService>();

builder.Services.AddScoped<ILogDownloadService, LogDownloadService>();

builder.Services.AddScoped<IReverseProxyManagerService, ReverseProxyManagerService>();
builder.Services.AddSingleton<WebSitesConfigurationService>();
builder.Services.AddSingleton<IWebSiteHostingService, WebSiteHostingService>();
builder.Services.AddSingleton(sp => (IHostedService)sp.GetRequiredService<IWebSiteHostingService>());

// DSM's nginx proxies over loopback and appends the client last to X-Forwarded-For: the default ForwardLimit of 1
// reads only that entry, so the login throttle sees the real, unspoofable address. nginx also terminates TLS:
// without XForwardedProto, Request.IsHttps is always false and UseHsts writes nothing. Only the loopback proxies below
// may set either header, so a client cannot spoof them.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownProxies.Add(IPAddress.Loopback);
    options.KnownProxies.Add(IPAddress.IPv6Loopback);
});

// Rate limiting for the login and diagnostic re-check throttles (brute-force protection), partitioned per client address
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy(ApplicationConstants.RateLimitPolicyLogin, LoginRateLimitPolicy.Partition);

    // Its own bucket, so re-checking the DSM connection never spends a login attempt
    options.AddPolicy(ApplicationConstants.RateLimitPolicyDiagnostic, LoginRateLimitPolicy.Partition);
});

var app = builder.Build();

var applicationLogger = app.Services.GetRequiredService<ILogger<ILogApplication>>();
applicationLogger.ApplicationStarting(ApplicationVersion.Current);

// Hosted sites run as this same user. Production only: a debugger must still attach to a local run, and the tests'
// host must stay inspectable
if (OperatingSystem.IsLinux() && app.Environment.IsProduction())
{
    if (ProcessHardening.TryForbidSameUserInspection(out var prctlError))
    {
        applicationLogger.ProcessMemoryClosed();
    }
    else
    {
        applicationLogger.ProcessMemoryNotClosed(prctlError);
    }
}

app.ApplyDsmSystemCulture();

// First: every later middleware sees the path without the prefix
app.UsePathBase(ApplicationConstants.ApplicationUrlSubPath);

// Must precede any middleware reading the client address — notably the login rate limiter
app.UseForwardedHeaders();

// Every request reads the browser's session cookies once, after the forwarded headers fixed its address; a circuit's
// scope does the same when the circuit opens (CircuitActivityGate)
app.Use((context, next) =>
{
    context.RequestServices.GetRequiredService<SessionContext>().Capture(context);
    return next();
});

// After path base, before routing
app.UseGlobalizationRequestLocalization();

// Early, so the request ID covers the whole pipeline
app.UseMiddleware<RequestTrackingMiddleware>();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

// Before status code pages, so a 429 is not re-executed to /not-found
app.UseRateLimiter();

app.UseStatusCodePagesWithReExecute(ApplicationConstants.NotFoundPagePath, ApplicationConstants.NotFoundPageQueryFormat, createScopeForStatusCodePages: true);

// No UseHttpsRedirection: no HTTPS port binds in this process, and DSM's nginx does not redirect /adwh either
// (measured), so the login page offers HTTPS itself. The cookies stay Secure on purpose.

app.Use((context, next) =>
{
    context.Response.Headers.Append(SecurityHeaders.XContentTypeOptionsName, SecurityHeaders.XContentTypeOptions);
    context.Response.Headers.Append(SecurityHeaders.XFrameOptionsName, SecurityHeaders.XFrameOptions);
    context.Response.Headers.Append(SecurityHeaders.ReferrerPolicyName, SecurityHeaders.ReferrerPolicy);
    context.Response.Headers.Append(SecurityHeaders.ContentSecurityPolicyName, SecurityHeaders.ContentSecurityPolicy);
    context.Response.Headers.Append(SecurityHeaders.XXssProtectionName, SecurityHeaders.XXssProtection);
    return next();
});

// Before antiforgery and controllers
app.UseSession();

// Sets the WebSocket feature for the check below; the hub's own pipeline finds it already set
app.UseWebSockets();

// WebSockets only: long polling would be a second, unmeasured transport carrying the circuit. Only the hub's own path
// is refused: negotiate, disconnect and the initializers live below it and stay reachable
app.Use((context, next) =>
{
    if (context.Request.Path.Equals(ApplicationConstants.BlazorHubPath, StringComparison.OrdinalIgnoreCase) && !context.WebSockets.IsWebSocketRequest)
    {
        // Not re-executed to the not-found page: a POST would reach it as a 405
        context.Features.Get<IStatusCodePagesFeature>()?.Enabled = false;
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return Task.CompletedTask;
    }

    return next();
});

app.UseRouting();

app.MapControllers();
app.MapErrorEndpoints();
app.MapSessionEndpoints();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

// Stopped, not Stopping: the sites stop in between, for up to 125 s, and their stop must reach the log
app.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped.Register(() => Log.CloseAndFlush());

app.Run();

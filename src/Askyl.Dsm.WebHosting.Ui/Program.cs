using System.Net;
using System.Threading.RateLimiting;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Tools.Diagnostics;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Tools.Network;
using Askyl.Dsm.WebHosting.Tools.Runtime;
using Askyl.Dsm.WebHosting.Ui.Authorization;
using Askyl.Dsm.WebHosting.Ui.Components;
using Askyl.Dsm.WebHosting.Ui.Endpoints;
using Askyl.Dsm.WebHosting.Ui.Extensions;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Interfaces;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Serilog;
using Serilog.Configuration;
using Serilog.Events;
using SharedRateLimiter = System.Threading.RateLimiting.PartitionedRateLimiter<(Askyl.Dsm.WebHosting.Ui.Infrastructure.LoginRateLimitPolicy.Window Window, string ClientAddress)>;

var builder = WebApplication.CreateBuilder(args);

// The package's var folder on the NAS, null elsewhere
var varDirectory = builder.Configuration[ApplicationConstants.VarDirectoryVariable];

// A local run logs more, to a file of its own and to the console too
var isDevelopment = builder.Environment.IsDevelopment();
var logFileName = isDevelopment ? DevelopmentLogFilePath : ApplicationLogFilePath;
var logFilePath = varDirectory is null ? logFileName : Path.Combine(varDirectory, logFileName);

// Owner-only before the first line: the logs name accounts and client addresses and carry the sites' output, and DSM's
// umask leaves the folder open to every account on the NAS
if (!OperatingSystem.IsWindows())
{
    var logDirectory = Directory.CreateDirectory(Path.GetDirectoryName(logFilePath)!).FullName;
    File.SetUnixFileMode(logDirectory, LogDirectoryMode);
}

var logging = new LoggerConfiguration()
    .MinimumLevel.Is(isDevelopment ? LogEventLevel.Debug : LogEventLevel.Information)
    .MinimumLevel.Override(MicrosoftLogCategory, isDevelopment ? LogEventLevel.Information : LogEventLevel.Warning)
    .MinimumLevel.Override(SystemLogCategory, LogEventLevel.Warning)
    .MinimumLevel.Override(ApplicationLogCategory, LogEventLevel.Debug)
    .Enrich.FromLogContext()
    // The hosted sites' output gets a file and a size cap of its own: in the interface's, a verbose site rotated the
    // interface's own events away
    .WriteTo.Logger(sink => WriteToLogFile(sink.Filter.ByExcluding(IsSiteOutput).WriteTo, logFileName, LogFileSizeLimitBytes, RetainedLogFileCount))
    .WriteTo.Logger(sink => WriteToLogFile(sink.Filter.ByIncludingOnly(IsSiteOutput).WriteTo, SiteOutputLogFilePath, SiteOutputLogFileSizeLimitBytes, RetainedSiteOutputLogFileCount));

void WriteToLogFile(LoggerSinkConfiguration sink, string path, long fileSizeLimitBytes, int retainedFileCount)
    => sink.File(
        Path.Combine(varDirectory ?? String.Empty, path),
        outputTemplate: LogOutputTemplate,
        fileSizeLimitBytes: fileSizeLimitBytes,
        rollingInterval: RollingInterval.Day,
        rollOnFileSizeLimit: true,
        retainedFileCountLimit: retainedFileCount,
        flushToDiskInterval: TimeSpan.FromSeconds(LogFlushIntervalSeconds),
        // Test hosts share the day's file within one process, a class's host beside a test's own: there they write one
        // whole line at a time, or their lines interleave. On the NAS one host writes alone
        shared: builder.Environment.IsEnvironment(TestingEnvironmentName));

// A line a hosted site wrote, as the process runner logs it: Microsoft's logging hands Serilog the event id as a structure
static bool IsSiteOutput(LogEvent logEvent)
    => logEvent.Properties.TryGetValue(EventIdPropertyName, out var eventId)
        && eventId is StructureValue structure
        && structure.Properties.Any(property => property.Name == EventIdIdPropertyName && property.Value is ScalarValue { Value: int id } && SystemProcessRunner.SiteOutputEventIds.Contains(id));

if (isDevelopment)
{
    logging.WriteTo.Console(restrictedToMinimumLevel: LogEventLevel.Information, outputTemplate: LogOutputTemplate);
}

// One logger per host, disposed with it once the sites have stopped: the static Log.Logger was shared by every host a
// test run starts, so one host stopping could close another's
builder.Host.UseSerilog(logging.CreateLogger(), dispose: true);

// Kestrel's default body limit, about 30 MB, suits an API taking uploads; the largest body read here is Blazor's circuit
// disconnect beacon, a few hundred bytes. Circuits are not affected: the limit never applies to an upgraded connection
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = MaxRequestBodyBytes);

// The sites stop at once, each within its own timeout: the host's 30 s default cut the slower ones short
builder.Host.ConfigureHostOptions(options => options.ShutdownTimeout = TimeSpan.FromSeconds(WebSiteConstants.MaxProcessTimeoutSeconds + HostShutdownMarginSeconds));

// DSM session validation cache: shared, since a Scoped IDsmSession's fields reset every request
builder.Services.AddMemoryCache();

// Server-side sessions behind the opaque cookie, and the sign-in tickets that open them
builder.Services.AddSingleton<SessionStore>();

// One per request or circuit, captured by its own scope only: a scope nobody captured holds no session, never another's
builder.Services.AddScoped<SessionContext>();

// The login and the DSM re-check are throttled where they now run, in the circuit, and the ticket's redemption over HTTP,
// per client address: each in its own buckets of one shared limiter, which runs one replenishment timer for them all
builder.Services.AddSingleton(_ => LoginRateLimitPolicy.CreateLimiter());
builder.Services.AddKeyedSingleton(ApplicationConstants.RateLimitPolicyLogin, (provider, _) => LoginRateLimitPolicy.For(provider.GetRequiredService<SharedRateLimiter>(), LoginRateLimitPolicy.Window.LoginMinute));
builder.Services.AddKeyedSingleton(ApplicationConstants.RateLimitPolicyLoginFailures, (provider, _) => LoginRateLimitPolicy.For(provider.GetRequiredService<SharedRateLimiter>(), LoginRateLimitPolicy.Window.LoginHour));
builder.Services.AddKeyedSingleton(ApplicationConstants.RateLimitPolicyDiagnostic, (provider, _) => LoginRateLimitPolicy.For(provider.GetRequiredService<SharedRateLimiter>(), LoginRateLimitPolicy.Window.DiagnosticRecheck));
builder.Services.AddKeyedSingleton(ApplicationConstants.RateLimitPolicySessionRotate, (provider, _) => LoginRateLimitPolicy.For(provider.GetRequiredService<SharedRateLimiter>(), LoginRateLimitPolicy.Window.SessionRotate));
builder.Services.AddKeyedSingleton(ApplicationConstants.RateLimitPolicySessionRotateLog, (provider, _) => LoginRateLimitPolicy.For(provider.GetRequiredService<SharedRateLimiter>(), LoginRateLimitPolicy.Window.SessionRotateLog));
builder.Services.AddKeyedSingleton(ApplicationConstants.RateLimitPolicyCircuitOriginLog, (provider, _) => LoginRateLimitPolicy.For(provider.GetRequiredService<SharedRateLimiter>(), LoginRateLimitPolicy.Window.CircuitOriginLog));
builder.Services.AddKeyedSingleton(ApplicationConstants.RateLimitPolicyLogArchiveLog, (provider, _) => LoginRateLimitPolicy.For(provider.GetRequiredService<SharedRateLimiter>(), LoginRateLimitPolicy.Window.LogArchiveLog));
builder.Services.AddKeyedSingleton(ApplicationConstants.RateLimitPolicyLoginThrottledLog, (provider, _) => LoginRateLimitPolicy.For(provider.GetRequiredService<SharedRateLimiter>(), LoginRateLimitPolicy.Window.LoginThrottledLog));
builder.Services.AddKeyedSingleton(ApplicationConstants.RateLimitPolicyDiagnosticRecheckLog, (provider, _) => LoginRateLimitPolicy.For(provider.GetRequiredService<SharedRateLimiter>(), LoginRateLimitPolicy.Window.DiagnosticRecheckLog));
builder.Services.AddKeyedSingleton(ApplicationConstants.RateLimitPolicyCircuitActivityLog, (provider, _) => LoginRateLimitPolicy.For(provider.GetRequiredService<SharedRateLimiter>(), LoginRateLimitPolicy.Window.CircuitActivityLog));

// DSM gets its own client: only it may accept DSM's certificate, and only for a loopback IP literal whose port a root-owned listener holds
builder.Services.AddSingleton<IRootListenerProbe, ProcNetTcpRootListenerProbe>();
builder.Services.AddSingleton<DsmCertificatePolicy>();
builder.Services.AddHttpClient(ApplicationConstants.DsmHttpClientName).ConfigurePrimaryHttpMessageHandler(provider => provider.GetRequiredService<DsmCertificatePolicy>().CreateHandler());
builder.Services.AddFluentUIComponentsWithDefaults();

builder.Services.AddSingleton<ILocalizer, Localizer>();
builder.Services.AddSingleton<IGlobalizationSettings, GlobalizationSettings>();

builder.Services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();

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
builder.Services.AddScoped<TreeContentService>();
builder.Services.AddSingleton<ILicenseService, LicenseFileService>();

// Per circuit, so a moved DSM port is followed by the next page
builder.Services.AddScoped(provider => new DsmHttpsEndpoint(provider.GetRequiredService<IDsmSettingsService>().Port));
builder.Services.AddScoped<CircuitHandler, CircuitActivityGate>();

// Singleton: caches the latest report for every visitor
builder.Services.AddSingleton<IDsmConnectionDiagnosticService, DsmConnectionDiagnosticService>();
builder.Services.AddScoped<DiagnosticRecheck>();

builder.Services.AddSingleton<IDownloaderService, DownloaderService>();

// Singleton: the Singleton AssemblyRuntimeDetector asks it whether a site's channel is installed
builder.Services.AddSingleton<RuntimeService>();

builder.Services.AddSingleton<IAssemblyRuntimeDetector, AssemblyRuntimeDetector>();

builder.Services.AddSingleton<IProcessRunner, SystemProcessRunner>();

builder.Services.AddScoped<IFileSystemService, FileSystemService>();

builder.Services.AddScoped<LogDownloadService>();

builder.Services.AddScoped<IReverseProxyManagerService, ReverseProxyManagerService>();
builder.Services.AddSingleton(provider => new WebSitesConfigurationService(provider.GetRequiredService<ILogger<WebSitesConfigurationService>>(), varDirectory));
builder.Services.AddSingleton<IWebSiteHostingService, WebSiteHostingService>();
builder.Services.AddSingleton(sp => (IHostedService)sp.GetRequiredService<IWebSiteHostingService>());

// DSM's nginx proxies over loopback and appends the client last to X-Forwarded-For: the default ForwardLimit of 1
// reads only that entry, so the login throttle, keyed by client address, sees the real, unspoofable address. nginx also terminates TLS:
// without XForwardedProto, Request.Scheme is always http and the hub's origin check refuses every HTTPS page. Only the
// loopback proxies below may set either header, so a client cannot spoof them.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownProxies.Add(IPAddress.Loopback);
    options.KnownProxies.Add(IPAddress.IPv6Loopback);
});

var app = builder.Build();

// Program sits in the global namespace, outside the Askyl.Dsm level override: the root component names the category
var applicationLogger = app.Services.GetRequiredService<ILogger<App>>();
LogApplicationStarting(applicationLogger, ApplicationVersion.Current);

// Hosted sites run as this same user. Production only: a debugger must still attach to a local run, and the tests'
// host must stay inspectable
if (OperatingSystem.IsLinux() && app.Environment.IsProduction())
{
    if (ProcessHardening.TryForbidSameUserInspection(out var prctlError))
    {
        LogProcessMemoryClosed(applicationLogger);
    }
    else
    {
        LogProcessMemoryNotClosed(applicationLogger, prctlError);
    }
}

app.ApplyDsmSystemCulture();

// First: every later middleware sees the path without the prefix
app.UsePathBase(ApplicationConstants.ApplicationUrlSubPath);

// Must precede any middleware reading the client address — notably the login throttle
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

// No UseHsts: /adwh shares DSM's host name, and HSTS covers that name on every port, DSM over HTTP and every HTTP-only
// service of the NAS included. DSM's own HSTS setting decides
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStatusCodePagesWithReExecute(ApplicationConstants.NotFoundPagePath, NotFoundPageQueryFormat, createScopeForStatusCodePages: true);

// No UseHttpsRedirection: no HTTPS port binds in this process, and DSM's nginx does not redirect /adwh either
// (measured), so the login page offers HTTPS itself. The cookies stay Secure on purpose.

app.Use((context, next) =>
{
    context.Response.Headers.Append(XContentTypeOptionsName, XContentTypeOptions);
    context.Response.Headers.Append(XFrameOptionsName, XFrameOptions);
    context.Response.Headers.Append(ReferrerPolicyName, ReferrerPolicy);
    context.Response.Headers.Append(ContentSecurityPolicyName, ContentSecurityPolicy);
    return next();
});

// Sets the WebSocket feature for the long-polling check below; the hub's own pipeline finds it already set
app.UseWebSockets();

// A stopping server refuses the hub: SignalR closes every circuit as the stop begins and the browser reconnects at once.
// A negotiation it still accepted ended in a refused WebSocket, which Blazor shows as its error bar; a refused
// negotiation is the one failure blazor.web.js reports quietly, as when the server is already gone
var stopping = app.Lifetime.ApplicationStopping;

app.Use((context, next) =>
{
    if (stopping.IsCancellationRequested && context.Request.Path.StartsWithSegments(BlazorHubPath, StringComparison.OrdinalIgnoreCase))
    {
        context.Features.Get<IStatusCodePagesFeature>()?.Enabled = false;
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        return Task.CompletedTask;
    }

    return next();
});

// WebSockets only: long polling would be a second, unmeasured transport carrying the circuit. Only the hub's own path
// is refused, trailing slash included since routing matches it too: negotiate, disconnect and the initializers live
// below it and stay reachable
app.Use((context, next) =>
{
    if (String.Equals(context.Request.Path.Value?.TrimEnd('/'), BlazorHubPath, StringComparison.OrdinalIgnoreCase) && !context.WebSockets.IsWebSocketRequest)
    {
        // Not re-executed to the not-found page: a POST would reach it as a 405
        context.Features.Get<IStatusCodePagesFeature>()?.Enabled = false;
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return Task.CompletedTask;
    }

    return next();
});

// The page's own origin only: the circuit's session comes from a cookie, and cookies ignore ports, so a page on the
// NAS's name and another port (a hosted site, a container) could open a circuit with the administrator's session.
// Browsers send Origin with every WebSocket handshake and every POST, the negotiation's included; the expected origin
// is the request's as this process sees it after the forwarded headers, which carry nginx's scheme and the browser's Host.
// Seen over HTTP, the HTTPS page of that same host and port is accepted too: a proxy that ends TLS in front of DSM
// reaches it over HTTP, and only that proxy serves HTTPS there. Never the reverse, which would be a downgrade
var originRefusalLog = app.Services.GetRequiredKeyedService<PartitionedRateLimiter<string>>(ApplicationConstants.RateLimitPolicyCircuitOriginLog);

// Origin and Host are anyone's text: the log keeps no more of either than a real origin needs
static string ForLog(string origin) => origin.Length > MaxLoggedOriginLength ? origin[..MaxLoggedOriginLength] : origin;

app.Use((context, next) =>
{
    var path = context.Request.Path.Value?.TrimEnd('/');

    if (!String.Equals(path, BlazorHubPath, StringComparison.OrdinalIgnoreCase) && !String.Equals(path, BlazorHubNegotiatePath, StringComparison.OrdinalIgnoreCase))
    {
        return next();
    }

    var origin = context.Request.Headers.Origin.ToString();
    var ownOrigin = $"{context.Request.Scheme}{Uri.SchemeDelimiter}{context.Request.Host}";

    if (String.Equals(origin, ownOrigin, StringComparison.OrdinalIgnoreCase)
        || (!context.Request.IsHttps && String.Equals(origin, $"{Uri.UriSchemeHttps}{Uri.SchemeDelimiter}{context.Request.Host}", StringComparison.OrdinalIgnoreCase)))
    {
        return next();
    }

    var clientAddress = LoginRateLimitPolicy.ResolvePartitionKey(context);

    // Anyone can send this: one refusal line per client address and window, whatever their number
    if (LoginRateLimitPolicy.MayLog(originRefusalLog, clientAddress))
    {
        LogCircuitOriginRefused(applicationLogger, clientAddress, ForLog(origin), ForLog(ownOrigin));
    }

    context.Features.Get<IStatusCodePagesFeature>()?.Enabled = false;
    context.Response.StatusCode = StatusCodes.Status403Forbidden;
    return Task.CompletedTask;
});

app.UseRouting();

app.MapErrorEndpoints();
app.MapSessionEndpoints();
app.MapLogEndpoints();

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();

// The values only this file uses, as members of Program so the tests can read them
public partial class Program
{
    #region Constants

    /// <summary>
    /// The environment the test host runs in: not Development, whose branch skips the exception handler under test.
    /// </summary>
    internal const string TestingEnvironmentName = "Testing";

    /// <summary>
    /// Kept apart from the path: the middleware assigns the path to Request.Path verbatim, so an embedded query matches no route.
    /// </summary>
    private const string NotFoundPageQueryFormat = "?" + ApplicationConstants.NotFoundPageStatusParameter + "={0}";

    /// <summary>
    /// The Blazor hub's path below the path base; the circuit's WebSocket connects here.
    /// </summary>
    internal const string BlazorHubPath = "/" + ApplicationConstants.BlazorHubRelativePath;

    /// <summary>
    /// The hub's negotiation, which SignalR maps below the hub's path.
    /// </summary>
    internal const string BlazorHubNegotiatePath = BlazorHubPath + "/negotiate";

    /// <summary>
    /// Under the package's var folder on the NAS, beside the scripts' logs; else relative to the working directory. The
    /// date goes before the extension.
    /// </summary>
    private const string ApplicationLogFilePath = LogConstants.LogsDirectoryName + "/adwh-.txt";

    /// <summary>
    /// A local run's log, in the project's folder.
    /// </summary>
    private const string DevelopmentLogFilePath = LogConstants.LogsDirectoryName + "/log-.txt";

    /// <summary>
    /// Every line's format, which compare-logs.sh parses: timestamp, level, event id.
    /// </summary>
    private const string LogOutputTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [EventId:{EventId}] {Message:lj}{NewLine}{Exception}";

    private const long LogFileSizeLimitBytes = 10 * 1024 * 1024;

    private const int RetainedLogFileCount = 7;

    /// <summary>
    /// The hosted sites' output, beside the application's log, in both environments: rolled and capped on its own, so a
    /// verbose site rotates only its own lines away.
    /// </summary>
    private const string SiteOutputLogFilePath = LogConstants.LogsDirectoryName + "/sites-.txt";

    private const long SiteOutputLogFileSizeLimitBytes = 10 * 1024 * 1024;

    private const int RetainedSiteOutputLogFileCount = 5;

    /// <summary>
    /// The property Serilog's Microsoft logging bridge stores the event id in, and the id's own field inside it.
    /// </summary>
    private const string EventIdPropertyName = "EventId";

    private const string EventIdIdPropertyName = "Id";

    private const int LogFlushIntervalSeconds = 1;

    private const UnixFileMode LogDirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private const string MicrosoftLogCategory = "Microsoft";

    private const string SystemLogCategory = "System";

    private const string ApplicationLogCategory = "Askyl.Dsm";

    internal const string XContentTypeOptionsName = "X-Content-Type-Options";

    private const string XContentTypeOptions = "nosniff";

    internal const string XFrameOptionsName = "X-Frame-Options";

    private const string XFrameOptions = "SAMEORIGIN";

    private const string ReferrerPolicyName = "Referrer-Policy";

    private const string ReferrerPolicy = "strict-origin-when-cross-origin";

    internal const string ContentSecurityPolicyName = "Content-Security-Policy";

    /// <summary>
    /// Both 'unsafe-inline' grants are load-bearing: App.razor's inline Blazor.start() bootstrap, which configures the
    /// circuit's transport, and FluentUI's inline styles.
    /// </summary>
    private const string ContentSecurityPolicy = "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self' data:;";

    /// <summary>
    /// Added to <see cref="WebSiteConstants.MaxProcessTimeoutSeconds"/> for the host's own shutdown; start-stop-status waits for both.
    /// </summary>
    internal const int HostShutdownMarginSeconds = 5;

    /// <summary>
    /// The largest request body Kestrel accepts. The bodies read here are the ticket's form, about 70 bytes, and Blazor's
    /// disconnect beacon, a circuit identifier of about 220 characters in a multipart form.
    /// </summary>
    internal const long MaxRequestBodyBytes = 4 * 1024;

    /// <summary>
    /// The most of a refused hub request's origins the log keeps: the browser's Origin and Host are anyone's text, a
    /// real origin is far shorter.
    /// </summary>
    internal const int MaxLoggedOriginLength = 128;

    #endregion

    #region Logging

    // ILogger qualified: this file also imports Serilog, which declares its own
    /// <summary>
    /// Logs the full version at startup, so every log archive names the build that wrote it.
    /// </summary>
    [LoggerMessage(EventId = 3000001, Level = LogLevel.Information, Message = "Application starting, version {Version}")]
    private static partial void LogApplicationStarting(Microsoft.Extensions.Logging.ILogger logger, string version);

    /// <summary>
    /// Logs that other processes of the package user, hosted sites included, can no longer read this one's memory.
    /// </summary>
    [LoggerMessage(EventId = 3000002, Level = LogLevel.Information, Message = "Process memory closed to other processes of the same user")]
    private static partial void LogProcessMemoryClosed(Microsoft.Extensions.Logging.ILogger logger);

    /// <summary>
    /// Logs that the kernel refused to close this process's memory to other processes of the same user.
    /// </summary>
    [LoggerMessage(EventId = 3000003, Level = LogLevel.Warning, Message = "Process memory stays readable by other processes of the same user: prctl failed with errno {Error}")]
    private static partial void LogProcessMemoryNotClosed(Microsoft.Extensions.Logging.ILogger logger, int error);

    /// <summary>
    /// Logs a hub request refused because its origin, empty when the browser sent none, is not the page's own; at most one
    /// line per client address and window, each origin cut to <see cref="MaxLoggedOriginLength"/>.
    /// </summary>
    [LoggerMessage(EventId = 3000004, Level = LogLevel.Warning, Message = "Circuit refused for client {ClientAddress}: origin '{Origin}' is not the page's own, {OwnOrigin}")]
    private static partial void LogCircuitOriginRefused(Microsoft.Extensions.Logging.ILogger logger, string clientAddress, string origin, string ownOrigin);

    #endregion
}

namespace Askyl.Dsm.WebHosting.Constants.Application;

/// <summary>
/// Application settings constants; website hosting ones live in <see cref="WebSiteConstants"/>.
/// </summary>
public static class ApplicationConstants
{
    #region Configuration Files

    public const string SettingsFileName = "appsettings.json";

    public const string ChannelVersionKey = "Download:ChannelVersion";

    public const string DefaultConfigurationVersion = "1.0";

    #endregion

    #region HTTP Client

    public const string HttpClientName = "UiClient";

    /// <summary>
    /// The browser's client for what may wait for a site to stop: stopping, editing or removing it.
    /// </summary>
    public const string SiteOperationHttpClientName = "UiSiteOperation";

    /// <summary>
    /// The only HTTP client with the loopback certificate policy.
    /// </summary>
    public const string DsmHttpClientName = "Dsm";

    /// <summary>
    /// The browser's: must exceed a site's shutdown timeout (<see cref="WebSiteConstants.DefaultProcessTimeoutSeconds"/>), or it gives
    /// up on a stop first, and a login's <see cref="DsmLoginTimeoutSeconds"/> plus a full diagnostic.
    /// </summary>
    public const int HttpClientTimeoutSeconds = 25;

    /// <summary>
    /// The browser's wait on <see cref="SiteOperationHttpClientName"/>: a stop may take a site's whole shutdown timeout,
    /// up to <see cref="WebSiteConstants.MaxProcessTimeoutSeconds"/>, and the rest of the operation keeps the ordinary
    /// budget. nginx's proxy_read_timeout on /adwh must cover it.
    /// </summary>
    public const int SiteOperationTimeoutSeconds = WebSiteConstants.MaxProcessTimeoutSeconds + HttpClientTimeoutSeconds;

    /// <summary>
    /// Per network step of the DSM diagnostic; its three steps run in sequence and must fit in <see cref="HttpClientTimeoutSeconds"/>.
    /// </summary>
    public const int DsmDiagnosticStepTimeoutSeconds = 3;

    /// <summary>
    /// Measured on a Virtual DSM: a login takes under a second, refusing a wrong password 4.5 to 6.6 s. With the
    /// diagnostic that follows a timeout, it must fit in <see cref="HttpClientTimeoutSeconds"/>.
    /// </summary>
    public const int DsmLoginTimeoutSeconds = 10;

    /// <summary>
    /// A .NET release lookup's whole budget, Microsoft's index and a channel's releases together: it must end within
    /// <see cref="HttpClientTimeoutSeconds"/>, so the browser hears why rather than giving up first.
    /// </summary>
    public const int ReleaseLookupTimeoutSeconds = 20;

    #endregion

    #region Runtime Path

    public const string RuntimesRootPath = "../runtimes";

    #endregion

    #region Application Paths & Routing

    public const string ApplicationUrlSubPath = "/adwh";

    public const string HomePagePath = "";

    public const string LoginPagePath = "login";

    /// <summary>
    /// Both the status code page's route and the path the status code pages middleware re-executes against.
    /// </summary>
    public const string NotFoundPagePath = "/not-found";

    /// <summary>
    /// Kept apart from the path: the middleware assigns the path to Request.Path verbatim, so an embedded query matches no route.
    /// </summary>
    public const string NotFoundPageQueryFormat = "?status={0}";

    public const string NotFoundPageStatusParameter = "status";

    /// <summary>
    /// The Blazor hub's path below the path base; the circuit's WebSocket connects here.
    /// </summary>
    public const string BlazorHubPath = "/" + BlazorHubRelativePath;

    /// <summary>
    /// The hub's path as the browser resolves it against the page's base href.
    /// </summary>
    public const string BlazorHubRelativePath = "_blazor";

    /// <summary>
    /// The folder of wwwroot holding the license texts the licenses dialog shows.
    /// </summary>
    public const string LicensesFolder = "licenses";

    #endregion

    #region Session & Authentication

    public const string DsmSessionKey = "DsmSid";

    /// <summary>
    /// Session validation fetches this user through SYNO.Core.User.get.
    /// </summary>
    public const string DsmUsernameKey = "DsmUsername";

    /// <summary>
    /// Idle timeout.
    /// </summary>
    public const int SessionTimeoutMinutes = 30;

    /// <summary>
    /// DSM's minimum session timeout, so an expired session is caught promptly without a DSM call per request.
    /// </summary>
    public const int SessionValidationTtlMinutes = 1;

    /// <summary>
    /// The SID is appended, so one session's validity never answers for another's.
    /// </summary>
    public const string SessionValidationCacheKeyPrefix = "dsm-session-valid:";

    /// <summary>
    /// Random bytes in a session identifier and in a sign-in ticket, written as hexadecimal.
    /// </summary>
    public const int SessionTokenBytes = 32;

    /// <summary>
    /// Seconds a signed-in circuit's ticket stays redeemable: the browser posts it at once.
    /// </summary>
    public const int SessionTicketLifetimeSeconds = 30;

    /// <summary>
    /// Cache key prefix of a pending sign-in ticket.
    /// </summary>
    public const string SessionTicketCacheKeyPrefix = "adwh-session-ticket:";

    /// <summary>
    /// Cache key prefix of a session, keyed by the identifier the session cookie carries.
    /// </summary>
    public const string SessionCacheKeyPrefix = "adwh-session:";

    /// <summary>
    /// The session cookie: an opaque identifier only, the session itself stays on the server. <c>__Host-</c> forbids a
    /// Domain attribute, so no subdomain can set it.
    /// </summary>
    public const string SessionCookieName = "__Host-ADWH.Session";

    /// <summary>
    /// The minimal endpoint the browser posts a sign-in ticket to, below the path base.
    /// </summary>
    public const string SessionRotateRoute = "session/rotate";

    /// <summary>
    /// The form field carrying the ticket.
    /// </summary>
    public const string SessionTicketFormField = "t";

    /// <summary>
    /// ASP.NET Core cannot rotate the session key, so this token ties a session to the browser that signed in.
    /// </summary>
    public const string SessionBindingKey = "SessionBinding";

    /// <summary>
    /// Issued afresh at every login, so a planted session cookie never carries it.
    /// </summary>
    public const string SessionBindingCookieName = "ADWH.Binding";

    public const int SessionBindingTokenBytes = 32;

    /// <summary>
    /// The device token DSM gave this browser at its last login, presented at the next: DSM's Account Protection then
    /// counts it as a client it trusts, which stays able to sign in while wrong passwords lock the account for others.
    /// </summary>
    public const string DeviceTokenCookieName = "ADWH.Device";

    /// <summary>
    /// Kept across sign-outs, as DSM keeps trusting the browser; a token DSM has forgotten is replaced at the next login.
    /// </summary>
    public const int DeviceTokenCookieDays = 365;

    public const string RateLimitPolicyLogin = "login-throttle";

    /// <summary>
    /// Partitioned like login but in its own bucket, so re-running the diagnostic never spends a login attempt.
    /// </summary>
    public const string RateLimitPolicyDiagnostic = "diagnostic-throttle";

    /// <summary>
    /// Per client, within <see cref="LoginRateLimitWindowMinutes"/>.
    /// </summary>
    public const int LoginRateLimitPermitLimit = 5;

    public const int LoginRateLimitWindowMinutes = 1;

    /// <summary>
    /// Clients without a known address share this bucket: throttled together rather than unlimited.
    /// </summary>
    public const string RateLimitUnknownPartitionKey = "unknown-client";

    #endregion

    #region UI Interaction

    public const int DoubleClickTimeoutMilliseconds = 400;

    /// <summary>
    /// After this wait the loading overlay counts the seconds: a login may take <see cref="DsmLoginTimeoutSeconds"/>,
    /// and a still screen that long reads as frozen.
    /// </summary>
    public const int LoadingElapsedThresholdSeconds = 5;

    #endregion

    #region File Operations

    public const string WriteTestFileName = ".write_test";

    #endregion

    #region Request Tracking

    public const string XRequestIdHeaderName = "X-Request-ID";

    /// <summary>
    /// HttpContext.Items key.
    /// </summary>
    public const string RequestIdItemKey = "RequestId";

    #endregion

    #region Build Version

    /// <summary>
    /// Separates the version from the build metadata (the commit) in an informational version.
    /// </summary>
    public const char BuildMetadataSeparator = '+';

    /// <summary>
    /// Git's default abbreviation.
    /// </summary>
    public const int ShortCommitLength = 7;

    /// <summary>
    /// The argument is the full commit hash.
    /// </summary>
    public const string RepositoryCommitUrlFormat = "https://github.com/brice-fromentin/ASkyl.Dsm.WebHosting/commit/{0}";

    /// <summary>
    /// Passed from the server to the WASM client through <c>Blazor.start()</c>.
    /// </summary>
    public const string DsmHttpsPortEnvironmentVariable = "ADWH_DSM_HTTPS_PORT";

    /// <summary>
    /// DSM's URL for local debugging; unset on the NAS, which reaches DSM over loopback.
    /// </summary>
    public const string DsmUrlEnvironmentVariable = "ADWH_DSM_URL";

    /// <summary>
    /// Local debugging only: SHA-256 (64 hex digits, no colons) of a DSM certificate the machine does not trust.
    /// </summary>
    public const string DsmCertificateSha256EnvironmentVariable = "ADWH_DSM_CERT_SHA256";

    #endregion
}

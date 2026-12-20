namespace Askyl.Dsm.WebHosting.Constants.Application;

/// <summary>
/// Application settings constants; website hosting ones live in <see cref="WebSiteConstants"/>.
/// </summary>
public static class ApplicationConstants
{
    #region Configuration Files

    public const string ChannelVersionKey = "Download:ChannelVersion";

    /// <summary>
    /// The package's var folder, which DSM keeps across upgrades: start-stop-status exports it, and websites.json and the
    /// logs live there. Unset in a local run, which keeps them beside the application; the tests point it at a folder of
    /// their own (ApplicationHostFactory).
    /// </summary>
    public const string VarDirectoryVariable = "ADWH_VAR_DIR";

    #endregion

    #region HTTP Client

    /// <summary>
    /// The only HTTP client with the loopback certificate policy.
    /// </summary>
    public const string DsmHttpClientName = "Dsm";

    /// <summary>
    /// The budget of each DSM call a sign-in makes (handshake, login, administrator check, preferences) and of a session
    /// check. Measured on a Virtual DSM: a login takes under a second, refusing a wrong password 4.5 to 6.6 s.
    /// </summary>
    public const int DsmLoginTimeoutSeconds = 10;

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
    /// The query parameter that carries the original status code to the not-found page.
    /// </summary>
    public const string NotFoundPageStatusParameter = "status";

    /// <summary>
    /// The hub's path as the browser resolves it against the page's base href.
    /// </summary>
    public const string BlazorHubRelativePath = "_blazor";

    #endregion

    #region Session & Authentication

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
    /// The log archive's download, below the path base: the home page links to it, the endpoint checks the session.
    /// </summary>
    public const string LogArchiveRoute = "logs/archive";

    /// <summary>
    /// The form field carrying the ticket.
    /// </summary>
    public const string SessionTicketFormField = "t";

    /// <summary>
    /// The device token DSM gave this browser at its last login, presented at the next: DSM's Account Protection then
    /// counts it as a client it trusts, which stays able to sign in while wrong passwords lock the account for others.
    /// </summary>
    public const string DeviceTokenCookieName = "ADWH.Device";

    /// <summary>
    /// The sign-in's attempts within a minute, per client address, each spending one.
    /// </summary>
    public const string RateLimitPolicyLogin = "login-throttle";

    /// <summary>
    /// The sign-in's failures within an hour, per client address: checked before an attempt, spent only by one that fails.
    /// </summary>
    public const string RateLimitPolicyLoginFailures = "login-failures-throttle";

    /// <summary>
    /// Partitioned like login but in its own bucket, so re-running the diagnostic never spends a login attempt.
    /// </summary>
    public const string RateLimitPolicyDiagnostic = "diagnostic-throttle";

    /// <summary>
    /// The ticket's redemption, which anyone can post to: per client address, checked before the form is read.
    /// </summary>
    public const string RateLimitPolicySessionRotate = "session-rotate-throttle";

    /// <summary>
    /// The redemption's refusals, logged once per client address and window rather than once per request.
    /// </summary>
    public const string RateLimitPolicySessionRotateLog = "session-rotate-log-throttle";

    /// <summary>
    /// The hub's origin refusals, logged once per client address and window rather than once per request.
    /// </summary>
    public const string RateLimitPolicyCircuitOriginLog = "circuit-origin-log-throttle";

    /// <summary>
    /// The log archive's refusals, logged once per client address and window rather than once per request.
    /// </summary>
    public const string RateLimitPolicyLogArchiveLog = "log-archive-log-throttle";

    /// <summary>
    /// The sign-in's throttle refusals, logged once per client address and window rather than once per attempt.
    /// </summary>
    public const string RateLimitPolicyLoginThrottledLog = "login-throttled-log-throttle";

    /// <summary>
    /// The DSM re-check's throttle refusals, logged once per client address and window rather than once per click.
    /// </summary>
    public const string RateLimitPolicyDiagnosticRecheckLog = "diagnostic-recheck-log-throttle";

    /// <summary>
    /// The circuit gate's refusals, logged once per client address and window rather than once per circuit.
    /// </summary>
    public const string RateLimitPolicyCircuitActivityLog = "circuit-activity-log-throttle";

    /// <summary>
    /// Clients without a known address share this bucket: throttled together rather than unlimited.
    /// </summary>
    public const string RateLimitUnknownPartitionKey = "unknown-client";

    #endregion
}

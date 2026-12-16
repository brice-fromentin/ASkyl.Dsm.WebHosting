namespace Askyl.Dsm.WebHosting.Constants.Application;

public static class WebSiteConstants
{
    #region Configuration Files

    public const string ConfigurationFileName = "websites.json";

    #endregion

    #region Environment & Runtime

    public const string DefaultEnvironment = "Production";

    public const string AspNetCoreUrlsEnvironmentVariable = "ASPNETCORE_URLS";

    public const string AspNetCoreEnvironmentVariable = "ASPNETCORE_ENVIRONMENT";

    public const string DotnetExecutable = "dotnet";

    #endregion

    #region Channel

    /// <summary>
    /// Lifecycle commands queued per site.
    /// </summary>
    public const int CommandChannelCapacity = 16;

    #endregion

    #region Process Lifecycle

    /// <summary>
    /// Time a site gets to stop after SIGTERM before it is killed; the .NET host itself would wait up to 30 s.
    /// </summary>
    public const int DefaultProcessTimeoutSeconds = 10;

    public const int MinProcessTimeoutSeconds = DefaultProcessTimeoutSeconds;

    public const int MaxProcessTimeoutSeconds = 120;

    /// <summary>
    /// Added to <see cref="MaxProcessTimeoutSeconds"/> for the host's own shutdown; start-stop-status waits for both.
    /// </summary>
    public const int HostShutdownMarginSeconds = 5;

    public const int ProcessKillCleanupDelayMs = 500;

    public const int MillisecondsPerSecond = 1000;

    #endregion

    #region Port Configuration

    public const int DefaultPublicPort = 443;

    /// <summary>
    /// The public port proposed for HTTP, as <see cref="DefaultPublicPort"/> is for HTTPS.
    /// </summary>
    public const int DefaultHttpPublicPort = 80;

    /// <summary>
    /// Allowed as public ports although below <see cref="MinWebApplicationPort"/>.
    /// </summary>
    public static readonly int[] WellKnownWebPorts = [80, 443];

    /// <summary>
    /// Lower ports belong to system services.
    /// </summary>
    public const int MinWebApplicationPort = 1024;

    public const int MaxWebApplicationPort = 65535;

    /// <summary>
    /// The package's range, declared to DSM in <c>adwh.sc</c>: DSM's reverse proxy then refuses a rule listening on it
    /// (measured on DSM 7.2.2). The SPK scripts and files repeat these values; <c>ServiceConfigurationTests</c> holds them
    /// together.
    /// </summary>
    public const int ReservedPortFirst = 64000;

    public const int ReservedPortLast = 64099;

    public const int AdminUiPort = ReservedPortFirst;

    /// <summary>
    /// Sites get the first free port from here to <see cref="ReservedPortLast"/>, assigned by the server.
    /// </summary>
    public const int FirstSitePort = ReservedPortFirst + 1;

    #endregion

    #region Validation Patterns

    /// <summary>
    /// Dot-separated alphanumeric labels; a hyphen is allowed except at a label's ends.
    /// </summary>
    public const string HostNamePattern = @"^[a-zA-Z0-9]([a-zA-Z0-9\-]*[a-zA-Z0-9])?(\.[a-zA-Z0-9]([a-zA-Z0-9\-]*[a-zA-Z0-9])?)*$";

    #endregion

    #region File Extensions

    /// <summary>
    /// Temporary file of the atomic write.
    /// </summary>
    public const string ConfigurationTempExtension = ".tmp";

    #endregion
}

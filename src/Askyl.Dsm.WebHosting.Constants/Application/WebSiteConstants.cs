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

    /// <summary>
    /// Read by the .NET runtime at startup; an environment variable takes precedence over the application's
    /// runtimeconfig.json.
    /// </summary>
    public const string DotnetGcServerEnvironmentVariable = "DOTNET_gcServer";

    public const string DotnetGcConcurrentEnvironmentVariable = "DOTNET_gcConcurrent";

    public const string DotnetSettingDisabled = "0";

    public const string DotnetSettingEnabled = "1";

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

    public const int ProcessKillCleanupDelayMs = 500;

    public const int MillisecondsPerSecond = 1000;

    #endregion

    #region Port Configuration

    public const int DefaultPublicPort = 443;

    /// <summary>
    /// Allowed as public ports although below <see cref="MinWebApplicationPort"/>.
    /// </summary>
    public static readonly int[] WellKnownWebPorts = [80, 443];

    /// <summary>
    /// Lower ports belong to system services.
    /// </summary>
    public const int MinWebApplicationPort = 1024;

    public const int MaxWebApplicationPort = 65535;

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

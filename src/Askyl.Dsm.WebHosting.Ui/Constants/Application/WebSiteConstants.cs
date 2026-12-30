namespace Askyl.Dsm.WebHosting.Ui.Constants.Application;

public static class WebSiteConstants
{
    #region Process Lifecycle

    /// <summary>
    /// Time a site gets to stop after SIGTERM before it is killed; the .NET host itself would wait up to 30 s.
    /// </summary>
    public const int DefaultProcessTimeoutSeconds = 10;

    public const int MaxProcessTimeoutSeconds = 120;

    #endregion

    #region Port Configuration

    public const int DefaultPublicPort = 443;

    /// <summary>
    /// The package's range, declared to DSM in <c>adwh.sc</c>: DSM's reverse proxy then refuses a rule listening on it
    /// (measured on DSM 7.2.2). The SPK scripts and files repeat these values; <c>ServiceConfigurationTests</c> holds them
    /// together. The admin UI listens on the first, <c>ADMIN_UI_PORT</c> in <c>common-functions.sh</c>.
    /// </summary>
    public const int ReservedPortFirst = 64000;

    public const int ReservedPortLast = 64099;

    /// <summary>
    /// The host a hosted site listens on and DSM's reverse proxy forwards to: the site's process and its rule must agree.
    /// </summary>
    public const string SiteHost = "localhost";

    #endregion

    #region Site Environment

    /// <summary>
    /// Set by the package on every site's process, from its port: the address its rule forwards to.
    /// </summary>
    public const string AspNetCoreUrlsVariable = "ASPNETCORE_URLS";

    /// <summary>
    /// Set by the package on every site's process, from its Environment field.
    /// </summary>
    public const string AspNetCoreEnvironmentVariable = "ASPNETCORE_ENVIRONMENT";

    /// <summary>
    /// Between two levels of a setting's name in .NET's configuration, which reads <see cref="EnvironmentLevelSeparator"/>
    /// in a variable's name as the same.
    /// </summary>
    public const string ConfigurationLevelSeparator = ":";

    public const string EnvironmentLevelSeparator = "__";

    #endregion
}

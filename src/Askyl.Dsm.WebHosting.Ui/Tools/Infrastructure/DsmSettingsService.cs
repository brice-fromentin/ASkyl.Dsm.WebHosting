using System.Net;
using System.Text.Json;
using Askyl.Dsm.WebHosting.Ui.Constants.DSM.System;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;

namespace Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

/// <summary>
/// Reads DSM's endpoint (at startup and on <see cref="Reload"/>) and the language of synoinfo.conf (at startup): loopback
/// on DSM.json's HTTPS port on a NAS, ADWH_DSM_URL on a developer machine.
/// </summary>
public sealed partial class DsmSettingsService(ILogger<DsmSettingsService> logger, IFileReader fileReader, IConfiguration configuration) : IDsmSettingsService
{
    #region Constants

    internal const string SynoInfoConfPath = "/etc/synoinfo.conf";

    /// <summary>
    /// Holds DSM's HTTPS port.
    /// </summary>
    internal const string DsmWebConfigPath = "/usr/syno/etc/www/DSM.json";

    /// <summary>
    /// A DSM language code, or <see cref="SystemDefaults.DefaultLanguage"/> to follow the browser.
    /// </summary>
    internal const string KeyLanguage = "language";

    /// <summary>
    /// Object holding the HTTPS settings in DSM.json.
    /// </summary>
    private const string KeyDsmWebConfigSsl = "ssl";

    private const string KeyDsmWebConfigPort = "port";

    /// <summary>
    /// Configuration key overriding <see cref="DsmWebConfigPath"/>.
    /// </summary>
    internal const string ConfigKeyWebConfigPath = "DsmSettings:WebConfigPath";

    /// <summary>
    /// Configuration key overriding <see cref="SynoInfoConfPath"/>.
    /// </summary>
    internal const string ConfigKeySynoInfoPath = "DsmSettings:ConfigPath";

    /// <summary>
    /// Address of DSM on the NAS itself, where nothing on the network can intercept the traffic.
    /// </summary>
    internal const string LoopbackAddress = "127.0.0.1";

    /// <summary>
    /// DSM's documented default, used when DSM.json gives none.
    /// </summary>
    private const int DefaultHttpsPort = 5001;

    /// <summary>
    /// DSM's URL for local debugging; unset on the NAS, which reaches DSM over loopback.
    /// </summary>
    internal const string DsmUrlEnvironmentVariable = "ADWH_DSM_URL";

    #endregion

    /// <summary>
    /// The DSM endpoint (127.0.0.1 on the NAS, the host of ADWH_DSM_URL on a developer machine) and the raw DSM language
    /// code, "def" for the browser's language.
    /// </summary>
    private sealed record Preferences(string Server, int Port, string Language);

    // Swapped whole by Reload, so a reader sees one read's values, never a mix of two
    private volatile Preferences _preferences = ReadSettings(logger, fileReader, configuration);

    public string Server => _preferences.Server;

    public int Port => _preferences.Port;

    public string Language => _preferences.Language;

    // The watcher and a diagnostic run both reload: one at a time, or the one that read the older file could land last
    private readonly Lock _reloadLock = new();

    public void Reload()
    {
        lock (_reloadLock)
        {
            // The language is kept: the culture it sets is applied once, at startup
            _preferences = ReadSettings(logger, fileReader, configuration, _preferences.Language);
        }
    }

    /// <summary>
    /// The path of DSM's web configuration (DSM.json), or the override in DsmSettings:WebConfigPath.
    /// </summary>
    public static string WebConfigPath(IConfiguration configuration) => configuration.GetValue<string>(ConfigKeyWebConfigPath) ?? DsmWebConfigPath;

    static Preferences ReadSettings(ILogger<DsmSettingsService> logger, IFileReader fileReader, IConfiguration configuration, string? knownLanguage = null)
    {
        var language = knownLanguage ?? ReadLanguage(logger, fileReader, configuration);

        if (configuration[DsmUrlEnvironmentVariable] is { Length: > 0 } url)
        {
            // A developer's mistake: stopping the start says so more plainly than a diagnostic could
            if (!Uri.TryCreate(url, UriKind.Absolute, out var dsm) || dsm.Scheme != Uri.UriSchemeHttps)
            {
                throw new InvalidOperationException($"{DsmUrlEnvironmentVariable} must be an absolute https URL, such as https://nas.example:5001.");
            }

            // Punycode, as the HTTP client sends it; an IPv6 literal keeps the brackets a URL needs, which the certificate policy strips
            var host = dsm.HostNameType == UriHostNameType.IPv6 ? dsm.Host : dsm.IdnHost;

            LogReachingDsmFromUrl(logger, host, dsm.Port);

            return new(host, dsm.Port, language);
        }

        var port = ReadLoopbackPort(logger, fileReader, configuration);

        LogReachingDsmOverLoopback(logger, port);

        return new(LoopbackAddress, port, language);
    }

    static string ReadLanguage(ILogger<DsmSettingsService> logger, IFileReader fileReader, IConfiguration configuration)
    {
        var configuredPath = configuration.GetValue<string>(ConfigKeySynoInfoPath);
        var configPath = configuredPath ?? SynoInfoConfPath;

        LogResolvingConfigPath(logger, configPath, configuredPath != null);

        // A developer machine has no synoinfo.conf, and the default language defers to the browser's
        if (!fileReader.FileExists(configPath))
        {
            LogConfigurationFileNotFound(logger, configPath);
            return SystemDefaults.DefaultLanguage;
        }

        try
        {
            var settings = fileReader.ReadAllLines(configPath)
                                     .Where(x => x.Contains('='))
                                     .ToDictionary(k => k.Split(['='], 2)[0], v => v.Split(['='], 2)[1].Replace("\"", String.Empty));

            LogConfigurationLoaded(logger, settings.Count);

            return settings.TryGetValue(KeyLanguage, out var language) && language.Length > 0 ? language : SystemDefaults.DefaultLanguage;
        }
        catch (Exception ex)
        {
            LogSettingsReadFailed(logger, ex);
            return SystemDefaults.DefaultLanguage;
        }
    }

    // Not synoinfo.conf: its external_port_dsm_https is the router's public port, untouched when DSM's port moves.
    // A wrong port fails closed: the certificate policy accepts loopback only where root holds the listener
    static int ReadLoopbackPort(ILogger<DsmSettingsService> logger, IFileReader fileReader, IConfiguration configuration)
    {
        var path = WebConfigPath(configuration);
        Exception? failure = null;

        try
        {
            if (fileReader.FileExists(path))
            {
                using var document = JsonDocument.Parse(String.Join('\n', fileReader.ReadAllLines(path)));

                if (document.RootElement.TryGetProperty(KeyDsmWebConfigSsl, out var ssl)
                    && ssl.TryGetProperty(KeyDsmWebConfigPort, out var port)
                    && port.TryGetInt32(out var value)
                    && value is > IPEndPoint.MinPort and <= IPEndPoint.MaxPort)
                {
                    return value;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            failure = ex;
        }

        LogWebConfigurationUnreadable(logger, DefaultHttpsPort, path, failure);

        return DefaultHttpsPort;
    }

    #region Logging

    /// <summary>
    /// Logs that the DSM configuration file was not found at the expected path.
    /// </summary>
    [LoggerMessage(EventId = 2800001, Level = LogLevel.Warning, Message = "Configuration file not found: {ConfigurationFileName}")]
    private static partial void LogConfigurationFileNotFound(ILogger logger, string configurationFileName);

    /// <summary>
    /// Logs the number of settings parsed from the configuration file.
    /// </summary>
    [LoggerMessage(EventId = 2800002, Level = LogLevel.Information, Message = "Configuration loaded with {Count} settings")]
    private static partial void LogConfigurationLoaded(ILogger logger, int count);

    /// <summary>
    /// Logs that reading the configuration file failed with an unexpected exception.
    /// </summary>
    [LoggerMessage(EventId = 2800003, Level = LogLevel.Error, Message = "Failed to read DSM settings")]
    private static partial void LogSettingsReadFailed(ILogger logger, Exception exception);

    /// <summary>
    /// Logs the resolved configuration file path for debugging local development setup.
    /// </summary>
    [LoggerMessage(EventId = 2800004, Level = LogLevel.Debug, Message = "Resolving DSM settings from: {ConfigPath} (configured: {HasConfigurationOverride})")]
    private static partial void LogResolvingConfigPath(ILogger logger, string configPath, bool hasConfigurationOverride);

    /// <summary>
    /// Logs that DSM is reached over loopback on the port named by its web configuration.
    /// </summary>
    [LoggerMessage(EventId = 2800005, Level = LogLevel.Information, Message = "Reaching DSM over loopback on port {Port}")]
    private static partial void LogReachingDsmOverLoopback(ILogger logger, int port);

    /// <summary>
    /// Logs that DSM's web configuration is missing or cannot give a port, so DSM's default HTTPS port is used.
    /// </summary>
    [LoggerMessage(EventId = 2800006, Level = LogLevel.Warning, Message = "DSM web configuration missing or unreadable, using the default port {Port}: {Path}")]
    private static partial void LogWebConfigurationUnreadable(ILogger logger, int port, string path, Exception? exception);

    /// <summary>
    /// Logs that DSM is reached at the URL a developer set in ADWH_DSM_URL instead of over loopback.
    /// </summary>
    [LoggerMessage(EventId = 2800007, Level = LogLevel.Information, Message = "Reaching DSM at {Host}:{Port} from ADWH_DSM_URL")]
    private static partial void LogReachingDsmFromUrl(ILogger logger, string host, int port);

    #endregion
}

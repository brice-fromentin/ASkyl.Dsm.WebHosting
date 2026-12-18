namespace Askyl.Dsm.WebHosting.Ui.Services;

public static partial class WebSitesConfigurationServiceLog
{
    /// <summary>
    /// Logs that configuration was loaded and cached with site count.
    /// </summary>
    [LoggerMessage(EventId = 1900001, Level = LogLevel.Information, Message = "Configuration loaded and cached. Found {SiteCount} sites")]
    public static partial void ConfigurationLoadedAndCached(this ILogger<WebSitesConfigurationService> logger, int siteCount);

    /// <summary>
    /// Logs that configuration file was not found and empty collection created.
    /// </summary>
    [LoggerMessage(EventId = 1900003, Level = LogLevel.Information, Message = "Configuration file not found, creating empty collection")]
    public static partial void ConfigurationFileNotFound(this ILogger<WebSitesConfigurationService> logger);

    /// <summary>
    /// Logs that configuration file is empty.
    /// </summary>
    [LoggerMessage(EventId = 1900004, Level = LogLevel.Warning, Message = "Configuration file is empty, creating new collection")]
    public static partial void ConfigurationFileEmpty(this ILogger<WebSitesConfigurationService> logger);

    /// <summary>
    /// Logs that configuration deserialization returned null.
    /// </summary>
    [LoggerMessage(EventId = 1900005, Level = LogLevel.Warning, Message = "Configuration deserialization returned null, creating new collection")]
    public static partial void ConfigurationDeserializationNull(this ILogger<WebSitesConfigurationService> logger);

    /// <summary>
    /// Logs successful configuration load with site count.
    /// </summary>
    [LoggerMessage(EventId = 1900006, Level = LogLevel.Debug, Message = "Configuration loaded successfully with {SiteCount} sites")]
    public static partial void ConfigurationLoadedSuccessfully(this ILogger<WebSitesConfigurationService> logger, int siteCount);

    /// <summary>
    /// Logs that configuration file is corrupted (invalid JSON).
    /// </summary>
    [LoggerMessage(EventId = 1900007, Level = LogLevel.Error, Message = "Configuration file is corrupted (invalid JSON). It is left untouched and no site is loaded — repair or restore it, then restart")]
    public static partial void ConfigurationCorrupted(this ILogger<WebSitesConfigurationService> logger, Exception ex);

    /// <summary>
    /// Logs failure to load configuration from file path.
    /// </summary>
    [LoggerMessage(EventId = 1900008, Level = LogLevel.Error, Message = "Failed to load configuration from {FilePath}")]
    public static partial void FailedToLoadConfiguration(this ILogger<WebSitesConfigurationService> logger, Exception ex, string filePath);

    /// <summary>
    /// Logs successful configuration save to file path.
    /// </summary>
    [LoggerMessage(EventId = 1900009, Level = LogLevel.Information, Message = "Configuration saved successfully to {FilePath}")]
    public static partial void ConfigurationSaved(this ILogger<WebSitesConfigurationService> logger, string filePath);

    /// <summary>
    /// Logs failure to save configuration to file path.
    /// </summary>
    [LoggerMessage(EventId = 1900010, Level = LogLevel.Error, Message = "Failed to save configuration to {FilePath}")]
    public static partial void FailedToSaveConfiguration(this ILogger<WebSitesConfigurationService> logger, Exception ex, string filePath);
}

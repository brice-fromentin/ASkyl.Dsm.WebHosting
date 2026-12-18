namespace Askyl.Dsm.WebHosting.Ui.Infrastructure;

public static partial class GlobalizationSettingsLog
{
    /// <summary>
    /// Logs the start of supported culture discovery from satellite resources.
    /// </summary>
    [LoggerMessage(EventId = 2700001, Level = LogLevel.Information, Message = "Discovering supported cultures from assembly {AssemblyName}")]
    public static partial void DiscoveringCultures(this ILogger<GlobalizationSettings> logger, string assemblyName);

    /// <summary>
    /// Logs a culture skipped because it exists in the file system but not in the runtime.
    /// </summary>
    [LoggerMessage(EventId = 2700002, Level = LogLevel.Debug, Message = "Culture '{CultureName}' exists in file system but not supported by runtime — skipping")]
    public static partial void CultureSkippedNotSupported(this ILogger<GlobalizationSettings> logger, string cultureName);

    /// <summary>
    /// Logs the total number of supported cultures discovered.
    /// </summary>
    [LoggerMessage(EventId = 2700003, Level = LogLevel.Information, Message = "Discovered {CultureCount} supported cultures")]
    public static partial void CulturesDiscovered(this ILogger<GlobalizationSettings> logger, int cultureCount);
}

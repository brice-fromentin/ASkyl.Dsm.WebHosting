namespace Askyl.Dsm.WebHosting.Ui.Services;

public static partial class DsmWebConfigurationWatcherLog
{
    /// <summary>
    /// Logs that watching DSM's web configuration failed, so a moved DSM port waits for the next diagnostic run.
    /// </summary>
    [LoggerMessage(EventId = 2800008, Level = LogLevel.Warning, Message = "Watching DSM web configuration failed, a moved DSM port waits for the next diagnostic: {Path}")]
    public static partial void WebConfigurationWatchFailed(this ILogger<DsmWebConfigurationWatcher> logger, string path, Exception? exception);
}

namespace Askyl.Dsm.WebHosting.Ui.Services;

public static partial class LogDownloadServiceLog
{
    /// <summary>
    /// Logs creation of log archive stream.
    /// </summary>
    [LoggerMessage(EventId = 1300001, Level = LogLevel.Debug, Message = "Creating log archive stream (BaseDirectory: {BaseDirectory})")]
    public static partial void CreatingLogArchiveStream(this ILogger<LogDownloadService> logger, string baseDirectory);

    /// <summary>
    /// Logs created log archive with size.
    /// </summary>
    [LoggerMessage(EventId = 1300004, Level = LogLevel.Information, Message = "Created log archive stream with size {Size} bytes")]
    public static partial void CreatedLogArchiveStream(this ILogger<LogDownloadService> logger, long size);

    /// <summary>
    /// Logs added application log from directory.
    /// </summary>
    [LoggerMessage(EventId = 1300005, Level = LogLevel.Debug, Message = "Added {LogName} from directory: {DirectoryPath} (BaseDirectory: {BaseDirectory})")]
    public static partial void AddedAppLog(this ILogger<LogDownloadService> logger, string logName, string directoryPath, string baseDirectory);

    /// <summary>
    /// Logs missing application log directory.
    /// </summary>
    [LoggerMessage(EventId = 1300006, Level = LogLevel.Warning, Message = "{LogName} directory not found at path: {DirectoryPath} (BaseDirectory: {BaseDirectory})")]
    public static partial void AppLogDirectoryNotFound(this ILogger<LogDownloadService> logger, string logName, string directoryPath, string baseDirectory);

    /// <summary>
    /// Logs file added to archive.
    /// </summary>
    [LoggerMessage(EventId = 1300007, Level = LogLevel.Debug, Message = "Added file to archive: {EntryName}")]
    public static partial void AddedFileToArchive(this ILogger<LogDownloadService> logger, string entryName);
}

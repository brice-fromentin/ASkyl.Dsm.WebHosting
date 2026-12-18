namespace Askyl.Dsm.WebHosting.Constants.Application;

public static class LogConstants
{
    #region Directory and Path Constants

    public const string LogsDirectoryName = "logs";
    public const string PackageLogDirectoryPath = "/var/packages/AskylWebHosting/var/logs";
    public const string DebugLogFilePath = "/tmp/adwh-debug.log";

    #endregion

    #region Application Log

    /// <summary>
    /// Relative to the working directory, the package's folder on the NAS; the date goes before the extension.
    /// </summary>
    public const string ApplicationLogFilePath = LogsDirectoryName + "/adwh-.txt";

    /// <summary>
    /// A local run's log, in the project's folder.
    /// </summary>
    public const string DevelopmentLogFilePath = LogsDirectoryName + "/log-.txt";

    /// <summary>
    /// Every line's format, which compare-logs.sh parses: timestamp, level, event id.
    /// </summary>
    public const string LogOutputTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [EventId:{EventId}] {Message:lj}{NewLine}{Exception}";

    public const long LogFileSizeLimitBytes = 10 * 1024 * 1024;

    public const int RetainedLogFileCount = 7;

    public const int LogFlushIntervalSeconds = 1;

    public const string MicrosoftLogCategory = "Microsoft";

    public const string SystemLogCategory = "System";

    public const string ApplicationLogCategory = "Askyl.Dsm";

    #endregion

    #region File Type Constants

    public const string ZipFileExtension = ".zip";

    /// <summary>
    /// The log archive's file name, formatted with the local time of the download.
    /// </summary>
    public const string ArchiveFileNameFormat = "adwh-logs-{0:yyyy-MM-dd_HHmmss}" + ZipFileExtension;

    #endregion

    #region Archive Entry Paths

    public const string LogArchivePackagePrefix = "package-logs";

    public const string LogArchivePackageDisplayName = "Package logs";

    public const string LogArchiveDebugEntryPath = "debug-logs/adwh-debug.log";

    public const string LogArchiveAppPrefix = "application-logs";

    public const string LogArchiveAppDisplayName = "Application logs";

    #endregion
}

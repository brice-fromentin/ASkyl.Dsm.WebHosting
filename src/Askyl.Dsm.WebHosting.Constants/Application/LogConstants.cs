namespace Askyl.Dsm.WebHosting.Constants.Application;

public static class LogConstants
{
    #region Directory and Path Constants

    public const string LogsDirectoryName = "logs";
    public const string PackageLogDirectoryPath = "/var/packages/AskylWebHosting/var/logs";
    public const string DebugLogFilePath = "/tmp/adwh-debug.log";

    #endregion

    #region File Type Constants

    public const string ZipFileExtension = ".zip";

    #endregion

    #region Archive Entry Paths

    public const string LogArchivePackagePrefix = "package-logs";

    public const string LogArchivePackageDisplayName = "Package logs";

    public const string LogArchiveDebugEntryPath = "debug-logs/adwh-debug.log";

    public const string LogArchiveAppPrefix = "application-logs";

    public const string LogArchiveAppDisplayName = "Application logs";

    #endregion
}

namespace Askyl.Dsm.WebHosting.Ui.Services;

public static partial class RuntimeServiceLog
{
    /// <summary>
    /// Logs directory existence check.
    /// </summary>
    [LoggerMessage(EventId = 1200003, Level = LogLevel.Debug, Message = "Ensuring directory exists: {DirectoryPath}")]
    public static partial void EnsuringDirectoryExists(this ILogger<RuntimeService> logger, string directoryPath);

    /// <summary>
    /// Logs directory deletion.
    /// </summary>
    [LoggerMessage(EventId = 1200004, Level = LogLevel.Information, Message = "Deleting directory: {DirectoryPath}")]
    public static partial void DeletingDirectory(this ILogger<RuntimeService> logger, string directoryPath);

    /// <summary>
    /// Logs skipped directory deletion (directory does not exist).
    /// </summary>
    [LoggerMessage(EventId = 1200005, Level = LogLevel.Debug, Message = "Directory does not exist, skipping deletion: {DirectoryPath}")]
    public static partial void DirectoryNotFoundSkippingDeletion(this ILogger<RuntimeService> logger, string directoryPath);

    /// <summary>
    /// Logs a failed install attempt due to missing version parameter.
    /// </summary>
    [LoggerMessage(EventId = 1400001, Level = LogLevel.Warning, Message = "Install failed - Version is required")]
    public static partial void InstallFailedVersionRequired(this ILogger<RuntimeService> logger);

    /// <summary>
    /// Logs successful ASP.NET Core installation.
    /// </summary>
    [LoggerMessage(EventId = 1400002, Level = LogLevel.Information, Message = "ASP.NET Core {Version} installed successfully")]
    public static partial void FrameworkInstalled(this ILogger<RuntimeService> logger, string version);

    /// <summary>
    /// Logs an error during ASP.NET Core installation.
    /// </summary>
    [LoggerMessage(EventId = 1400003, Level = LogLevel.Error, Message = "Error while installing ASP.NET Core {Version}")]
    public static partial void FrameworkInstallError(this ILogger<RuntimeService> logger, Exception ex, string version);

    /// <summary>
    /// Logs a failed uninstall attempt due to missing version parameter.
    /// </summary>
    [LoggerMessage(EventId = 1400004, Level = LogLevel.Warning, Message = "Uninstall failed - Version is required")]
    public static partial void UninstallFailedVersionRequired(this ILogger<RuntimeService> logger);

    /// <summary>
    /// Logs successful ASP.NET Core uninstallation.
    /// </summary>
    [LoggerMessage(EventId = 1400005, Level = LogLevel.Information, Message = "ASP.NET Core {Version} uninstalled successfully")]
    public static partial void FrameworkUninstalled(this ILogger<RuntimeService> logger, string version);

    /// <summary>
    /// Logs an uninstall refused because the version is its channel's only installed release.
    /// </summary>
    [LoggerMessage(EventId = 1400006, Level = LogLevel.Warning, Message = "Cannot uninstall ASP.NET Core {Version}: it is the only installed release of channel {Channel}")]
    public static partial void LastReleaseUninstallRefused(this ILogger<RuntimeService> logger, string version, string channel);

    /// <summary>
    /// Logs an error during ASP.NET Core uninstallation.
    /// </summary>
    [LoggerMessage(EventId = 1400007, Level = LogLevel.Error, Message = "Error while uninstalling ASP.NET Core {Version}")]
    public static partial void FrameworkUninstallError(this ILogger<RuntimeService> logger, Exception ex, string version);

    /// <summary>
    /// Logs a downloaded runtime archive left on disk because it could not be deleted after the installation.
    /// </summary>
    [LoggerMessage(EventId = 1400008, Level = LogLevel.Warning, Message = "Could not delete the runtime archive's folder {Folder}")]
    public static partial void ArchiveDeletionFailed(this ILogger<RuntimeService> logger, Exception exception, string folder);

    /// <summary>
    /// Logs failure to retrieve installed .NET versions.
    /// </summary>
    [LoggerMessage(EventId = 1500001, Level = LogLevel.Error, Message = "Failed to retrieve installed .NET versions")]
    public static partial void FailedToGetInstalledVersions(this ILogger<RuntimeService> logger, Exception ex);

    /// <summary>
    /// Logs querying available .NET channels.
    /// </summary>
    [LoggerMessage(EventId = 1500004, Level = LogLevel.Debug, Message = "Querying available .NET channels")]
    public static partial void QueryingChannels(this ILogger<RuntimeService> logger);

    /// <summary>
    /// Logs failure to retrieve available .NET channels.
    /// </summary>
    [LoggerMessage(EventId = 1500005, Level = LogLevel.Error, Message = "Failed to retrieve available .NET channels")]
    public static partial void FailedToGetChannels(this ILogger<RuntimeService> logger, Exception ex);

    /// <summary>
    /// Logs querying releases for a specific .NET channel.
    /// </summary>
    [LoggerMessage(EventId = 1500006, Level = LogLevel.Debug, Message = "Querying releases for channel {Channel}")]
    public static partial void QueryingReleases(this ILogger<RuntimeService> logger, string channel);

    /// <summary>
    /// Logs failure to retrieve releases for a specific .NET channel.
    /// </summary>
    [LoggerMessage(EventId = 1500007, Level = LogLevel.Error, Message = "Failed to retrieve releases for channel {Channel}")]
    public static partial void FailedToGetReleases(this ILogger<RuntimeService> logger, Exception ex, string channel);

    /// <summary>
    /// Logs successful archive extraction.
    /// </summary>
    [LoggerMessage(EventId = 2100003, Level = LogLevel.Debug, Message = "Successfully extracted archive: {InputFile} to {TargetDirectory}")]
    public static partial void ArchiveExtracted(this ILogger<RuntimeService> logger, string inputFile, string targetDirectory);

    /// <summary>
    /// Logs archive extraction failure due to corruption or invalid format.
    /// </summary>
    [LoggerMessage(EventId = 2100004, Level = LogLevel.Error, Message = "Failed to extract archive. The file may be corrupted or not in valid tar.gz format: {InputFile}")]
    public static partial void ArchiveExtractionCorrupted(this ILogger<RuntimeService> logger, Exception ex, string inputFile);

    /// <summary>
    /// Logs archive extraction failure due to permission denial.
    /// </summary>
    [LoggerMessage(EventId = 2100005, Level = LogLevel.Error, Message = "Permission denied when extracting archive to target directory: {TargetDirectory}")]
    public static partial void ArchiveExtractionPermissionDenied(this ILogger<RuntimeService> logger, Exception ex, string targetDirectory);

    /// <summary>
    /// Logs archive extraction failure due to I/O error.
    /// </summary>
    [LoggerMessage(EventId = 2100006, Level = LogLevel.Error, Message = "I/O error occurred while extracting archive: {InputFile}")]
    public static partial void ArchiveExtractionIoError(this ILogger<RuntimeService> logger, Exception ex, string inputFile);
}

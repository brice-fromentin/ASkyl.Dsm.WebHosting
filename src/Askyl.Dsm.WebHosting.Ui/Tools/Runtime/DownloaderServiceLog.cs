namespace Askyl.Dsm.WebHosting.Tools.Runtime;

public static partial class DownloaderServiceLog
{
    /// <summary>
    /// Logs full file path resolution.
    /// </summary>
    [LoggerMessage(EventId = 1200006, Level = LogLevel.Debug, Message = "Getting full file path: {FullPath}")]
    public static partial void GettingFullPath(this ILogger<DownloaderService> logger, string fullPath);

    /// <summary>
    /// Logs download start with file name and destination.
    /// </summary>
    [LoggerMessage(EventId = 2400001, Level = LogLevel.Information, Message = "Downloading {FileName} to {Destination}")]
    public static partial void DownloadStarted(this ILogger<DownloaderService> logger, string fileName, string destination);

    /// <summary>
    /// Logs download completion with size.
    /// </summary>
    [LoggerMessage(EventId = 2400002, Level = LogLevel.Information, Message = "Download completed: {Destination} ({Size} bytes)")]
    public static partial void DownloadCompleted(this ILogger<DownloaderService> logger, string destination, long size);

    /// <summary>
    /// Logs download failure.
    /// </summary>
    [LoggerMessage(EventId = 2400004, Level = LogLevel.Error, Message = "Download failed: {FileName}")]
    public static partial void DownloadFailed(this ILogger<DownloaderService> logger, Exception ex, string fileName);

    /// <summary>
    /// Logs detected CPU architecture.
    /// </summary>
    [LoggerMessage(EventId = 2300001, Level = LogLevel.Information, Message = "Detected architecture = {Architecture}")]
    public static partial void DetectedArchitecture(this ILogger<DownloaderService> logger, string architecture);

    /// <summary>
    /// Logs detected operating system.
    /// </summary>
    [LoggerMessage(EventId = 2300002, Level = LogLevel.Information, Message = "Detected OS = {OperatingSystem}")]
    public static partial void DetectedOS(this ILogger<DownloaderService> logger, string operatingSystem);
}

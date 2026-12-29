using System.IO.Compression;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Builds the log archive: on the NAS, every log is in the package's var folder, the scripts' and the application's
/// alike, the hosted sites' output included; elsewhere the application's own, beside it.
/// </summary>
public partial class LogDownloadService(ILogger<LogDownloadService> logger, IFileReader fileReader, IConfiguration configuration)
{
    #region Constants

    private const string LogArchivePrefix = "logs";

    private const string LogArchiveDisplayName = "Logs";

    #endregion

    /// <summary>
    /// Zips the logs straight into the destination, one file at a time: nothing holds the whole archive, and the
    /// destination need not seek, nor accept a synchronous write (an HTTP response body).
    /// </summary>
    public async Task WriteLogArchiveAsync(Stream destination, CancellationToken cancellationToken = default)
    {
        var baseDirectory = AppContext.BaseDirectory;
        LogCreatingLogArchiveStream(baseDirectory);

        var logsPath = Path.Combine(configuration[ApplicationConstants.VarDirectoryVariable] ?? baseDirectory, LogConstants.LogsDirectoryName);
        int fileCount;

        await using (var archive = await ZipArchive.CreateAsync(destination, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, cancellationToken))
        {
            fileCount = await TryAddDirectoryToArchiveAsync(archive, logsPath, LogArchivePrefix, LogArchiveDisplayName, baseDirectory, cancellationToken);
        }

        LogWroteLogArchive(fileCount);
    }

    private async Task<int> TryAddDirectoryToArchiveAsync(ZipArchive archive, string directoryPath, string entryPrefix, string logName, string baseDirectory, CancellationToken cancellationToken)
    {
        if (!fileReader.DirectoryExists(directoryPath))
        {
            LogAppLogDirectoryNotFound(logName, directoryPath, baseDirectory);
            return 0;
        }

        var fileCount = await AddDirectoryToArchiveAsync(archive, directoryPath, entryPrefix, cancellationToken);
        LogAddedAppLog(logName, directoryPath, baseDirectory);

        return fileCount;
    }

    private async Task<int> AddDirectoryToArchiveAsync(ZipArchive archive, string directoryPath, string entryPrefix, CancellationToken cancellationToken)
    {
        var fileCount = 0;

        foreach (var file in fileReader.GetFiles(directoryPath, "*", true))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relativePath = Path.GetRelativePath(directoryPath, file);
            var entryName = Path.Combine(entryPrefix, relativePath).Replace(Path.DirectorySeparatorChar, '/');

            await AddFileToArchiveAsync(archive, file, entryName, cancellationToken);
            fileCount++;
        }

        return fileCount;
    }

    private async Task AddFileToArchiveAsync(ZipArchive archive, string filePath, string entryName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var entry = archive.CreateEntry(entryName);

        await using var entryStream = await entry.OpenAsync(cancellationToken);
        await using var fileStream = fileReader.OpenRead(filePath);

        await fileStream.CopyToAsync(entryStream, cancellationToken);

        LogAddedFileToArchive(entryName);
    }

    #region Logging

    /// <summary>
    /// Logs creation of log archive stream.
    /// </summary>
    [LoggerMessage(EventId = 1300001, Level = LogLevel.Debug, Message = "Creating log archive stream (BaseDirectory: {BaseDirectory})")]
    private partial void LogCreatingLogArchiveStream(string baseDirectory);

    /// <summary>
    /// Logs a log archive written whole, with the number of files it holds: streamed, its size is never known here.
    /// </summary>
    [LoggerMessage(EventId = 1300004, Level = LogLevel.Information, Message = "Wrote log archive of {FileCount} files")]
    private partial void LogWroteLogArchive(int fileCount);

    /// <summary>
    /// Logs added application log from directory.
    /// </summary>
    [LoggerMessage(EventId = 1300005, Level = LogLevel.Debug, Message = "Added {LogName} from directory: {DirectoryPath} (BaseDirectory: {BaseDirectory})")]
    private partial void LogAddedAppLog(string logName, string directoryPath, string baseDirectory);

    /// <summary>
    /// Logs missing application log directory.
    /// </summary>
    [LoggerMessage(EventId = 1300006, Level = LogLevel.Warning, Message = "{LogName} directory not found at path: {DirectoryPath} (BaseDirectory: {BaseDirectory})")]
    private partial void LogAppLogDirectoryNotFound(string logName, string directoryPath, string baseDirectory);

    /// <summary>
    /// Logs file added to archive.
    /// </summary>
    [LoggerMessage(EventId = 1300007, Level = LogLevel.Debug, Message = "Added file to archive: {EntryName}")]
    private partial void LogAddedFileToArchive(string entryName);

    #endregion
}

using System.IO.Compression;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Builds the log archive: on the NAS, every log is in the package's var folder, the scripts' and the application's
/// alike; elsewhere the application's own, beside it.
/// </summary>
public partial class LogDownloadService(ILogger<LogDownloadService> logger, IFileReader fileReader, IConfiguration configuration) : Data.Contracts.ILogDownloadService
{
    #region Constants

    private const string LogArchivePrefix = "logs";

    private const string LogArchiveDisplayName = "Logs";

    #endregion

    public async Task<Stream> CreateLogZipStreamAsync(CancellationToken cancellationToken = default)
    {
        var baseDirectory = AppContext.BaseDirectory;
        LogCreatingLogArchiveStream(baseDirectory);

        var logsPath = Path.Combine(configuration[ApplicationConstants.VarDirectoryVariable] ?? baseDirectory, LogConstants.LogsDirectoryName);
        var memoryStream = new MemoryStream();

        using (var archive = new ZipArchive(memoryStream, ZipArchiveMode.Create, true))
        {
            await TryAddDirectoryToArchiveAsync(archive, logsPath, LogArchivePrefix, LogArchiveDisplayName, baseDirectory, cancellationToken);
        }

        memoryStream.Position = 0;

        LogCreatedLogArchiveStream(memoryStream.Length);

        return memoryStream;
    }

    private async Task TryAddDirectoryToArchiveAsync(ZipArchive archive, string directoryPath, string entryPrefix, string logName, string baseDirectory, CancellationToken cancellationToken)
    {
        if (fileReader.DirectoryExists(directoryPath))
        {
            await AddDirectoryToArchiveAsync(archive, directoryPath, entryPrefix, cancellationToken);
            LogAddedAppLog(logName, directoryPath, baseDirectory);
        }
        else
        {
            LogAppLogDirectoryNotFound(logName, directoryPath, baseDirectory);
        }
    }

    private async Task AddDirectoryToArchiveAsync(ZipArchive archive, string directoryPath, string entryPrefix, CancellationToken cancellationToken)
    {
        foreach (var file in fileReader.GetFiles(directoryPath, "*", true))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relativePath = Path.GetRelativePath(directoryPath, file);
            var entryName = Path.Combine(entryPrefix, relativePath).Replace(Path.DirectorySeparatorChar, '/');

            await AddFileToArchiveAsync(archive, file, entryName, cancellationToken);
        }
    }

    private async Task AddFileToArchiveAsync(ZipArchive archive, string filePath, string entryName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var entry = archive.CreateEntry(entryName);

        using var entryStream = entry.Open();
        using var fileStream = fileReader.OpenRead(filePath);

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
    /// Logs created log archive with size.
    /// </summary>
    [LoggerMessage(EventId = 1300004, Level = LogLevel.Information, Message = "Created log archive stream with size {Size} bytes")]
    private partial void LogCreatedLogArchiveStream(long size);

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

using System.IO.Compression;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Builds the log archive: on the NAS, every log is in the package's var folder, the scripts' and the application's
/// alike; elsewhere the application's own, beside it.
/// </summary>
public class LogDownloadService(ILogger<LogDownloadService> logger, IFileReader fileReader, IConfiguration configuration) : Data.Contracts.ILogDownloadService
{
    #region Constants

    private const string LogArchivePrefix = "logs";

    private const string LogArchiveDisplayName = "Logs";

    #endregion

    public async Task<Stream> CreateLogZipStreamAsync(CancellationToken cancellationToken = default)
    {
        var baseDirectory = AppContext.BaseDirectory;
        logger.CreatingLogArchiveStream(baseDirectory);

        var logsPath = Path.Combine(configuration[ApplicationConstants.VarDirectoryVariable] ?? baseDirectory, LogConstants.LogsDirectoryName);
        var memoryStream = new MemoryStream();

        using (var archive = new ZipArchive(memoryStream, ZipArchiveMode.Create, true))
        {
            await TryAddDirectoryToArchiveAsync(archive, logsPath, LogArchivePrefix, LogArchiveDisplayName, baseDirectory, cancellationToken);
        }

        memoryStream.Position = 0;

        logger.CreatedLogArchiveStream(memoryStream.Length);

        return memoryStream;
    }

    private async Task TryAddDirectoryToArchiveAsync(ZipArchive archive, string directoryPath, string entryPrefix, string logName, string baseDirectory, CancellationToken cancellationToken)
    {
        if (fileReader.DirectoryExists(directoryPath))
        {
            await AddDirectoryToArchiveAsync(archive, directoryPath, entryPrefix, cancellationToken);
            logger.AddedAppLog(logName, directoryPath, baseDirectory);
        }
        else
        {
            logger.AppLogDirectoryNotFound(logName, directoryPath, baseDirectory);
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

        logger.AddedFileToArchive(entryName);
    }
}

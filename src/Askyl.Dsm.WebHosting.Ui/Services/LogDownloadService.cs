using System.IO.Compression;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Builds the log archive: package logs and the application logs.
/// </summary>
public class LogDownloadService(ILogger<LogDownloadService> logger, IFileReader fileReader) : Data.Contracts.ILogDownloadService
{
    private const string PackageLogDirectoryPath = "/var/packages/AskylWebHosting/var/logs";

    private const string LogArchivePackagePrefix = "package-logs";

    private const string LogArchivePackageDisplayName = "Package logs";

    private const string LogArchiveAppPrefix = "application-logs";

    private const string LogArchiveAppDisplayName = "Application logs";

    public async Task<Stream> CreateLogZipStreamAsync(CancellationToken cancellationToken = default)
    {
        var baseDirectory = AppContext.BaseDirectory;
        logger.CreatingLogArchiveStream(baseDirectory);

        var memoryStream = new MemoryStream();

        using (var archive = new ZipArchive(memoryStream, ZipArchiveMode.Create, true))
        {
            await TryAddDirectoryToArchiveAsync(archive, PackageLogDirectoryPath, LogArchivePackagePrefix, LogArchivePackageDisplayName, baseDirectory, cancellationToken);

            var logsPath = Path.Combine(baseDirectory, LogConstants.LogsDirectoryName);
            await TryAddDirectoryToArchiveAsync(archive, logsPath, LogArchiveAppPrefix, LogArchiveAppDisplayName, baseDirectory, cancellationToken);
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

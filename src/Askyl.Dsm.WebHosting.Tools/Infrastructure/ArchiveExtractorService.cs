using System.Formats.Tar;
using System.IO.Compression;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Logging;
using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Tools.Infrastructure;

/// <summary>
/// Extracts tar.gz archives.
/// </summary>
public sealed class ArchiveExtractorService(IFileManagerService fileManager, ILogger<ILogArchiveExtractorService> logger) : IArchiveExtractorService
{
    /// <inheritdoc/>
    public void Decompress(string inputFile)
    {
        if (String.IsNullOrWhiteSpace(inputFile))
        {
            throw new ArgumentException("Input file path cannot be null or empty", nameof(inputFile));
        }

        if (!File.Exists(inputFile))
        {
            throw new FileNotFoundException("Archive file not found", inputFile);
        }

        var targetDirectory = fileManager.GetDirectory(String.Empty);

        try
        {
            using var archiveStream = File.OpenRead(inputFile);
            using var gzipStream = new GZipStream(archiveStream, CompressionMode.Decompress);

            // .NET's own extraction refuses an entry that would land outside the target, a sibling folder included,
            // which a prefix check on a target without its trailing separator let through
            TarFile.ExtractToDirectory(gzipStream, targetDirectory, overwriteFiles: true);

            logger.ArchiveExtracted(inputFile, targetDirectory);
        }
        catch (InvalidDataException exception)
        {
            logger.ArchiveExtractionCorrupted(exception, inputFile);
            throw;
        }
        catch (UnauthorizedAccessException exception)
        {
            logger.ArchiveExtractionPermissionDenied(exception, targetDirectory);
            throw;
        }
        catch (IOException exception)
        {
            logger.ArchiveExtractionIoError(exception, inputFile);
            throw;
        }
    }
}

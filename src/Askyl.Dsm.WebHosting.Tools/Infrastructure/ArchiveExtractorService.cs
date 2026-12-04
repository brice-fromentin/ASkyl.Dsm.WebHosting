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
    public void Decompress(string inputFile, string? exclude = null)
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
        var doExclusion = !String.IsNullOrWhiteSpace(exclude);

        try
        {
            using var archiveStream = File.OpenRead(inputFile);
            using var gzipStream = new GZipStream(archiveStream, CompressionMode.Decompress);
            using var tarReader = new TarReader(gzipStream);

            for (var entry = tarReader.GetNextEntry(); entry is not null; entry = tarReader.GetNextEntry())
            {
                var entryName = entry.Name;

                if (doExclusion && Path.GetFileName(entryName).Equals(exclude, StringComparison.OrdinalIgnoreCase))
                {
                    logger.SkippingArchiveEntry(entryName);
                    continue;
                }

                // Zip slip: no entry may land outside the target directory
                var absoluteTargetPath = Path.GetFullPath(Path.Combine(targetDirectory, entryName));

                if (!absoluteTargetPath.StartsWith(targetDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    logger.ArchiveEntryEscapeAttempt(entryName);
                    continue;
                }

                if (entry.EntryType == TarEntryType.Directory)
                {
                    Directory.CreateDirectory(absoluteTargetPath);
                }
                else
                {
                    entry.ExtractToFile(absoluteTargetPath, true);
                }
            }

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

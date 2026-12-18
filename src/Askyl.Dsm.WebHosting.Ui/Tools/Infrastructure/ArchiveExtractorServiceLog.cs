namespace Askyl.Dsm.WebHosting.Tools.Infrastructure;

public static partial class ArchiveExtractorServiceLog
{
    /// <summary>
    /// Logs successful archive extraction.
    /// </summary>
    [LoggerMessage(EventId = 2100003, Level = LogLevel.Debug, Message = "Successfully extracted archive: {InputFile} to {TargetDirectory}")]
    public static partial void ArchiveExtracted(this ILogger<ArchiveExtractorService> logger, string inputFile, string targetDirectory);

    /// <summary>
    /// Logs archive extraction failure due to corruption or invalid format.
    /// </summary>
    [LoggerMessage(EventId = 2100004, Level = LogLevel.Error, Message = "Failed to extract archive. The file may be corrupted or not in valid tar.gz format: {InputFile}")]
    public static partial void ArchiveExtractionCorrupted(this ILogger<ArchiveExtractorService> logger, Exception ex, string inputFile);

    /// <summary>
    /// Logs archive extraction failure due to permission denial.
    /// </summary>
    [LoggerMessage(EventId = 2100005, Level = LogLevel.Error, Message = "Permission denied when extracting archive to target directory: {TargetDirectory}")]
    public static partial void ArchiveExtractionPermissionDenied(this ILogger<ArchiveExtractorService> logger, Exception ex, string targetDirectory);

    /// <summary>
    /// Logs archive extraction failure due to I/O error.
    /// </summary>
    [LoggerMessage(EventId = 2100006, Level = LogLevel.Error, Message = "I/O error occurred while extracting archive: {InputFile}")]
    public static partial void ArchiveExtractionIoError(this ILogger<ArchiveExtractorService> logger, Exception ex, string inputFile);
}

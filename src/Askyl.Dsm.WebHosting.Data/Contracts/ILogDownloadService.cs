namespace Askyl.Dsm.WebHosting.Data.Contracts;

/// <summary>
/// Service for creating log archive streams.
/// </summary>
public interface ILogDownloadService
{
    /// <summary>
    /// Creates a ZIP archive stream containing application logs, package logs, and debug logs.
    /// </summary>
    Task<Stream> CreateLogZipStreamAsync(CancellationToken cancellationToken = default);
}

namespace Askyl.Dsm.WebHosting.Data.Contracts;

/// <summary>
/// Provides archive extraction operations for compressed files (tar.gz format).
/// </summary>
public interface IArchiveExtractorService
{
    /// <summary>
    /// Decompresses a tar.gz archive file to the target directory.
    /// </summary>
    void Decompress(string inputFile, string? exclude = null);
}

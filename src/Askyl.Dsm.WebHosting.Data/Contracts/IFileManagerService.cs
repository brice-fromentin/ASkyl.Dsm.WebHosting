namespace Askyl.Dsm.WebHosting.Data.Contracts;

/// <summary>
/// Provides file system operations for managing application directories and files.
/// </summary>
public interface IFileManagerService
{
    /// <summary>
    /// Creates the default directories (downloads, temp) under the root if missing.
    /// </summary>
    void Initialize();

    /// <summary>
    /// Full path of a directory under the root, created if missing.
    /// </summary>
    string GetDirectory(string name);

    /// <summary>
    /// Deletes a directory under the root if it exists.
    /// </summary>
    void DeleteDirectory(string name);

    /// <summary>
    /// Full path of a file in a directory under the root, the directory created if missing.
    /// </summary>
    string GetFullName(string directory, string file);
}

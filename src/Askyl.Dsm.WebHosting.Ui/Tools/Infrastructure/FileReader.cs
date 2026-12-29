namespace Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

/// <summary>
/// File system reads, behind an interface so tests need no real files.
/// </summary>
public interface IFileReader
{
    /// <summary>
    /// Whether a file is there; false too for one this process may not see.
    /// </summary>
    bool FileExists(string path);

    /// <summary>
    /// Whether a folder is there; false too for one this process may not see.
    /// </summary>
    bool DirectoryExists(string path);

    /// <summary>
    /// The whole file, line by line; throws when it cannot be read.
    /// </summary>
    string[] ReadAllLines(string path);

    /// <summary>
    /// The file, open for reading, the caller's to close; throws when it cannot be read.
    /// </summary>
    Stream OpenRead(string path);

    /// <summary>
    /// The full paths of the folder's files whose name matches the pattern; throws when the folder is missing.
    /// </summary>
    string[] GetFiles(string directoryPath, string searchPattern, bool recurseSubdirectories);
}

/// <summary>
/// <see cref="IFileReader"/> over the real file system.
/// </summary>
public sealed class SystemFileReader : IFileReader
{
    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public string[] ReadAllLines(string path) => File.ReadAllLines(path);

    public Stream OpenRead(string path) => File.OpenRead(path);

    public string[] GetFiles(string directoryPath, string searchPattern, bool recurseSubdirectories)
        => Directory.GetFiles(directoryPath, searchPattern, recurseSubdirectories ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
}

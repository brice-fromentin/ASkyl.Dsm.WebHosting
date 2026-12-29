namespace Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

/// <summary>
/// File system reads, behind an interface so tests need no real files.
/// </summary>
public interface IFileReader
{
    bool FileExists(string path);

    bool DirectoryExists(string path);

    string[] ReadAllLines(string path);

    Stream OpenRead(string path);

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

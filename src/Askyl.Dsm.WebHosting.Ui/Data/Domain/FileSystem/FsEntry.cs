namespace Askyl.Dsm.WebHosting.Ui.Data.Domain.FileSystem;

/// <summary>
/// A file or folder, as exchanged between server and client.
/// </summary>
/// <param name="RealPath">The resolved real path (mounted drives, external storage).</param>
/// <param name="Size">In bytes; null for a directory.</param>
public record FsEntry(string Path, string Name, bool IsDirectory, string RealPath, long? Size, DateTime Modified);

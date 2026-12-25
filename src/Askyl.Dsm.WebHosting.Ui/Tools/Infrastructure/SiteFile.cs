using System.Text;

namespace Askyl.Dsm.WebHosting.Tools.Infrastructure;

/// <summary>
/// Reads the files of a site's folder, which the site itself can write: a named pipe in place of one would block its
/// reader for ever, an endless device fill the memory.
/// </summary>
internal static class SiteFile
{
    #region Constants

    /// <summary>
    /// A file opens at once; past this, it is no file.
    /// </summary>
    private const int OpenTimeoutSeconds = 5;

    #endregion

    /// <summary>
    /// Opens the file and closes it again: throws what an open throws when it is missing or closed to this account.
    /// </summary>
    internal static async Task CheckReadableAsync(string path) => (await OpenAsync(path)).Dispose();

    /// <summary>
    /// The whole text of a file, which must hold less than <paramref name="maxBytes"/>.
    /// </summary>
    internal static async Task<string> ReadAllTextAsync(string path, int maxBytes)
    {
        await using var file = await OpenAsync(path);
        var content = new byte[maxBytes];
        var length = await file.ReadAtLeastAsync(content, maxBytes, throwOnEndOfStream: false);

        return length < maxBytes ? Encoding.UTF8.GetString(content, 0, length) : throw new IOException($"{path} is too large");
    }

    private static async Task<FileStream> OpenAsync(string path)
    {
        // An open that never returns keeps its thread, and only that
        var opening = Task.Run(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 0));

        try
        {
            return await opening.WaitAsync(TimeSpan.FromSeconds(OpenTimeoutSeconds));
        }
        catch (TimeoutException ex)
        {
            throw new IOException($"{path} does not open", ex);
        }
    }
}

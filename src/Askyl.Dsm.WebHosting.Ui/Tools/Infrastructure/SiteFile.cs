using System.Text;

namespace Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

/// <summary>
/// Reads the files of a site's folder, which the site itself can write: a named pipe in place of one would block its
/// reader for ever, an endless device fill the memory, a link lead to another site's pipes.
/// </summary>
internal static class SiteFile
{
    #region Constants

    /// <summary>
    /// A small file is read at once; past this, it is no file.
    /// </summary>
    private const int ReadTimeoutSeconds = 5;

    /// <summary>
    /// Longer: every site opens its application at the same time while the NAS starts, its disks busy.
    /// </summary>
    private const int OpenTimeoutSeconds = 30;

    private const char ByteOrderMark = '\uFEFF';

    #endregion

    /// <summary>
    /// Opens the file and closes it again: throws what an open throws when it is missing or closed to this account.
    /// </summary>
    internal static Task CheckReadableAsync(string path) => InTimeAsync(path, OpenTimeoutSeconds, () =>
    {
        Open(path).Dispose();
        return true;
    });

    /// <summary>
    /// The whole text of a file, which must hold less than <paramref name="maxBytes"/>.
    /// </summary>
    internal static string ReadAllText(string path, int maxBytes) => InTimeAsync(path, ReadTimeoutSeconds, () =>
    {
        using var file = Open(path);
        var content = new byte[maxBytes];
        var length = file.ReadAtLeast(content, maxBytes, throwOnEndOfStream: false);

        // Without the mark some editors begin a file with, which .NET's host skips and a JSON parser refuses
        return length < maxBytes ? Encoding.UTF8.GetString(content, 0, length).TrimStart(ByteOrderMark) : throw new IOException($"{path} is too large");
    }).GetAwaiter().GetResult();

    private static FileStream Open(string path)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 0);

        if (file.CanSeek)
        {
            return file;
        }

        // Never read, even once: what a pipe gives is lost for the keeper or the site it was meant for
        file.Dispose();
        throw new IOException($"{path} is a pipe or a device");
    }

    /// <summary>
    /// Off the caller's thread and never back on it: a circuit's page waits for the result there. An open that never ends
    /// keeps its thread, and only that.
    /// </summary>
    private static async Task<T> InTimeAsync<T>(string path, int timeoutSeconds, Func<T> read)
    {
        try
        {
            return await Task.Run(read).WaitAsync(TimeSpan.FromSeconds(timeoutSeconds)).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw new IOException($"{path} could not be read within {timeoutSeconds}s", ex);
        }
    }
}

using System.Runtime.InteropServices;

namespace Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

/// <summary>
/// The POSIX calls .NET has no equivalent for: the product runs on Linux, and its tests on Linux or macOS.
/// </summary>
internal static partial class PosixCalls
{
    #region Constants

    /// <summary>
    /// Sends nothing: only asks whether the process exists.
    /// </summary>
    private const int NoSignal = 0;

    /// <summary>
    /// ESRCH, no such process; a process of another account answers EPERM instead.
    /// </summary>
    private const int NoSuchProcess = 3;

    /// <summary>
    /// The mode of a pipe any account may read and write; the folder holding it decides who reaches it.
    /// </summary>
    private const uint PipeMode = 0x1B6;

    #endregion

    /// <summary>
    /// Whether a process exists, whatever its account.
    /// </summary>
    internal static bool ProcessExists(int processId)
        => processId > 0 && (Kill(processId, NoSignal) == 0 || Marshal.GetLastPInvokeError() != NoSuchProcess);

    internal static void CreateNamedPipe(string path)
    {
        if (MakeFifo(path, PipeMode) != 0)
        {
            throw new IOException($"Failed to create the named pipe {path}. Error code: {Marshal.GetLastPInvokeError()}");
        }

        // Past the umask
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, (UnixFileMode)PipeMode);
        }
    }

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int Kill(int processId, int signal);

    [LibraryImport("libc", EntryPoint = "mkfifo", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MakeFifo(string path, uint mode);
}

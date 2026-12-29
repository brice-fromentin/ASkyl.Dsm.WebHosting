using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

/// <summary>
/// Asks a process to stop with SIGTERM: the product runs on Linux, and a local run on Linux or macOS.
/// </summary>
public static partial class ProcessTerminator
{
    #region Constants

    // A POSIX constant, not application configuration, so it stays out of Constants
    private const int SigtermSignal = 15;

    #endregion

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int SysKill(int pid, int signal);

    public static void SendGracefulShutdownSignal(Process process)
    {
        if (process.HasExited)
        {
            return;
        }

        int result = SysKill(process.Id, SigtermSignal);

        if (result != 0)
        {
            int errno = Marshal.GetLastPInvokeError();
            throw new IOException($"Failed to send SIGTERM signal to process. Error code: {errno}");
        }
    }
}

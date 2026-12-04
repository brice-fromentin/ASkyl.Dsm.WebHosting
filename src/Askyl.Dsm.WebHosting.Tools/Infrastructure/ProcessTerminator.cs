using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Askyl.Dsm.WebHosting.Tools.Infrastructure;

/// <summary>
/// Asks a process to stop: SIGTERM on Unix, CloseMainWindow on Windows.
/// </summary>
public static partial class ProcessTerminator
{
    // A POSIX constant, not application configuration, so it stays out of the Constants project
    private const int SigtermSignal = 15;

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int SysKill(int pid, int signal);

    public static void SendGracefulShutdownSignal(Process process)
    {
        if (process.HasExited)
        {
            return;
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            process.CloseMainWindow();
        }
        else
        {
            int result = SysKill(process.Id, SigtermSignal);

            if (result != 0)
            {
                int errno = Marshal.GetLastPInvokeError();
                throw new IOException($"Failed to send SIGTERM signal to process. Error code: {errno}");
            }
        }
    }
}

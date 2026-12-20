using System.Diagnostics;
using System.Runtime.InteropServices;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;

/// <summary>
/// The graceful stop, on real processes: SIGTERM through libc, as a site is stopped before any kill.
/// </summary>
public class ProcessTerminatorTests
{
    #region Constants

    /// <summary>
    /// What .NET reports for a process a signal ended: 128 plus the signal, SIGTERM's 15.
    /// </summary>
    const int SigtermExitCode = 143;

    /// <summary>
    /// The system's first process, always there and owned by root.
    /// </summary>
    const int InitProcessId = 1;

    /// <summary>
    /// Signal 0 checks the right to signal a process without sending anything.
    /// </summary>
    const int NoSignal = 0;

    #endregion

    [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    static extern int ProbeKill(int pid, int signal);

    [Fact]
    public async Task SendGracefulShutdownSignal_EndsTheProcessAsSigtermDoes()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // exec: the signal reaches sleep itself, not a shell that would leave it running
        using var process = Process.Start(new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", "exec sleep 60" } })!;

        try
        {
            ProcessTerminator.SendGracefulShutdownSignal(process);

            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(SigtermExitCode, process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }

    [Fact]
    public async Task SendGracefulShutdownSignal_AProcessThatEnded_IsLeftAlone()
    {
        // Reaped, its id names no process: kill would fail with ESRCH, and a stop racing the site's own exit would throw
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var process = Process.Start(new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", "exit 0" } })!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(Record.Exception(() => ProcessTerminator.SendGracefulShutdownSignal(process)));
    }

    [Fact]
    public void SendGracefulShutdownSignal_AProcessItMayNotSignal_ThrowsIOException()
    {
        // Init belongs to root: the kernel refuses the signal with EPERM, which must not pass for a stop. Root, or an init
        // of this user's (a container), would receive it: the probe sends nothing, and the test runs only on its refusal
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess || ProbeKill(InitProcessId, NoSignal) == 0)
        {
            return;
        }

        using var init = Process.GetProcessById(InitProcessId);

        Assert.Throws<IOException>(() => ProcessTerminator.SendGracefulShutdownSignal(init));
    }
}

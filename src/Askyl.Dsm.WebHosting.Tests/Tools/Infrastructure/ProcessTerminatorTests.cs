using System.Diagnostics;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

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

    #endregion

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
        // Reaped, its id names no process: without the exit check, kill fails with ESRCH and the call throws
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var process = Process.Start(new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", "exit 0" } })!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(Record.Exception(() => ProcessTerminator.SendGracefulShutdownSignal(process)));
    }
}

using System.Diagnostics;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;

public class ProcessRunnerTests
{
    #region Constants

    /// <summary>
    /// Lines written to each redirected stream (~160 KB): past the OS pipe buffer (64 KB on Linux), or nothing blocks.
    /// </summary>
    const int LineCount = 4000;

    const string Line = "0123456789012345678901234567890123456789";

    #endregion

    [Fact]
    public async Task Start_DrainsRedirectedOutput_WhenChildWritesPastPipeBuffer()
    {
        // A full, unread redirected pipe blocks the child forever: it exits only if the runner drains both streams
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var runner = new SystemProcessRunner(NullLogger<SystemProcessRunner>.Instance, NullLoggerFactory.Instance);

        using var handle = runner.Start(CreateNoisyChildStartInfo());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        await handle.WaitForExitAsync(timeout.Token);

        Assert.True(handle.HasExited);
    }

    /// <summary>
    /// Builds a POSIX shell child flooding stdout and stderr, without coreutils so it runs on any host.
    /// </summary>
    static ProcessStartInfo CreateNoisyChildStartInfo()
    {
        var script = $"i=0; while [ $i -lt {LineCount} ]; do echo {Line}; echo {Line} >&2; i=$((i+1)); done";

        return new ProcessStartInfo
        {
            FileName = "/bin/sh",
            Arguments = $"-c \"{script}\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
    }
}

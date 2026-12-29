using System.Diagnostics;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;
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

    [Fact]
    public async Task Kill_EndsTheProcessChildrenToo()
    {
        // The kill a stop falls back on reached the main process only: a site's own children outlived it
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var childPidFile = Path.Combine(Path.GetTempPath(), $"adwh-child-{Guid.NewGuid():N}");
        var runner = new SystemProcessRunner(NullLogger<SystemProcessRunner>.Instance, NullLoggerFactory.Instance);
        var childPid = 0;

        try
        {
            using var handle = runner.Start(new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", $"sleep 60 & echo $! > \"{childPidFile}\"; wait" } });
            Assert.True(await WaitUntilAsync(() => File.Exists(childPidFile) && Int32.TryParse(File.ReadAllText(childPidFile), out childPid)), "the child never started");
            Assert.True(IsAlive(childPid));

            handle.Kill();

            // Real processes: the kill is a signal, delivered and reaped outside this test
            Assert.True(await WaitUntilAsync(() => !IsAlive(childPid)), $"child {childPid} survived the kill");
        }
        finally
        {
            if (childPid != 0 && IsAlive(childPid))
            {
                using var survivor = Process.GetProcessById(childPid);
                survivor.Kill();
            }

            File.Delete(childPidFile);
        }
    }

    [Fact]
    public async Task Exited_IsRaisedWithTheExitCode_EvenWhenTheProcessExitedBeforeTheSubscription()
    {
        // The lifecycle manager subscribes once the process is started: one that dies at once must not go unseen. Its
        // exit is watched from outside: reading the handle's HasExited first would raise the event to no handler
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var runner = new SystemProcessRunner(NullLogger<SystemProcessRunner>.Instance, NullLoggerFactory.Instance);
        using var handle = runner.Start(new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", "exit 3" } });
        Assert.True(await WaitUntilAsync(() => !IsAlive(handle.Id)), "the process never exited");
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        handle.Exited += (_, _) => exited.TrySetResult();

        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, handle.ExitCode);
    }

    /// <summary>
    /// Polls <paramref name="condition"/> for at most five seconds; false if it never holds.
    /// </summary>
    static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        while (!condition())
        {
            if (timeout.IsCancellationRequested)
            {
                return false;
            }

            await Task.Delay(50);
        }

        return true;
    }

    static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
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

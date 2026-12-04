using System.Diagnostics;
using Askyl.Dsm.WebHosting.Logging;
using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Tools.Infrastructure;

/// <summary>
/// Process spawning, behind an interface so tests need no real process.
/// </summary>
public interface IProcessRunner
{
    IProcessHandle Start(ProcessStartInfo startInfo);
}

/// <summary>
/// Spawns real OS processes.
/// </summary>
public sealed class SystemProcessRunner(ILogger<ILogSystemProcessRunner> logger, ILoggerFactory loggerFactory) : IProcessRunner
{
    public IProcessHandle Start(ProcessStartInfo startInfo)
    {
        var workingDirectory = startInfo.WorkingDirectory ?? String.Empty;
        var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Failed to start process: {startInfo.FileName} {startInfo.Arguments}");

        logger.ProcessSpawned(startInfo.FileName, startInfo.Arguments ?? String.Empty, workingDirectory);

        DrainRedirectedStreams(process);

        return new SystemProcessHandle(loggerFactory.CreateLogger<ILogSystemProcessHandle>(), process);
    }

    /// <summary>
    /// Logs every redirected stream: an unread pipe fills its 64 KB Linux buffer and blocks the child on its next write.
    /// </summary>
    private void DrainRedirectedStreams(Process process)
    {
        // The handlers outlive SystemProcessHandle.Dispose, and Id throws on a disposed Process
        var processId = process.Id;

        if (process.StartInfo.RedirectStandardOutput)
        {
            process.OutputDataReceived += (_, args) => LogLine(processId, args.Data, isError: false);
            process.BeginOutputReadLine();
        }

        if (process.StartInfo.RedirectStandardError)
        {
            process.ErrorDataReceived += (_, args) => LogLine(processId, args.Data, isError: true);
            process.BeginErrorReadLine();
        }
    }

    /// <summary>
    /// Logs one output line; null marks the end of the stream.
    /// </summary>
    private void LogLine(int processId, string? line, bool isError)
    {
        if (line is null)
        {
            return;
        }

        if (isError)
        {
            logger.ProcessErrorReceived(processId, line);
        }
        else
        {
            logger.ProcessOutputReceived(processId, line);
        }
    }
}

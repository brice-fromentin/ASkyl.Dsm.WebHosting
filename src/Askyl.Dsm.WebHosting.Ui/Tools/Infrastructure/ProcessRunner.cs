using System.Diagnostics;

namespace Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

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
public sealed partial class SystemProcessRunner(ILogger<SystemProcessRunner> logger, ILoggerFactory loggerFactory) : IProcessRunner
{
    #region Constants

    /// <summary>
    /// The ids of the two output events below: the application's logging writes them to the sites' file, not its own.
    /// </summary>
    internal static readonly int[] SiteOutputEventIds = [2500002, 2500003];

    #endregion

    public IProcessHandle Start(ProcessStartInfo startInfo)
    {
        var workingDirectory = startInfo.WorkingDirectory ?? String.Empty;
        var arguments = startInfo.ArgumentList.Count > 0 ? String.Join(' ', startInfo.ArgumentList) : startInfo.Arguments;
        var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Failed to start process: {startInfo.FileName} {arguments}");

        LogProcessSpawned(startInfo.FileName, arguments, workingDirectory);

        DrainRedirectedStreams(process);

        return new SystemProcessHandle(loggerFactory.CreateLogger<SystemProcessHandle>(), process);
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
            LogProcessErrorReceived(processId, line);
        }
        else
        {
            LogProcessOutputReceived(processId, line);
        }
    }

    #region Logging

    /// <summary>
    /// Logs process spawn with working directory and arguments.
    /// </summary>
    [LoggerMessage(EventId = 2500001, Level = LogLevel.Debug, Message = "Spawning process: {FileName} {Arguments} (WorkingDirectory: {WorkingDirectory})")]
    private partial void LogProcessSpawned(string fileName, string arguments, string workingDirectory);

    /// <summary>
    /// Logs a line written by a hosted process to its standard output.
    /// </summary>
    [LoggerMessage(EventId = 2500002, Level = LogLevel.Information, Message = "Process {ProcessId} stdout: {Line}")]
    private partial void LogProcessOutputReceived(int processId, string line);

    /// <summary>
    /// Logs a line written by a hosted process to its standard error.
    /// </summary>
    [LoggerMessage(EventId = 2500003, Level = LogLevel.Error, Message = "Process {ProcessId} stderr: {Line}")]
    private partial void LogProcessErrorReceived(int processId, string line);

    #endregion
}

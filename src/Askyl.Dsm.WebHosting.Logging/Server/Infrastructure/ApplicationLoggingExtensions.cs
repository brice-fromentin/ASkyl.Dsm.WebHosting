using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Logging;

/// <summary>Category marker for ILogger&lt;T&gt; — no implementation required.</summary>
public interface ILogApplication { }

public static partial class ApplicationLoggingExtensions
{
    /// <summary>
    /// Logs the full version at startup, so every log archive names the build that wrote it.
    /// </summary>
    [LoggerMessage(EventId = 3000001, Level = LogLevel.Information, Message = "Application starting, version {Version}")]
    public static partial void ApplicationStarting(this ILogger<ILogApplication> logger, string version);

    /// <summary>
    /// Logs that other processes of the package user, hosted sites included, can no longer read this one's memory.
    /// </summary>
    [LoggerMessage(EventId = 3000002, Level = LogLevel.Information, Message = "Process memory closed to other processes of the same user")]
    public static partial void ProcessMemoryClosed(this ILogger<ILogApplication> logger);

    /// <summary>
    /// Logs that the kernel refused to close this process's memory to other processes of the same user.
    /// </summary>
    [LoggerMessage(EventId = 3000003, Level = LogLevel.Warning, Message = "Process memory stays readable by other processes of the same user: prctl failed with errno {Error}")]
    public static partial void ProcessMemoryNotClosed(this ILogger<ILogApplication> logger, int error);
}

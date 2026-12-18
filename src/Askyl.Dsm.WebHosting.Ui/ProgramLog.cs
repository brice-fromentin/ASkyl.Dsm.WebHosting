namespace Askyl.Dsm.WebHosting.Ui;

// Components.App, qualified: the logging generator cannot see the types Razor generates, and copies the name as written
public static partial class ProgramLog
{
    /// <summary>
    /// Logs the full version at startup, so every log archive names the build that wrote it.
    /// </summary>
    [LoggerMessage(EventId = 3000001, Level = LogLevel.Information, Message = "Application starting, version {Version}")]
    public static partial void ApplicationStarting(this ILogger<Components.App> logger, string version);

    /// <summary>
    /// Logs that other processes of the package user, hosted sites included, can no longer read this one's memory.
    /// </summary>
    [LoggerMessage(EventId = 3000002, Level = LogLevel.Information, Message = "Process memory closed to other processes of the same user")]
    public static partial void ProcessMemoryClosed(this ILogger<Components.App> logger);

    /// <summary>
    /// Logs that the kernel refused to close this process's memory to other processes of the same user.
    /// </summary>
    [LoggerMessage(EventId = 3000003, Level = LogLevel.Warning, Message = "Process memory stays readable by other processes of the same user: prctl failed with errno {Error}")]
    public static partial void ProcessMemoryNotClosed(this ILogger<Components.App> logger, int error);
}

namespace Askyl.Dsm.WebHosting.Tools.Infrastructure;

public static partial class PlatformInfoServiceLog
{
    /// <summary>
    /// Logs detected CPU architecture.
    /// </summary>
    [LoggerMessage(EventId = 2300001, Level = LogLevel.Information, Message = "Detected architecture = {Architecture}")]
    public static partial void DetectedArchitecture(this ILogger<PlatformInfoService> logger, string architecture);

    /// <summary>
    /// Logs detected operating system.
    /// </summary>
    [LoggerMessage(EventId = 2300002, Level = LogLevel.Information, Message = "Detected OS = {OperatingSystem}")]
    public static partial void DetectedOS(this ILogger<PlatformInfoService> logger, string operatingSystem);
}

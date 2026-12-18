namespace Askyl.Dsm.WebHosting.Ui.Services;

public static partial class DotnetVersionServiceLog
{
    /// <summary>
    /// Logs failure to retrieve installed .NET versions.
    /// </summary>
    [LoggerMessage(EventId = 1500001, Level = LogLevel.Error, Message = "Failed to retrieve installed .NET versions")]
    public static partial void FailedToGetInstalledVersions(this ILogger<DotnetVersionService> logger, Exception ex);

    /// <summary>
    /// Logs querying available .NET channels.
    /// </summary>
    [LoggerMessage(EventId = 1500004, Level = LogLevel.Debug, Message = "Querying available .NET channels")]
    public static partial void QueryingChannels(this ILogger<DotnetVersionService> logger);

    /// <summary>
    /// Logs failure to retrieve available .NET channels.
    /// </summary>
    [LoggerMessage(EventId = 1500005, Level = LogLevel.Error, Message = "Failed to retrieve available .NET channels")]
    public static partial void FailedToGetChannels(this ILogger<DotnetVersionService> logger, Exception ex);

    /// <summary>
    /// Logs querying releases for a specific .NET channel.
    /// </summary>
    [LoggerMessage(EventId = 1500006, Level = LogLevel.Debug, Message = "Querying releases for channel {Channel}")]
    public static partial void QueryingReleases(this ILogger<DotnetVersionService> logger, string channel);

    /// <summary>
    /// Logs failure to retrieve releases for a specific .NET channel.
    /// </summary>
    [LoggerMessage(EventId = 1500007, Level = LogLevel.Error, Message = "Failed to retrieve releases for channel {Channel}")]
    public static partial void FailedToGetReleases(this ILogger<DotnetVersionService> logger, Exception ex, string channel);
}

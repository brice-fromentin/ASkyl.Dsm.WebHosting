namespace Askyl.Dsm.WebHosting.Ui.Services;

public static partial class CircuitCultureLog
{
    /// <summary>
    /// Logs that the user's culture from login was not supported and fell back to system resolution.
    /// </summary>
    [LoggerMessage(EventId = 7600006, Level = LogLevel.Warning, Message = "User culture '{UserCulture}' not supported, falling back to '{FallbackCulture}'")]
    public static partial void UserCultureUnsupported(this ILogger<CircuitCulture> logger, string userCulture, string fallbackCulture);
}

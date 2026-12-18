using Askyl.Dsm.WebHosting.Ui.Infrastructure;

namespace Askyl.Dsm.WebHosting.Ui.Extensions;

public static partial class GlobalizationExtensionsLog
{
    /// <summary>
    /// Logs that the DSM system culture has been set.
    /// </summary>
    [LoggerMessage(EventId = 2700004, Level = LogLevel.Information, Message = "System culture set to '{CultureName}'")]
    public static partial void SystemCultureSet(this ILogger<GlobalizationSettings> logger, string cultureName);
}

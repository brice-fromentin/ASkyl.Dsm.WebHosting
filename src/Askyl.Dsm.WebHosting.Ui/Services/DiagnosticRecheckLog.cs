namespace Askyl.Dsm.WebHosting.Ui.Services;

public static partial class DiagnosticRecheckLog
{
    /// <summary>
    /// Logs a login-page re-check refused because its client address re-checked too often.
    /// </summary>
    [LoggerMessage(EventId = 3100006, Level = LogLevel.Warning, Message = "DSM re-check throttled for client {ClientAddress}")]
    public static partial void DiagnosticRecheckThrottled(this ILogger<DiagnosticRecheck> logger, string clientAddress);
}

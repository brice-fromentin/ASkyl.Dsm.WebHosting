namespace Askyl.Dsm.WebHosting.Ui.Authorization;

public static partial class CircuitActivityGateLog
{
    /// <summary>
    /// A circuit's activity refused: no session DSM still confirms, outside the public pages.
    /// </summary>
    [LoggerMessage(EventId = 2900012, Level = LogLevel.Warning, Message = "Circuit activity refused for client {ClientAddress}: no valid session")]
    public static partial void CircuitActivityRefused(this ILogger<CircuitActivityGate> logger, string clientAddress);

    /// <summary>
    /// A circuit opened without the connection's HttpContext: it carries no session, so every protected page refuses it.
    /// </summary>
    [LoggerMessage(EventId = 2900013, Level = LogLevel.Warning, Message = "Circuit opened without its connection's HttpContext; it has no session")]
    public static partial void CircuitOpenedWithoutHttpContext(this ILogger<CircuitActivityGate> logger);

    /// <summary>
    /// A circuit's session check failed instead of answering: the activity is refused, as for an invalid session.
    /// </summary>
    [LoggerMessage(EventId = 2900014, Level = LogLevel.Warning, Message = "Circuit session check failed; the activity is refused")]
    public static partial void CircuitSessionCheckFailed(this ILogger<CircuitActivityGate> logger, Exception exception);
}

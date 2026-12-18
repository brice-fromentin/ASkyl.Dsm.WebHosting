using Askyl.Dsm.WebHosting.Ui.Sessions;

namespace Askyl.Dsm.WebHosting.Ui.Endpoints;

public static partial class SessionEndpointsLog
{
    /// <summary>
    /// A sign-in ticket redeemed: the browser now holds a fresh session identifier.
    /// </summary>
    [LoggerMessage(EventId = 2900010, Level = LogLevel.Information, Message = "Session opened for client {ClientAddress}")]
    public static partial void SessionOpened(this ILogger<SessionStore> logger, string clientAddress);

    /// <summary>
    /// A ticket presented to the rotation endpoint was unknown, replayed or expired.
    /// </summary>
    [LoggerMessage(EventId = 2900011, Level = LogLevel.Warning, Message = "Sign-in ticket refused for client {ClientAddress}")]
    public static partial void SessionTicketRefused(this ILogger<SessionStore> logger, string clientAddress);
}

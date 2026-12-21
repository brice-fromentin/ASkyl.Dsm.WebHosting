namespace Askyl.Dsm.WebHosting.Ui.Sessions;

/// <summary>
/// The session a redeemed ticket opened, and the device token DSM gave at that sign-in, for the endpoint to set.
/// </summary>
public sealed record RedeemedTicket(string SessionId, string? DeviceToken);

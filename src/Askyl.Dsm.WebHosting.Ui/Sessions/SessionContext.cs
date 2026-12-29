using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;

namespace Askyl.Dsm.WebHosting.Ui.Sessions;

/// <summary>
/// One scope's view of the browser, read once: a request at its start, a circuit when it opens. Values only: nothing
/// here keeps the HttpContext, which a circuit outlives and Kestrel recycles for later requests.
/// </summary>
public sealed class SessionContext
{
    public string? SessionId { get; private set; }

    public string? DeviceToken { get; private set; }

    public string ClientAddress { get; private set; } = ApplicationConstants.RateLimitUnknownPartitionKey;

    public string? AcceptLanguage { get; private set; }

    /// <summary>
    /// Whether this scope's user signed out: what its circuit still receives afterwards is no refusal to report.
    /// </summary>
    public bool SignedOut { get; private set; }

    /// <summary>
    /// Copies the browser's session cookies, address and languages; the values stay unvalidated, as the browser sent them.
    /// </summary>
    public void Capture(HttpContext context)
    {
        SessionId = context.Request.Cookies[ApplicationConstants.SessionCookieName];
        DeviceToken = context.Request.Cookies[ApplicationConstants.DeviceTokenCookieName];
        ClientAddress = LoginRateLimitPolicy.ResolvePartitionKey(context);
        AcceptLanguage = context.Request.Headers.AcceptLanguage.ToString();
    }

    /// <summary>
    /// Records that the user ended the session, not that it died: the circuit's gate then lets what still arrives run
    /// nothing, without the exception and warning of a refusal.
    /// </summary>
    public void MarkSignedOut() => SignedOut = true;
}

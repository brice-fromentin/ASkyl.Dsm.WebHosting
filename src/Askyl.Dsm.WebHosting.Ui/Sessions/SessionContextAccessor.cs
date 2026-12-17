namespace Askyl.Dsm.WebHosting.Ui.Sessions;

/// <summary>
/// The browser session of the request or circuit activity being served, ambient as the HttpContext accessor carried the
/// request before the migration: a scope a singleton creates on that path (<c>WebSiteHostingService</c> reaching DSM's
/// reverse proxy) resolves the caller's <see cref="SessionContext"/>, not an uncaptured one that sends DSM no SID.
/// Set inside the request middleware and the circuit's inbound activity handler, both async, so the value flows into
/// what they run and starts, and never back out to the caller that ran them.
/// </summary>
public sealed class SessionContextAccessor
{
    readonly AsyncLocal<SessionContext?> _current = new();

    public SessionContext? Current
    {
        get => _current.Value;
        set => _current.Value = value;
    }
}

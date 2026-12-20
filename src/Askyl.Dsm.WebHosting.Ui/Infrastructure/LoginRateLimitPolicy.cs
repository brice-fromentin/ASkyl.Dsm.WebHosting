using System.Threading.RateLimiting;
using Askyl.Dsm.WebHosting.Constants.Application;

namespace Askyl.Dsm.WebHosting.Ui.Infrastructure;

/// <summary>
/// The throttles of what anyone can reach, partitioned per client address, so one caller cannot exhaust everyone's
/// allowance. One partitioned limiter holds them all, a bucket per window and address: each partitioned limiter runs its
/// own replenishment timer.
/// </summary>
public static class LoginRateLimitPolicy
{
    #region Constants

    /// <summary>
    /// Per client, within <see cref="LoginRateLimitWindowMinutes"/>; the login page's DSM re-check gets as many, apart.
    /// </summary>
    internal const int LoginRateLimitPermitLimit = 5;

    private const int LoginRateLimitWindowMinutes = 1;

    /// <summary>
    /// Per client, within <see cref="LoginHourlyWindowMinutes"/>, beside the minute's: DSM sees every sign-in through the
    /// package come from loopback, which its Auto Block exempts, so this is the only limit a guesser meets for long.
    /// </summary>
    internal const int LoginHourlyPermitLimit = 20;

    private const int LoginHourlyWindowMinutes = 60;

    /// <summary>
    /// Ticket redemptions per client, within <see cref="LoginRateLimitWindowMinutes"/>: a browser posts one per sign-in, and
    /// sign-ins are five a minute.
    /// </summary>
    internal const int SessionRotatePermitLimit = 10;

    /// <summary>
    /// Refusal lines per client, within <see cref="LoginRateLimitWindowMinutes"/>, at each refusal anyone can reach: the
    /// ticket's redemption, the hub's origin check, the log archive.
    /// </summary>
    private const int RefusalLogPermitLimit = 1;

    #endregion

    /// <summary>
    /// A bucket per client address in each.
    /// </summary>
    public enum Window
    {
        LoginMinute,
        LoginHour,
        DiagnosticRecheck,
        SessionRotate,
        SessionRotateLog,
        CircuitOriginLog,
        LogArchiveLog
    }

    /// <summary>
    /// The one limiter every throttle draws from; its owner disposes it.
    /// </summary>
    public static PartitionedRateLimiter<(Window Window, string ClientAddress)> CreateLimiter()
        => PartitionedRateLimiter.Create<(Window Window, string ClientAddress), (Window, string)>(key => RateLimitPartition.GetFixedWindowLimiter(key, _ => WindowOptions(key.Window)));

    static FixedWindowRateLimiterOptions WindowOptions(Window window) => window switch
    {
        Window.LoginMinute or Window.DiagnosticRecheck => new() { PermitLimit = LoginRateLimitPermitLimit, Window = TimeSpan.FromMinutes(LoginRateLimitWindowMinutes) },
        Window.LoginHour => new() { PermitLimit = LoginHourlyPermitLimit, Window = TimeSpan.FromMinutes(LoginHourlyWindowMinutes) },
        Window.SessionRotate => new() { PermitLimit = SessionRotatePermitLimit, Window = TimeSpan.FromMinutes(LoginRateLimitWindowMinutes) },
        Window.SessionRotateLog or Window.CircuitOriginLog or Window.LogArchiveLog => new() { PermitLimit = RefusalLogPermitLimit, Window = TimeSpan.FromMinutes(LoginRateLimitWindowMinutes) },
        _ => throw new ArgumentOutOfRangeException(nameof(window), window, null)
    };

    /// <summary>
    /// The sign-in's throttle, for checks made inside a circuit, which no middleware sees: both windows, the minute first,
    /// so an attempt it refuses spends none of the hour's.
    /// </summary>
    public static PartitionedRateLimiter<string> ForLogin(PartitionedRateLimiter<(Window Window, string ClientAddress)> limiter)
        => PartitionedRateLimiter.CreateChained(For(limiter, Window.LoginMinute), For(limiter, Window.LoginHour));

    /// <summary>
    /// One window's buckets, keyed by client address. The shared limiter stays open: disposing this disposes nothing of it.
    /// </summary>
    public static PartitionedRateLimiter<string> For(PartitionedRateLimiter<(Window Window, string ClientAddress)> limiter, Window window)
        => limiter.WithTranslatedKey<string>(clientAddress => (window, clientAddress), leaveOpen: true);

    /// <summary>
    /// Whether a refusal from this client address may still be logged in its window: anyone can reach these refusals, so
    /// each takes one line per address and window, whatever their number.
    /// </summary>
    public static bool MayLog(PartitionedRateLimiter<string> refusalLog, string clientAddress)
    {
        using var lease = refusalLog.AttemptAcquire(clientAddress);
        return lease.IsAcquired;
    }

    /// <summary>
    /// The client address: UseForwardedHeaders must run first, or every request proxied by nginx shares loopback's
    /// partition. A caller with many addresses (an IPv6 prefix) still gets one allowance each.
    /// </summary>
    public static string ResolvePartitionKey(HttpContext context)
        => context.Connection.RemoteIpAddress?.ToString() ?? ApplicationConstants.RateLimitUnknownPartitionKey;
}

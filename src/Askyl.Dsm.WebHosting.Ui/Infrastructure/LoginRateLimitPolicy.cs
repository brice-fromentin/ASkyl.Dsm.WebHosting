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

    #endregion

    /// <summary>
    /// A bucket per client address in each.
    /// </summary>
    public enum Window
    {
        LoginMinute,
        DiagnosticRecheck
    }

    /// <summary>
    /// The one limiter every throttle draws from; its owner disposes it.
    /// </summary>
    public static PartitionedRateLimiter<(Window Window, string ClientAddress)> CreateLimiter()
        => PartitionedRateLimiter.Create<(Window Window, string ClientAddress), (Window, string)>(key => RateLimitPartition.GetFixedWindowLimiter(key, _ => WindowOptions(key.Window)));

    static FixedWindowRateLimiterOptions WindowOptions(Window window) => window switch
    {
        Window.LoginMinute or Window.DiagnosticRecheck => new() { PermitLimit = LoginRateLimitPermitLimit, Window = TimeSpan.FromMinutes(LoginRateLimitWindowMinutes) },
        _ => throw new ArgumentOutOfRangeException(nameof(window), window, null)
    };

    /// <summary>
    /// The sign-in's throttle, for checks made inside a circuit, which no middleware sees.
    /// </summary>
    public static PartitionedRateLimiter<string> ForLogin(PartitionedRateLimiter<(Window Window, string ClientAddress)> limiter)
        => For(limiter, Window.LoginMinute);

    /// <summary>
    /// One window's buckets, keyed by client address. The shared limiter stays open: disposing this disposes nothing of it.
    /// </summary>
    public static PartitionedRateLimiter<string> For(PartitionedRateLimiter<(Window Window, string ClientAddress)> limiter, Window window)
        => limiter.WithTranslatedKey<string>(clientAddress => (window, clientAddress), leaveOpen: true);

    /// <summary>
    /// The client address: UseForwardedHeaders must run first, or every request proxied by nginx shares loopback's
    /// partition. A caller with many addresses (an IPv6 prefix) still gets one allowance each.
    /// </summary>
    public static string ResolvePartitionKey(HttpContext context)
        => context.Connection.RemoteIpAddress?.ToString() ?? ApplicationConstants.RateLimitUnknownPartitionKey;
}

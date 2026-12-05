using System.Threading.RateLimiting;
using Askyl.Dsm.WebHosting.Constants.Application;

namespace Askyl.Dsm.WebHosting.Ui.Infrastructure;

/// <summary>
/// Login throttle partitioned per client address, so one caller cannot exhaust everyone's allowance.
/// </summary>
public static class LoginRateLimitPolicy
{
    /// <summary>
    /// Builds the fixed window partition for a request, keyed on the client address.
    /// </summary>
    public static RateLimitPartition<string> Partition(HttpContext context)
    {
        return RateLimitPartition.GetFixedWindowLimiter(ResolvePartitionKey(context), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = ApplicationConstants.LoginRateLimitPermitLimit,
            Window = TimeSpan.FromMinutes(ApplicationConstants.LoginRateLimitWindowMinutes)
        });
    }

    /// <summary>
    /// The client address: UseForwardedHeaders must run first, or every request proxied by nginx shares loopback's
    /// partition. A caller with many addresses (an IPv6 prefix) still gets one allowance each.
    /// </summary>
    public static string ResolvePartitionKey(HttpContext context)
        => context.Connection.RemoteIpAddress?.ToString() ?? ApplicationConstants.RateLimitUnknownPartitionKey;
}

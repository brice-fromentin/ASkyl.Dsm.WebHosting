using System.Threading.RateLimiting;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Sessions;

namespace Askyl.Dsm.WebHosting.Ui.Endpoints;

/// <summary>
/// The one HTTP endpoint the session needs: a circuit cannot set a cookie, so the browser posts the ticket its
/// sign-in received and gets the session cookie in return.
/// </summary>
public static partial class SessionEndpoints
{
    #region Constants

    /// <summary>
    /// Kept across sign-outs, as DSM keeps trusting the browser; a token DSM has forgotten is replaced at the next login.
    /// </summary>
    internal const int DeviceTokenCookieDays = 365;

    #endregion

    /// <summary>
    /// Maps <c>POST session/rotate</c>. The one-shot ticket doubles as its CSRF token: secret, single-use, seconds long.
    /// </summary>
    public static void MapSessionEndpoints(this IEndpointRouteBuilder routes)
        => routes.MapPost(ApplicationConstants.SessionRotateRoute, RedeemTicketAsync).DisableAntiforgery();

    // A static class cannot be a logger category: the store whose tickets it redeems names it
    internal static async Task<IResult> RedeemTicketAsync(
        HttpContext context,
        SessionStore store,
        [FromKeyedServices(ApplicationConstants.RateLimitPolicySessionRotate)] PartitionedRateLimiter<string> throttle,
        [FromKeyedServices(ApplicationConstants.RateLimitPolicySessionRotateLog)] PartitionedRateLimiter<string> refusalLog,
        ILogger<SessionStore> logger)
    {
        var clientAddress = LoginRateLimitPolicy.ResolvePartitionKey(context);
        var loginPage = $"{context.Request.PathBase}/{ApplicationConstants.LoginPagePath}";

        // Anyone can post here: past its allowance an address is refused before its form is read, and its refusals take
        // one log line per window, whatever their number
        using var lease = throttle.AttemptAcquire(clientAddress);

        if (!lease.IsAcquired)
        {
            if (MayLog(refusalLog, clientAddress))
            {
                LogSessionRotateThrottled(logger, clientAddress);
            }

            return TypedResults.Redirect(loginPage);
        }

        var redeemed = store.Redeem(await ReadTicketAsync(context));

        if (redeemed is null)
        {
            if (MayLog(refusalLog, clientAddress))
            {
                LogSessionTicketRefused(logger, clientAddress);
            }

            return TypedResults.Redirect(loginPage);
        }

        // A fresh identifier at every sign-in: one a third party planted before it is overwritten here
        context.Response.Cookies.Append(ApplicationConstants.SessionCookieName, redeemed.SessionId, new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, Path = "/" });

        // It outlives the session: DSM keeps trusting this browser after a sign-out
        if (redeemed.DeviceToken is { } deviceToken)
        {
            context.Response.Cookies.Append(ApplicationConstants.DeviceTokenCookieName, deviceToken, new()
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Strict,
                Expires = DateTimeOffset.UtcNow.AddDays(DeviceTokenCookieDays)
            });
        }

        LogSessionOpened(logger, clientAddress);

        return TypedResults.Redirect($"{context.Request.PathBase}/");
    }

    /// <summary>
    /// The ticket the form carries; null for none, and for a body past Kestrel's limit or malformed, which reading it throws
    /// on: a refusal like the others, never an unhandled exception and its stack trace in the log.
    /// </summary>
    static async Task<string?> ReadTicketAsync(HttpContext context)
    {
        if (!context.Request.HasFormContentType)
        {
            return null;
        }

        try
        {
            var form = await context.Request.ReadFormAsync(context.RequestAborted);
            return form[ApplicationConstants.SessionTicketFormField].ToString();
        }
        catch (Exception exception) when (exception is BadHttpRequestException or InvalidDataException)
        {
            return null;
        }
    }

    static bool MayLog(PartitionedRateLimiter<string> refusalLog, string clientAddress)
    {
        using var lease = refusalLog.AttemptAcquire(clientAddress);
        return lease.IsAcquired;
    }

    #region Logging

    /// <summary>
    /// A sign-in ticket redeemed: the browser now holds a fresh session identifier.
    /// </summary>
    [LoggerMessage(EventId = 2900010, Level = LogLevel.Information, Message = "Session opened for client {ClientAddress}")]
    private static partial void LogSessionOpened(ILogger logger, string clientAddress);

    /// <summary>
    /// A ticket presented to the rotation endpoint was unknown, replayed or expired; at most one refusal line per client
    /// address and window, this one or the throttle's.
    /// </summary>
    [LoggerMessage(EventId = 2900011, Level = LogLevel.Warning, Message = "Sign-in ticket refused for client {ClientAddress}")]
    private static partial void LogSessionTicketRefused(ILogger logger, string clientAddress);

    /// <summary>
    /// A client address posted to the rotation endpoint past its allowance and was refused unread; at most one refusal line
    /// per client address and window, this one or the refused ticket's.
    /// </summary>
    [LoggerMessage(EventId = 2900015, Level = LogLevel.Warning, Message = "Sign-in ticket redemption throttled for client {ClientAddress}")]
    private static partial void LogSessionRotateThrottled(ILogger logger, string clientAddress);

    #endregion
}

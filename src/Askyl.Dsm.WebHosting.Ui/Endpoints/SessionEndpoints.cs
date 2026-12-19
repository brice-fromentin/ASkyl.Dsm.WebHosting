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
    internal static async Task<IResult> RedeemTicketAsync(HttpContext context, SessionStore store, ILogger<SessionStore> logger)
    {
        var form = context.Request.HasFormContentType ? await context.Request.ReadFormAsync(context.RequestAborted) : null;
        var redeemed = store.Redeem(form?[ApplicationConstants.SessionTicketFormField].ToString());
        var clientAddress = LoginRateLimitPolicy.ResolvePartitionKey(context);

        if (redeemed is null)
        {
            LogSessionTicketRefused(logger, clientAddress);
            return TypedResults.Redirect($"{context.Request.PathBase}/{ApplicationConstants.LoginPagePath}");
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

    #region Logging

    /// <summary>
    /// A sign-in ticket redeemed: the browser now holds a fresh session identifier.
    /// </summary>
    [LoggerMessage(EventId = 2900010, Level = LogLevel.Information, Message = "Session opened for client {ClientAddress}")]
    private static partial void LogSessionOpened(ILogger logger, string clientAddress);

    /// <summary>
    /// A ticket presented to the rotation endpoint was unknown, replayed or expired.
    /// </summary>
    [LoggerMessage(EventId = 2900011, Level = LogLevel.Warning, Message = "Sign-in ticket refused for client {ClientAddress}")]
    private static partial void LogSessionTicketRefused(ILogger logger, string clientAddress);

    #endregion
}

using System.Globalization;
using System.Net.Mime;
using System.Threading.RateLimiting;
using Askyl.Dsm.WebHosting.Ui.Authorization;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.AspNetCore.Http.Features;

namespace Askyl.Dsm.WebHosting.Ui.Endpoints;

/// <summary>
/// The log archive's download: zipped straight into the response, where the circuit carried it whole, in memory on both
/// sides and within its one-minute call limit.
/// </summary>
public static partial class LogEndpoints
{
    #region Constants

    /// <summary>
    /// The archive's file name, formatted with the server's local time of the download.
    /// </summary>
    private const string ArchiveFileNameFormat = "adwh-logs-{0:yyyy-MM-dd_HHmmss}.zip";

    /// <summary>
    /// Logs hold account names and client addresses: no cache, the browser's included, keeps a copy.
    /// </summary>
    private const string NoStore = "no-store";

    #endregion

    /// <summary>
    /// Maps <c>GET logs/archive</c>. Not a page: the circuit gate never sees it, so it runs the gate's own session check,
    /// <see cref="CircuitActivityGate.IsSessionValidAsync"/>.
    /// </summary>
    public static void MapLogEndpoints(this IEndpointRouteBuilder routes)
        => routes.MapGet(ApplicationConstants.LogArchiveRoute, DownloadArchiveAsync);

    // A static class cannot be a logger category: the service whose archive it sends names it
    internal static async Task<IResult> DownloadArchiveAsync(
        HttpContext context,
        IDsmSession dsmSession,
        LogDownloadService logs,
        TimeProvider timeProvider,
        PartitionedRateLimiter<(LoginRateLimitPolicy.Window Window, string ClientAddress)> throttles,
        ILogger<LogDownloadService> logger)
    {
        if (!await CircuitActivityGate.IsSessionValidAsync(dsmSession, timeProvider, exception => LogArchiveSessionCheckFailed(logger, exception)))
        {
            var clientAddress = LoginRateLimitPolicy.ResolvePartitionKey(context);

            // Anyone can ask: one refusal line per client address and window, whatever their number
            if (LoginRateLimitPolicy.MayLog(throttles, LoginRateLimitPolicy.Window.LogArchiveLog, clientAddress))
            {
                LogArchiveRefused(logger, clientAddress);
            }

            return TypedResults.Redirect($"{context.Request.PathBase}/{ApplicationConstants.LoginPagePath}");
        }

        context.Response.Headers.CacheControl = NoStore;

        // shortcut: .NET 10's zip entry stream has no DisposeAsync, so each file's last bytes (about 10 KB, measured) go out
        // synchronously; the bulk and the central directory stay asynchronous. Drop it once the runtime's entry stream
        // disposes asynchronously
        context.Features.Get<IHttpBodyControlFeature>()?.AllowSynchronousIO = true;
        var fileName = String.Format(CultureInfo.InvariantCulture, ArchiveFileNameFormat, timeProvider.GetLocalNow());

        return TypedResults.Stream(body => logs.WriteLogArchiveAsync(body, context.RequestAborted), MediaTypeNames.Application.Zip, fileName);
    }

    #region Logging

    /// <summary>
    /// A log archive refused: no session DSM still confirms; at most one line per client address and window.
    /// </summary>
    [LoggerMessage(EventId = 7700001, Level = LogLevel.Warning, Message = "Log archive refused for client {ClientAddress}: no valid session")]
    private static partial void LogArchiveRefused(ILogger logger, string clientAddress);

    /// <summary>
    /// The log archive's session check failed instead of answering: the download is refused, as for an invalid session.
    /// </summary>
    [LoggerMessage(EventId = 7700002, Level = LogLevel.Warning, Message = "Log archive session check failed; the download is refused")]
    private static partial void LogArchiveSessionCheckFailed(ILogger logger, Exception exception);

    #endregion
}

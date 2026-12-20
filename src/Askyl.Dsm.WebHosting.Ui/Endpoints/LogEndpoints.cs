using System.Globalization;
using System.Net.Mime;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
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
    /// Maps <c>GET logs/archive</c>. Not a page: the circuit gate never sees it, so it runs the gate's session check itself.
    /// </summary>
    public static void MapLogEndpoints(this IEndpointRouteBuilder routes)
        => routes.MapGet(ApplicationConstants.LogArchiveRoute, DownloadArchiveAsync);

    // A static class cannot be a logger category: the service whose archive it sends names it
    internal static async Task<IResult> DownloadArchiveAsync(
        HttpContext context, IDsmSession dsmSession, LogDownloadService logs, TimeProvider timeProvider, ILogger<LogDownloadService> logger)
    {
        if (!await IsSessionValidAsync(dsmSession, timeProvider, logger))
        {
            LogArchiveRefused(logger, LoginRateLimitPolicy.ResolvePartitionKey(context));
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

    // The circuit gate's check (CircuitActivityGate): DSM's confirmation within a login's budget; no session, DSM's
    // refusal, no answer in time and a failed check all refuse
    private static async Task<bool> IsSessionValidAsync(IDsmSession dsmSession, TimeProvider timeProvider, ILogger logger)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(ApplicationConstants.DsmLoginTimeoutSeconds), timeProvider);

            return await dsmSession.ValidateSessionAsync(timeout.Token);
        }
        catch (Exception exception)
        {
            LogArchiveSessionCheckFailed(logger, exception);

            return false;
        }
    }

    #region Logging

    /// <summary>
    /// A log archive refused: no session DSM still confirms.
    /// </summary>
    [LoggerMessage(EventId = 1300008, Level = LogLevel.Warning, Message = "Log archive refused for client {ClientAddress}: no valid session")]
    private static partial void LogArchiveRefused(ILogger logger, string clientAddress);

    /// <summary>
    /// The log archive's session check failed instead of answering: the download is refused, as for an invalid session.
    /// </summary>
    [LoggerMessage(EventId = 1300009, Level = LogLevel.Warning, Message = "Log archive session check failed; the download is refused")]
    private static partial void LogArchiveSessionCheckFailed(ILogger logger, Exception exception);

    #endregion
}

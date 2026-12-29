using System.Net.Mime;
using System.Text.Encodings.Web;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.WebUtilities;

namespace Askyl.Dsm.WebHosting.Ui.Endpoints;

/// <summary>
/// Maps error handling endpoints for production exception and status code pages.
/// </summary>
public static class ErrorEndpoints
{
    #region Constants

    /// <summary>
    /// The highest status HTTP defines, the 5xx class's last.
    /// </summary>
    private const int LastErrorStatusCode = 599;

    #endregion

    /// <summary>
    /// Maps the /Error and /not-found endpoints to handle unhandled exceptions and 4xx status codes.
    /// </summary>
    public static void MapErrorEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/Error", HandleException);
        routes.MapGet(ApplicationConstants.NotFoundPagePath, HandleStatusCode);
    }

    static IResult HandleException(HttpContext context)
    {
        var feature = context.Features.Get<IExceptionHandlerFeature>();
        var errorType = feature?.Error?.GetType().Name ?? "Unknown";
        var message = $"An unexpected error occurred: {errorType}";

        var html = $"""
            <!DOCTYPE html>
            <html>
            <head><meta charset="utf-8"/><title>Error</title></head>
            <body><h1>An error occurred.</h1><p>{message}</p></body>
            </html>
            """;

        return TypedResults.Text(html, statusCode: StatusCodes.Status500InternalServerError, contentType: MediaTypeNames.Text.Html);
    }

    internal static IResult HandleStatusCode(HttpContext context)
    {
        // The route also answers when called directly: only an error status is taken from the caller
        var statusCode = Int32.TryParse(context.Request.Query[ApplicationConstants.NotFoundPageStatusParameter], out var code) && code is >= StatusCodes.Status400BadRequest and <= LastErrorStatusCode
            ? code
            : StatusCodes.Status404NotFound;
        var originalPath = context.Features.Get<IStatusCodeReExecuteFeature>()?.OriginalPath ?? context.Request.Path;
        var reason = ReasonPhrases.GetReasonPhrase(statusCode);

        // Caller-controlled and URL-decoded: encoded before it reaches the HTML body
        var encodedPath = HtmlEncoder.Default.Encode(originalPath);

        var html = $"""
            <!DOCTYPE html>
            <html>
            <head><meta charset="utf-8"/><title>{statusCode} {reason}</title></head>
            <body><h1>{statusCode}</h1><p>{reason}: {encodedPath}</p></body>
            </html>
            """;

        return TypedResults.Text(html, statusCode: statusCode, contentType: MediaTypeNames.Text.Html);
    }
}

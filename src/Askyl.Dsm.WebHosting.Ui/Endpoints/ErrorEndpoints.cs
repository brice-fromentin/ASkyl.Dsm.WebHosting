using System.Net.Mime;
using System.Text.Encodings.Web;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Results;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.WebUtilities;

namespace Askyl.Dsm.WebHosting.Ui.Endpoints;

/// <summary>
/// Maps error handling endpoints for production exception and status code pages.
/// </summary>
public static class ErrorEndpoints
{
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

        if (RequestAcceptsJson(context))
        {
            return TypedResults.Json(new ApiResult(false, message), statusCode: StatusCodes.Status500InternalServerError);
        }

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
        var statusCode = Int32.TryParse(context.Request.Query[ApplicationConstants.NotFoundPageStatusParameter], out var code) ? code : StatusCodes.Status404NotFound;
        var originalPath = context.Features.Get<IStatusCodeReExecuteFeature>()?.OriginalPath ?? context.Request.Path;
        var reason = ReasonPhrases.GetReasonPhrase(statusCode);

        if (RequestAcceptsJson(context))
        {
            // The statuses ApiErrorCode carries at their HTTP value keep it; any other is a plain failure
            var errorCode = Enum.IsDefined((ApiErrorCode)statusCode) ? (ApiErrorCode)statusCode : ApiErrorCode.Failure;

            return TypedResults.Json(new ApiResult(false, $"{reason}: {originalPath}", errorCode), statusCode: statusCode);
        }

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

    static bool RequestAcceptsJson(HttpContext context)
        => context.Request.Headers.Accept.Any(header => header is not null && header.Contains(MediaTypeNames.Application.Json, StringComparison.OrdinalIgnoreCase));
}

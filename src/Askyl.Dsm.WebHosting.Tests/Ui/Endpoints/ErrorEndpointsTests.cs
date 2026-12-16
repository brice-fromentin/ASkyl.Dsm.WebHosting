using System.Net.Mime;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Endpoints;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Endpoints;

public class ErrorEndpointsTests
{
    const string MaliciousPath = "/<script>alert(1)</script>";

    [Fact]
    public void HandleStatusCode_EncodesOriginalPath_InHtmlResponse()
    {
        // Re-execution supplies OriginalPath URL-decoded, unlike Request.Path (a percent-encoded PathString): it is
        // the path that reaches the HTML body in production, so the one that must be encoded.
        var context = CreateContextWithReExecutedPath(MaliciousPath);

        var result = ErrorEndpoints.HandleStatusCode(context);

        var content = Assert.IsType<ContentHttpResult>(result);
        Assert.NotNull(content.ResponseContent);
        Assert.DoesNotContain("<script>", content.ResponseContent);
        Assert.Contains("&lt;script&gt;", content.ResponseContent);
    }

    [Fact]
    public void HandleStatusCode_ReturnsRequestedStatusCode()
    {
        var context = CreateContextWithReExecutedPath("/missing");
        context.Request.QueryString = new QueryString("?status=404");

        var result = ErrorEndpoints.HandleStatusCode(context);

        var content = Assert.IsType<ContentHttpResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, content.StatusCode);
    }

    [Theory]
    [InlineData(StatusCodes.Status401Unauthorized, ApiErrorCode.Unauthorized, "Unauthorized")]
    [InlineData(StatusCodes.Status403Forbidden, ApiErrorCode.Forbidden, "Forbidden")]
    [InlineData(StatusCodes.Status404NotFound, ApiErrorCode.NotFound, "Not Found")]
    [InlineData(StatusCodes.Status418ImATeapot, ApiErrorCode.Failure, "I'm a teapot")]
    public void HandleStatusCode_Json_NamesTheStatusItAnswers(int status, ApiErrorCode expectedCode, string expectedReason)
    {
        var context = CreateContextWithReExecutedPath("/api/v1/somewhere");
        context.Request.QueryString = new QueryString($"?status={status}");
        context.Request.Headers.Accept = MediaTypeNames.Application.Json;

        var result = ErrorEndpoints.HandleStatusCode(context);

        var json = Assert.IsType<JsonHttpResult<ApiResult>>(result);
        Assert.Equal(status, json.StatusCode);
        Assert.Equal(expectedCode, json.Value!.ErrorCode);
        Assert.StartsWith(expectedReason, json.Value.Message, StringComparison.Ordinal);
    }

    static DefaultHttpContext CreateContextWithReExecutedPath(string originalPath)
    {
        var context = new DefaultHttpContext();

        context.Features.Set<IStatusCodeReExecuteFeature>(new StatusCodeReExecuteFeature
        {
            OriginalPath = originalPath,
            OriginalPathBase = String.Empty
        });

        return context;
    }
}

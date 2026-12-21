using Askyl.Dsm.WebHosting.Ui.Endpoints;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Endpoints;

public class ErrorEndpointsTests
{
    #region Constants

    const string MaliciousPath = "/<script>alert(1)</script>";

    #endregion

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
    [InlineData("200", StatusCodes.Status404NotFound)]
    [InlineData("204", StatusCodes.Status404NotFound)]
    [InlineData("1", StatusCodes.Status404NotFound)]
    [InlineData("503", StatusCodes.Status503ServiceUnavailable)]
    public void HandleStatusCode_KeepsOnlyAnErrorStatus_FromItsQuery(string status, int expected)
    {
        // The route also answers when called directly: a caller must not turn it into a success, nor into the 500 and
        // stack trace an invalid status ends in
        var context = CreateContextWithReExecutedPath("/missing");
        context.Request.QueryString = QueryString.Create("status", status);

        var result = ErrorEndpoints.HandleStatusCode(context);

        Assert.Equal(expected, Assert.IsType<ContentHttpResult>(result).StatusCode);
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

using System.Net;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Http;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Sessions;

public class SessionContextTests
{
    [Fact]
    public void Capture_CopiesTheCookiesAddressAndLanguages()
    {
        var http = new DefaultHttpContext();
        http.Request.Headers.Cookie = $"{ApplicationConstants.SessionCookieName}=abc; {ApplicationConstants.DeviceTokenCookieName}=did";
        http.Request.Headers.AcceptLanguage = "fr-FR,fr;q=0.9";
        http.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.7");
        var context = new SessionContext();

        context.Capture(http);

        Assert.Equal("abc", context.SessionId);
        Assert.Equal("did", context.DeviceToken);
        Assert.Equal("192.0.2.7", context.ClientAddress);
        Assert.Equal("fr-FR,fr;q=0.9", context.AcceptLanguage);
    }

    [Fact]
    public void Uncaptured_HasNoSession_AndTheSharedUnknownAddress()
    {
        var context = new SessionContext();

        Assert.Null(context.SessionId);
        Assert.Equal(ApplicationConstants.RateLimitUnknownPartitionKey, context.ClientAddress);
    }
}

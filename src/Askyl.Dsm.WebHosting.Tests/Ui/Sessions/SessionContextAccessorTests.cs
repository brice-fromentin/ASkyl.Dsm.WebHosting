using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Sessions;

/// <summary>
/// The registrations of the real host: a scope a singleton creates (WebSiteHostingService reaching DSM's reverse proxy)
/// must see the session of the request or circuit activity it serves, or DSM gets no SID (error 119).
/// </summary>
public class SessionContextAccessorTests(ApplicationHostFactory factory) : IClassFixture<ApplicationHostFactory>
{
    [Fact]
    public async Task AScopeCreatedInsideTheFlow_ResolvesTheCallersSession()
    {
        var services = factory.Services;
        await using var callerScope = services.CreateAsyncScope();
        var http = new DefaultHttpContext();
        http.Request.Headers.Cookie = $"{ApplicationConstants.SessionCookieName}=abc";
        var callerContext = callerScope.ServiceProvider.GetRequiredService<SessionContext>();
        callerContext.Capture(http);
        services.GetRequiredService<SessionContextAccessor>().Current = callerContext;

        await using var singletonScope = services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();

        Assert.Equal("abc", singletonScope.ServiceProvider.GetRequiredService<SessionContext>().SessionId);
    }

    [Fact]
    public async Task AScopeCreatedOutsideAnyFlow_ResolvesAnUncapturedSession()
    {
        await using var scope = factory.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();

        Assert.Null(scope.ServiceProvider.GetRequiredService<SessionContext>().SessionId);
    }
}

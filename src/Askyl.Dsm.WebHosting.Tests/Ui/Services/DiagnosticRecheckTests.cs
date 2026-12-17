using System.Net;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

public class DiagnosticRecheckTests
{
    [Fact]
    public async Task RecheckAsync_RefusesTheSixthFromOneAddress_WithoutRunningTheChecks()
    {
        var diagnostic = new Mock<IDsmConnectionDiagnosticService>();
        diagnostic.Setup(d => d.RecheckAsync(It.IsAny<CancellationToken>())).ReturnsAsync(DsmConnectionReportResult.CreateFailure("down"));
        using var limiter = LoginRateLimitPolicy.CreateLimiter();
        var recheck = new DiagnosticRecheck(diagnostic.Object, Client("192.0.2.1"), limiter, Mock.Of<ILogger<ILogDsmConnectionDiagnosticService>>(), Mock.Of<ILocalizer>());

        for (var i = 0; i < ApplicationConstants.LoginRateLimitPermitLimit; i++)
        {
            await recheck.RecheckAsync();
        }

        var refused = await recheck.RecheckAsync();

        Assert.False(refused.Success);
        diagnostic.Verify(d => d.RecheckAsync(It.IsAny<CancellationToken>()), Times.Exactly(ApplicationConstants.LoginRateLimitPermitLimit));

        var other = new DiagnosticRecheck(diagnostic.Object, Client("192.0.2.2"), limiter, Mock.Of<ILogger<ILogDsmConnectionDiagnosticService>>(), Mock.Of<ILocalizer>());

        Assert.False((await other.RecheckAsync()).Success);
        diagnostic.Verify(d => d.RecheckAsync(It.IsAny<CancellationToken>()), Times.Exactly(ApplicationConstants.LoginRateLimitPermitLimit + 1));
    }

    private static SessionContext Client(string address)
    {
        var context = new SessionContext();
        context.Capture(new DefaultHttpContext { Connection = { RemoteIpAddress = IPAddress.Parse(address) } });
        return context;
    }
}

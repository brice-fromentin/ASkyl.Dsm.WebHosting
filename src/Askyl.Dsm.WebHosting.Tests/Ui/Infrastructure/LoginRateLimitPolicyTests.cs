using System.Net;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Microsoft.AspNetCore.Http;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Infrastructure;

public class LoginRateLimitPolicyTests
{
    static DefaultHttpContext CreateContext(string? clientAddress)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = clientAddress is null ? null : IPAddress.Parse(clientAddress);

        return context;
    }

    [Fact]
    public void ResolvePartitionKey_FallsBackToASharedKey_WhenAddressIsUnknown()
    {
        // Throttled together rather than left unlimited.
        var key = LoginRateLimitPolicy.ResolvePartitionKey(CreateContext(null));

        Assert.Equal(ApplicationConstants.RateLimitUnknownPartitionKey, key);
    }

    [Fact]
    public void ResolvePartitionKey_UsesTheClientAddress()
    {
        var key = LoginRateLimitPolicy.ResolvePartitionKey(CreateContext("192.0.2.10"));

        Assert.Equal("192.0.2.10", key);
    }

    [Fact]
    public void ForLogin_RefusesTheSixthAttempt_AndKeepsAnotherAddressAllowed()
    {
        using var throttles = LoginRateLimitPolicy.CreateLimiter();
        using var limiter = LoginRateLimitPolicy.ForLogin(throttles);

        for (var i = 0; i < LoginRateLimitPolicy.LoginRateLimitPermitLimit; i++)
        {
            Assert.True(limiter.AttemptAcquire("192.0.2.1").IsAcquired);
        }

        Assert.False(limiter.AttemptAcquire("192.0.2.1").IsAcquired);
        Assert.True(limiter.AttemptAcquire("192.0.2.2").IsAcquired);
    }

    [Fact]
    public void ForLogin_RefusesOnceTheHourIsSpent_ThoughTheMinuteIsFresh()
    {
        // Five a minute alone let a guesser go on for ever: DSM's Auto Block never sees the package's loopback address
        using var throttles = LoginRateLimitPolicy.CreateLimiter();
        using var hour = LoginRateLimitPolicy.For(throttles, LoginRateLimitPolicy.Window.LoginHour);
        using var login = LoginRateLimitPolicy.ForLogin(throttles);

        for (var i = 0; i < LoginRateLimitPolicy.LoginHourlyPermitLimit; i++)
        {
            Assert.True(hour.AttemptAcquire("192.0.2.1").IsAcquired);
        }

        Assert.False(login.AttemptAcquire("192.0.2.1").IsAcquired);
        Assert.True(login.AttemptAcquire("192.0.2.2").IsAcquired);
    }

    [Fact]
    public void ForLogin_AnAttemptTheMinuteRefuses_SpendsNoneOfTheHour()
    {
        using var throttles = LoginRateLimitPolicy.CreateLimiter();
        using var hour = LoginRateLimitPolicy.For(throttles, LoginRateLimitPolicy.Window.LoginHour);
        using var login = LoginRateLimitPolicy.ForLogin(throttles);

        for (var i = 0; i <= LoginRateLimitPolicy.LoginRateLimitPermitLimit; i++)
        {
            login.AttemptAcquire("192.0.2.1");
        }

        var left = Enumerable.Range(0, LoginRateLimitPolicy.LoginHourlyPermitLimit).Count(_ => hour.AttemptAcquire("192.0.2.1").IsAcquired);

        Assert.Equal(LoginRateLimitPolicy.LoginHourlyPermitLimit - LoginRateLimitPolicy.LoginRateLimitPermitLimit, left);
    }

    [Fact]
    public void OneSharedLimiter_KeepsTheLoginAndTheRecheck_InBucketsOfTheirOwn()
    {
        // Re-running the diagnostic never spends a sign-in attempt, nor the reverse, though both draw from one limiter
        using var throttles = LoginRateLimitPolicy.CreateLimiter();
        using var login = LoginRateLimitPolicy.ForLogin(throttles);
        using var recheck = LoginRateLimitPolicy.For(throttles, LoginRateLimitPolicy.Window.DiagnosticRecheck);

        for (var i = 0; i < LoginRateLimitPolicy.LoginRateLimitPermitLimit; i++)
        {
            Assert.True(login.AttemptAcquire("192.0.2.1").IsAcquired);
        }

        Assert.True(recheck.AttemptAcquire("192.0.2.1").IsAcquired);
    }

    [Fact]
    public void DisposingAThrottle_LeavesTheSharedLimiterOpen()
    {
        using var throttles = LoginRateLimitPolicy.CreateLimiter();

        LoginRateLimitPolicy.ForLogin(throttles).Dispose();

        Assert.True(LoginRateLimitPolicy.For(throttles, LoginRateLimitPolicy.Window.DiagnosticRecheck).AttemptAcquire("192.0.2.1").IsAcquired);
    }
}

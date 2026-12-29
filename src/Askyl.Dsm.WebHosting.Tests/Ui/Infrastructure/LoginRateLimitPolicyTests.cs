using System.Net;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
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
    public void TheLoginMinute_RefusesTheSixthAttempt_AndKeepsAnotherAddressAllowed()
    {
        using var throttles = LoginRateLimitPolicy.CreateLimiter();
        using var limiter = LoginRateLimitPolicy.For(throttles, LoginRateLimitPolicy.Window.LoginMinute);

        for (var i = 0; i < LoginRateLimitPolicy.LoginRateLimitPermitLimit; i++)
        {
            Assert.True(limiter.AttemptAcquire("192.0.2.1").IsAcquired);
        }

        Assert.False(limiter.AttemptAcquire("192.0.2.1").IsAcquired);
        Assert.True(limiter.AttemptAcquire("192.0.2.2").IsAcquired);
    }

    [Fact]
    public void TheLoginHour_AskedForNoPermit_SaysWhetherOneIsLeft_WithoutSpendingIt()
    {
        // The sign-in checks the hour this way before each attempt and spends a permit only on a failure
        using var throttles = LoginRateLimitPolicy.CreateLimiter();
        using var hour = LoginRateLimitPolicy.For(throttles, LoginRateLimitPolicy.Window.LoginHour);

        Assert.True(hour.AttemptAcquire("192.0.2.1", 0).IsAcquired);

        for (var i = 0; i < LoginRateLimitPolicy.LoginHourlyPermitLimit; i++)
        {
            Assert.True(hour.AttemptAcquire("192.0.2.1").IsAcquired);
        }

        Assert.False(hour.AttemptAcquire("192.0.2.1", 0).IsAcquired);
        Assert.True(hour.AttemptAcquire("192.0.2.2", 0).IsAcquired);
    }

    [Fact]
    public void OneSharedLimiter_KeepsTheLoginAndTheRecheck_InBucketsOfTheirOwn()
    {
        // Re-running the diagnostic never spends a sign-in attempt, nor the reverse, though both draw from one limiter
        using var throttles = LoginRateLimitPolicy.CreateLimiter();
        using var login = LoginRateLimitPolicy.For(throttles, LoginRateLimitPolicy.Window.LoginMinute);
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

        LoginRateLimitPolicy.For(throttles, LoginRateLimitPolicy.Window.LoginMinute).Dispose();

        Assert.True(LoginRateLimitPolicy.For(throttles, LoginRateLimitPolicy.Window.DiagnosticRecheck).AttemptAcquire("192.0.2.1").IsAcquired);
    }
}

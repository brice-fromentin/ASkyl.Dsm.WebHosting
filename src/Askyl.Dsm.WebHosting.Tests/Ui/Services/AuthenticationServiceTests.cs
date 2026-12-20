using System.Net;
using System.Threading.RateLimiting;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Authentication;
using Askyl.Dsm.WebHosting.Data.Domain.Diagnostics;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

public sealed class AuthenticationServiceTests : IDisposable
{
    readonly Mock<IDsmSession> _dsmSession;
    readonly Localizer _localizer = new();
    readonly Mock<IDsmConnectionDiagnosticService> _diagnostic = new();
    readonly PartitionedRateLimiter<(LoginRateLimitPolicy.Window Window, string ClientAddress)> _throttles = LoginRateLimitPolicy.CreateLimiter();
    SessionContext _sessionContext = new();
    TimeProvider _time = TimeProvider.System;

    public AuthenticationServiceTests()
    {
        _dsmSession = new Mock<IDsmSession>();
    }

    // A partitioned limiter keeps an idle-sweep timer until disposed
    public void Dispose() => _throttles.Dispose();

    AuthenticationService CreateService(ILogger<AuthenticationService>? logger = null)
        => new(
            _dsmSession.Object,
            _diagnostic.Object,
            _sessionContext,
            LoginRateLimitPolicy.For(_throttles, LoginRateLimitPolicy.Window.LoginMinute),
            LoginRateLimitPolicy.For(_throttles, LoginRateLimitPolicy.Window.LoginHour),
            LoginRateLimitPolicy.For(_throttles, LoginRateLimitPolicy.Window.LoginThrottledLog),
            _time,
            logger ?? NullLogger<AuthenticationService>.Instance,
            _localizer);

    #region LoginAsync — DSM Unreachable

    void DiagnosticReports(bool isHealthy)
        => _diagnostic.Setup(d => d.RecheckAsync(It.IsAny<CancellationToken>()))
                      .ReturnsAsync(ApiResult<DsmConnectionReport>.CreateSuccess(new DsmConnectionReport(isHealthy, DateTimeOffset.UtcNow, 0, [])));

    [Fact]
    public async Task LoginAsync_WhenDsmCannotBeReached_SaysSoInsteadOfThrowing()
    {
        // Arrange — a TLS failure surfaced as an unhandled 500 and a generic toast
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("TLS failure"));
        DiagnosticReports(isHealthy: false);

        // Act
        var result = await CreateService().LoginAsync("admin", "password123", null);

        // Assert
        Assert.False(result.Success);
        Assert.Equal(ApiErrorCode.DsmUnreachable, result.ErrorCode);
    }

    [Fact]
    public async Task LoginAsync_WhenTheDiagnosticFindsDsmHealthy_FailsAsBefore()
    {
        // Arrange — the diagnostic decides; a healthy DSM means the failure lies elsewhere
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("transient"));
        DiagnosticReports(isHealthy: true);

        // Act
        var result = await CreateService().LoginAsync("admin", "password123", null);

        // Assert
        Assert.False(result.Success);
        Assert.Equal(ApiErrorCode.Failure, result.ErrorCode);
        Assert.Equal(_localizer[LK.Error.AuthenticationFailed], result.Message);
    }

    [Fact]
    public async Task LoginAsync_CancelledByTheCaller_PropagatesWithoutADiagnostic()
    {
        // Arrange — cancelled during the DSM call, not before, so validation cannot be what throws
        DiagnosticReports(isHealthy: true);
        using var cancellation = new CancellationTokenSource();
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                cancellation.Cancel();
                return Task.FromException<ApiResult<string>>(new OperationCanceledException(cancellation.Token));
            });

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(() => CreateService().LoginAsync("admin", "password123", null, cancellation.Token));
        _diagnostic.Verify(d => d.RecheckAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task LoginAsync_WhenADsmCallRunsOutOfItsBudget_SaysSoThroughTheDiagnostic()
    {
        // A DSM call past its budget (DsmSession times each one) is no answer, not the caller's cancellation: the
        // diagnostic decides what the page says (DsmSessionTests runs the budgets themselves)
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>())).ThrowsAsync(new OperationCanceledException());
        DiagnosticReports(isHealthy: false);

        var result = await CreateService().LoginAsync("admin", "password123", null);

        Assert.Equal(ApiErrorCode.DsmUnreachable, result.ErrorCode);
    }

    [Fact]
    public async Task IsAuthenticatedAsync_WhenDsmNeverAnswers_FailsClosedInTimeToSaySo()
    {
        // Arrange — the check behind every navigation must not wait out the HTTP client's 100 s, past the browser's wait
        _time = new ExpiredTimeProvider();
        _dsmSession.SetupGet(s => s.HasSession).Returns(true);
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>()))
            .Returns(async (CancellationToken token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return true;
            });
        DiagnosticReports(isHealthy: false);

        // Act — WaitAsync turns a check that never gives up into a failure, not a hang
        var result = await CreateService().IsAuthenticatedAsync().WaitAsync(TimeSpan.FromSeconds(5));

        // Assert — refused; kept, as DSM never said the session was dead; and the report the login page reads refreshed
        Assert.False(result.Value);
        _dsmSession.Verify(s => s.Disconnect(), Times.Never);
        _diagnostic.Verify(d => d.RecheckAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task IsAuthenticatedAsync_WhenDsmCannotBeReached_RefusesButKeepsTheSession()
    {
        // Removed on a transport error, the session signed every tab out and left its SID live on DSM with no holder
        _dsmSession.SetupGet(s => s.HasSession).Returns(true);
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("reset"));
        DiagnosticReports(isHealthy: false);

        var result = await CreateService().IsAuthenticatedAsync();

        Assert.True(result.Success);
        Assert.False(result.Value);
        _dsmSession.Verify(s => s.Disconnect(), Times.Never);
    }

    [Fact]
    public async Task IsAuthenticatedAsync_CancelledByTheCaller_PropagatesWithoutADiagnostic()
    {
        _dsmSession.SetupGet(s => s.HasSession).Returns(true);
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>()))
            .Returns(async (CancellationToken token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return true;
            });

        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateService().IsAuthenticatedAsync(cancellation.Token));
        _diagnostic.Verify(d => d.RecheckAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    #endregion

    #region LoginAsync

    [Fact]
    public async Task LoginAsync_ReturnsSuccess_WithValidCredentials()
    {
        // Arrange
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<string>.CreateSuccess("ticket"));

        var service = CreateService();

        // Act
        var result = await service.LoginAsync("admin", "password123", null);

        // Assert
        Assert.True(result.Success);
        Assert.Equal("ticket", result.Value);
        _dsmSession.Verify(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task LoginAsync_RejectsEmptyCredentials_WithoutContactingDsm()
    {
        // Arrange — the service itself must refuse what the shared validator rejects, before any DSM call.
        var service = CreateService();

        // Act
        var result = await service.LoginAsync(String.Empty, String.Empty, null);

        // Assert
        Assert.False(result.Success);
        Assert.False(String.IsNullOrWhiteSpace(result.Message));
        _dsmSession.Verify(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(ApiErrorCode.Unauthorized, "admin", "wrongpassword", LK.Error.AuthenticationFailed)]
    // Valid credentials without administrator rights get a distinct message, not the generic failure
    [InlineData(ApiErrorCode.Forbidden, "guest", "password123", LK.Error.AdministratorRequired)]
    public async Task LoginAsync_WhenDsmRefuses_SaysWhy(ApiErrorCode errorCode, string login, string password, string messageKey)
    {
        // Arrange
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<string>.CreateFailure(null, errorCode));

        var service = CreateService();

        // Act
        var result = await service.LoginAsync(login, password, null);

        // Assert
        Assert.False(result.Success);
        Assert.Equal(_localizer[messageKey], result.Message);
    }

    [Fact]
    public async Task LoginAsync_PassesOtpCode_WhenProvided()
    {
        // Arrange
        var capturedCredentials = default(LoginCredentials);
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
            .Returns((LoginCredentials credentials, CancellationToken ct) =>
            {
                capturedCredentials = credentials;
                return Task.FromResult(ApiResult<string>.CreateSuccess("ticket"));
            });

        var service = CreateService();

        // Act
        await service.LoginAsync("admin", "password", "123456");

        // Assert
        Assert.NotNull(capturedCredentials);
        Assert.Equal("admin", capturedCredentials!.Login);
        Assert.Equal("password", capturedCredentials.Password);
        Assert.Equal("123456", capturedCredentials.OtpCode);
    }

    [Fact]
    public async Task LoginAsync_RefusesTheSixthAttemptFromOneAddress_WithoutContactingDsm()
    {
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<string>.CreateFailure(null, ApiErrorCode.Unauthorized));
        var service = CreateService();

        for (var i = 0; i < LoginRateLimitPolicy.LoginRateLimitPermitLimit; i++)
        {
            await service.LoginAsync("admin", "wrong", null);
        }

        var result = await service.LoginAsync("admin", "wrong", null);

        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.RateLimitExceeded], result.Message);
        _dsmSession.Verify(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()), Times.Exactly(LoginRateLimitPolicy.LoginRateLimitPermitLimit));
    }

    [Fact]
    public async Task LoginAsync_ThrottledAttempts_AreLoggedOncePerWindow_NotOncePerAttempt()
    {
        // The login page is public: a script looping on its form wrote a line per refused attempt
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult<string>.CreateFailure(null, ApiErrorCode.Unauthorized));
        var logger = new CapturingLogger<AuthenticationService>();
        var service = CreateService(logger);

        for (var i = 0; i < 4 * LoginRateLimitPolicy.LoginRateLimitPermitLimit; i++)
        {
            await service.LoginAsync("admin", "wrong", null);
        }

        Assert.Single(logger.Entries, entry => entry.EventId == 1000009);
    }

    /// <summary>
    /// The hour's permits this client address has left, spent in counting them.
    /// </summary>
    int HourLeft()
    {
        using var hour = LoginRateLimitPolicy.For(_throttles, LoginRateLimitPolicy.Window.LoginHour);
        return Enumerable.Range(0, LoginRateLimitPolicy.LoginHourlyPermitLimit).Count(_ => hour.AttemptAcquire(_sessionContext.ClientAddress).IsAcquired);
    }

    [Fact]
    public async Task LoginAsync_Successes_LeaveTheHourUntouched()
    {
        // An administrator who signs in often must never lock themself out: the hour counts what a guesser spends
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult<string>.CreateSuccess("ticket"));
        var service = CreateService();

        for (var i = 0; i < LoginRateLimitPolicy.LoginRateLimitPermitLimit; i++)
        {
            Assert.True((await service.LoginAsync("admin", "password123", null)).Success);
        }

        Assert.Equal(LoginRateLimitPolicy.LoginHourlyPermitLimit, HourLeft());
    }

    [Fact]
    public async Task LoginAsync_EveryFailure_SpendsOneOfTheHour_ButNotAnAttemptTheMinuteRefuses()
    {
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult<string>.CreateFailure(null, ApiErrorCode.Unauthorized));
        var service = CreateService();

        for (var i = 0; i <= LoginRateLimitPolicy.LoginRateLimitPermitLimit; i++)
        {
            await service.LoginAsync("admin", "wrong", null);
        }

        Assert.Equal(LoginRateLimitPolicy.LoginHourlyPermitLimit - LoginRateLimitPolicy.LoginRateLimitPermitLimit, HourLeft());
    }

    [Fact]
    public async Task LoginAsync_ATransportFailure_SpendsOneOfTheHour()
    {
        // Else a guesser whom DSM refuses slower than it accepts would read every timeout as a free wrong password
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>())).ThrowsAsync(new OperationCanceledException());
        DiagnosticReports(isHealthy: false);

        await CreateService().LoginAsync("admin", "password123", null);

        Assert.Equal(LoginRateLimitPolicy.LoginHourlyPermitLimit - 1, HourLeft());
    }

    [Fact]
    public async Task LoginAsync_OnceTheHourIsSpent_SaysTheBlockLastsUpToAnHour_WithoutContactingDsm()
    {
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<string>.CreateFailure(null, ApiErrorCode.Unauthorized));
        using var hour = LoginRateLimitPolicy.For(_throttles, LoginRateLimitPolicy.Window.LoginHour);

        for (var i = 0; i < LoginRateLimitPolicy.LoginHourlyPermitLimit; i++)
        {
            hour.AttemptAcquire(_sessionContext.ClientAddress);
        }

        var result = await CreateService().LoginAsync("admin", "wrong", null);

        // Not the minute's "wait a minute": the block lasts until the hour's window ends
        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.LoginBlockedForTheHour], result.Message);
        _dsmSession.Verify(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    #endregion

    #region LoginAsync — What the Log Keeps

    [Theory]
    [InlineData("validation")]
    [InlineData("refused")]
    [InlineData("transport")]
    public async Task LoginAsync_AFailedLogin_LogsTheClientAddress_NeverWhatWasTypedAsTheAccount(string failure)
    {
        // Arrange — a password typed into the account field must not reach a log archive that may be shared
        const string typed = "pa55word-typed-as-account";
        const string clientAddress = "203.0.113.7";
        var logger = new CapturingLogger<AuthenticationService>();
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse(clientAddress);
        _sessionContext.Capture(http);

        if (failure == "refused")
        {
            _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(ApiResult<string>.CreateFailure(null, ApiErrorCode.Unauthorized));
        }
        else if (failure == "transport")
        {
            _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new HttpRequestException("reset"));
            DiagnosticReports(isHealthy: true);
        }

        // Act
        var result = await CreateService(logger).LoginAsync(typed, failure == "validation" ? String.Empty : "password123", null);

        // Assert
        Assert.False(result.Success);
        Assert.DoesNotContain(logger.Messages, message => message.Contains(typed, StringComparison.Ordinal));
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains(clientAddress, StringComparison.Ordinal));
    }

    #endregion

    #region LogoutAsync

    [Fact]
    public async Task LogoutAsync_ClearsSession()
    {
        // Arrange
        var service = CreateService();

        // Act
        var result = await service.LogoutAsync();

        // Assert — the revoking variant, so the SID is invalidated on the NAS, not only forgotten locally.
        Assert.True(result.Success);
        _dsmSession.Verify(s => s.DisconnectAsync(It.IsAny<CancellationToken>()), Times.Once);
        _dsmSession.Verify(s => s.Disconnect(), Times.Never);
    }

    #endregion

    #region IsAuthenticatedAsync

    [Fact]
    public async Task IsAuthenticatedAsync_DoesNotClearAnything_WhenNoSessionWasEverEstablished()
    {
        // Arrange — an anonymous visitor on the login page: nothing to report as invalid, no session to clear.
        _dsmSession.SetupGet(s => s.HasSession).Returns(false);
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var service = CreateService();

        // Act
        var result = await service.IsAuthenticatedAsync();

        // Assert
        Assert.True(result.Success);
        Assert.False(result.Value);
        _dsmSession.Verify(s => s.Disconnect(), Times.Never);
    }

    [Fact]
    public async Task IsAuthenticatedAsync_ReturnsTrue_WhenSessionValid()
    {
        // Arrange
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var service = CreateService();

        // Act
        var result = await service.IsAuthenticatedAsync();

        // Assert
        Assert.True(result.Success);
        Assert.True(result.Value);
        _dsmSession.Verify(s => s.Disconnect(), Times.Never);
    }

    [Fact]
    public async Task IsAuthenticatedAsync_ReturnsFalse_WhenSessionInvalid()
    {
        // Arrange — the genuine case: a session existed and DSM no longer accepts it. An anonymous caller is never
        // cleared nor warned about.
        _dsmSession.SetupGet(s => s.HasSession).Returns(true);
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // Act
        var result = await service.IsAuthenticatedAsync();

        // Assert
        Assert.True(result.Success);
        Assert.False(result.Value);
        Assert.Equal(_localizer[LK.Error.SessionExpired], result.Message);
        _dsmSession.Verify(s => s.Disconnect(), Times.Once);
    }

    #endregion
}

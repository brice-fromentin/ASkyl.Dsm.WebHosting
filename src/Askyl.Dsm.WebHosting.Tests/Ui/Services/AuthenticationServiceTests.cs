using System.Net;
using System.Threading.RateLimiting;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Authentication;
using Askyl.Dsm.WebHosting.Data.Domain.Diagnostics;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Globalization.Validators;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

public sealed class AuthenticationServiceTests : IDisposable
{
    readonly Mock<IDsmSession> _dsmSession;
    readonly Mock<ILogger<ILogAuthenticationService>> _logger;
    readonly Mock<ILocalizer> _localizer;
    readonly Mock<IDsmConnectionDiagnosticService> _diagnostic = new();
    readonly PartitionedRateLimiter<string> _loginLimiter = LoginRateLimitPolicy.CreateLimiter();
    SessionContext _sessionContext = new();
    TimeProvider _time = TimeProvider.System;

    public AuthenticationServiceTests()
    {
        _dsmSession = new Mock<IDsmSession>();
        _logger = new Mock<ILogger<ILogAuthenticationService>>();
        _localizer = new Mock<ILocalizer>();
        _localizer.Setup(l => l[LK.Error.AuthenticationFailed]).Returns("Authentication failed");
        _localizer.Setup(l => l[LK.Error.AdministratorRequired]).Returns("Administrators only");
        _localizer.Setup(l => l[LK.Success.LogoutSuccessful]).Returns("Logout successful");
        _localizer.Setup(l => l[LK.Error.SessionExpired]).Returns("Session expired");
        _localizer.Setup(l => l[LK.Diagnostic.DsmUnreachable]).Returns("DSM cannot be reached");
    }

    // A partitioned limiter keeps an idle-sweep timer until disposed
    public void Dispose() => _loginLimiter.Dispose();

    AuthenticationService CreateService(ILogger<ILogAuthenticationService>? logger = null)
        => new(_dsmSession.Object, _diagnostic.Object, new LoginCredentialsValidator(), _sessionContext, _loginLimiter, _time, logger ?? _logger.Object, _localizer.Object);

    #region LoginAsync — DSM Unreachable

    void DiagnosticReports(bool isHealthy)
        => _diagnostic.Setup(d => d.RecheckAsync(It.IsAny<CancellationToken>()))
                      .ReturnsAsync(DsmConnectionReportResult.CreateSuccess(new DsmConnectionReport(isHealthy, DateTimeOffset.UtcNow, 0, [])));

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
        Assert.Equal("Authentication failed", result.Message);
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
                return Task.FromException<SessionTicketResult>(new OperationCanceledException(cancellation.Token));
            });

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(() => CreateService().LoginAsync("admin", "password123", null, cancellation.Token));
        _diagnostic.Verify(d => d.RecheckAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task LoginAsync_WhenDsmNeverAnswers_GivesUpInTimeToSaySo()
    {
        // Arrange — a hung DSM must not hold the login past the browser's own wait, or the diagnostic never shows
        _time = new ExpiredTimeProvider();
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
            .Returns(async (LoginCredentials _, CancellationToken token) =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return SessionTicketResult.CreateSuccess("ticket");
            });
        DiagnosticReports(isHealthy: false);

        // Act — WaitAsync turns a login that never gives up into a failure, not a hang
        var result = await CreateService().LoginAsync("admin", "password123", null).WaitAsync(TimeSpan.FromSeconds(5));

        // Assert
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

        // Assert — refused; cleared, so the login page's own check answers at once; and the report it reads refreshed
        Assert.False(result.Value);
        _dsmSession.Verify(s => s.Disconnect(), Times.Once);
        _diagnostic.Verify(d => d.RecheckAsync(It.IsAny<CancellationToken>()), Times.Once);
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

    [Fact]
    public void LoginBudget_AndAFullDiagnostic_FitInsideTheBrowsersWait()
    {
        var diagnostic = Enum.GetValues<DsmConnectionCheck>().Length * ApplicationConstants.DsmDiagnosticStepTimeoutSeconds;

        Assert.True(ApplicationConstants.DsmLoginTimeoutSeconds + diagnostic < ApplicationConstants.HttpClientTimeoutSeconds);
    }

    /// <summary>
    /// Starts every timer already due: the login's DSM budget is spent before the call begins.
    /// </summary>
    sealed class ExpiredTimeProvider : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => TimeProvider.System.CreateTimer(callback, state, TimeSpan.Zero, period);
    }

    #endregion

    #region LoginAsync

    [Fact]
    public async Task LoginAsync_ReturnsSuccess_WithValidCredentials()
    {
        // Arrange
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SessionTicketResult.CreateSuccess("ticket"));

        var service = CreateService();

        // Act
        var result = await service.LoginAsync("admin", "password123", null);

        // Assert
        Assert.True(result.Success);
        Assert.True(result.IsAuthenticated);
        Assert.Equal("ticket", result.SessionTicket);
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

    [Fact]
    public async Task LoginAsync_ReturnsFailure_WithInvalidCredentials()
    {
        // Arrange
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SessionTicketResult.CreateFailure(ApiErrorCode.Unauthorized));

        var service = CreateService();

        // Act
        var result = await service.LoginAsync("admin", "wrongpassword", null);

        // Assert
        Assert.False(result.Success);
        Assert.False(result.IsAuthenticated);
        Assert.Equal("Authentication failed", result.Message);
    }

    [Fact]
    public async Task LoginAsync_ReturnsAdministratorMessage_WhenUserIsNotAdministrator()
    {
        // Arrange — valid credentials without administrator rights get a distinct message, not the generic failure.
        _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SessionTicketResult.CreateFailure(ApiErrorCode.Forbidden));

        var service = CreateService();

        // Act
        var result = await service.LoginAsync("guest", "password123", null);

        // Assert
        Assert.False(result.Success);
        Assert.False(result.IsAuthenticated);
        Assert.Equal("Administrators only", result.Message);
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
                return Task.FromResult(SessionTicketResult.CreateSuccess("ticket"));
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
            .ReturnsAsync(SessionTicketResult.CreateFailure(ApiErrorCode.Unauthorized));
        var service = CreateService();

        for (var i = 0; i < ApplicationConstants.LoginRateLimitPermitLimit; i++)
        {
            await service.LoginAsync("admin", "wrong", null);
        }

        var result = await service.LoginAsync("admin", "wrong", null);

        Assert.False(result.Success);
        _dsmSession.Verify(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()), Times.Exactly(ApplicationConstants.LoginRateLimitPermitLimit));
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
        var logger = new CapturingLogger<ILogAuthenticationService>();
        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse(clientAddress);
        _sessionContext.Capture(http);

        if (failure == "refused")
        {
            _dsmSession.Setup(s => s.ConnectAsync(It.IsAny<LoginCredentials>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(SessionTicketResult.CreateFailure(ApiErrorCode.Unauthorized));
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
    public async Task IsAuthenticatedAsync_ClearsTheSession_WhenAnEstablishedOneIsRejected()
    {
        // Arrange — the genuine case: a session existed and DSM no longer accepts it.
        _dsmSession.SetupGet(s => s.HasSession).Returns(true);
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var service = CreateService();

        // Act
        var result = await service.IsAuthenticatedAsync();

        // Assert
        Assert.False(result.Value);
        _dsmSession.Verify(s => s.Disconnect(), Times.Once);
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
        // Arrange — a session existed: an anonymous caller is never cleared nor warned about.
        _dsmSession.SetupGet(s => s.HasSession).Returns(true);
        _dsmSession.Setup(s => s.ValidateSessionAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService();

        // Act
        var result = await service.IsAuthenticatedAsync();

        // Assert
        Assert.True(result.Success);
        Assert.False(result.Value);
        Assert.Equal("Session expired", result.Message);
        _dsmSession.Verify(s => s.Disconnect(), Times.Once);
    }

    #endregion
}

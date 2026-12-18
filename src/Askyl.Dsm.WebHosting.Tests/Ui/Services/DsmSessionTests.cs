using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Constants.Network;
using Askyl.Dsm.WebHosting.Data.Domain.Authentication;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Auth;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Tools.Network;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

public class DsmSessionTests : IDisposable
{
    // DSM's answers to an invalid or expired SID, and to a non-administrator calling an administrator-only API
    const int AuthenticationFailedCode = -4;
    const int PermissionDeniedCode = 105;

    readonly Mock<HttpMessageHandler> _httpHandler;
    readonly HttpClient _httpClient;
    readonly DsmSettingsService _settingsService;
    readonly Mock<ILogger<DsmApiClient>> _clientLogger;
    readonly Mock<ILogger<DsmSession>> _logger;
    readonly MemoryCache _cache;            // sessions, tickets and validations in one cache, as Program.cs registers it
    readonly SessionStore _store;
    SessionContext _context = new();

    public DsmSessionTests()
    {
        _httpHandler = new Mock<HttpMessageHandler>();
        _httpClient = new HttpClient(_httpHandler.Object) { BaseAddress = new Uri("https://localhost:5001/") };
        _settingsService = FakeDsmSettings.Create();
        _clientLogger = new Mock<ILogger<DsmApiClient>>();
        _logger = new Mock<ILogger<DsmSession>>();

        // One cache shared by every session the fixture builds, mirroring the Singleton registration:
        // a per-instance cache would hide the very defect these tests cover.
        _cache = new MemoryCache(new MemoryCacheOptions());
        _store = new SessionStore(_cache, TimeProvider.System);
    }

    DsmApiClient CreateClient()
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(_httpClient);

        var client = new DsmApiClient(factory.Object, _settingsService, _clientLogger.Object);

        client.ApiInformations.Replace(KnownApis);

        return client;
    }

    static readonly Dictionary<string, ApiInformation> KnownApis = new()
    {
        { ApiConstants.Auth, new ApiInformation { Path = "entry.cgi", MinVersion = 1, MaxVersion = 7 } },
        { ApiConstants.CoreUser, new ApiInformation { Path = "entry.cgi", MinVersion = 1, MaxVersion = 7 } },
        { ApiConstants.CoreUserSettings, new ApiInformation { Path = "entry.cgi", MinVersion = 1, MaxVersion = 7 } },
        { "test", new ApiInformation { Path = "entry.cgi", MinVersion = 1, MaxVersion = 7 } }
    };

    // What DSM answers to SYNO.API.Info, listing the same APIs as the cache the client starts with
    static readonly string HandshakeJson = JsonSerializer.Serialize(new { success = true, data = KnownApis });

    DsmSession CreateSession() => new(CreateClient(), _context, _store, _cache, _logger.Object);

    public void Dispose()
    {
        _httpClient.Dispose();
        _httpHandler.Object.Dispose();
        _cache.Dispose();
    }

    #region ValidateSessionAsync

    [Fact]
    public async Task ValidateSessionAsync_NoSid_ReturnsFalse()
    {
        // Arrange
        var session = CreateSession();

        // Act
        var result = await session.ValidateSessionAsync();

        // Assert
        Assert.False(result);
    }

    [Fact]
    public async Task ValidateSessionAsync_SuccessfulResponse_ReturnsTrue()
    {
        // Arrange
        SeedAuthenticatedSession("admin");

        SetupHttpResponse("{\"success\":true,\"data\":{\"users\":[{\"name\":\"admin\",\"uid\":1024}]}}");

        var session = CreateSession();

        // Act
        var result = await session.ValidateSessionAsync();

        // Assert
        Assert.True(result);
    }

    [Fact]
    public async Task ValidateSessionAsync_PermissionError_ReturnsFalse()
    {
        // Arrange — 105 is "insufficient user privilege", the code a non-administrator gets from SYNO.Core.User.get.
        SeedAuthenticatedSession("guest");

        SetupHttpResponse($"{{\"success\":false,\"error\":{{\"code\":{PermissionDeniedCode}}}}}");

        var session = CreateSession();

        // Act
        var result = await session.ValidateSessionAsync();

        // Assert
        Assert.False(result);
    }

    [Fact]
    public async Task ValidateSessionAsync_NonOkStatusCode_ReturnsFalse()
    {
        // Arrange
        SeedAuthenticatedSession("admin");

        SetupHttpResponse(String.Empty, HttpStatusCode.InternalServerError);

        var session = CreateSession();

        // Act
        var result = await session.ValidateSessionAsync();

        // Assert
        Assert.False(result);
    }

    [Fact]
    public async Task ValidateSessionAsync_ReusesTheCachedResult_AcrossSessionInstances()
    {
        // Arrange — IDsmSession is Scoped, a new instance per request: validity must live in the shared cache.
        SeedAuthenticatedSession("admin");

        SetupHttpResponse("{\"success\":true,\"data\":{\"users\":[{\"name\":\"admin\",\"uid\":1024}]}}");

        // Act — two separate instances, exactly as two consecutive HTTP requests would produce.
        Assert.True(await CreateSession().ValidateSessionAsync());
        Assert.True(await CreateSession().ValidateSessionAsync());

        // Assert — the second must be served from cache, costing no DSM round trip.
        VerifyHttpCallCount(Times.Once());
    }

    [Fact]
    public async Task ValidateSessionAsync_CallsDsmAgain_AfterTheSessionIsDisconnected()
    {
        // Arrange — a signed-out SID must not keep passing validation until the TTL lapses.
        SeedAuthenticatedSession("admin");

        SetupHttpResponse("{\"success\":true,\"data\":{\"users\":[{\"name\":\"admin\",\"uid\":1024}]}}");

        Assert.True(await CreateSession().ValidateSessionAsync());

        // Act — disconnect evicts, then the same SID comes back.
        CreateSession().Disconnect();

        SeedAuthenticatedSession("admin");

        Assert.True(await CreateSession().ValidateSessionAsync());

        // Assert
        VerifyHttpCallCount(Times.Exactly(2));
    }

    #endregion

    #region ConnectAsync

    [Fact]
    public async Task ConnectAsync_NonAdministrator_ReturnsForbidden_AndIssuesNoTicket()
    {
        // Arrange — any DSM user can log in; a permission error from the admin-only SYNO.Core.User.get must reject it.
        // Read during the call: DsmApiClient disposes each request, its body with it, once DSM has answered
        List<(string Body, string? Cookie)> sent = [];
        Queue<string> answers = new([
            "{\"success\":true,\"data\":{\"sid\":\"test-sid\"}}",
            $"{{\"success\":false,\"error\":{{\"code\":{PermissionDeniedCode}}}}}",
            "{\"success\":true}"]);

        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((request, _) => sent.Add((
                request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? String.Empty,
                request.Headers.TryGetValues(NetworkConstants.CookieHeader, out var values) ? String.Join("; ", values) : null)))
            .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answers.Dequeue()) });

        AnswerTheHandshake();

        var session = CreateSession();

        // Act
        var result = await session.ConnectAsync(new LoginCredentials("guest", "password", null));

        // Assert — refused, and the SID DSM issued is revoked rather than left usable on the NAS
        Assert.False(result.Success);
        Assert.Equal(ApiErrorCode.Forbidden, result.ErrorCode);
        Assert.Null(result.Value);
        Assert.Contains(sent, request => request.Body.Contains($"method={new AuthLogoutParameters().Method}", StringComparison.Ordinal)
            && request.Cookie == NetworkConstants.SessionCookiePrefix + "test-sid");
    }

    [Fact]
    public async Task ConnectAsync_WhenSomethingElseNowHoldsDsmsPort_NeverSendsThePassword()
    {
        // The handshake was cached by an earlier login; since then DSM's port went to another service, here a web page
        List<string> sentBodies = [];
        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>((request, _) => sentBodies.Add(request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? String.Empty))
            .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html></html>") });

        await Assert.ThrowsAnyAsync<Exception>(() => CreateSession().ConnectAsync(new LoginCredentials("admin", "s3cret", null)));

        Assert.NotEmpty(sentBodies);
        Assert.DoesNotContain(sentBodies, body => body.Contains("s3cret", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("VGhpcy1pcy1hLWRldmljZS10b2tlbi1mcm9tLURTTQ", "did=VGhpcy1pcy1hLWRldmljZS10b2tlbi1mcm9tLURTTQ")]
    [InlineData("forged; id=stolen", null)]
    [InlineData(null, null)]
    public async Task ConnectAsync_PresentsTheBrowsersDeviceToken_AndOnlyAWellFormedOne(string? presented, string? expectedCookie)
    {
        // Arrange — DSM's Account Protection trusts a client by the did it gave it: without one, every browser is the same
        // unknown client, which five wrong passwords lock out of the account (measured). Forwarded as written, a forged
        // value would add cookies of its own to the request
        SetupHttpResponse($"{{\"success\":false,\"error\":{{\"code\":{AuthenticationFailedCode}}}}}");

        _context = ContextFor(null, presented);

        // Act
        await CreateSession().ConnectAsync(new LoginCredentials("admin", "password", null));

        // Assert — the login request, the one carrying the password
        var login = SentRequests().Single(request => request.Content is not null && !request.RequestUri!.AbsolutePath.Contains($"/{DsmApiClient.Handshake}/", StringComparison.Ordinal));
        var cookies = login.Headers.TryGetValues(NetworkConstants.CookieHeader, out var values) ? String.Join("; ", values) : null;

        Assert.Equal(expectedCookie, cookies);
    }

    [Fact]
    public async Task ConnectAsync_ReturnsTheDeviceTokenDsmGives_WithTheTicket()
    {
        // Arrange
        SetupHttpResponses(
            "{\"success\":true,\"data\":{\"sid\":\"test-sid\",\"did\":\"device-token-from-dsm\"}}",
            "{\"success\":true,\"data\":{\"users\":[{\"name\":\"admin\",\"uid\":1024}]}}",
            "{\"success\":true,\"data\":{\"personal\":{}}}");

        // Act
        var result = await CreateSession().ConnectAsync(new LoginCredentials("admin", "password", null));

        // Assert — the endpoint that redeems the ticket sets it as a cookie
        Assert.True(result.Success);
        Assert.Equal("device-token-from-dsm", _store.Redeem(result.Value)!.DeviceToken);
    }

    [Fact]
    public async Task ConnectAsync_InvalidCredentials_ReturnsUnauthorized()
    {
        // Arrange — DSM rejects the login itself: distinct from the non-administrator case, which the UI words differently.
        SetupHttpResponse($"{{\"success\":false,\"error\":{{\"code\":{AuthenticationFailedCode}}}}}");

        var session = CreateSession();

        // Act
        var result = await session.ConnectAsync(new LoginCredentials("admin", "wrong", null));

        // Assert
        Assert.False(result.Success);
        Assert.Equal(ApiErrorCode.Unauthorized, result.ErrorCode);
    }

    [Fact]
    public async Task ConnectAsync_Administrator_IssuesATicketThatOpensTheSession()
    {
        // Arrange
        SetupHttpResponses(
            "{\"success\":true,\"data\":{\"sid\":\"test-sid\"}}",
            "{\"success\":true,\"data\":{\"users\":[{\"name\":\"admin\",\"uid\":1024}]}}",
            "{\"success\":true,\"data\":{\"personal\":{}}}");

        var session = CreateSession();

        // Act
        var result = await session.ConnectAsync(new LoginCredentials("admin", "password", null));

        // Assert
        Assert.True(result.Success);
        var sessionId = _store.Redeem(result.Value)!.SessionId;
        Assert.Equal(("test-sid", "admin"), (_store.Find(sessionId)!.Sid, _store.Find(sessionId)!.Username));
    }

    #endregion

    #region DisconnectAsync

    [Fact]
    public async Task DisconnectAsync_CallsDsmLogout_AndClearsSessionState()
    {
        // Arrange
        SeedAuthenticatedSession("admin");

        var requestBody = CaptureRequestBody("{\"success\":true}");
        var session = CreateSession();

        // Act
        await session.DisconnectAsync();

        // Assert — the SID must actually be revoked on the NAS, not merely forgotten here.
        Assert.NotNull(requestBody.Value);
        Assert.Contains($"method={new AuthLogoutParameters().Method}", requestBody.Value);
        Assert.Contains($"api={ApiConstants.Auth}", requestBody.Value);
        Assert.False(CreateSession().HasSession);
    }

    [Fact]
    public async Task DisconnectAsync_MarksTheCircuitSignedOut()
    {
        SeedAuthenticatedSession("admin");
        CaptureRequestBody("{\"success\":true}");

        await CreateSession().DisconnectAsync();

        Assert.True(_context.SignedOut);
    }

    [Fact]
    public void Disconnect_LeavesTheCircuitNotSignedOut()
    {
        // A dead session is no sign-out: the gate must keep refusing what follows, loudly
        SeedAuthenticatedSession("admin");

        CreateSession().Disconnect();

        Assert.False(_context.SignedOut);
    }

    [Fact]
    public async Task DisconnectAsync_StillClearsSessionState_WhenDsmRefusesTheLogout()
    {
        // Arrange — an unreachable or unhappy NAS must never leave the user stuck signed in.
        SeedAuthenticatedSession("admin");

        SetupHttpResponse(String.Empty, HttpStatusCode.InternalServerError);

        var session = CreateSession();

        // Act
        await session.DisconnectAsync();

        // Assert
        Assert.False(CreateSession().HasSession);
    }

    [Fact]
    public async Task DisconnectAsync_SkipsTheLogoutCall_WhenNoSessionExists()
    {
        // Arrange — nothing to revoke, so no pointless round trip to the NAS.
        var requestBody = CaptureRequestBody("{\"success\":true}");
        var session = CreateSession();

        // Act
        await session.DisconnectAsync();

        // Assert
        Assert.Null(requestBody.Value);
    }

    #endregion

    #region Disconnect

    [Fact]
    public void Disconnect_ClearsSessionState()
    {
        // Arrange
        SeedAuthenticatedSession("admin");

        var session = CreateSession();

        // Act
        session.Disconnect();

        // Assert
        Assert.False(CreateSession().HasSession);
    }

    [Fact]
    public async Task Disconnect_EndsTheSession_ForEveryTabHoldingIt()
    {
        SeedAuthenticatedSession("admin");
        var otherTab = ContextFor(_context.SessionId, null);

        CreateSession().Disconnect();

        Assert.False(new DsmSession(CreateClient(), otherTab, _store, _cache, _logger.Object).HasSession);
        Assert.False(await new DsmSession(CreateClient(), otherTab, _store, _cache, _logger.Object).ValidateSessionAsync());
    }

    #endregion

    #region ExecuteAsync

    [Fact]
    public async Task ExecuteAsync_DelegatesToClientWithSid()
    {
        // Arrange
        SeedAuthenticatedSession("admin");

        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"success\":true}")
            });

        var session = CreateSession();

        // Act
        var result = await session.ExecuteAsync<TestResponse>(CreateTestParameters());

        // Assert
        Assert.NotNull(result);
        Assert.True(result.Success);
    }

    #endregion

    #region Test Helpers

    TestParameters CreateTestParameters()
    {
        return new TestParameters();
    }

    /// <summary>
    /// Leaves the store as a completed login does, with this scope presenting the session's identifier.
    /// </summary>
    /// <param name="username">DSM user the session belongs to.</param>
    void SeedAuthenticatedSession(string username)
        => _context = ContextFor(_store.Redeem(_store.IssueTicket(new("test-sid", username, null, null, null), null))!.SessionId, null);

    /// <summary>
    /// A scope captured from a browser presenting these cookies, or none.
    /// </summary>
    static SessionContext ContextFor(string? sessionId, string? deviceToken)
    {
        var http = new DefaultHttpContext();
        List<string> cookies = [];

        if (sessionId is not null)
        {
            cookies.Add($"{ApplicationConstants.SessionCookieName}={sessionId}");
        }

        if (deviceToken is not null)
        {
            cookies.Add($"{ApplicationConstants.DeviceTokenCookieName}={Uri.EscapeDataString(deviceToken)}");
        }

        if (cookies.Count > 0)
        {
            http.Request.Headers.Cookie = String.Join("; ", cookies);
        }

        var context = new SessionContext();
        context.Capture(http);
        return context;
    }

    void SetupHttpResponse(string json, HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(json)
            });

        AnswerTheHandshake();
    }

    /// <summary>
    /// Answers SYNO.API.Info as DSM does, whatever the other setups queue: a login confirms DSM first. Set up
    /// last, since Moq takes the most recent matching setup.
    /// </summary>
    void AnswerTheHandshake()
    {
        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.Is<HttpRequestMessage>(request => request.RequestUri!.AbsolutePath.Contains($"/{DsmApiClient.Handshake}/", StringComparison.Ordinal)),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(HandshakeJson) });
    }

    /// <summary>
    /// The requests that reached DSM, in order.
    /// </summary>
    List<HttpRequestMessage> SentRequests()
        => [.. _httpHandler.Invocations.Where(call => call.Method.Name == "SendAsync").Select(call => call.Arguments[0]).OfType<HttpRequestMessage>()];

    /// <summary>
    /// Asserts how many HTTP calls reached the handler, which is how cache hits are observed.
    /// </summary>
    /// <param name="times">Expected number of calls.</param>
    void VerifyHttpCallCount(Times times)
    {
        _httpHandler.Protected().Verify(
            "SendAsync",
            times,
            ItExpr.IsAny<HttpRequestMessage>(),
            ItExpr.IsAny<CancellationToken>());
    }

    /// <summary>
    /// Records the body of the next outgoing request so a test can assert what was actually sent.
    /// Read inside the callback because the request is disposed once the call returns.
    /// </summary>
    /// <param name="json">Body to reply with.</param>
    /// <returns>A holder whose Value is null until a request is made.</returns>
    StrongBox<string?> CaptureRequestBody(string json)
    {
        var captured = new StrongBox<string?>(null);

        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Callback<HttpRequestMessage, CancellationToken>(
                (request, _) => captured.Value = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult())
            .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json)
            });

        AnswerTheHandshake();

        return captured;
    }

    /// <summary>
    /// Queues one JSON body per successive HTTP call, in order.
    /// </summary>
    void SetupHttpResponses(params string[] jsonBodies)
    {
        var sequence = _httpHandler.Protected()
            .SetupSequence<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>());

        foreach (var json in jsonBodies)
        {
            sequence = sequence.ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json)
            });
        }

        AnswerTheHandshake();
    }

    sealed class TestParameters : IApiParameters
    {
        public string Name => "test";
        public int Version => 1;
        public string Method => "test";
        public SerializationFormats SerializationFormat => SerializationFormats.Form;

        public string BuildUrl(string server, int port, string path) => $"https://{server}:{port}/webapi/{path}/test";

        public StringContent ToForm() => new("test");
        public StringContent ToJson() => new("{}");
    }

    sealed class TestResponse : IApiResponse
    {
        [System.Text.Json.Serialization.JsonPropertyName("success")]
        public bool Success { get; set; }
        public ApiError? Error => null;
    }

    #endregion
}

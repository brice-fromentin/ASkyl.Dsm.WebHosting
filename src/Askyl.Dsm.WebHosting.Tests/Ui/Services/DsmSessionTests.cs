using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Constants.Network;
using Askyl.Dsm.WebHosting.Data.Domain.Authentication;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Tools.Network;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using Moq;
using Moq.Protected;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

public class DsmSessionTests : IDisposable
{
    readonly Mock<HttpMessageHandler> _httpHandler;
    readonly HttpClient _httpClient;
    readonly DsmSettingsService _settingsService;
    readonly Mock<ILogger<ILogDsmApiClient>> _clientLogger;
    readonly FakeSession _session;
    readonly Mock<IHttpContextAccessor> _httpContextAccessor;
    readonly Mock<ILogger<ILogDsmSession>> _logger;
    readonly MemoryCache _validationCache;
    DefaultHttpContext _request;

    public DsmSessionTests()
    {
        _httpHandler = new Mock<HttpMessageHandler>();
        _httpClient = new HttpClient(_httpHandler.Object) { BaseAddress = new Uri("https://localhost:5001/") };
        _settingsService = FakeDsmSettings.Create();
        _clientLogger = new Mock<ILogger<ILogDsmApiClient>>();
        _session = new FakeSession();
        _request = new DefaultHttpContext { Session = _session };
        _httpContextAccessor = new Mock<IHttpContextAccessor>();
        _httpContextAccessor.Setup(h => h.HttpContext).Returns(() => _request);
        _logger = new Mock<ILogger<ILogDsmSession>>();

        // One cache shared by every session the fixture builds, mirroring the Singleton registration:
        // a per-instance cache would hide the very defect these tests cover.
        _validationCache = new MemoryCache(new MemoryCacheOptions());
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

    DsmSession CreateSession()
    {
        return new DsmSession(CreateClient(), _httpContextAccessor.Object, _validationCache, _logger.Object);
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _httpHandler.Object.Dispose();
        _validationCache.Dispose();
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
    public async Task ValidateSessionAsync_NoUsername_ReturnsFalse()
    {
        // Arrange
        _session.Set(ApplicationConstants.DsmSessionKey, "test-sid");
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

        SetupHttpResponse($"{{\"success\":false,\"error\":{{\"code\":{DsmConstants.ErrorCodePermissionDenied}}}}}");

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

    [Theory]
    [InlineData(null)]
    [InlineData("forged-binding")]
    public async Task ValidateSessionAsync_RejectsAFixatedSession_EvenWhileItsSidIsCached(string? attackerBinding)
    {
        // Arrange — the victim signs in on a session key the attacker planted, so both browsers present the
        // same session cookie and only the binding cookie tells them apart. The login primes the cache.
        SetupHttpResponses(
            "{\"success\":true,\"data\":{\"sid\":\"test-sid\"}}",
            "{\"success\":true,\"data\":{\"users\":[{\"name\":\"admin\",\"uid\":1024}]}}",
            "{\"success\":true,\"data\":{\"personal\":{}}}");

        Assert.True((await CreateSession().ConnectAsync(new LoginCredentials("admin", "password", null))).Success);

        StartRequest(IssuedBindingCookie()?.Value.ToString());
        Assert.True(await CreateSession().ValidateSessionAsync());

        // Act — the attacker's next request, on the very same session.
        StartRequest(attackerBinding);
        var result = await CreateSession().ValidateSessionAsync();

        // Assert
        Assert.False(result);
    }

    #endregion

    #region ConnectAsync

    [Fact]
    public async Task ConnectAsync_NonAdministrator_ReturnsForbiddenAndClearsSession()
    {
        // Arrange — any DSM user can log in; a permission error from the admin-only SYNO.Core.User.get must reject it.
        SetupHttpResponses(
            "{\"success\":true,\"data\":{\"sid\":\"test-sid\"}}",
            $"{{\"success\":false,\"error\":{{\"code\":{DsmConstants.ErrorCodePermissionDenied}}}}}");

        var session = CreateSession();

        // Act
        var result = await session.ConnectAsync(new LoginCredentials("guest", "password", null));

        // Assert
        Assert.False(result.Success);
        Assert.Equal(ApiErrorCode.Forbidden, result.ErrorCode);
        Assert.Null(_session.Get(ApplicationConstants.DsmSessionKey));
        Assert.Null(_session.Get(ApplicationConstants.DsmUsernameKey));
        Assert.Null(_session.Get(ApplicationConstants.SessionBindingKey));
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
    [InlineData("forged; _SSID=stolen", null)]
    [InlineData(null, null)]
    public async Task ConnectAsync_PresentsTheBrowsersDeviceToken_AndOnlyAWellFormedOne(string? presented, string? expectedCookie)
    {
        // Arrange — DSM's Account Protection trusts a client by the did it gave it: without one, every browser is the same
        // unknown client, which five wrong passwords lock out of the account (measured). Forwarded as written, a forged
        // value would add cookies of its own to the request
        SetupHttpResponse($"{{\"success\":false,\"error\":{{\"code\":{DsmConstants.ErrorCodeAuthenticationFailed}}}}}");

        if (presented is not null)
        {
            _request.Request.Headers.Cookie = $"{ApplicationConstants.DeviceTokenCookieName}={Uri.EscapeDataString(presented)}";
        }

        // Act
        await CreateSession().ConnectAsync(new LoginCredentials("admin", "password", null));

        // Assert — the login request, the one carrying the password
        var login = SentRequests().Single(request => request.Content is not null && !request.RequestUri!.AbsolutePath.Contains($"/{ApiConstants.Handshake}/", StringComparison.Ordinal));
        var cookies = login.Headers.TryGetValues(NetworkConstants.CookieHeader, out var values) ? String.Join("; ", values) : null;

        Assert.Equal(expectedCookie, cookies);
    }

    [Fact]
    public async Task ConnectAsync_KeepsTheDeviceTokenDsmGives_InTheBrowser()
    {
        // Arrange
        SetupHttpResponses(
            "{\"success\":true,\"data\":{\"sid\":\"test-sid\",\"did\":\"device-token-from-dsm\"}}",
            "{\"success\":true,\"data\":{\"users\":[{\"name\":\"admin\",\"uid\":1024}]}}",
            "{\"success\":true,\"data\":{\"personal\":{}}}");

        // Act
        Assert.True((await CreateSession().ConnectAsync(new LoginCredentials("admin", "password", null))).Success);

        // Assert — it outlives the session: DSM keeps trusting the browser after a sign-out
        var cookie = _request.Response.Headers.SetCookie
            .Select(value => SetCookieHeaderValue.Parse(value))
            .Single(cookie => cookie.Name.Equals(ApplicationConstants.DeviceTokenCookieName, StringComparison.Ordinal));

        Assert.Equal("device-token-from-dsm", cookie.Value.ToString());
        Assert.True(cookie.HttpOnly);
        Assert.True(cookie.Secure);
        Assert.Equal(Microsoft.Net.Http.Headers.SameSiteMode.Strict, cookie.SameSite);
        Assert.True(cookie.Expires > DateTimeOffset.UtcNow.AddDays(30));
    }

    [Fact]
    public async Task ConnectAsync_InvalidCredentials_ReturnsUnauthorized()
    {
        // Arrange — DSM rejects the login itself: distinct from the non-administrator case, which the UI words differently.
        SetupHttpResponse($"{{\"success\":false,\"error\":{{\"code\":{DsmConstants.ErrorCodeAuthenticationFailed}}}}}");

        var session = CreateSession();

        // Act
        var result = await session.ConnectAsync(new LoginCredentials("admin", "wrong", null));

        // Assert
        Assert.False(result.Success);
        Assert.Equal(ApiErrorCode.Unauthorized, result.ErrorCode);
    }

    [Fact]
    public async Task ConnectAsync_Administrator_ReturnsSuccessAndPersistsSession()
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
        Assert.Equal("test-sid", _session.Get(ApplicationConstants.DsmSessionKey));
        Assert.Equal("admin", _session.Get(ApplicationConstants.DsmUsernameKey));
    }

    [Fact]
    public async Task ConnectAsync_Administrator_IssuesABindingCookieMatchingTheSession()
    {
        // Arrange
        SetupHttpResponses(
            "{\"success\":true,\"data\":{\"sid\":\"test-sid\"}}",
            "{\"success\":true,\"data\":{\"users\":[{\"name\":\"admin\",\"uid\":1024}]}}",
            "{\"success\":true,\"data\":{\"personal\":{}}}");

        // Act
        await CreateSession().ConnectAsync(new LoginCredentials("admin", "password", null));

        // Assert — same attributes as the session cookie: script, plain HTTP and cross-site requests never see it.
        var cookie = IssuedBindingCookie();

        Assert.NotNull(cookie);
        Assert.Equal(_session.Get(ApplicationConstants.SessionBindingKey), cookie.Value.ToString());
        Assert.True(cookie.HttpOnly);
        Assert.True(cookie.Secure);
        Assert.Equal(Microsoft.Net.Http.Headers.SameSiteMode.Strict, cookie.SameSite);
    }

    [Fact]
    public async Task ConnectAsync_ReplacesTheBinding_OnEveryLogin()
    {
        // Arrange — rotation is the defence: a binding surviving from an earlier login is known to whoever
        // held the browser at the time.
        _session.Set(ApplicationConstants.SessionBindingKey, "earlier-binding");

        SetupHttpResponses(
            "{\"success\":true,\"data\":{\"sid\":\"test-sid\"}}",
            "{\"success\":true,\"data\":{\"users\":[{\"name\":\"admin\",\"uid\":1024}]}}",
            "{\"success\":true,\"data\":{\"personal\":{}}}");

        // Act
        await CreateSession().ConnectAsync(new LoginCredentials("admin", "password", null));

        // Assert
        Assert.NotEqual("earlier-binding", _session.Get(ApplicationConstants.SessionBindingKey));
    }

    #endregion

    #region DisconnectAsync

    [Fact]
    public async Task DisconnectAsync_CallsDsmLogout_AndClearsSessionState()
    {
        // Arrange
        _session.Set(ApplicationConstants.DsmSessionKey, "test-sid");
        _session.Set(ApplicationConstants.DsmUsernameKey, "admin");

        var requestBody = CaptureRequestBody("{\"success\":true}");
        var session = CreateSession();

        // Act
        await session.DisconnectAsync();

        // Assert — the SID must actually be revoked on the NAS, not merely forgotten here.
        Assert.NotNull(requestBody.Value);
        Assert.Contains($"method={ApiConstants.MethodLogout}", requestBody.Value);
        Assert.Contains($"api={ApiConstants.Auth}", requestBody.Value);
        Assert.Null(_session.Get(ApplicationConstants.DsmSessionKey));
        Assert.Null(_session.Get(ApplicationConstants.DsmUsernameKey));
    }

    [Fact]
    public async Task DisconnectAsync_StillClearsSessionState_WhenDsmRefusesTheLogout()
    {
        // Arrange — an unreachable or unhappy NAS must never leave the user stuck signed in.
        _session.Set(ApplicationConstants.DsmSessionKey, "test-sid");
        _session.Set(ApplicationConstants.DsmUsernameKey, "admin");

        SetupHttpResponse(String.Empty, HttpStatusCode.InternalServerError);

        var session = CreateSession();

        // Act
        await session.DisconnectAsync();

        // Assert
        Assert.Null(_session.Get(ApplicationConstants.DsmSessionKey));
        Assert.Null(_session.Get(ApplicationConstants.DsmUsernameKey));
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
        _session.Set(ApplicationConstants.DsmSessionKey, "test-sid");
        _session.Set(ApplicationConstants.DsmUsernameKey, "admin");

        var session = CreateSession();

        // Act
        session.Disconnect();

        // Assert
        Assert.Null(_session.Get(ApplicationConstants.DsmSessionKey));
        Assert.Null(_session.Get(ApplicationConstants.DsmUsernameKey));
    }

    [Fact]
    public void Disconnect_ClearsTheBinding_AndExpiresItsCookie()
    {
        // Arrange
        SeedAuthenticatedSession("admin");

        // Act
        CreateSession().Disconnect();

        // Assert
        var cookie = IssuedBindingCookie();

        Assert.Null(_session.Get(ApplicationConstants.SessionBindingKey));
        Assert.NotNull(cookie);
        Assert.True(cookie.Expires < DateTimeOffset.UtcNow);
    }

    #endregion

    #region ExecuteAsync

    [Fact]
    public async Task ExecuteAsync_DelegatesToClientWithSid()
    {
        // Arrange
        var sid = "test-session-id";
        _session.Set(ApplicationConstants.DsmSessionKey, sid);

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
    /// Starts the next request on the same session, as a browser holding the same session cookie would.
    /// </summary>
    /// <param name="bindingCookie">Binding cookie the browser presents, or null for none.</param>
    void StartRequest(string? bindingCookie)
    {
        _request = new DefaultHttpContext { Session = _session };

        if (bindingCookie is not null)
        {
            _request.Request.Headers.Cookie = $"{ApplicationConstants.SessionBindingCookieName}={bindingCookie}";
        }
    }

    /// <summary>
    /// Leaves the session as a completed login does, with the current request presenting its binding.
    /// </summary>
    /// <param name="username">DSM user the session belongs to.</param>
    void SeedAuthenticatedSession(string username)
    {
        _session.Set(ApplicationConstants.DsmSessionKey, "test-sid");
        _session.Set(ApplicationConstants.DsmUsernameKey, username);
        _session.Set(ApplicationConstants.SessionBindingKey, "test-binding");

        StartRequest("test-binding");
    }

    /// <summary>
    /// Reads the binding cookie the current response sets.
    /// </summary>
    /// <returns>The cookie, or null when the response sets none.</returns>
    SetCookieHeaderValue? IssuedBindingCookie()
    {
        return _request.Response.Headers.SetCookie
            .Select(value => SetCookieHeaderValue.Parse(value))
            .SingleOrDefault(cookie => cookie.Name.Equals(ApplicationConstants.SessionBindingCookieName, StringComparison.Ordinal));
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
                ItExpr.Is<HttpRequestMessage>(request => request.RequestUri!.AbsolutePath.Contains($"/{ApiConstants.Handshake}/", StringComparison.Ordinal)),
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

    /// <summary>
    /// Fake ISession implementation that doesn't require mocking extension methods.
    /// </summary>
    sealed class FakeSession : ISession
    {
#pragma warning disable IDE0028 // Collection initialization can be simplified
        readonly Dictionary<string, byte[]> _data = new();
#pragma warning restore IDE0028
        readonly byte[] _emptyArray = [];

        public string Id { get; } = "test-session-id";
        public bool IsAvailable => true;

        public Task CommitAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task LoadAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public void Clear() => _data.Clear();

        public IEnumerable<string> Keys => _data.Keys;

        public bool TryGetValue(string key, [MaybeNullWhen(false)] out byte[] value) => _data.TryGetValue(key, out value);
        public void Set(string key, byte[] value) => _data[key] = value;
        public void Remove(string key) => _data.Remove(key);

        // Public helpers for test setup
        public void Set(string key, string value) => _data[key] = System.Text.Encoding.UTF8.GetBytes(value);
        public string? Get(string key) => _data.TryGetValue(key, out var bytes) ? System.Text.Encoding.UTF8.GetString(bytes) : null;
    }
    #endregion
}

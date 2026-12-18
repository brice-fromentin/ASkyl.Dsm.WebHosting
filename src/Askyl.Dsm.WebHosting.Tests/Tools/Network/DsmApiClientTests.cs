using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Constants.Network;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Tools.Network;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Network;

[Trait("Category", "FileSystem")]
public partial class DsmApiClientTests : IDisposable
{
    readonly Mock<HttpMessageHandler> _httpHandler;
    readonly HttpClient _httpClient;
    readonly DsmSettingsService _settingsService;
    readonly Mock<ILogger<ILogDsmApiClient>> _logger;

    public DsmApiClientTests()
    {
        _httpHandler = new Mock<HttpMessageHandler>();
        _httpClient = new HttpClient(_httpHandler.Object) { BaseAddress = new Uri("https://localhost:5001/") };
        _settingsService = FakeDsmSettings.Create();
        _logger = new Mock<ILogger<ILogDsmApiClient>>();
    }

    DsmApiClient CreateClient(ILogger<ILogDsmApiClient>? logger = null)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(_httpClient);

        var client = new DsmApiClient(factory.Object, _settingsService, logger ?? _logger.Object);

        client.ApiInformations.Replace(new Dictionary<string, ApiInformation>
        {
            { ApiConstants.Auth, new ApiInformation { Path = "entry.cgi", MinVersion = 1, MaxVersion = 7 } },
            { "test", new ApiInformation { Path = "entry.cgi", MinVersion = 1, MaxVersion = 7 } }
        });

        return client;
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _httpHandler.Object.Dispose();
    }

    #region Cookie Header

    [Fact]
    public async Task ExecuteAsync_WithSid_AttachesCookieHeader()
    {
        // Arrange
        var receivedRequest = (HttpRequestMessage?)null;
        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage req, CancellationToken _) =>
            {
                receivedRequest = req;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            })
            .Verifiable();

        var client = CreateClient();
        var parameters = new TestFormParameters();

        // Act
        await client.ExecuteAsync<TestResponse>("test-session-id", parameters);

        // Assert
        Assert.NotNull(receivedRequest);
        Assert.True(receivedRequest.Headers.TryGetValues(NetworkConstants.CookieHeader, out var cookies));
        // Written out, not through the constant: the cookie DSM reads, measured; a _SSID cookie alone is refused with 119
        Assert.Contains(cookies, c => c == "id=test-session-id");
    }

    [Fact]
    public async Task ExecuteAsync_WithoutSid_SkipsCookieHeader()
    {
        // Arrange
        var receivedRequest = (HttpRequestMessage?)null;
        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage req, CancellationToken _) =>
            {
                receivedRequest = req;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            })
            .Verifiable();

        var client = CreateClient();
        var parameters = new TestFormParameters();

        // Act
        await client.ExecuteAsync<TestResponse>(null, parameters);

        // Assert
        Assert.NotNull(receivedRequest);
        Assert.False(receivedRequest.Headers.TryGetValues(NetworkConstants.CookieHeader, out _));
    }

    #endregion

    #region Serialization Strategy

    [Fact]
    public async Task ExecuteAsync_FormSerialization_UsesToForm()
    {
        // Arrange
        var receivedContent = String.Empty;
        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage req, CancellationToken _) =>
            {
                receivedContent = req.Content?.ReadAsStringAsync().Result ?? String.Empty;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            })
            .Verifiable();

        var client = CreateClient();
        var parameters = new TestFormParameters();

        // Act
        await client.ExecuteAsync<TestResponse>(null, parameters);

        // Assert
        Assert.NotEmpty(receivedContent);
    }

    [Fact]
    public async Task ExecuteAsync_JsonSerialization_UsesToJson()
    {
        // Arrange
        var receivedContentType = String.Empty;
        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage req, CancellationToken _) =>
            {
                receivedContentType = req.Content?.Headers.ContentType?.MediaType ?? String.Empty;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            })
            .Verifiable();

        var client = CreateClient();
        var parameters = new TestJsonParameters();

        // Act
        await client.ExecuteAsync<TestResponse>(null, parameters);

        // Assert
        Assert.Equal(NetworkConstants.ApplicationJson, receivedContentType);
    }

    #endregion

    #region HTTP Error Handling

    [Fact]
    public async Task ExecuteAsync_HttpError_ReturnsDefault()
    {
        // Arrange
        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.InternalServerError))
            .Verifiable();

        var client = CreateClient();
        var parameters = new TestFormParameters();

        // Act
        var result = await client.ExecuteAsync<TestResponse>(null, parameters);

        // Assert
        Assert.Null(result);
    }

    #endregion

    #region URL Construction

    [Fact]
    public async Task ExecuteAsync_UsesDsmSettingsServiceForUrl()
    {
        // Arrange
        string? receivedUrl = null;
        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage req, CancellationToken _) =>
            {
                receivedUrl = req.RequestUri?.ToString();
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            })
            .Verifiable();

        var client = CreateClient();
        var parameters = new TestFormParameters();

        // Act
        await client.ExecuteAsync<TestResponse>(null, parameters);

        // Assert
        Assert.NotNull(receivedUrl);
        Assert.Contains(_settingsService.Server, receivedUrl);
        Assert.Contains(_settingsService.Port.ToString(), receivedUrl);
    }

    #endregion

    #region ExecuteSimpleAsync

    [Fact]
    public async Task ExecuteSimpleAsync_DelegatesToExecuteAsync()
    {
        // Arrange
        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") })
            .Verifiable();

        var client = CreateClient();
        var parameters = new TestFormParameters();

        // Act
        var result = await client.ExecuteSimpleAsync(null, parameters);

        // Assert
        Assert.NotNull(result);
    }

    #endregion

    #region Concurrency

    [Fact]
    public async Task ExecuteAsync_ConcurrentRequests_NoSharedStateMutation()
    {
        // Arrange
        var requestCount = 0;
        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage req, CancellationToken _) =>
            {
                Interlocked.Increment(ref requestCount);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            })
            .Verifiable();

        var client = CreateClient();
        var parameters = new TestFormParameters();

        // Act — 10 concurrent requests with different SIDs
        var tasks = Enumerable.Range(0, 10)
            .Select(async i => await client.ExecuteAsync<TestResponse>($"sid-{i}", parameters))
            .ToList();

        await Task.WhenAll(tasks);

        // Assert
        Assert.Equal(10, requestCount);
    }

    #endregion

    #region Failure Propagation

    [Fact]
    public async Task ExecuteAsync_WhenDsmRefusesTheCall_LeavesTheSeverityToTheCaller()
    {
        // A wrong password, a non-administrator or an expired session is an expected refusal: the caller reports it
        var recorder = new CapturingLogger<ILogDsmApiClient>();
        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"success":false,"error":{"code":400}}""") });

        var result = await CreateClient(recorder).ExecuteSimpleAsync(null, new TestFormParameters());

        Assert.False(result?.Success);
        Assert.DoesNotContain(recorder.Entries, entry => entry.Level >= LogLevel.Warning);

        // Still in the log, which keeps the application's Debug lines, naming the API that refused
        Assert.Single(recorder.Entries, entry => entry.Level == LogLevel.Debug && entry.Message.Contains("test", StringComparison.Ordinal) && entry.Message.Contains("400", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheSendThrows_SurfacesTheOriginalException()
    {
        // The request timer reports while this exception unwinds: a callback reading the null response would replace
        // the real cause with a NullReferenceException
        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("network down"));

        var client = CreateClient();
        var parameters = new TestFormParameters();

        // Act & Assert
        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => client.ExecuteAsync<TestResponse>("test-session-id", parameters));

        Assert.Equal("network down", exception.Message);
    }

    [Fact]
    public async Task ExecuteAsync_WhenTheHandshakeNeverAnswers_GivesUpWithTheCaller()
    {
        // The first call runs the SYNO.API.Info handshake, which must honour the caller's token, not HttpClient's 100 s
        using var caller = new CancellationTokenSource();

        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns(async (HttpRequestMessage _, CancellationToken token) =>
            {
                caller.Cancel();
                await Task.Delay(Timeout.Infinite, token);
                return new HttpResponseMessage(HttpStatusCode.OK);
            });

        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(_httpClient);

        var client = new DsmApiClient(factory.Object, _settingsService, _logger.Object);

        // Act & Assert — WaitAsync turns a token that never reaches the handshake into a failure, not a hang
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.ExecuteAsync<TestResponse>(null, new TestFormParameters(), caller.Token).WaitAsync(TimeSpan.FromSeconds(5)));
    }

    #endregion

    #region Probe

    internal const string ApiInformationJson = """{"success":true,"data":{"SYNO.API.Auth":{"path":"entry.cgi","minVersion":1,"maxVersion":7}}}""";

    DsmApiClient CreateClientWithEmptyCache(HttpStatusCode status, string body)
    {
        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(() => new HttpResponseMessage(status) { Content = new StringContent(body) });

        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(_httpClient);

        return new DsmApiClient(factory.Object, _settingsService, _logger.Object);
    }

    [Fact]
    public async Task ProbeAsync_WhenDsmAnswers_ReportsItWithoutTouchingTheCache()
    {
        var client = CreateClientWithEmptyCache(HttpStatusCode.OK, ApiInformationJson);

        var (answered, statusCode) = await client.ProbeAsync(CancellationToken.None);

        Assert.True(answered);
        Assert.Equal((int)HttpStatusCode.OK, statusCode);
        Assert.Null(client.ApiInformations.Get(ApiConstants.Auth));
    }

    [Fact]
    public async Task ProbeAsync_WhenSomethingElseAnswers_ReportsItsStatus()
    {
        var client = CreateClientWithEmptyCache(HttpStatusCode.BadGateway, String.Empty);

        var (answered, statusCode) = await client.ProbeAsync(CancellationToken.None);

        Assert.False(answered);
        Assert.Equal((int)HttpStatusCode.BadGateway, statusCode);
    }

    [Fact]
    public async Task ProbeAsync_WhenAPageAnswers_ReportsNotDsm()
    {
        var client = CreateClientWithEmptyCache(HttpStatusCode.OK, "<html></html>");

        var (answered, _) = await client.ProbeAsync(CancellationToken.None);

        Assert.False(answered);
    }

    #endregion

    #region Request Log

    [Fact]
    public async Task ExecuteAsync_LogsEveryCallInTheShapeCompareLogsReads()
    {
        // compare-logs.sh ranks the slowest DSM calls from this line: a status and whole milliseconds, a failed send included
        const int delayMilliseconds = 20;
        var logger = new CapturingLogger<ILogDsmApiClient>();
        var calls = 0;
        _httpHandler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns(async () =>
            {
                if (++calls > 1)
                {
                    throw new HttpRequestException("Connection refused");
                }

                await Task.Delay(delayMilliseconds);
                return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") };
            });

        var client = CreateClient(logger);

        // Bounded by a reference started first: the logged duration cannot exceed it, while a wrong unit would. The lower
        // bound is half the delay, as a timer may end a tick early and the log truncates to whole milliseconds
        var reference = Stopwatch.StartNew();
        await client.ExecuteAsync<TestResponse>(null, new TestFormParameters());
        var referenceMilliseconds = reference.ElapsedMilliseconds;

        await Assert.ThrowsAsync<HttpRequestException>(() => client.ExecuteAsync<TestResponse>(null, new TestFormParameters()));

        var lines = logger.Messages.Where(message => message.StartsWith("DSM API request: ", StringComparison.Ordinal)).ToList();

        Assert.Equal(2, lines.Count);

        var answered = RequestLogLine().Match(lines[0]);
        var failed = RequestLogLine().Match(lines[1]);

        Assert.True(answered.Success && failed.Success, String.Join(Environment.NewLine, lines));
        Assert.Equal("500", answered.Groups[1].Value);
        Assert.InRange(Int64.Parse(answered.Groups[2].Value), delayMilliseconds / 2, referenceMilliseconds);
        Assert.Equal("0", failed.Groups[1].Value);
    }

    /// <summary>
    /// The part of the line compare-logs.sh parses: status, then whole milliseconds.
    /// </summary>
    [GeneratedRegex(@"^DSM API request: POST \S+/test - Status (\d+) \((\d+)ms\)$")]
    private static partial Regex RequestLogLine();

    #endregion

    #region Test Helpers

    sealed class TestFormParameters : IApiParameters
    {
        public string Name => "test";
        public int Version => 1;
        public string Method => "test";
        public SerializationFormats SerializationFormat => SerializationFormats.Form;

        public string BuildUrl(string server, int port, string path) => $"https://{server}:{port}/webapi/{path}/test";

        public StringContent ToForm() => new("api=test&version=1&method=test");
        public StringContent ToJson() => new("{}");
    }

    sealed class TestJsonParameters : IApiParameters
    {
        public string Name => "test";
        public int Version => 1;
        public string Method => "test";
        public SerializationFormats SerializationFormat => SerializationFormats.Json;

        public string BuildUrl(string server, int port, string path) => $"https://{server}:{port}/webapi/{path}/test";

        public StringContent ToForm() => new("api=test&version=1&method=test");
        public StringContent ToJson() => new("{}", System.Text.Encoding.UTF8, NetworkConstants.ApplicationJson);
    }

    sealed class TestResponse : IApiResponse
    {
        public bool Success => true;
        public ApiError? Error => null;
    }

    #endregion
}

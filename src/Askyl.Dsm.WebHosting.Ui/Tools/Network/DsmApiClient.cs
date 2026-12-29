using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Info;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses;

namespace Askyl.Dsm.WebHosting.Ui.Tools.Network;

public partial class DsmApiClient(IHttpClientFactory httpClientFactory, IDsmSettingsService settingsService, ILogger<DsmApiClient> logger)
    : IAsyncDisposable
{
    #region Constants

    internal const string CookieHeader = "Cookie";

    /// <summary>
    /// DSM's session cookie, the one its login sets. Measured on DSM 7.2.2: a SID sent as a _SSID cookie, as this
    /// application long did, is ignored (error 119); its calls worked only through the id cookie the HTTP client
    /// kept from the last login, whichever browser made it.
    /// </summary>
    internal const string SessionCookiePrefix = "id=";

    /// <summary>
    /// DSM's device token cookie: Account Protection trusts a client by the did it gave it.
    /// </summary>
    private const string DeviceTokenCookiePrefix = "did=";

    private const string CookieSeparator = "; ";

    internal const string Handshake = "query.cgi";

    // DSM gives a reason for few of its error codes
    private const string NoReasonGiven = "no reason given";

    #endregion

    private readonly HttpClient _httpClient = httpClientFactory.CreateClient(ApplicationConstants.DsmHttpClientName);

    private readonly HttpClient _fromNetworkClient = httpClientFactory.CreateClient(ApplicationConstants.DsmFromNetworkHttpClientName);

    /// <summary>
    /// Serializes the handshakes that fill <see cref="ApiInformations"/>.
    /// </summary>
    private readonly SemaphoreSlim _lock = new(1, 1);

    public ApiInformationCollection ApiInformations { get; } = new();

    /// <summary>
    /// Whether DSM sees this process's calls come from its own loopback address: on the NAS, not in a local run.
    /// </summary>
    public bool CallsDsmLocally => IPAddress.TryParse(settingsService.Server, out var address) && IPAddress.IsLoopback(address);

    public ValueTask DisposeAsync()
    {
        _lock.Dispose();
        return default;
    }

    #region HTTP Request calls

    /// <summary>
    /// Calls a DSM API with the caller's session, if any, sent as DSM's id cookie.
    /// </summary>
    /// <param name="deviceToken">DSM's device token, sent as its did cookie: on a login, it presents a client DSM trusts.</param>
    /// <param name="fromNetwork">Calls from the NAS's network address, which decides what a session opened so may do.</param>
    public async Task<R?> ExecuteAsync<R>(string? sid, IApiParameters parameters, CancellationToken cancellationToken = default, string? deviceToken = null, bool fromNetwork = false)
        where R : IApiResponse
    {
        await EnsureInitializedAsync(cancellationToken);

        var path = (parameters.Name == ApiConstants.Info)
            ? Handshake
            : ApiInformations.Get(parameters.Name)?.Path
                ?? throw new InvalidOperationException($"Unknown API: {parameters.Name}");

        var url = parameters.BuildUrl(settingsService.Server, settingsService.Port, path);

        var (result, _) = await ExecutePostAsync<R>(fromNetwork ? _fromNetworkClient : _httpClient, sid, deviceToken, url, parameters.ToContent(), cancellationToken);

        LogApiErrorIfFailed(result, parameters.Name, logger);

        return result;
    }

    /// <summary>
    /// Sends the SYNO.API.Info request for the connection diagnostic, leaving the handshake cache alone.
    /// </summary>
    public async Task<(bool Answered, int StatusCode)> ProbeAsync(CancellationToken cancellationToken)
    {
        try
        {
            var (result, statusCode) = await QueryApiInformationAsync(cancellationToken);

            return (result is { Success: true, Data.Count: > 0 }, statusCode);
        }
        catch (JsonException)
        {
            // Something other than DSM answered on that port, with a 200: no other status has its body parsed
            return (false, (int)HttpStatusCode.OK);
        }
    }

    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (ApiInformations.Get(ApiConstants.Auth) is not null)
        {
            return;
        }

        // The caller's token, so a DSM that never answers cannot hold a login past its budget
        await _lock.WaitAsync(cancellationToken);

        try
        {
            if (ApiInformations.Get(ApiConstants.Auth) is not null)
            {
                return;
            }

            await HandShakeAsync(cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Repeats the handshake whatever the cache holds: a login calls it first, as DSM's port may have changed hands, so a
    /// listener that does not answer as DSM never gets the password (one imitating DSM still would).
    /// </summary>
    public async Task ConfirmDsmAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);

        try
        {
            await HandShakeAsync(cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task HandShakeAsync(CancellationToken cancellationToken)
    {
        var (result, _) = await QueryApiInformationAsync(cancellationToken);

        if (result?.Success != true || result.Data is null || result.Data.Count == 0)
        {
            LogHandshakeFailure();
            throw new InvalidOperationException("DSM API handshake failed");
        }

        ApiInformations.Replace(result.Data);
        LogHandshakeSuccess();
    }

    /// <summary>
    /// Sends SYNO.API.Info, the request the handshake and the connection diagnostic share.
    /// </summary>
    private Task<(ApiInformationResponse? Result, int StatusCode)> QueryApiInformationAsync(CancellationToken cancellationToken)
    {
        var parameters = new InformationsQueryParameters();
        var url = parameters.BuildUrl(settingsService.Server, settingsService.Port, Handshake);

        return ExecutePostAsync<ApiInformationResponse>(_httpClient, null, null, url, parameters.ToContent(), cancellationToken);
    }

    #endregion

    #region HTTP Helpers

    private static void LogApiErrorIfFailed<R>(R? result, string apiName, ILogger<DsmApiClient> logger)
        where R : IApiResponse
    {
        if (result is { Success: false, Error: { } error })
        {
            LogApiError(logger, apiName, error.Code, error.Errors?.Reason ?? NoReasonGiven);
        }
    }

    private async Task<(R? Result, int StatusCode)> ExecutePostAsync<R>(
        HttpClient client, string? sid, string? deviceToken, string url, HttpContent content, CancellationToken cancellationToken)
        where R : IApiResponse
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };

        List<string> cookies = [];

        if (sid is { Length: > 0 })
        {
            cookies.Add(SessionCookiePrefix + sid);
        }

        if (deviceToken is { Length: > 0 })
        {
            cookies.Add(DeviceTokenCookiePrefix + deviceToken);
        }

        if (cookies.Count != 0)
        {
            request.Headers.Add(CookieHeader, String.Join(CookieSeparator, cookies));
        }

        // Started before the request, as SendAsync buffers the whole body. It reports after the response is disposed, so it
        // reads a captured status: dereferencing the response would replace a failed send's exception with a NullReferenceException
        var statusCode = 0;
        var started = Stopwatch.GetTimestamp();

        try
        {
            using var response = await client.SendAsync(request, cancellationToken);

            statusCode = (int)response.StatusCode;

            var text = await response.Content.ReadAsStringAsync(cancellationToken);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                return (default, statusCode);
            }

            return (JsonSerializer.Deserialize<R>(text), statusCode);
        }
        finally
        {
            // Whole milliseconds, as compare-logs.sh reads them
            LogApiRequest(request.Method.Method, url, statusCode, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    #endregion

    #region Logging

    /// <summary>
    /// Logs a DSM API request with method, URL, and duration.
    /// </summary>
    [LoggerMessage(EventId = 2000001, Level = LogLevel.Debug, Message = "DSM API request: {Method} {Url} - Status {StatusCode} ({Duration}ms)")]
    private partial void LogApiRequest(string method, string url, int statusCode, long duration);

    /// <summary>
    /// Logs a DSM refusal at Debug: each caller logs the outcome at its own level, as a wrong password is no error.
    /// </summary>
    [LoggerMessage(EventId = 2000002, Level = LogLevel.Debug, Message = "DSM API {ApiName} refused the call with code {ErrorCode}: {ErrorMessage}")]
    private static partial void LogApiError(ILogger logger, string apiName, int? errorCode, string errorMessage);

    /// <summary>
    /// Logs successful handshake with the DSM API.
    /// </summary>
    [LoggerMessage(EventId = 2000003, Level = LogLevel.Debug, Message = "DSM API handshake completed successfully")]
    private partial void LogHandshakeSuccess();

    /// <summary>
    /// Logs failed handshake with the DSM API.
    /// </summary>
    [LoggerMessage(EventId = 2000004, Level = LogLevel.Warning, Message = "DSM API handshake failed")]
    private partial void LogHandshakeFailure();

    #endregion
}

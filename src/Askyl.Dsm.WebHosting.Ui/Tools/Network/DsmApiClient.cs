using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Info;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses;

namespace Askyl.Dsm.WebHosting.Tools.Network;

public class DsmApiClient(IHttpClientFactory httpClientFactory, IDsmSettingsService settingsService, ILogger<DsmApiClient> logger)
    : IAsyncDisposable
{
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

    private readonly HttpClient _httpClient = httpClientFactory.CreateClient(ApplicationConstants.DsmHttpClientName);

    /// <summary>
    /// Serializes the handshakes that fill <see cref="ApiInformations"/>.
    /// </summary>
    private readonly SemaphoreSlim _lock = new(1, 1);

    public ApiInformationCollection ApiInformations { get; } = new();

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
    public async Task<R?> ExecuteAsync<R>(string? sid, IApiParameters parameters, CancellationToken cancellationToken = default, string? deviceToken = null)
        where R : IApiResponse
    {
        await EnsureInitializedAsync(cancellationToken);

        var path = (parameters.Name == ApiConstants.Info)
            ? Handshake
            : ApiInformations.Get(parameters.Name)?.Path
                ?? throw new InvalidOperationException($"Unknown API: {parameters.Name}");

        var url = parameters.BuildUrl(settingsService.Server, settingsService.Port, path);

        var result = parameters.SerializationFormat switch
        {
            SerializationFormats.Form
                => await ExecutePostAsync<R>(sid, deviceToken, url, parameters.ToForm(), cancellationToken),
            SerializationFormats.Json
                => await ExecutePostAsync<R>(sid, deviceToken, url, parameters.ToJson(), cancellationToken),
            _
                => throw new NotSupportedException($"SerializationFormat : {parameters.SerializationFormat} not supported.")
        };

        LogApiErrorIfFailed(result, parameters.Name, logger);

        return result;
    }

    /// <summary>
    /// Sends the SYNO.API.Info request for the connection diagnostic, leaving the handshake cache alone.
    /// </summary>
    public async Task<(bool Answered, int StatusCode)> ProbeAsync(CancellationToken cancellationToken)
    {
        var parameters = new InformationsQueryParameters();
        var url = parameters.BuildUrl(settingsService.Server, settingsService.Port, Handshake);

        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = parameters.ToForm() };
        using var response = await _httpClient.SendAsync(request, cancellationToken);

        var statusCode = (int)response.StatusCode;

        if (response.StatusCode != HttpStatusCode.OK)
        {
            return (false, statusCode);
        }

        try
        {
            var result = JsonSerializer.Deserialize<ApiInformationResponse>(await response.Content.ReadAsStringAsync(cancellationToken));

            return (result is { Success: true, Data.Count: > 0 }, statusCode);
        }
        catch (JsonException)
        {
            // Something other than DSM answered on that port
            return (false, statusCode);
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
        var parameters = new InformationsQueryParameters();
        var url = parameters.BuildUrl(settingsService.Server, settingsService.Port, Handshake);

        var result = await ExecutePostAsync<ApiInformationResponse>(null, null, url, parameters.ToForm(), cancellationToken);

        if (result?.Success != true || result.Data is null || result.Data.Count == 0)
        {
            logger.HandshakeFailure();
            throw new InvalidOperationException("DSM API handshake failed");
        }

        ApiInformations.Replace(result.Data);
        logger.HandshakeSuccess();
    }

    #endregion

    #region HTTP Helpers

    private static void LogApiErrorIfFailed<R>(R? result, string apiName, ILogger<DsmApiClient> logger)
        where R : IApiResponse
    {
        if (result is { Success: false, Error: { } error })
        {
            logger.ApiError(apiName, error.Code, error.Errors?.Reason ?? NoReasonGiven);
        }
    }

    private async Task<R?> ExecutePostAsync<R>(
        string? sid, string? deviceToken, string url, StringContent content, CancellationToken cancellationToken)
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
            using var response = await _httpClient.SendAsync(request, cancellationToken);

            statusCode = (int)response.StatusCode;

            var text = await response.Content.ReadAsStringAsync(cancellationToken);

            if (response.StatusCode != HttpStatusCode.OK)
            {
                return default;
            }

            return JsonSerializer.Deserialize<R>(text);
        }
        finally
        {
            // Whole milliseconds, as compare-logs.sh reads them
            logger.ApiRequest(request.Method.Method, url, statusCode, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    #endregion
}

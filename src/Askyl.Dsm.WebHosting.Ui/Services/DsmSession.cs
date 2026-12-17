using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Authentication;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Auth;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core.User;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Auth;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.User;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.UserSettings;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses.Auth;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses.Core.User;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses.Core.UserSettings;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Tools.Network;
using Microsoft.Extensions.Caching.Memory;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Per-user DSM session over DsmApiClient: SID in ISession, TTL validation cache and user preferences.
/// </summary>
public sealed partial class DsmSession(DsmApiClient client, IHttpContextAccessor httpContextAccessor, IMemoryCache validationCache, ILogger<ILogDsmSession> logger) : IDsmSession, IAsyncDisposable
{
    private readonly HttpContext _httpContext = httpContextAccessor.HttpContext!;
    private readonly ISession _session = httpContextAccessor.HttpContext!.Session;
    private readonly DsmApiClient _client = client;
    private readonly SemaphoreSlim _validationLock = new(1, 1);

    private string? Sid
    {
        get => _session.GetString(ApplicationConstants.DsmSessionKey);
        set => UpdateSessionValue(ApplicationConstants.DsmSessionKey, value);
    }

    private string? Username
    {
        get => _session.GetString(ApplicationConstants.DsmUsernameKey);
        set => UpdateSessionValue(ApplicationConstants.DsmUsernameKey, value);
    }

    private string? Binding
    {
        get => _session.GetString(ApplicationConstants.SessionBindingKey);
        set => UpdateSessionValue(ApplicationConstants.SessionBindingKey, value);
    }

    /// <summary>
    /// Whether a DSM session is currently established locally.
    /// </summary>
    public bool HasSession => !String.IsNullOrEmpty(Sid);

    /// <summary>
    /// User's language in DSM format (e.g. "enu", "fra").
    /// </summary>
    public string? UserLanguage { get; private set; }

    /// <summary>
    /// User's date format in PHP-style format string.
    /// </summary>
    public string? UserDateFormat { get; private set; }

    /// <summary>
    /// User's time format in PHP-style format string.
    /// </summary>
    public string? UserTimeFormat { get; private set; }

    /// <summary>
    /// Signs in to DSM and rejects users without administrator rights.
    /// </summary>
    public async Task<ApiResult> ConnectAsync(LoginCredentials model, CancellationToken cancellationToken = default)
    {
        var sid = await AuthenticateAsync(model, cancellationToken);

        if (sid is null)
        {
            return new(false, null, ApiErrorCode.Unauthorized);
        }

        Sid = sid;
        Username = model.Login;

        // A cached entry for a recycled SID must never skip the administrator check below
        validationCache.Remove(BuildValidationCacheKey(sid));

        // DSM authenticates non-administrators too; no binding check, it does not exist until this passes
        if (!await ConfirmWithDsmAsync(sid, model.Login, cancellationToken))
        {
            // The SID is live: revoke it rather than leave a usable session on the NAS
            logger.NotAnAdministrator(model.Login);
            await DisconnectAsync(cancellationToken);
            return new(false, null, ApiErrorCode.Forbidden);
        }

        BindToThisBrowser();

        await FetchUserPreferencesAsync(sid, cancellationToken);

        return ApiResult.CreateSuccess();
    }

    /// <summary>
    /// Requires the binding issued at login, then DSM's confirmation of the SID; fails closed.
    /// </summary>
    public async Task<bool> ValidateSessionAsync(CancellationToken cancellationToken = default)
    {
        if (String.IsNullOrEmpty(Sid) || String.IsNullOrEmpty(Username))
        {
            return false;
        }

        // Before the SID-keyed cache: a fixated session shares its victim's SID
        if (!IsBoundToThisBrowser())
        {
            logger.SessionBindingRejected();
            return false;
        }

        return await ConfirmWithDsmAsync(Sid, Username, cancellationToken);
    }

    /// <summary>
    /// Confirms the SID with the admin-only SYNO.Core.User.get, which doubles as the administrator check.
    /// Cached in a shared cache because IDsmSession is Scoped: instance state resets every request.
    /// </summary>
    private async Task<bool> ConfirmWithDsmAsync(string sid, string username, CancellationToken cancellationToken)
    {
        var cacheKey = BuildValidationCacheKey(sid);

        if (validationCache.TryGetValue(cacheKey, out _))
        {
            return true;
        }

        await _validationLock.WaitAsync(cancellationToken);

        try
        {
            if (validationCache.TryGetValue(cacheKey, out _))
            {
                return true;
            }

            var parameters = new CoreUserGetParameters(new CoreUserGetEntry(username));
            var response = await _client.ExecuteAsync<CoreUserGetResponse>(sid, parameters, cancellationToken);

            // Fail closed: a permission error is precisely a non-administrator session
            if (response?.Success != true)
            {
                validationCache.Remove(cacheKey);
                return false;
            }

            // Absolute, not sliding: a session revoked on the NAS must not stay accepted while its user keeps clicking
            validationCache.Set(cacheKey, true, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(ApplicationConstants.SessionValidationTtlMinutes)
            });

            // Tells a DSM round trip from a cache hit in the log; the caller logs both alike
            logger.SessionValidatedAgainstDsm(ApplicationConstants.SessionValidationTtlMinutes);

            return true;
        }
        finally
        {
            _validationLock.Release();
        }
    }

    /// <summary>
    /// Per-SID key, so one user's validity never answers for another's in the shared cache.
    /// </summary>
    private static string BuildValidationCacheKey(string sid)
        => ApplicationConstants.SessionValidationCacheKeyPrefix + sid;

    /// <summary>
    /// Whether the request presents this session's login binding: ASP.NET Core accepts any validly protected
    /// session key, including one an attacker planted before its owner signed in.
    /// </summary>
    private bool IsBoundToThisBrowser()
        => Binding is { Length: > 0 } expected
            && _httpContext.Request.Cookies[ApplicationConstants.SessionBindingCookieName] is { } presented
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(presented));

    /// <summary>
    /// Issues a fresh binding on every login: the rotation the session key itself cannot have.
    /// </summary>
    private void BindToThisBrowser()
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(ApplicationConstants.SessionBindingTokenBytes));

        Binding = token;
        _httpContext.Response.Cookies.Append(ApplicationConstants.SessionBindingCookieName, token, BuildBindingCookieOptions());
    }

    /// <summary>
    /// Same attributes as the session cookie in Program.cs, so the binding travels exactly where the session does.
    /// </summary>
    private static CookieOptions BuildBindingCookieOptions()
        => new() { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict };

    /// <summary>
    /// Revokes the session on the NAS, then clears local state; <see cref="Disconnect"/> alone leaves a live SID usable.
    /// </summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await RevokeSessionAsync(cancellationToken);

        Disconnect();
    }

    /// <summary>
    /// Calls SYNO.API.Auth.logout; failures are logged and swallowed so an unreachable NAS never blocks signing out.
    /// </summary>
    private async Task RevokeSessionAsync(CancellationToken cancellationToken)
    {
        if (String.IsNullOrEmpty(Sid))
        {
            return;
        }

        try
        {
            var response = await _client.ExecuteAsync<ApiResponseBase<object>>(Sid, new AuthLogoutParameters(), cancellationToken);

            if (response?.Success == true)
            {
                logger.SessionRevoked();
            }
            else
            {
                logger.SessionRevocationRefused(response?.Error?.Code ?? 0);
            }
        }
        catch (Exception ex)
        {
            logger.SessionRevocationFailed(ex);
        }
    }

    /// <summary>
    /// Clears local state without contacting the NAS: only for a dead SID, otherwise <see cref="DisconnectAsync"/>.
    /// </summary>
    public void Disconnect()
    {
        // Evict while the SID the key derives from is still known, or a signed-out session passes until the TTL
        if (Sid is { Length: > 0 } sid)
        {
            validationCache.Remove(BuildValidationCacheKey(sid));
        }

        Sid = null;
        Username = null;
        Binding = null;
        _httpContext.Response.Cookies.Delete(ApplicationConstants.SessionBindingCookieName, BuildBindingCookieOptions());

        UserLanguage = null;
        UserDateFormat = null;
        UserTimeFormat = null;
    }

    /// <summary>
    /// Executes an API call with the session's SID attached.
    /// </summary>
    public Task<R?> ExecuteAsync<R>(IApiParameters parameters, CancellationToken cancellationToken = default) where R : IApiResponse
        => _client.ExecuteAsync<R>(Sid, parameters, cancellationToken);

    /// <summary>
    /// Executes a simple API call with the session's SID attached.
    /// </summary>
    public Task<ApiResponseBase<object>?> ExecuteSimpleAsync(IApiParameters parameters, CancellationToken cancellationToken = default)
        => _client.ExecuteAsync<ApiResponseBase<object>>(Sid, parameters, cancellationToken);

    private void UpdateSessionValue(string key, string? value)
    {
        if (value is { Length: > 0 })
        {
            _session.SetString(key, value);
        }
        else
        {
            _session.Remove(key);
        }
    }

    private async Task<string?> AuthenticateAsync(LoginCredentials model, CancellationToken cancellationToken)
    {
        // DSM's port may have changed hands since the cached handshake: whatever holds it must answer as DSM first
        await _client.ConfirmDsmAsync(cancellationToken);

        var login = new AuthenticateLogin(model.Login, model.Password, model.OtpCode);
        var parameters = new AuthLoginParameters(login);
        var response = await _client.ExecuteAsync<AuthLoginResponse>(null, parameters, cancellationToken, PresentedDeviceToken());

        if (response?.Success != true || response.Data is null)
        {
            var errorMessage = response?.Error?.Errors?.Reason ?? "Authentication failed";
            logger.AuthenticationFailed(errorMessage);
            return null;
        }

        logger.AuthenticationSuccess(model.Login);
        KeepDeviceToken(response.Data.Did);

        return response.Data.Sid;
    }

    /// <summary>
    /// The device token this browser holds, if well formed: it ends up in a Cookie header sent to DSM, where a forged value
    /// would add cookies of its own.
    /// </summary>
    private string? PresentedDeviceToken()
        => _httpContext.Request.Cookies[ApplicationConstants.DeviceTokenCookieName] is { } token && DeviceTokenPattern().IsMatch(token) ? token : null;

    /// <summary>
    /// Keeps the device token DSM gave at this login for the next one; DSM gives one at every login.
    /// </summary>
    private void KeepDeviceToken(string? token)
    {
        if (token is null || !DeviceTokenPattern().IsMatch(token))
        {
            return;
        }

        _httpContext.Response.Cookies.Append(ApplicationConstants.DeviceTokenCookieName, token, new()
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Expires = DateTimeOffset.UtcNow.AddDays(ApplicationConstants.DeviceTokenCookieDays)
        });
    }

    // DSM's did is base64 text; nothing else may reach the header, a semicolon or a line break least of all
    [GeneratedRegex(@"\A[A-Za-z0-9+/=_.~-]{1,256}\z")]
    private static partial Regex DeviceTokenPattern();

    private async Task FetchUserPreferencesAsync(string sid, CancellationToken cancellationToken)
    {
        try
        {
            var parameters = new CoreUserSettingsParameters();
            var response = await _client.ExecuteAsync<CoreUserSettingsResponse>(sid, parameters, cancellationToken);

            var personal = response?.Data?.Personal;

            if (personal?.Lang is { Length: > 0 } lang)
            {
                UserLanguage = lang;
            }

            if (personal?.DateFormat is { Length: > 0 } dateFormat)
            {
                UserDateFormat = dateFormat;
            }

            if (personal?.TimeFormat is { Length: > 0 } timeFormat)
            {
                UserTimeFormat = timeFormat;
            }
        }
        catch (Exception ex)
        {
            logger.FetchUserPreferencesFailed(ex);
        }
    }

    public ValueTask DisposeAsync()
    {
        _validationLock.Dispose();
        return default;
    }
}

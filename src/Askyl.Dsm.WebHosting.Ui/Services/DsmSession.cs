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
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.Extensions.Caching.Memory;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Per-scope DSM session over DsmApiClient: the SID lives in the server-side SessionStore, found through the identifier
/// the scope captured; TTL validation cache and the sign-in that issues the session's ticket.
/// </summary>
public sealed partial class DsmSession(
    DsmApiClient client,
    SessionContext context,
    SessionStore store,
    IMemoryCache validationCache,
    ILogger<ILogDsmSession> logger) : IDsmSession, IAsyncDisposable
{
    private readonly DsmApiClient _client = client;
    private readonly SemaphoreSlim _validationLock = new(1, 1);

    private SessionEntry? Entry => store.Find(context.SessionId);

    /// <summary>
    /// Whether this scope's browser holds a live session.
    /// </summary>
    public bool HasSession => Entry is not null;

    /// <summary>
    /// Signs in to DSM, rejects users without administrator rights, and returns the ticket that opens the session.
    /// </summary>
    public async Task<SessionTicketResult> ConnectAsync(LoginCredentials model, CancellationToken cancellationToken = default)
    {
        var (sid, deviceToken) = await AuthenticateAsync(model, cancellationToken);

        if (sid is null)
        {
            return SessionTicketResult.CreateFailure(ApiErrorCode.Unauthorized);
        }

        // A cached entry for a recycled SID must never skip the administrator check below
        validationCache.Remove(BuildValidationCacheKey(sid));

        // DSM authenticates non-administrators too
        if (!await ConfirmWithDsmAsync(sid, model.Login, cancellationToken))
        {
            // The SID is live: revoke it rather than leave a usable session on the NAS
            logger.NotAnAdministrator(model.Login);
            await RevokeSessionAsync(sid, cancellationToken);
            return SessionTicketResult.CreateFailure(ApiErrorCode.Forbidden);
        }

        var entry = await FetchUserPreferencesAsync(new(sid, model.Login, null, null, null), cancellationToken);

        return SessionTicketResult.CreateSuccess(store.IssueTicket(entry, deviceToken));
    }

    /// <summary>
    /// Requires a session in the store, then DSM's confirmation of its SID; fails closed.
    /// </summary>
    public async Task<bool> ValidateSessionAsync(CancellationToken cancellationToken = default)
        => Entry is { } entry && await ConfirmWithDsmAsync(entry.Sid, entry.Username, cancellationToken);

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
    /// Revokes the session on the NAS, then ends it for every tab; <see cref="Disconnect"/> alone leaves a live SID usable.
    /// </summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (Entry is { } entry)
        {
            await RevokeSessionAsync(entry.Sid, cancellationToken);
        }

        Disconnect();
        context.MarkSignedOut();
    }

    /// <summary>
    /// Calls SYNO.API.Auth.logout; failures are logged and swallowed so an unreachable NAS never blocks signing out.
    /// </summary>
    private async Task RevokeSessionAsync(string sid, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _client.ExecuteAsync<ApiResponseBase<object>>(sid, new AuthLogoutParameters(), cancellationToken);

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
    /// Ends the session without contacting the NAS: only for a dead SID, otherwise <see cref="DisconnectAsync"/>.
    /// </summary>
    public void Disconnect()
    {
        // Evict while the SID the key derives from is still known, or an ended session passes until the TTL
        if (Entry is { } entry)
        {
            validationCache.Remove(BuildValidationCacheKey(entry.Sid));
        }

        store.Remove(context.SessionId);
    }

    /// <summary>
    /// Executes an API call with the session's SID attached.
    /// </summary>
    public Task<R?> ExecuteAsync<R>(IApiParameters parameters, CancellationToken cancellationToken = default) where R : IApiResponse
        => _client.ExecuteAsync<R>(Entry?.Sid, parameters, cancellationToken);

    /// <summary>
    /// Executes a simple API call with the session's SID attached.
    /// </summary>
    public Task<ApiResponseBase<object>?> ExecuteSimpleAsync(IApiParameters parameters, CancellationToken cancellationToken = default)
        => _client.ExecuteAsync<ApiResponseBase<object>>(Entry?.Sid, parameters, cancellationToken);

    private async Task<(string? Sid, string? DeviceToken)> AuthenticateAsync(LoginCredentials model, CancellationToken cancellationToken)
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
            return (null, null);
        }

        logger.AuthenticationSuccess(model.Login);

        // DSM gives a device token at every login: kept with the ticket, the endpoint sets it as a cookie
        var deviceToken = response.Data.Did is { } did && DeviceTokenPattern().IsMatch(did) ? did : null;

        return (response.Data.Sid, deviceToken);
    }

    /// <summary>
    /// The device token this browser presented, if well formed: it ends up in a Cookie header sent to DSM, where a forged
    /// value would add cookies of its own.
    /// </summary>
    private string? PresentedDeviceToken()
        => context.DeviceToken is { } token && DeviceTokenPattern().IsMatch(token) ? token : null;

    // DSM's did is base64 text; nothing else may reach the header, a semicolon or a line break least of all
    [GeneratedRegex(@"\A[A-Za-z0-9+/=_.~-]{1,256}\z")]
    private static partial Regex DeviceTokenPattern();

    private async Task<SessionEntry> FetchUserPreferencesAsync(SessionEntry entry, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _client.ExecuteAsync<CoreUserSettingsResponse>(entry.Sid, new CoreUserSettingsParameters(), cancellationToken);
            var personal = response?.Data?.Personal;

            return entry with
            {
                UserLanguage = personal?.Lang is { Length: > 0 } lang ? lang : null,
                UserDateFormat = personal?.DateFormat is { Length: > 0 } dateFormat ? dateFormat : null,
                UserTimeFormat = personal?.TimeFormat is { Length: > 0 } timeFormat ? timeFormat : null
            };
        }
        catch (Exception ex)
        {
            logger.FetchUserPreferencesFailed(ex);
            return entry;
        }
    }

    public ValueTask DisposeAsync()
    {
        _validationLock.Dispose();
        return default;
    }
}

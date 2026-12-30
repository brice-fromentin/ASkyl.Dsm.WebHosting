using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Authentication;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.User;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Auth;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.User;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.UserSettings;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Auth;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Core.User;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Core.UserSettings;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Askyl.Dsm.WebHosting.Ui.Tools.Network;
using Microsoft.Extensions.Caching.Memory;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Per-scope DSM session over DsmApiClient: the SID lives in the server-side SessionStore, found through the identifier
/// the scope captured; TTL validation cache and the sign-in that issues the session's ticket.
/// </summary>
/// <param name="timeProvider">Times the budget of each DSM call a sign-in makes.</param>
public sealed partial class DsmSession(
    DsmApiClient client,
    SessionContext context,
    SessionStore store,
    IMemoryCache validationCache,
    TimeProvider timeProvider,
    ILogger<DsmSession> logger) : IDsmSession, IAsyncDisposable
{
    #region Constants

    /// <summary>
    /// DSM's minimum session timeout, so an expired session is caught promptly without a DSM call per request.
    /// </summary>
    private const int SessionValidationTtlMinutes = 1;

    /// <summary>
    /// The SID is appended, so one session's validity never answers for another's.
    /// </summary>
    internal const string SessionValidationCacheKeyPrefix = "dsm-session-valid:";

    /// <summary>
    /// The session check's response was missing: a status other than 200, nginx's 502 while DSM restarts for one.
    /// </summary>
    private const string NoAnswerToTheSessionCheck = "DSM gave no response to the session check";

    /// <summary>
    /// The password is right, and the account's 2-step verification waits for its code.
    /// </summary>
    internal const int OtpCodeMissing = 403;

    /// <summary>
    /// The password is right, and the 2-step verification code wrong or already used.
    /// </summary>
    internal const int OtpCodeRefused = 404;

    /// <summary>
    /// Each DSM call of a sign-in gets a whole budget: one for all of them timed out a correct password on a busy NAS,
    /// while a DSM that hangs still ends the sign-in after one.
    /// </summary>
    static readonly TimeSpan SignInCallBudget = TimeSpan.FromSeconds(ApplicationConstants.DsmLoginTimeoutSeconds);

    #endregion

    private readonly DsmApiClient _client = client;
    private readonly SemaphoreSlim _validationLock = new(1, 1);

    private SessionEntry? Entry => store.Find(context.SessionId);

    /// <summary>
    /// Whether this scope's browser holds a live session.
    /// </summary>
    public bool HasSession => Entry is not null;

    /// <summary>
    /// Signs in to DSM, rejects users without administrator rights, and returns the ticket that opens the session. Each
    /// DSM call runs within its own budget, besides the caller's token.
    /// </summary>
    public async Task<ApiResult<string>> ConnectAsync(LoginCredentials model, CancellationToken cancellationToken = default)
    {
        var (sid, deviceToken) = await AuthenticateAsync(model, cancellationToken);

        if (sid is null)
        {
            return ApiResult<string>.CreateFailure(null, ApiErrorCode.Unauthorized);
        }

        // A cached entry for a recycled SID must never skip the administrator check below
        validationCache.Remove(BuildValidationCacheKey(sid));

        bool isAdministrator;

        try
        {
            // DSM authenticates non-administrators too
            isAdministrator = await WithinBudgetAsync(token => ConfirmWithDsmAsync(sid, model.Login, token), cancellationToken);
        }
        catch when (!cancellationToken.IsCancellationRequested)
        {
            // No answer in time is not a refusal, but the SID is live all the same; the revocation has a budget of its
            // own. Never on the caller's own cancellation, which would cancel the revocation too
            await WithinBudgetAsync(token => store.RevokeAsync(sid, token), cancellationToken);
            throw;
        }

        if (!isAdministrator)
        {
            // The SID is live: revoke it rather than leave a usable session on the NAS
            LogNotAnAdministrator(model.Login);
            await WithinBudgetAsync(token => store.RevokeAsync(sid, token), cancellationToken);
            return ApiResult<string>.CreateFailure(null, ApiErrorCode.Forbidden);
        }

        var entry = await WithinBudgetAsync(token => FetchUserPreferencesAsync(new(sid, model.Login, null, null, null), token), cancellationToken);

        return ApiResult<string>.CreateSuccess(store.IssueTicket(entry, deviceToken));
    }

    /// <summary>
    /// Requires a session in the store, then DSM's confirmation of its SID; fails closed.
    /// </summary>
    public async Task<bool> ValidateSessionAsync(CancellationToken cancellationToken = default)
        => Entry is { } entry && await ConfirmWithDsmAsync(entry.Sid, entry.Username, cancellationToken);

    /// <summary>
    /// Confirms the SID with the admin-only SYNO.Core.User.get, which doubles as the administrator check.
    /// Cached in a shared cache because IDsmSession is Scoped: instance state resets every request.
    /// A missing response throws: no answer must never read as DSM's refusal, which ends the session.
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
            var response = await _client.ExecuteAsync<CoreUserGetResponse>(sid, parameters, cancellationToken)
                ?? throw new HttpRequestException(NoAnswerToTheSessionCheck);

            // Fail closed: a permission error is precisely a non-administrator session
            if (response.Success != true)
            {
                validationCache.Remove(cacheKey);
                return false;
            }

            // Absolute, not sliding: a session revoked on the NAS must not stay accepted while its user keeps clicking
            validationCache.Set(cacheKey, true, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(SessionValidationTtlMinutes)
            });

            // Tells a DSM round trip from a cache hit in the log; the caller logs both alike
            LogSessionValidatedAgainstDsm(SessionValidationTtlMinutes);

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
        => SessionValidationCacheKeyPrefix + sid;

    /// <summary>
    /// Revokes the session on the NAS, then ends it for every tab; <see cref="Disconnect"/> alone leaves a live SID usable.
    /// </summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        if (Entry is { } entry)
        {
            await store.RevokeAsync(entry.Sid, cancellationToken);
        }

        Disconnect();
        context.MarkSignedOut();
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

    private async Task<(string? Sid, string? DeviceToken)> AuthenticateAsync(LoginCredentials model, CancellationToken cancellationToken)
    {
        // DSM's port may have changed hands since the cached handshake: whatever holds it must answer as DSM first
        await WithinBudgetAsync(_client.ConfirmDsmAsync, cancellationToken);

        var response = _client.CallsDsmLocally ? await OpenFromNetworkAsync(model, cancellationToken) : await LoginAsync(model, model.OtpCode, cancellationToken);

        if (response?.Success != true || response.Data is null)
        {
            var errorMessage = response?.Error?.Errors?.Reason ?? "Authentication failed";
            LogAuthenticationFailed(errorMessage);
            return (null, null);
        }

        LogAuthenticationSuccess(model.Login);

        // DSM gives a device token at every login: kept with the ticket, the endpoint sets it as a cookie
        var deviceToken = response.Data.Did is { } did && DeviceTokenPattern().IsMatch(did) ? did : null;

        return (response.Data.Sid, deviceToken);
    }

    private Task<AuthLoginResponse?> LoginAsync(LoginCredentials model, string? otpCode, CancellationToken cancellationToken, bool fromNetwork = false)
        => WithinBudgetAsync(token => _client.ExecuteAsync<AuthLoginResponse>(null, new AuthLoginParameters(new(model.Login, model.Password, otpCode)), token, PresentedDeviceToken(), fromNetwork), cancellationToken);

    /// <summary>
    /// Opens the session from the NAS's network address: DSM lets no session opened from 127.0.0.1 create an account,
    /// which every site needs. DSM blocks that address after a few wrong passwords, though, and would shut everyone out,
    /// so the password is first checked from 127.0.0.1, which it never blocks (all measured on DSM 7.2.2). Without the
    /// code, which DSM takes only once: it says that the code is missing only when the password is right.
    /// </summary>
    private async Task<AuthLoginResponse?> OpenFromNetworkAsync(LoginCredentials model, CancellationToken cancellationToken)
    {
        var check = await LoginAsync(model, null, cancellationToken);

        if (check?.Success != true && (check?.Error?.Code != OtpCodeMissing || String.IsNullOrEmpty(model.OtpCode)))
        {
            return check;
        }

        AuthLoginResponse? opened = null;

        try
        {
            opened = await LoginAsync(model, model.OtpCode, cancellationToken, fromNetwork: true);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogNetworkSignInFailed(ex);
        }

        // A wrong code is the answer: sent again, it would count twice towards DSM's lock of the account, at 5 (measured)
        if (opened is { Success: true } or { Error.Code: OtpCodeRefused })
        {
            if (check.Data?.Sid is { } spare)
            {
                await WithinBudgetAsync(token => store.RevokeAsync(spare, token), cancellationToken);
            }

            return opened;
        }

        // Signed in all the same: only adding a site needs the other session
        LogNetworkSignInRefused(opened?.Error?.Code);

        return check.Success ? check : await LoginAsync(model, model.OtpCode, cancellationToken);
    }

    /// <summary>
    /// Runs one DSM call of a sign-in, cancelled by the caller or once <see cref="SignInCallBudget"/> runs out.
    /// </summary>
    private async Task WithinBudgetAsync(Func<CancellationToken, Task> call, CancellationToken cancellationToken)
    {
        using var budget = new CancellationTokenSource(SignInCallBudget, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);
        await call(linked.Token);
    }

    /// <inheritdoc cref="WithinBudgetAsync(Func{CancellationToken, Task}, CancellationToken)"/>
    private async Task<T> WithinBudgetAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        using var budget = new CancellationTokenSource(SignInCallBudget, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, budget.Token);
        return await call(linked.Token);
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
            LogFetchUserPreferencesFailed(ex);
            return entry;
        }
    }

    public ValueTask DisposeAsync()
    {
        _validationLock.Dispose();
        return default;
    }

    #region Logging

    /// <summary>
    /// Logs that authentication succeeded for the given login.
    /// </summary>
    [LoggerMessage(EventId = 2900001, Level = LogLevel.Information, Message = "Authentication successful: {Login}")]
    private partial void LogAuthenticationSuccess(string login);

    /// <summary>
    /// Logs that authentication failed with an error message.
    /// </summary>
    [LoggerMessage(EventId = 2900002, Level = LogLevel.Warning, Message = "Authentication failed: {ErrorMessage}")]
    private partial void LogAuthenticationFailed(string errorMessage);

    /// <summary>
    /// Logs that fetching user preferences failed.
    /// </summary>
    [LoggerMessage(EventId = 2900003, Level = LogLevel.Debug, Message = "Failed to fetch user preferences")]
    private partial void LogFetchUserPreferencesFailed(Exception exception);

    /// <summary>
    /// Logs that a user authenticated against DSM but lacks administrator rights.
    /// </summary>
    [LoggerMessage(EventId = 2900004, Level = LogLevel.Warning, Message = "Login rejected, not a DSM administrator: {Login}")]
    private partial void LogNotAnAdministrator(string login);

    /// <summary>
    /// Logs a session validated by an actual call to DSM, as opposed to one served from the cache.
    /// </summary>
    [LoggerMessage(EventId = 2900008, Level = LogLevel.Debug, Message = "DSM session validated against SYNO.Core.User and cached for {TtlMinutes} minutes")]
    private partial void LogSessionValidatedAgainstDsm(int ttlMinutes);

    /// <summary>
    /// Logs that the sign-in from the NAS's network address did not get through.
    /// </summary>
    [LoggerMessage(EventId = 2900017, Level = LogLevel.Warning, Message = "DSM could not be reached from the NAS's network address")]
    private partial void LogNetworkSignInFailed(Exception ex);

    /// <summary>
    /// Logs a session opened from 127.0.0.1 for want of better; 407 is DSM's Auto Block on the NAS's own address.
    /// </summary>
    [LoggerMessage(EventId = 2900018, Level = LogLevel.Warning, Message = "No session from the NAS's network address (DSM error code {ErrorCode}): this one cannot add a site")]
    private partial void LogNetworkSignInRefused(int? errorCode);

    #endregion
}

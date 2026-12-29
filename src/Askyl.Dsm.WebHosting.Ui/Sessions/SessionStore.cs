using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Auth;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Ui.Tools.Network;
using Microsoft.Extensions.Caching.Memory;

namespace Askyl.Dsm.WebHosting.Ui.Sessions;

/// <summary>
/// Sessions keyed by the opaque identifier the session cookie carries, and the one-shot tickets that open them: a
/// circuit cannot set a cookie, so a signed-in circuit hands the browser a ticket to redeem over HTTP. Revokes the DSM
/// sessions they hold, at a sign-out as for a ticket never redeemed.
/// </summary>
public sealed partial class SessionStore(IMemoryCache cache, TimeProvider timeProvider, DsmApiClient client, ILogger<SessionStore> logger)
{
    #region Constants

    /// <summary>
    /// Idle timeout.
    /// </summary>
    private const int SessionTimeoutMinutes = 30;

    /// <summary>
    /// Random bytes in a session identifier and in a sign-in ticket, written as hexadecimal.
    /// </summary>
    private const int SessionTokenBytes = 32;

    /// <summary>
    /// Seconds a signed-in circuit's ticket stays redeemable: the browser posts it at once.
    /// </summary>
    internal const int SessionTicketLifetimeSeconds = 30;

    /// <summary>
    /// Cache key prefix of a pending sign-in ticket.
    /// </summary>
    internal const string SessionTicketCacheKeyPrefix = "adwh-session-ticket:";

    /// <summary>
    /// Cache key prefix of a session, keyed by the identifier the session cookie carries.
    /// </summary>
    private const string SessionCacheKeyPrefix = "adwh-session:";

    static readonly TimeSpan TicketLifetime = TimeSpan.FromSeconds(SessionTicketLifetimeSeconds);

    static readonly TimeSpan SessionIdleTimeout = TimeSpan.FromMinutes(SessionTimeoutMinutes);

    #endregion

    /// <summary>
    /// Keeps a signed-in session under a fresh ticket, redeemable once within <see cref="TicketLifetime"/>.
    /// </summary>
    public string IssueTicket(SessionEntry entry, string? deviceToken)
    {
        var ticket = NewToken();
        var pending = new PendingTicket(entry, deviceToken, timeProvider.GetUtcNow() + TicketLifetime);

        // The cache's own expiry only reclaims the memory; the lifetime itself is checked against the clock
        cache.Set(TicketKey(ticket), pending, TicketLifetime + TicketLifetime);

        // Never redeemed, its SID would stay live on DSM, though nothing could ever use it
        pending.Expiry = timeProvider.CreateTimer(_ => Abandon(pending), null, TicketLifetime, Timeout.InfiniteTimeSpan);

        return ticket;
    }

    /// <summary>
    /// Consumes the ticket and opens its session under a fresh identifier; null for an unknown, replayed or expired one.
    /// </summary>
    public RedeemedTicket? Redeem(string? ticket)
    {
        // Past its lifetime it opens nothing, and stays unconsumed: its expiry revokes the SID
        if (!IsWellFormed(ticket)
            || !cache.TryGetValue(TicketKey(ticket), out object? value)
            || value is not PendingTicket pending
            || timeProvider.GetUtcNow() > pending.ExpiresAt
            || !pending.TryConsume())
        {
            return null;
        }

        pending.Expiry?.Dispose();
        cache.Remove(TicketKey(ticket));

        var sessionId = NewToken();
        cache.Set(SessionKey(sessionId), pending.Entry, new MemoryCacheEntryOptions { SlidingExpiration = SessionIdleTimeout });

        return new(sessionId, pending.DeviceToken);
    }

    /// <summary>
    /// The session the identifier maps to, sliding its expiry; null when there is none.
    /// </summary>
    public SessionEntry? Find(string? sessionId)
    {
        if (!IsWellFormed(sessionId) || !cache.TryGetValue(SessionKey(sessionId), out object? value))
        {
            return null;
        }

        return value as SessionEntry;
    }

    /// <summary>
    /// Ends the session for every tab holding its identifier.
    /// </summary>
    public void Remove(string? sessionId)
    {
        if (IsWellFormed(sessionId))
        {
            cache.Remove(SessionKey(sessionId));
        }
    }

    /// <summary>
    /// Calls SYNO.API.Auth.logout; failures are logged and swallowed so an unreachable NAS never blocks signing out.
    /// </summary>
    public async Task RevokeAsync(string sid, CancellationToken cancellationToken)
    {
        try
        {
            var response = await client.ExecuteAsync<ApiResponseBase<object>>(sid, new AuthLogoutParameters(), cancellationToken);

            if (response?.Success == true)
            {
                LogSessionRevoked();
            }
            else
            {
                LogSessionRevocationRefused(response?.Error?.Code ?? 0);
            }
        }
        catch (Exception ex)
        {
            LogSessionRevocationFailed(ex);
        }
    }

    /// <summary>
    /// A ticket's lifetime ended: unless its redemption consumed it first, nothing will ever use its SID.
    /// </summary>
    void Abandon(PendingTicket pending)
    {
        pending.Expiry?.Dispose();

        if (pending.TryConsume())
        {
            _ = RevokeUnredeemedAsync(pending.Entry.Sid);
        }
    }

    // Asynchronous, so nothing it throws reaches the timer's thread, where it would end the process
    async Task RevokeUnredeemedAsync(string sid)
    {
        LogTicketExpiredUnredeemed();
        await RevokeAsync(sid, CancellationToken.None);
    }

    static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(SessionTokenBytes));

    // Both come from the browser: nothing but the shape NewToken produces reaches the cache
    static bool IsWellFormed([NotNullWhen(true)] string? token)
        => token is { Length: SessionTokenBytes * 2 } && token.All(Char.IsAsciiHexDigit);

    static string TicketKey(string ticket) => SessionTicketCacheKeyPrefix + ticket;

    static string SessionKey(string sessionId) => SessionCacheKeyPrefix + sessionId;

    /// <summary>
    /// A ticket waiting for its redemption; the flag makes consuming it atomic, so one request wins any race, its expiry
    /// included.
    /// </summary>
    sealed class PendingTicket(SessionEntry entry, string? deviceToken, DateTimeOffset expiresAt)
    {
        int _consumed;

        public SessionEntry Entry { get; } = entry;

        public string? DeviceToken { get; } = deviceToken;

        public DateTimeOffset ExpiresAt { get; } = expiresAt;

        /// <summary>
        /// Fires once, at the end of the ticket's lifetime.
        /// </summary>
        public ITimer? Expiry
        {
            get;
            set;
        }

        public bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
    }

    #region Logging

    /// <summary>
    /// Logs that the DSM session was revoked server-side, so the SID is no longer usable on the NAS.
    /// </summary>
    [LoggerMessage(EventId = 2900005, Level = LogLevel.Information, Message = "DSM session revoked")]
    private partial void LogSessionRevoked();

    /// <summary>
    /// Logs that DSM refused the logout call, leaving the SID valid on the NAS until it expires.
    /// </summary>
    [LoggerMessage(EventId = 2900006, Level = LogLevel.Warning, Message = "DSM refused the session revocation (error {ErrorCode}); the SID stays valid on the NAS until it expires")]
    private partial void LogSessionRevocationRefused(int errorCode);

    /// <summary>
    /// Logs that the logout call could not be made at all, for example because the NAS was unreachable.
    /// </summary>
    [LoggerMessage(EventId = 2900007, Level = LogLevel.Warning, Message = "DSM session revocation call failed; the SID stays valid on the NAS until it expires")]
    private partial void LogSessionRevocationFailed(Exception exception);

    /// <summary>
    /// Logs a sign-in ticket that expired without being redeemed, the browser never having posted it; its DSM session is
    /// revoked next.
    /// </summary>
    [LoggerMessage(EventId = 2900016, Level = LogLevel.Information, Message = "Sign-in ticket expired unredeemed: revoking its DSM session")]
    private partial void LogTicketExpiredUnredeemed();

    #endregion
}

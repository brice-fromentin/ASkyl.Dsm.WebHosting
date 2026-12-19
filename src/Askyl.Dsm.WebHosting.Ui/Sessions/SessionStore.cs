using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Microsoft.Extensions.Caching.Memory;

namespace Askyl.Dsm.WebHosting.Ui.Sessions;

/// <summary>
/// Sessions keyed by the opaque identifier the session cookie carries, and the one-shot tickets that open them: a
/// circuit cannot set a cookie, so a signed-in circuit hands the browser a ticket to redeem over HTTP.
/// </summary>
public sealed class SessionStore(IMemoryCache cache, TimeProvider timeProvider)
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

        // The cache's own expiry only reclaims the memory; the lifetime itself is checked against the clock
        cache.Set(TicketKey(ticket), new PendingTicket(entry, deviceToken, timeProvider.GetUtcNow() + TicketLifetime), TicketLifetime + TicketLifetime);

        return ticket;
    }

    /// <summary>
    /// Consumes the ticket and opens its session under a fresh identifier; null for an unknown, replayed or expired one.
    /// </summary>
    public RedeemedTicket? Redeem(string? ticket)
    {
        if (!IsWellFormed(ticket) || !cache.TryGetValue(TicketKey(ticket), out object? value) || value is not PendingTicket pending || !pending.TryConsume())
        {
            return null;
        }

        cache.Remove(TicketKey(ticket));

        if (timeProvider.GetUtcNow() > pending.ExpiresAt)
        {
            return null;
        }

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

    static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(SessionTokenBytes));

    // Both come from the browser: nothing but the shape NewToken produces reaches the cache
    static bool IsWellFormed([NotNullWhen(true)] string? token)
        => token is { Length: SessionTokenBytes * 2 } && token.All(Char.IsAsciiHexDigit);

    static string TicketKey(string ticket) => SessionTicketCacheKeyPrefix + ticket;

    static string SessionKey(string sessionId) => SessionCacheKeyPrefix + sessionId;

    /// <summary>
    /// A ticket waiting for its redemption; the flag makes consuming it atomic, so one request wins any race.
    /// </summary>
    sealed class PendingTicket(SessionEntry entry, string? deviceToken, DateTimeOffset expiresAt)
    {
        int _consumed;

        public SessionEntry Entry { get; } = entry;

        public string? DeviceToken { get; } = deviceToken;

        public DateTimeOffset ExpiresAt { get; } = expiresAt;

        public bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;
    }
}

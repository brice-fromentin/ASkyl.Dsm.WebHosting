using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Microsoft.Extensions.Caching.Memory;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Sessions;

public sealed class SessionStoreTests : IDisposable
{
    static readonly SessionEntry Entry = new("sid-1", "admin", "enu", null, null);

    readonly MemoryCache _cache = new(new MemoryCacheOptions());
    readonly ManualClock _clock = new();

    public void Dispose() => _cache.Dispose();

    SessionStore CreateStore(IMemoryCache? cache = null) => new(cache ?? _cache, _clock);

    [Fact]
    public void Redeem_OpensTheSession_UnderAFreshIdentifier()
    {
        var store = CreateStore();
        var ticket = store.IssueTicket(Entry, "device-1");

        var redeemed = store.Redeem(ticket);

        Assert.NotNull(redeemed);
        Assert.NotEqual(ticket, redeemed.SessionId);
        Assert.Equal("device-1", redeemed.DeviceToken);
        Assert.Equal(Entry, store.Find(redeemed.SessionId));
    }

    [Fact]
    public void Redeem_RefusesASecondUse()
    {
        var store = CreateStore();
        var ticket = store.IssueTicket(Entry, null);
        Assert.NotNull(store.Redeem(ticket));

        Assert.Null(store.Redeem(ticket));
    }

    [Fact]
    public void Redeem_RefusesAnExpiredTicket()
    {
        var store = CreateStore();
        var ticket = store.IssueTicket(Entry, null);

        _clock.Advance(TimeSpan.FromSeconds(ApplicationConstants.SessionTicketLifetimeSeconds + 1));

        Assert.Null(store.Redeem(ticket));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-hex")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF")]
    public void Redeem_RefusesAMalformedOrUnknownTicket(string? ticket)
        => Assert.Null(CreateStore().Redeem(ticket));

    [Fact]
    public void Redeem_ConcurrentAttempts_OnlyOneWins()
    {
        // Every attempt reads the ticket before any removes it: only an atomic consumption lets just one through
        const int attempts = 8;
        using var rendezvous = new RendezvousCache(_cache, attempts);
        var store = CreateStore(rendezvous);
        var ticket = store.IssueTicket(Entry, null);

        var results = new RedeemedTicket?[attempts];
        Parallel.For(0, attempts, new ParallelOptions { MaxDegreeOfParallelism = attempts }, i => results[i] = store.Redeem(ticket));

        Assert.Single(results, r => r is not null);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-hex")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF")]
    public void Find_ReturnsNull_ForAMalformedOrUnknownIdentifier(string? sessionId)
        => Assert.Null(CreateStore().Find(sessionId));

    [Fact]
    public void Remove_EndsTheSession()
    {
        var store = CreateStore();
        var sessionId = store.Redeem(store.IssueTicket(Entry, null))!.SessionId;

        store.Remove(sessionId);

        Assert.Null(store.Find(sessionId));
    }

    sealed class ManualClock : TimeProvider
    {
        DateTimeOffset _now = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>
    /// Holds every ticket read until all attempts have read it, so the race the store must win always happens.
    /// </summary>
    sealed class RendezvousCache(IMemoryCache inner, int parties) : IMemoryCache
    {
        readonly Barrier _barrier = new(parties);

        public bool TryGetValue(object key, out object? value)
        {
            var found = inner.TryGetValue(key, out value);

            if (key is string text && text.StartsWith(ApplicationConstants.SessionTicketCacheKeyPrefix, StringComparison.Ordinal))
            {
                _barrier.SignalAndWait(TimeSpan.FromSeconds(10));
            }

            return found;
        }

        public ICacheEntry CreateEntry(object key) => inner.CreateEntry(key);

        public void Remove(object key) => inner.Remove(key);

        public void Dispose() => _barrier.Dispose();
    }
}

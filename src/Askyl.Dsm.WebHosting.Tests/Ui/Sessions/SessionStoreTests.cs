using System.Collections.Concurrent;
using System.Net;
using Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Constants.DSM.API;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Auth;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Askyl.Dsm.WebHosting.Ui.Tools.Network;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Sessions;

public sealed class SessionStoreTests : IDisposable
{
    #region Constants

    static readonly SessionEntry Entry = new("sid-1", "admin", "enu", null, null);

    /// <summary>
    /// Waits for a revocation, which may complete off the test's thread; reached at once when the code is right.
    /// </summary>
    static readonly TimeSpan RevocationWait = TimeSpan.FromSeconds(10);

    #endregion

    readonly MemoryCache _cache = new(new MemoryCacheOptions());
    readonly ManualTimeProvider _clock = new();
    readonly RecordingDsm _dsm = new();
    readonly HttpClient _httpClient;
    readonly CapturingLogger<SessionStore> _logger = new();

    public SessionStoreTests() => _httpClient = new(_dsm) { BaseAddress = new("https://localhost:5001/") };

    public void Dispose()
    {
        _cache.Dispose();
        _httpClient.Dispose();
    }

    SessionStore CreateStore(IMemoryCache? cache = null, TimeProvider? clock = null)
    {
        var client = new DsmApiClient(Mock.Of<IHttpClientFactory>(factory => factory.CreateClient(It.IsAny<string>()) == _httpClient), FakeDsmSettings.Create(), NullLogger<DsmApiClient>.Instance);
        client.ApiInformations.Replace(new Dictionary<string, ApiInformation> { { ApiConstants.Auth, new ApiInformation { Path = "entry.cgi", MinVersion = 1, MaxVersion = 7 } } });

        return new(cache ?? _cache, clock ?? _clock, client, _logger);
    }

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
    public void Redeem_RefusesAnExpiredTicket_ThoughItsExpiryHasNotRunYet()
    {
        // On a busy NAS the expiry timer can run late: Redeem's own comparison with the clock is what refuses then
        var clock = new LateTimersClock();
        var store = CreateStore(clock: clock);
        var ticket = store.IssueTicket(Entry, null);

        clock.Advance(TimeSpan.FromSeconds(SessionStore.SessionTicketLifetimeSeconds + 1));

        Assert.Null(store.Redeem(ticket));
    }

    [Fact]
    public async Task AnUnredeemedTicket_RevokesItsSid_WhenItExpires()
    {
        // Nothing can ever use that SID once its ticket is gone, yet DSM keeps it live until its own timeout
        var store = CreateStore();
        var ticket = store.IssueTicket(Entry, null);

        _clock.Advance(TimeSpan.FromSeconds(SessionStore.SessionTicketLifetimeSeconds + 1));

        Assert.Contains(2900016, _logger.EventIds);
        await _dsm.Revoked.Task.WaitAsync(RevocationWait);
        Assert.Equal([DsmApiClient.SessionCookiePrefix + Entry.Sid], _dsm.RevokedSessions);
        Assert.Null(store.Redeem(ticket));
    }

    [Fact]
    public void ARedeemedTicket_RevokesNothing_WhenItsLifetimeEnds()
    {
        var store = CreateStore();
        Assert.NotNull(store.Redeem(store.IssueTicket(Entry, null)));

        _clock.Advance(TimeSpan.FromSeconds(2 * SessionStore.SessionTicketLifetimeSeconds));

        Assert.DoesNotContain(2900016, _logger.EventIds);
        Assert.Empty(_dsm.RevokedSessions);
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

    /// <summary>
    /// DSM as the store reaches it: records the session each logout names, and accepts it.
    /// </summary>
    sealed class RecordingDsm : HttpMessageHandler
    {
        public ConcurrentQueue<string> RevokedSessions { get; } = new();

        public TaskCompletionSource Revoked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? String.Empty : await request.Content.ReadAsStringAsync(cancellationToken);

            if (body.Contains($"method={new AuthLogoutParameters().Method}", StringComparison.Ordinal))
            {
                RevokedSessions.Enqueue(request.Headers.TryGetValues(DsmApiClient.CookieHeader, out var cookies) ? cookies.Single() : String.Empty);
                Revoked.TrySetResult();
            }

            return new(HttpStatusCode.OK) { Content = new StringContent("""{"success":true}""") };
        }
    }

    /// <summary>
    /// A clock whose timers never fire, like a timer running late: only what reads the time sees it move.
    /// </summary>
    sealed class LateTimersClock : TimeProvider
    {
        DateTimeOffset _now = DateTimeOffset.UnixEpoch;

        public void Advance(TimeSpan duration) => _now += duration;

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => System.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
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

            if (key is string text && text.StartsWith(SessionStore.SessionTicketCacheKeyPrefix, StringComparison.Ordinal))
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

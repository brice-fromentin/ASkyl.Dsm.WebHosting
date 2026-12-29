using System.Globalization;
using Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Askyl.Dsm.WebHosting.Ui.Tools.Network;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

public sealed class CircuitCultureTests : IDisposable
{
    #region Constants

    static readonly CultureInfo[] Supported = [CultureInfo.GetCultureInfo("en-US"), CultureInfo.GetCultureInfo("fr-FR")];

    #endregion

    readonly MemoryCache _cache = new(new MemoryCacheOptions());
    readonly SessionStore _store;

    public CircuitCultureTests() => _store = new(_cache, TimeProvider.System, new DsmApiClient(Mock.Of<IHttpClientFactory>(), FakeDsmSettings.Create(), NullLogger<DsmApiClient>.Instance), NullLogger<SessionStore>.Instance);

    public void Dispose() => _cache.Dispose();

    CircuitCulture Create(SessionEntry? entry, string? systemCulture, string? acceptLanguage)
    {
        var http = new DefaultHttpContext();

        if (entry is not null)
        {
            http.Request.Headers.Cookie = $"{ApplicationConstants.SessionCookieName}={_store.Redeem(_store.IssueTicket(entry, null))!.SessionId}";
        }

        if (acceptLanguage is not null)
        {
            http.Request.Headers.AcceptLanguage = acceptLanguage;
        }

        var context = new SessionContext();
        context.Capture(http);
        var settings = Mock.Of<IGlobalizationSettings>(s => s.SupportedCultures == Supported && s.SystemCulture == systemCulture);

        return new(context, _store, settings, NullLogger<CircuitCulture>.Instance);
    }

    [Fact]
    public void SignedIn_UsesTheDsmUsersLanguage_OverTheSystemsAndTheBrowsers()
        => Assert.Equal("en-US", Create(new("sid", "admin", "enu", null, null), "fr-FR", "fr-FR").Current.Name);

    [Fact]
    public void SignedIn_WithALanguageTheUiLacks_FallsBackToTheSystems()
        => Assert.Equal("fr-FR", Create(new("sid", "admin", "ger", null, null), "fr-FR", null).Current.Name);

    [Fact]
    public void SignedIn_AppliesDsmsDateAndTimeFormats_ToBothPatterns()
    {
        var format = Create(new("sid", "admin", "enu", "Y-m-d", "H:i"), null, null).Current.DateTimeFormat;

        Assert.Equal("yyyy-MM-dd", format.ShortDatePattern);
        Assert.Equal("yyyy-MM-dd", format.LongDatePattern);
        Assert.Equal("HH:mm", format.ShortTimePattern);
        Assert.Equal("HH:mm", format.LongTimePattern);
    }

    [Fact]
    public void SignedIn_Formats_NeverChangeTheSharedCulture()
    {
        var shared = CultureInfo.GetCultureInfo("en-US").DateTimeFormat.ShortDatePattern;

        _ = Create(new("sid", "admin", "enu", "Y-m-d", null), null, null).Current;

        Assert.Equal(shared, CultureInfo.GetCultureInfo("en-US").DateTimeFormat.ShortDatePattern);
    }

    [Fact]
    public void SignedOut_UsesDsmsSystemLanguage()
        => Assert.Equal("fr-FR", Create(null, "fr-FR", "en-US").Current.Name);

    [Fact]
    public void SignedOut_WithoutSystemLanguage_MatchesTheBrowsersFirstLanguage_ToASupportedCulture()
        => Assert.Equal("fr-FR", Create(null, null, "fr-CH,fr;q=0.9,en;q=0.8").Current.Name);

    [Fact]
    public void SignedOut_WithAnUnsupportedBrowserLanguage_UsesItsNeutralCulture()
        => Assert.Equal("de", Create(null, null, "de-DE").Current.Name);

    [Fact]
    public void Current_IsResolvedOnce()
    {
        var culture = Create(null, "fr-FR", null);

        Assert.Same(culture.Current, culture.Current);
    }
}

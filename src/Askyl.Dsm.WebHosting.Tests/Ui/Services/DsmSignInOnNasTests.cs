using System.Net;
using Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Authentication;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Sessions;
using Askyl.Dsm.WebHosting.Ui.Tools.Network;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

/// <summary>
/// The sign-in on a NAS, where DSM lets no session opened from 127.0.0.1 create an account, and blocks the NAS's own
/// address after a few wrong passwords: what is sent from which address.
/// </summary>
public sealed class DsmSignInOnNasTests : IDisposable
{
    #region Constants

    const string Right = "right-password";

    const string Code = "123456";

    const string Refused = """{"success":false,"error":{"code":400}}""";

    const string CodeMissing = """{"success":false,"error":{"code":403,"errors":{"token":"t","types":[{"type":"otp"}]}}}""";

    const string CodeRefused = """{"success":false,"error":{"code":404}}""";

    const string AddressBlocked = """{"success":false,"error":{"code":407}}""";

    #endregion

    /// <summary>
    /// DSM as one of the two clients reaches it: "local" from 127.0.0.1, "network" from the NAS's address.
    /// </summary>
    sealed class Dsm(DsmSignInOnNasTests test, string from) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var form = (await request.Content!.ReadAsStringAsync(cancellationToken)).Split('&').Select(field => field.Split('=', 2)).ToDictionary(field => field[0], field => Uri.UnescapeDataString(field[1]));
            var method = form["method"];
            var sid = request.Headers.TryGetValues("Cookie", out var cookies) ? cookies.Single() : null;

            var answer = method switch
            {
                "query" => """{"success":true,"data":{"SYNO.API.Auth":{"path":"entry.cgi","minVersion":1,"maxVersion":7},"SYNO.Core.User":{"path":"entry.cgi","minVersion":1,"maxVersion":1},"SYNO.Core.UserSettings":{"path":"entry.cgi","minVersion":1,"maxVersion":1}}}""",
                "login" => test.Login(from, form.GetValueOrDefault("passwd"), form.GetValueOrDefault("otp_code")),
                _ => """{"success":true,"data":{}}"""
            };

            if (method is "login" or "logout")
            {
                test._calls.Add(method == "login" ? $"{from} login{(form.ContainsKey("otp_code") ? " with code" : String.Empty)}" : $"{from} logout {sid}");
            }

            return new(HttpStatusCode.OK) { Content = new StringContent(answer) };
        }
    }

    readonly List<string> _calls = [];
    readonly MemoryCache _cache = new(new MemoryCacheOptions());
    readonly HttpClient _local;
    readonly HttpClient _network;
    readonly DsmSession _session;
    readonly SessionStore _store;
    bool _hasSecondFactor;
    string? _networkAnswer;

    public DsmSignInOnNasTests()
    {
        _local = new(new Dsm(this, "local"));
        _network = new(new Dsm(this, "network"));
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(ApplicationConstants.DsmHttpClientName)).Returns(_local);
        factory.Setup(f => f.CreateClient(ApplicationConstants.DsmFromNetworkHttpClientName)).Returns(_network);
        var client = new DsmApiClient(factory.Object, FakeDsmSettings.CreateOnNas(), NullLogger<DsmApiClient>.Instance);
        _store = new(_cache, TimeProvider.System, client, NullLogger<SessionStore>.Instance);
        _session = new(client, new SessionContext(), _store, _cache, TimeProvider.System, NullLogger<DsmSession>.Instance);
    }

    public void Dispose()
    {
        _local.Dispose();
        _network.Dispose();
        _cache.Dispose();
    }

    /// <summary>
    /// As DSM answers: a missing code is only said of a right password.
    /// </summary>
    string Login(string from, string? password, string? code)
        => password != Right ? Refused
            : _hasSecondFactor && code is null ? CodeMissing
            : from == "network" && _networkAnswer is not null ? _networkAnswer
            : $$$"""{"success":true,"data":{"sid":"{{{from}}}-sid","device_id":"d"}}""";

    async Task<string?> SignInAsync(string password, string? code = null)
    {
        var result = await _session.ConnectAsync(new LoginCredentials("admin", password, code));

        return result.Success ? $"{_store.Redeem(result.Value)?.SessionId is not null}" : null;
    }

    [Fact]
    public async Task ARightPassword_OpensTheSessionFromTheNetwork_AndClosesTheOneThatCheckedIt()
    {
        Assert.NotNull(await SignInAsync(Right));

        Assert.Equal(["local login", "network login", "local logout id=local-sid"], _calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWrongPassword_NeverLeavesFromTheNetwork(bool secondFactor)
    {
        // DSM would soon block the NAS's own address, and with it everyone who signs in here
        _hasSecondFactor = secondFactor;

        Assert.Null(await SignInAsync("wrong", Code));

        Assert.Equal(["local login"], _calls);
    }

    [Fact]
    public async Task WithASecondFactor_TheCodeIsSentOnce_ByTheSignInThatCounts()
    {
        // DSM takes a code only once
        _hasSecondFactor = true;

        Assert.NotNull(await SignInAsync(Right, Code));

        Assert.Equal(["local login", "network login with code"], _calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AWrongCode_IsSentOnce_AndLeavesNoSessionOpen(bool askedFromEverywhere)
    {
        // DSM locks the account at the fifth: sent again from 127.0.0.1, each mistake counted twice
        _hasSecondFactor = askedFromEverywhere;
        _networkAnswer = CodeRefused;

        Assert.Null(await SignInAsync(Right, Code));

        Assert.Equal(["local login", "network login with code", .. askedFromEverywhere ? (string[])[] : ["local logout id=local-sid"]], _calls);
    }

    [Fact]
    public async Task WithASecondFactorButNoCode_TheSignInIsRefused()
    {
        _hasSecondFactor = true;

        Assert.Null(await SignInAsync(Right));

        Assert.Equal(["local login"], _calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenDsmBlocksTheNassOwnAddress_TheAdministratorStillSignsIn(bool secondFactor)
    {
        _hasSecondFactor = secondFactor;
        _networkAnswer = AddressBlocked;

        Assert.NotNull(await SignInAsync(Right, secondFactor ? Code : null));

        Assert.Equal(secondFactor ? ["local login", "network login with code", "local login with code"] : ["local login", "network login"], _calls);
    }

    [Fact]
    public async Task WithoutANetwork_TheAdministratorStillSignsIn()
    {
        _network.Dispose();

        Assert.NotNull(await SignInAsync(Right));

        Assert.Equal(["local login"], _calls);
    }
}

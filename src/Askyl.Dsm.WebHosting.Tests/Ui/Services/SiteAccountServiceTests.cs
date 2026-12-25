using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.FileSystem;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core.EventScheduler;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core.Share;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.EventScheduler;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.Share;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.User;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses.Core.Share;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses.Core.User;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

/// <summary>
/// Verifies what SiteAccountService asks of DSM, and in which order: each step is only safe after the one before it.
/// </summary>
public class SiteAccountServiceTests
{
    #region Constants

    const string Account = "adwh-blog-1a2b";

    const int AccountId = 1033;

    #endregion

    readonly Mock<IDsmSession> _dsmSession = new();
    readonly Mock<IFileSystemService> _fileSystem = new();
    readonly Mock<ISiteKeepers> _keepers = new();
    readonly Localizer _localizer = new();

    /// <summary>
    /// Every call that changes something, whoever it goes to, in order.
    /// </summary>
    readonly List<string> _steps = [];

    readonly List<IApiParameters> _sent = [];

    List<SharePermission> _shares = [new() { Name = "web" }, new() { Name = "photo" }, new() { Name = "music", IsDenied = true }];

    /// <summary>
    /// What still runs as the account, one answer per question; nothing once they are used up.
    /// </summary>
    readonly Queue<int[]> _processes = [];

    bool _accountExists;
    string? _refusedMethod;

    public SiteAccountServiceTests()
    {
        _keepers.SetupGet(k => k.IsAvailable).Returns(true);
        _keepers.Setup(k => k.FindAccountId(It.IsAny<string>())).Returns(() => _accountExists ? AccountId : null);
        _keepers.Setup(k => k.FindProcesses(It.IsAny<string>())).Returns(() => _processes.Count == 0 ? [] : _processes.Dequeue());
        _keepers.Setup(k => k.GetTaskScript(It.IsAny<string>())).Returns((string account) => $"run {account}");
        _keepers.Setup(k => k.CreateFolderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).Callback(() => _steps.Add("folder")).Returns(Task.CompletedTask);
        _keepers.Setup(k => k.DeleteFolderAsync(It.IsAny<string>())).Callback(() => _steps.Add("delete folder")).Returns(Task.CompletedTask);
        _fileSystem.Setup(f => f.GrantSiteAccessAsync(It.IsAny<SiteAccessRequest>(), It.IsAny<CancellationToken>())).Callback(() => _steps.Add("grant")).ReturnsAsync(ApiResult.CreateSuccess());
        _fileSystem.Setup(f => f.RevokeSiteAccessAsync(It.IsAny<SiteAccessRequest>(), It.IsAny<CancellationToken>())).Callback((SiteAccessRequest access, CancellationToken _) => _steps.Add($"revoke {access.ApplicationPath}")).ReturnsAsync(true);

        Answer(() => new CoreUserCreateResponse { Success = true, Data = new() { Uid = AccountId } });
        Answer(() => new SharePermissionListResponse { Success = true, Data = new() { Shares = _shares } });
        Answer(() => new ApiResponseBase<object> { Success = true });
    }

    void Answer<T>(Func<T> answer) where T : class, IApiResponse, new()
        => _dsmSession.Setup(s => s.ExecuteAsync<T>(It.IsAny<IApiParameters>(), It.IsAny<CancellationToken>())).ReturnsAsync((IApiParameters parameters, CancellationToken _) =>
        {
            _sent.Add(parameters);

            if (parameters.Method == _refusedMethod)
            {
                return new T();
            }

            if (parameters.Method is not "list_by_user")
            {
                _steps.Add($"{parameters.Name.Split('.')[^1]} {parameters.Method}");
            }

            return answer();
        });

    SiteAccountService CreateService() => new(NullLogger<SiteAccountService>.Instance, _dsmSession.Object, _fileSystem.Object, _keepers.Object, _localizer);

    static WebSiteConfiguration Site(string account = "", string folder = "blog") => new()
    {
        Name = "Blog",
        Account = account,
        ApplicationPath = $"/web/{folder}/Blog.dll",
        ApplicationRealPath = $"/volume1/web/{folder}/Blog.dll"
    };

    [Fact]
    public async Task PrepareAsync_MakesADisabledAccount_ThenAllItNeeds_AndItsTaskLast()
    {
        var site = Site(Account);

        Assert.True((await CreateService().PrepareAsync(site)).Success);

        // What an account of that name deleted in DSM left goes before the new one is there: at a next try, nothing would tell
        Assert.Equal(["delete folder", "User create", "folder", "Permission set_by_user_group", "grant", "EventScheduler delete", "EventScheduler create"], _steps);

        var account = _sent.OfType<CoreUserCreateParameters>().Single().Parameters;
        Assert.Equal(site.Account, account.Name);
        Assert.Equal("now", account.Expired);
        Assert.True(account.Password.Length > 30);

        var task = _sent.OfType<EventTaskParameters<EventTask>>().Single().Parameters;
        Assert.Equal(new() { [$"{AccountId}"] = site.Account }, task.Owner);
        Assert.Equal($"run {site.Account}", task.Operation);
        Assert.Equal("bootup", task.Event);
        Assert.True(task.Enable);
    }

    [Fact]
    public async Task PrepareAsync_GoesOnPastAFolderTheSiteClosed()
    {
        _keepers.Setup(k => k.DeleteFolderAsync(It.IsAny<string>())).ThrowsAsync(new IOException("Permission denied"));

        Assert.True((await CreateService().PrepareAsync(Site(Account))).Success);

        Assert.Contains("folder", _steps);
    }

    [Fact]
    public async Task PrepareAsync_RefusesEverySharedFolder_ButTheSitesOwn()
    {
        // Every DSM account is in the "users" group, to which shared folders are often open; "music" is refused already
        await CreateService().PrepareAsync(Site(Account));

        var changes = _sent.OfType<SharePermissionParameters>().Single(call => call.Method == "set_by_user_group").Parameters.Permissions!;
        Assert.Equal([new SharePermission { Name = "photo", IsDenied = true }], changes);
    }

    [Fact]
    public async Task PrepareAsync_LiftsARefusalOfTheSitesOwnShare_BeforeGivingItsFolder()
    {
        // A site moved into a share it was refused: DSM's "No access" forbids passage too, and wins
        _shares = [new() { Name = "web", IsDenied = true }];

        await CreateService().PrepareAsync(Site(Account));

        var changes = _sent.OfType<SharePermissionParameters>().Single(call => call.Method == "set_by_user_group").Parameters.Permissions!;
        Assert.Equal([new SharePermission { Name = "web" }], changes);
        Assert.True(_steps.IndexOf("Permission set_by_user_group") < _steps.IndexOf("grant"));
    }

    [Fact]
    public async Task PrepareAsync_RefusesASharedFolderMadeSince_AndLeavesTheSitesOwn()
    {
        // The site's own share has entries of its own by now, which are not DSM's "No access"
        _accountExists = true;
        _shares = [new() { Name = "web", IsDenied = true, IsCustom = true }, new() { Name = "new" }];

        Assert.True((await CreateService().PrepareAsync(Site(Account))).Success);

        var changes = _sent.OfType<SharePermissionParameters>().Single(call => call.Method == "set_by_user_group").Parameters.Permissions!;
        Assert.Equal([new SharePermission { Name = "new", IsDenied = true }], changes);
    }

    [Fact]
    public async Task PrepareAsync_KeepsWhatIsThere()
    {
        _accountExists = true;
        var site = Site(Account);

        Assert.True((await CreateService().PrepareAsync(site)).Success);

        // The task is written again: the package may have moved to another volume
        Assert.Equal(Account, site.Account);
        Assert.Equal(["folder", "Permission set_by_user_group", "grant", "EventScheduler delete", "EventScheduler create"], _steps);
    }

    [Fact]
    public async Task PrepareAsync_StopsAtARefusedFolder_AndSaysWhy()
    {
        _fileSystem.Setup(f => f.GrantSiteAccessAsync(It.IsAny<SiteAccessRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.CreateFailure("not there"));

        var result = await CreateService().PrepareAsync(Site(Account));

        Assert.Equal("not there", result.Message);
        Assert.DoesNotContain("EventScheduler create", _steps);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("list_by_user")]
    [InlineData("set_by_user_group")]
    public async Task PrepareAsync_Fails_WhenDsmRefusesAStep(string method)
    {
        _refusedMethod = method;

        var result = await CreateService().PrepareAsync(Site(Account));

        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.SiteAccountFailed], result.Message);
    }

    [Fact]
    public async Task OutsideDsm_ASiteGetsNoAccount_AndNothingIsAsked()
    {
        _keepers.SetupGet(k => k.IsAvailable).Returns(false);
        var site = Site();
        var service = CreateService();

        Assert.True((await service.PrepareAsync(site)).Success);
        Assert.True(await service.RemoveAsync(site));
        Assert.False((await service.LaunchAsync(site)).Success);

        Assert.Empty(site.Account);
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task LaunchAsync_RunsTheTask_AndNothingElse()
    {
        Assert.True((await CreateService().LaunchAsync(Site(Account))).Success);

        Assert.Equal(["EventScheduler run"], _steps);
        Assert.Equal(Account, _sent.OfType<EventTaskParameters<EventTaskName>>().Single().Parameters.Name);
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(1000, false)]
    public async Task LaunchAsync_RunsNoTask_WhileAProcessCouldReadTheSessionDsmHandsIt(int questions, bool runs)
    {
        // The keeper sent away a moment ago is still ending; or the site's code killed its keeper and waits for the next
        for (var question = 0; question < questions; question++)
        {
            _processes.Enqueue([4242]);
        }

        Assert.Equal(runs, (await CreateService().LaunchAsync(Site(Account))).Success);

        Assert.Equal(runs, _sent.OfType<EventTaskParameters<EventTaskName>>().Any());
    }

    [Fact]
    public async Task MoveAsync_TakesTheOldFolderBack_ThenGivesTheNewOne()
    {
        _accountExists = true;

        Assert.True((await CreateService().MoveAsync(Site(Account), Site(Account, "blog2"))).Success);

        Assert.Equal("revoke /web/blog/Blog.dll", _steps[0]);
        Assert.Contains("grant", _steps);
    }

    [Fact]
    public async Task RemoveAsync_DeletesTheAccountAfterItsPermissions_WhichWouldNameNobody()
    {
        _accountExists = true;

        Assert.True(await CreateService().RemoveAsync(Site(Account)));

        Assert.Equal(["EventScheduler delete", "revoke /web/blog/Blog.dll", "Permission set_by_user_group", "User delete", "delete folder"], _steps);
        Assert.Equal([new SharePermission { Name = "music" }], _sent.OfType<SharePermissionParameters>().Last().Parameters.Permissions);
        Assert.Equal([Account], _sent.OfType<CoreUserDeleteParameters>().Single().Parameters.Names);
    }

    [Fact]
    public async Task RemoveAsync_GoesOnPastARefusal_AndSaysSomethingIsLeft()
    {
        _accountExists = true;
        _refusedMethod = "set_by_user_group";

        Assert.False(await CreateService().RemoveAsync(Site(Account)));

        Assert.Contains("User delete", _steps);
        Assert.Contains("delete folder", _steps);
    }

    [Fact]
    public async Task RemoveAsync_AFolderTheSiteClosed_IsNothingToDeleteInDsm()
    {
        // The administrator is told to delete the account by hand when something of it is left: it is gone
        _accountExists = true;
        _keepers.Setup(k => k.DeleteFolderAsync(It.IsAny<string>())).ThrowsAsync(new IOException("Permission denied"));

        Assert.True(await CreateService().RemoveAsync(Site(Account)));
    }

    [Theory]
    [InlineData("My Blog", "adwh-my-blog-")]
    [InlineData("Équipe d'été", "adwh-equipe-d-ete-")]
    [InlineData("www.example.com", "adwh-www-example-com-")]
    [InlineData("A very long name for a very small site", "adwh-a-very-long-name-for-")]
    [InlineData("日本", "adwh-")]
    public void AnAccountsName_RecallsItsSites_InWhatDsmAccepts(string siteName, string expected)
    {
        var name = SiteAccountService.CreateAccountName(siteName);

        Assert.Matches($"^{expected}[0-9a-f]{{4}}$", name);
    }
}

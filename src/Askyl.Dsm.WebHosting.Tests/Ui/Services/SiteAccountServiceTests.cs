using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.FileSystem;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.EventScheduler;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.Share;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.EventScheduler;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.Share;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.User;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Core.Share;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;
using Microsoft.Extensions.Logging;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

/// <summary>
/// Verifies what SiteAccountService asks of DSM, and in which order: each step is only safe after the one before it.
/// </summary>
public class SiteAccountServiceTests
{
    #region Constants

    const string Account = "adwh-blog-1a2b";

    #endregion

    readonly Mock<IDsmSession> _dsmSession = new();
    readonly Mock<IFileSystemService> _fileSystem = new();
    readonly Mock<ISiteKeepers> _keepers = new();
    readonly Localizer _localizer = new();
    readonly CapturingLogger<SiteAccountService> _log = new();

    /// <summary>
    /// Every call that changes something, whoever it goes to, in order.
    /// </summary>
    readonly List<string> _steps = [];

    readonly List<IApiParameters> _sent = [];

    List<SharePermission> _shares = [new() { Name = "web" }, new() { Name = "photo" }, new() { Name = "music", IsDenied = true }];

    /// <summary>
    /// The encrypted ones, which DSM lets nobody set until they are unlocked.
    /// </summary>
    string[] _locked = [];

    /// <summary>
    /// Of a kind the package does not name when it asks for those that can be set.
    /// </summary>
    string[] _unnamed = [];

    int _shareRefusal = 3302;

    bool _accountExists;
    bool _taskExists = true;
    string? _refusedMethod;

    public SiteAccountServiceTests()
    {
        _keepers.SetupGet(k => k.IsAvailable).Returns(true);
        _keepers.Setup(k => k.HasAccount(It.IsAny<string>())).Returns(() => _accountExists);
        _keepers.Setup(k => k.CreateFolderAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).Callback(() => _steps.Add("folder")).Returns(Task.CompletedTask);
        _keepers.Setup(k => k.DeleteFolderAsync(It.IsAny<string>())).Callback(() => _steps.Add("delete folder")).Returns(Task.CompletedTask);
        _fileSystem.Setup(f => f.GrantSiteAccessAsync(It.IsAny<SiteAccessRequest>(), It.IsAny<CancellationToken>())).Callback(() => _steps.Add("grant")).ReturnsAsync(ApiResult.CreateSuccess());
        _fileSystem.Setup(f => f.RevokeSiteAccessAsync(It.IsAny<SiteAccessRequest>(), It.IsAny<CancellationToken>())).Callback((SiteAccessRequest access, CancellationToken _) => _steps.Add($"revoke {access.ApplicationPath}")).ReturnsAsync(true);

        Answer(() => new ApiResponseBase<EventTaskName> { Success = true, Data = _taskExists ? new() { Name = ApplicationConstants.SitesTaskName } : null });
        Answer(() => new SharePermissionListResponse { Success = true, Data = new() { Shares = ((SharePermissionParameters)_sent[^1]).Parameters.ShareTypes is null ? _shares : [.. _shares.Where(share => !_locked.Contains(share.Name) && !_unnamed.Contains(share.Name))] } });
        // One locked shared folder in the change, and DSM refuses all of it
        Answer(() => (_sent[^1] as SharePermissionParameters)?.Parameters.Permissions?.Any(share => _locked.Contains(share.Name)) == true
            ? new ApiResponseBase<object> { Success = false, Error = new() { Code = _shareRefusal } }
            : new() { Success = true });
    }

    void Answer<T>(Func<T> answer) where T : class, IApiResponse, new()
        => _dsmSession.Setup(s => s.ExecuteAsync<T>(It.IsAny<IApiParameters>(), It.IsAny<CancellationToken>())).ReturnsAsync((IApiParameters parameters, CancellationToken _) =>
        {
            _sent.Add(parameters);

            if (parameters.Method == _refusedMethod)
            {
                return new T();
            }

            if (parameters.Method is not ("list_by_user" or "get"))
            {
                _steps.Add($"{parameters.Name.Split('.')[^1]} {parameters.Method}");
            }

            return answer();
        });

    SiteAccountService CreateService() => new(_log, _dsmSession.Object, _fileSystem.Object, _keepers.Object, _localizer);

    static WebSiteConfiguration Site(string account = "", string folder = "blog") => new()
    {
        Name = "Blog",
        Account = account,
        ApplicationPath = $"/web/{folder}/Blog.dll",
        ApplicationRealPath = $"/volume1/web/{folder}/Blog.dll"
    };

    [Fact]
    public async Task PrepareAsync_MakesADisabledAccount_ThenAllItNeeds()
    {
        var site = Site(Account);

        Assert.True((await CreateService().PrepareAsync(site)).Success);

        // What an account of that name deleted in DSM left goes before the new one is there: at a next try, nothing would tell
        Assert.Equal(["delete folder", "User create", "folder", "Permission set_by_user_group", "grant"], _steps);

        var account = _sent.OfType<CoreUserCreateParameters>().Single().Parameters;
        Assert.Equal(site.Account, account.Name);
        Assert.Equal("now", account.Expired);
        Assert.True(account.Password.Length > 30);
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
    public async Task PrepareAsync_LeavesALockedFolderOut_AndSaysSo()
    {
        // DSM refuses the whole change when one is in it: no site could start on that NAS
        _shares = [new() { Name = "web" }, new() { Name = "photo" }, new() { Name = "vault" }];
        _locked = ["vault"];

        Assert.True((await CreateService().PrepareAsync(Site(Account))).Success);

        Assert.Equal([new SharePermission { Name = "photo", IsDenied = true }], _sent.OfType<SharePermissionParameters>().Last(call => call.Method == "set_by_user_group").Parameters.Permissions!);
        Assert.Contains(_log.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("vault", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PrepareAsync_Fails_WhenDsmRefusesForAnotherReason()
    {
        // Taken for a locked folder's, the refusal would let the site start with a shared folder open to it
        _shares = [new() { Name = "web" }, new() { Name = "vault" }];
        _locked = ["vault"];
        _shareRefusal = 105;

        Assert.False((await CreateService().PrepareAsync(Site(Account))).Success);
    }

    [Fact]
    public async Task PrepareAsync_RefusesASharedFolderOfAKindThePackageDoesNotName()
    {
        // Left out for not being in a list of the package's own, it stayed open to the site without DSM being asked
        _unnamed = ["photo"];

        Assert.True((await CreateService().PrepareAsync(Site(Account))).Success);

        Assert.Equal([new SharePermission { Name = "photo", IsDenied = true }], _sent.OfType<SharePermissionParameters>().Single(call => call.Method == "set_by_user_group").Parameters.Permissions!);
        Assert.DoesNotContain(_log.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task RemoveAsync_SaysThatALockedFolderKeepsItsRefusal()
    {
        _accountExists = true;
        _shares = [new() { Name = "web" }, new() { Name = "vault", IsDenied = true }];
        _locked = ["vault"];

        Assert.False(await CreateService().RemoveAsync(Site(Account)));

        // Asked, and refused: nothing is left to ask again
        Assert.Single(_steps, step => step == "Permission set_by_user_group");
        Assert.Contains("User delete", _steps);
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

        Assert.Equal(Account, site.Account);
        Assert.Equal(["folder", "Permission set_by_user_group", "grant"], _steps);
    }

    [Fact]
    public async Task PrepareAsync_StopsAtARefusedFolder_AndSaysWhy()
    {
        _fileSystem.Setup(f => f.GrantSiteAccessAsync(It.IsAny<SiteAccessRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(ApiResult.CreateFailure("not there"));

        var result = await CreateService().PrepareAsync(Site(Account));

        Assert.Equal("not there", result.Message);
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
    public async Task LaunchAsync_RunsThePackagesTask_AndNothingElse()
    {
        Assert.True((await CreateService().LaunchAsync(Site(Account))).Success);

        Assert.Equal(["EventScheduler run"], _steps);
        Assert.All(_sent.Cast<EventTaskParameters>(), call => Assert.Equal(ApplicationConstants.SitesTaskName, call.Parameters.Name));
    }

    [Fact]
    public async Task LaunchAsync_WithoutThePackagesTask_SaysHowToGetItBack()
    {
        // Deleted in DSM, or a package installed without its wizard: DSM answers success to the run of a missing task, and the
        // start waited half a minute for a keeper before saying nothing of use
        _taskExists = false;

        var result = await CreateService().LaunchAsync(Site(Account));

        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.SitesTaskMissing, ApplicationConstants.SitesTaskName], result.Message);
        Assert.Empty(_steps);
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
    public async Task MoveAsync_Fails_WhenDsmKeepsTheOldFolderOpenToTheSite()
    {
        // Saved all the same, the site went on writing in a folder another one could be given
        _accountExists = true;
        _fileSystem.Setup(f => f.RevokeSiteAccessAsync(It.IsAny<SiteAccessRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        Assert.False((await CreateService().MoveAsync(Site(Account), Site(Account, "blog2"))).Success);

        // Given all the same: undoing the move comes here too, and the site needs its folder back
        Assert.Contains("grant", _steps);
    }

    [Fact]
    public async Task RemoveAsync_DeletesTheFolderFirst_AndTheAccountAfterItsPermissions()
    {
        _accountExists = true;

        Assert.True(await CreateService().RemoveAsync(Site(Account)));

        // The start of another site would bring a keeper to a folder still there; the task ends a keeper the site's code froze,
        // once its folder is gone; permissions left behind would name nobody
        Assert.Equal(["delete folder", "EventScheduler run", "revoke /web/blog/Blog.dll", "Permission set_by_user_group", "User delete"], _steps);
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

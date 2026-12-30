using System.Text.Json;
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
    /// Those DSM lets nobody set, encrypted ones that are locked for instance: it stops at the first it meets, and names it.
    /// </summary>
    string[] _locked = [];

    /// <summary>
    /// What DSM answers to the first change of share permissions, and to that one only: a second would be let through.
    /// </summary>
    string? _refusal;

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
        Answer(() => new SharePermissionListResponse { Success = true, Data = new() { Shares = _shares } });
        Answer(() =>
        {
            if (_sent[^1] is not SharePermissionParameters { Parameters.Permissions: { } changes })
            {
                return new ApiResponseBase<object> { Success = true };
            }

            var locked = changes.Select(share => share.Name).FirstOrDefault(_locked.Contains);
            var refusal = _refusal ?? (locked is null ? null : Refused(3302, locked));
            _refusal = null;

            // Read from DSM's own text: a name misspelled in the class would leave the folder unknown
            return refusal is null ? new() { Success = true } : JsonSerializer.Deserialize<ApiResponseBase<object>>(refusal)!;
        });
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

    static string Refused(int code, string share) => $$$"""{"error":{"code":{{{code}}},"errors":{"fail_share":"{{{share}}}"}},"success":false}""";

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
    public async Task PrepareAsync_LeavesOutTheFoldersDsmNames_AndOnlyThose()
    {
        // DSM stops at the first it cannot set: no site could start on that NAS
        _shares = [new() { Name = "web" }, new() { Name = "vault" }, new() { Name = "photo" }, new() { Name = "safe" }];
        _locked = ["vault", "safe"];

        Assert.True((await CreateService().PrepareAsync(Site(Account))).Success);

        Assert.Equal([new SharePermission { Name = "photo", IsDenied = true }], _sent.OfType<SharePermissionParameters>().Last(call => call.Method == "set_by_user_group").Parameters.Permissions!);
        Assert.Contains(_log.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("vault, safe", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PrepareAsync_LeavesOutAFolderGoneSinceTheList()
    {
        _shares = [new() { Name = "web" }, new() { Name = "photo" }, new() { Name = "video" }];
        _refusal = Refused(402, "photo");

        Assert.True((await CreateService().PrepareAsync(Site(Account))).Success);
        Assert.Equal([new SharePermission { Name = "video", IsDenied = true }], _sent.OfType<SharePermissionParameters>().Last().Parameters.Permissions!);
    }

    [Theory]
    [InlineData(105, null)] // the caller has no right
    [InlineData(3300, "photo")] // the account is missing: DSM names the first folder all the same (measured)
    [InlineData(3302, "elsewhere")] // not in the change: leaving it out changes nothing, and would be asked for ever
    public async Task PrepareAsync_Fails_WhenTheRefusalIsNotOfAFolderItAskedFor(int code, string? share)
    {
        // Taken for a folder's, the refusal would let the site start with every shared folder open to it
        _refusal = share is null ? $$$"""{"error":{"code":{{{code}}}},"success":false}""" : Refused(code, share);

        Assert.False((await CreateService().PrepareAsync(Site(Account))).Success);
        Assert.Single(_steps, step => step == "Permission set_by_user_group");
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

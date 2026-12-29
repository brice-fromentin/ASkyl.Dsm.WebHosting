using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.Acl;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.FileStation;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.Acl;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Core.Acl;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.FileStation;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

/// <summary>
/// Verifies FileSystemService's DSM calls, made through IDsmSession.
/// </summary>
public class FileSystemServiceTests
{
    #region Constants

    // The only APIs FileSystemService may call: its setups answer no other
    static readonly string[] AllowedApis = ["SYNO.FileStation.List", "SYNO.Core.ACL"];

    #endregion

    readonly Mock<IDsmSession> _dsmSession;
    readonly Localizer _localizer = new();

    public FileSystemServiceTests()
    {
        _dsmSession = new Mock<IDsmSession>();
    }

    FileSystemService CreateService()
    {
        return new FileSystemService(_dsmSession.Object, NullLogger<FileSystemService>.Instance, _localizer);
    }

    void Answer<T>(T? response) where T : IApiResponse
        => _dsmSession.Setup(s => s.ExecuteAsync<T>(It.Is<IApiParameters>(p => AllowedApis.Contains(p.Name)), It.IsAny<CancellationToken>())).ReturnsAsync(response);

    void AnswerInTurn<T>(params T?[] responses) where T : IApiResponse
    {
        var sequence = _dsmSession.SetupSequence(s => s.ExecuteAsync<T>(It.Is<IApiParameters>(p => AllowedApis.Contains(p.Name)), It.IsAny<CancellationToken>()));

        foreach (var response in responses)
        {
            sequence = sequence.ReturnsAsync(response);
        }
    }

    List<IApiParameters> Sent() => [.. _dsmSession.Invocations.Select(invocation => invocation.Arguments[0]).OfType<IApiParameters>()];

    static FileStationShareAdditional CreateShareAdditional(string realPath)
    {
        return new FileStationShareAdditional
        {
            RealPath = realPath,
            Time = new FileStationTime { ModifyTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }
        };
    }

    static FileStationFileAdditional CreateFileAdditional(string realPath, long? size = null)
    {
        return new FileStationFileAdditional
        {
            RealPath = realPath,
            Size = size,
            Time = new FileStationTime { ModifyTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }
        };
    }

    #region GetSharedFoldersAsync

    [Fact]
    public async Task GetSharedFoldersAsync_Success_ReturnsSharedFolders()
    {
        // Arrange
        var service = CreateService();
        var shares = new FileStationListShareData
        {
            Shares =
            [
                new FileStationShare
                {
                    Name = "test",
                    Path = "/test",
                    IsDirectory = true,
                    Additional = CreateShareAdditional("/volume1/test")
                }
            ]
        };

        Answer(new FileStationListShareResponse { Success = true, Data = shares });

        // Act
        var result = await service.GetSharedFoldersAsync();

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.Value);
        Assert.Single(result.Value);
        Assert.Equal("test", result.Value[0].Name);
        Assert.Single(_dsmSession.Invocations);
    }

    [Fact]
    public async Task GetSharedFoldersAsync_AShareDsmDescribesOnlyInPart_IsLeftOut()
    {
        // One odd entry used to throw, and the whole listing failed with it
        var shares = new FileStationListShareData
        {
            Shares =
            [
                new FileStationShare { Name = "odd", Path = "/odd" },
                new FileStationShare { Name = "test", Path = "/test", Additional = CreateShareAdditional("/volume1/test") }
            ]
        };

        Answer(new FileStationListShareResponse { Success = true, Data = shares });

        var result = await CreateService().GetSharedFoldersAsync();

        Assert.True(result.Success);
        Assert.Equal("test", Assert.Single(result.Value!).Name);
    }

    [Fact]
    public async Task GetSharedFoldersAsync_ApiFailure_ReturnsFailureResult()
    {
        // Arrange
        var service = CreateService();
        Answer<FileStationListShareResponse>(null);

        // Act
        var result = await service.GetSharedFoldersAsync();

        // Assert
        Assert.False(result.Success);
    }

    #endregion

    #region GetDirectoryContentsAsync

    [Fact]
    public async Task GetDirectoryContentsAsync_DirectoryOnly_ReturnsDirectories()
    {
        // Arrange
        var service = CreateService();
        var files = new FileStationListData
        {
            Files =
            [
                new FileStationFile
                {
                    Name = "subdir",
                    Path = "/test/subdir",
                    IsDirectory = true,
                    Additional = CreateFileAdditional("/volume1/test/subdir")
                }
            ]
        };

        Answer(new FileStationListResponse { Success = true, Data = files });

        // Act
        var result = await service.GetDirectoryContentsAsync("/test", directoryOnly: true);

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.Value);
        Assert.Single(result.Value);
        Assert.Equal("subdir", result.Value[0].Name);
    }

    [Fact]
    public async Task GetDirectoryContentsAsync_WithFiles_MakesParallelCalls()
    {
        // Arrange
        var service = CreateService();
        var dirs = new FileStationListData
        {
            Files =
            [
                new FileStationFile
                {
                    Name = "subdir",
                    Path = "/test/subdir",
                    IsDirectory = true,
                    Additional = CreateFileAdditional("/volume1/test/subdir")
                }
            ]
        };
        var fileFiles = new FileStationListData
        {
            Files =
            [
                new FileStationFile
                {
                    Name = "app.dll",
                    Path = "/test/app.dll",
                    IsDirectory = false,
                    Additional = CreateFileAdditional("/volume1/test/app.dll", size: 1024)
                }
            ]
        };

        AnswerInTurn(
            new FileStationListResponse { Success = true, Data = dirs },
            new FileStationListResponse { Success = true, Data = dirs },
            new FileStationListResponse { Success = true, Data = fileFiles });

        // Act
        var result = await service.GetDirectoryContentsAsync("/test", directoryOnly: false);

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.Value);
        Assert.Equal(2, result.Value.Count);
    }

    [Fact]
    public async Task GetDirectoryContentsAsync_AnEntryDsmDescribesOnlyInPart_IsLeftOut()
    {
        var files = new FileStationListData
        {
            Files =
            [
                new FileStationFile { Name = "no-time", Path = "/test/no-time", IsDirectory = true, Additional = new() { RealPath = "/volume1/test/no-time" } },
                new FileStationFile { Name = "no-real-path", Path = "/test/no-real-path", IsDirectory = true, Additional = CreateFileAdditional(null!) },
                new FileStationFile { Name = "subdir", Path = "/test/subdir", IsDirectory = true, Additional = CreateFileAdditional("/volume1/test/subdir") }
            ]
        };

        Answer(new FileStationListResponse { Success = true, Data = files });
        var logger = new CapturingLogger<FileSystemService>();

        var result = await new FileSystemService(_dsmSession.Object, logger, _localizer).GetDirectoryContentsAsync("/test", directoryOnly: true);

        Assert.True(result.Success);
        Assert.Equal("subdir", Assert.Single(result.Value!).Name);
        Assert.Equal(["/test/no-time", "/test/no-real-path"], logger.Messages.Where(message => message.Contains("left out", StringComparison.Ordinal)).Select(message => message.Split(' ')[0]));
    }

    [Fact]
    public async Task GetDirectoryContentsAsync_APathTraversal_IsRefusedWithoutCallingDsm()
    {
        var result = await CreateService().GetDirectoryContentsAsync("/test/../etc", directoryOnly: true);

        Assert.False(result.Success);
        Assert.Empty(_dsmSession.Invocations);
    }

    [Theory]
    [InlineData("/test/%2e%2e")]
    [InlineData("/test/100%252f")]
    public async Task GetDirectoryContentsAsync_APercentSequenceInAName_IsListed(string path)
    {
        // No URL carries a path since the Web API went: the circuit hands it over verbatim, and the client form-encodes
        // it once, so DSM reads these as the characters they are, part of a name, never as a dot or a slash
        Answer(new FileStationListResponse { Success = true, Data = new() { Files = [] } });

        var result = await CreateService().GetDirectoryContentsAsync(path, directoryOnly: true);

        Assert.True(result.Success);
        Assert.Single(_dsmSession.Invocations);
    }

    #endregion

    #region GrantSiteAccessAsync

    static CoreAclRule Entry(string owner, int level, bool readData = true) => new()
    {
        OwnerType = FileSystemService.AclOwnerTypeGroup,
        OwnerName = owner,
        OwnerId = 101,
        PermissionType = FileSystemService.AclPermissionTypeAllow,
        Permission = new() { ReadData = readData, ExeFile = true },
        Inherit = new() { ThisFolder = true, ChildFiles = true, ChildFolders = true, AllDescendants = true },
        Level = level
    };

    static CoreAclGetResponse Acl(bool isInherited, params CoreAclRule[] entries)
        => new() { Success = true, Data = new() { IsAcl = true, IsInherited = isInherited, Acl = [.. entries] } };

    void SetupAcls(params CoreAclGetResponse[] folders)
    {
        AnswerInTurn(folders);
        Answer(new CoreAclSetResponse { Success = true, Data = new() { TaskId = "task" } });
        Answer(new CoreAclStatusResponse { Success = true, Data = new() { Finished = true } });
    }

    List<CoreAclSet> SetCalls() => [.. Sent().OfType<CoreAclSetParameters>().Select(p => p.Parameters)];

    [Fact]
    public async Task GrantSiteAccessAsync_PassesThroughEachFolderAbove_ReadsTheSiteFolder_AndKeepsTheirEntries()
    {
        // Arrange — the shared folder, a folder in between, the site's folder: as measured on the Virtual DSM
        var service = CreateService();
        var administrators = Entry("administrators", 0);
        var someone = Entry("someone", 0, readData: false);
        SetupAcls(
            Acl(isInherited: false, administrators),
            Acl(isInherited: true, administrators with { Level = 1 }),
            Acl(isInherited: true, administrators with { Level = 2 }, someone));

        // Act
        var result = await service.GrantSiteAccessAsync(new("/data/websites/blog/Blog.dll", "/volume1/data/websites/blog/Blog.dll"));

        // Assert — set replaces the explicit entries, so each one goes back; inherited ones are DSM's to keep
        Assert.True(result.Success);
        var sets = SetCalls();
        Assert.Equal(["/data", "/data/websites", "/data/websites/blog"], sets.Select(s => s.DirPaths));
        Assert.Equal(["/volume1/data", "/volume1/data/websites", "/volume1/data/websites/blog"], sets.Select(s => s.FilePath));
        Assert.Equal([false, true, true], sets.Select(s => s.Inherited));
        Assert.Equal(["administrators", "http"], sets[0].Rules.Select(r => r.OwnerName));
        Assert.Equal(["http"], sets[1].Rules.Select(r => r.OwnerName));
        Assert.Equal(["someone", "http"], sets[2].Rules.Select(r => r.OwnerName));
        Assert.All(sets.SelectMany(s => s.Rules), r => Assert.Null(r.Level));

        // Folders above: passage only, on that folder only. The site's folder: Read, inherited by everything in it
        var traverse = sets[0].Rules[^1];
        Assert.Equal(new CoreAclPermission { ExeFile = true }, traverse.Permission);
        Assert.Equal(new CoreAclInherit { ThisFolder = true }, traverse.Inherit);
        Assert.Equal(traverse, sets[1].Rules[^1]);
        var read = sets[2].Rules[^1];
        Assert.Equal(new CoreAclPermission { ReadData = true, ExeFile = true, ReadAttr = true, ReadExtAttr = true, ReadPerm = true }, read.Permission);
        Assert.Equal(new CoreAclInherit { ThisFolder = true, ChildFiles = true, ChildFolders = true, AllDescendants = true }, read.Inherit);
    }

    [Fact]
    public async Task GrantSiteAccessAsync_SendsEveryPermissionKey_AndOwnerIdButNotLevel()
    {
        // DSM refused a rule whose permission object lacked keys (403), and its own editor sends owner_id back
        var service = CreateService();
        SetupAcls(Acl(isInherited: false, Entry("administrators", 0)), Acl(isInherited: true));

        await service.GrantSiteAccessAsync(new("/data/blog/Blog.dll", "/volume1/data/blog/Blog.dll"));

        var form = Uri.UnescapeDataString(await Sent().OfType<CoreAclSetParameters>().First().ToContent().ReadAsStringAsync());
        Assert.Contains("\"owner_id\":101", form, StringComparison.Ordinal);
        Assert.Contains("\"write_data\":false", form, StringComparison.Ordinal);
        Assert.DoesNotContain("\"level\"", form, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GrantSiteAccessAsync_LeavesAFolderWithItsOwnHttpEntryAlone()
    {
        // An http entry someone set is theirs: replacing it could lift a deny or take away what they gave
        var service = CreateService();
        SetupAcls(Acl(isInherited: false, Entry("administrators", 0), Entry(FileSystemService.AclOwnerNameHttp, 0)), Acl(isInherited: true));

        var result = await service.GrantSiteAccessAsync(new("/data/blog/Blog.dll", "/volume1/data/blog/Blog.dll"));

        Assert.True(result.Success);
        Assert.Equal(["/data/blog"], SetCalls().Select(s => s.DirPaths));
    }

    [Fact]
    public async Task GrantSiteAccessAsync_TurnsItsOwnPassageIntoRead_WhenThatFolderNowHoldsASite()
    {
        // /data/websites holds a deeper site's passage-only entry, and now a site's dll: left alone, the dll stays unreadable
        var service = CreateService();
        CoreAclRule passage = new()
        {
            OwnerType = FileSystemService.AclOwnerTypeGroup,
            OwnerName = FileSystemService.AclOwnerNameHttp,
            OwnerId = 1023,
            PermissionType = FileSystemService.AclPermissionTypeAllow,
            Permission = new() { ExeFile = true },
            Inherit = new() { ThisFolder = true },
            Level = 0
        };
        SetupAcls(Acl(isInherited: false, Entry("administrators", 0), passage), Acl(isInherited: true, Entry("administrators", 1), passage));

        var result = await service.GrantSiteAccessAsync(new("/data/websites/App.dll", "/volume1/data/websites/App.dll"));

        // The shared folder keeps its passage; the site's folder trades it for Read, nothing else changes
        Assert.True(result.Success);
        var set = Assert.Single(SetCalls());
        Assert.Equal("/data/websites", set.DirPaths);
        var http = Assert.Single(set.Rules);
        Assert.True(http.Permission.ReadData);
        Assert.True(http.Inherit.AllDescendants);
    }

    [Fact]
    public async Task GrantSiteAccessAsync_WritesNothing_WhenAFolderUsesLinuxPermissions()
    {
        // Measured: an ACL written there converted the folder and gave the admin root's rights, yet the dll stayed unreadable
        var service = CreateService();
        var linux = Acl(isInherited: false, Entry("admin", 0));
        linux.Data!.IsAcl = false;
        SetupAcls(Acl(isInherited: false, Entry("administrators", 0)), linux, Acl(isInherited: true));

        var result = await service.GrantSiteAccessAsync(new("/data/copied/site/App.dll", "/volume1/data/copied/site/App.dll"));

        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.SiteFolderNotAcl, "/data/copied/site/App.dll"], result.Message);
        Assert.Empty(SetCalls());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GrantSiteAccessAsync_WritesNothing_WhenAnAclAnswerLacksWhatSetRelies(bool missingLevel)
    {
        // Without a level, every explicit entry would be dropped and set would wipe them; without is_inherited, the
        // folder would be cut off from its parent. Neither shape was seen on DSM 7.2.2: refused, not guessed
        var service = CreateService();
        var incomplete = Acl(isInherited: true, Entry("administrators", 0));

        if (missingLevel)
        {
            incomplete.Data!.Acl = [Entry("administrators", 0) with { Level = null }];
        }
        else
        {
            incomplete.Data!.IsInherited = null;
        }

        SetupAcls(Acl(isInherited: false, Entry("administrators", 0)), incomplete);

        var result = await service.GrantSiteAccessAsync(new("/data/site/App.dll", "/volume1/data/site/App.dll"));

        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.SiteAccessGrantFailed, "/data/site/App.dll"], result.Message);
        Assert.Empty(SetCalls());
    }

    [Fact]
    public async Task GrantSiteAccessAsync_StopsAtTheFirstRefusal()
    {
        var service = CreateService();
        SetupAcls(Acl(isInherited: false), Acl(isInherited: true));
        Answer(new CoreAclSetResponse { Success = false });

        var result = await service.GrantSiteAccessAsync(new("/data/blog/Blog.dll", "/volume1/data/blog/Blog.dll"));

        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.SiteAccessGrantFailed, "/data/blog/Blog.dll"], result.Message);
        Assert.Single(SetCalls());
    }

    [Theory]
    [InlineData("/data/blog/Blog.dll", "/volume1/other/blog/Blog.dll")]
    [InlineData("/data/../etc/Blog.dll", "/volume1/data/../etc/Blog.dll")]
    [InlineData("data/blog/Blog.dll", "/volume1/data/blog/Blog.dll")]
    [InlineData("/Blog.dll", "/volume1/Blog.dll")]
    [InlineData("/data/App.dll", "/volume1/data/App.dll")]
    public async Task GrantSiteAccessAsync_RefusesPathsItCannotTrust_WithoutCallingDsm(string applicationPath, string realPath)
    {
        // Both paths come from the browser: the share path must be the real path's tail, inside a shared folder. At the
        // root of its share, the last row, the site's folder is the share itself: Read there would open every file in it
        var service = CreateService();

        var result = await service.GrantSiteAccessAsync(new(applicationPath, realPath));

        Assert.False(result.Success);
        Assert.Empty(_dsmSession.Invocations);
    }

    #endregion
}

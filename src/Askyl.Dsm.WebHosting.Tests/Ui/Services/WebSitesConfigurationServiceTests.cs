using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

[Trait("Category", "FileSystem")]
public class WebSitesConfigurationServiceTests : IDisposable
{
    readonly string _configFilePath;
    readonly string _tempDir;

    public WebSitesConfigurationServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"asm_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _configFilePath = Path.Combine(_tempDir, WebSitesConfigurationService.ConfigurationFileName);
    }

    WebSitesConfigurationService CreateService()
    {
        return new WebSitesConfigurationService(NullLogger<WebSitesConfigurationService>.Instance, _tempDir);
    }

    void SetupEmptyConfig()
    {
        EnsureConfigFileDeleted();
        var config = new WebSitesConfiguration { Sites = [] };
        WriteConfigFile(config);
    }

    void SetupConfigWithSites(List<WebSiteConfiguration> sites)
    {
        EnsureConfigFileDeleted();
        var config = new WebSitesConfiguration { Sites = sites };
        WriteConfigFile(config);
    }

    void WriteConfigFile(WebSitesConfiguration config)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(config, System.Text.Json.JsonSerializerOptions.Default);
        File.WriteAllText(_configFilePath, json);
    }

    void EnsureConfigFileDeleted()
    {
        try
        {
            if (File.Exists(_configFilePath))
            {
                var backupPath = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.json");
                File.Move(_configFilePath, backupPath);
            }
        }
        catch
        {
            // Best-effort
        }
    }

    public void Dispose()
    {
        try
        {
            if (File.Exists(_configFilePath))
            {
                File.Delete(_configFilePath);
            }
        }
        catch
        {
            // Best-effort
        }

        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort
        }
    }

    #region GetAllSitesAsync

    [Fact]
    public async Task GetAllSitesAsync_ReturnsEmpty_WhenNoConfigFile()
    {
        // Arrange
        EnsureConfigFileDeleted();
        var service = CreateService();

        // Act
        var result = await service.GetAllSitesAsync();

        // Assert
        Assert.Empty(result);
    }

    [Fact]
    public async Task GetAllSitesAsync_ReturnsSites_WhenConfigExists()
    {
        // Arrange
        var sites = new List<WebSiteConfiguration>
        {
            new() { Id = Guid.NewGuid(), Name = "Site1", ApplicationPath = "/volume1/web/site1" },
            new() { Id = Guid.NewGuid(), Name = "Site2", ApplicationPath = "/volume1/web/site2" }
        };
        SetupConfigWithSites(sites);
        var service = CreateService();

        // Act
        var result = await service.GetAllSitesAsync();

        // Assert
        var resultList = result.ToList();
        Assert.Equal(2, resultList.Count);
        Assert.Contains(resultList, s => s.Name == "Site1");
        Assert.Contains(resultList, s => s.Name == "Site2");
    }

    [Fact]
    public async Task GetAllSitesAsync_LoadsAFileWrittenByAnOlderRelease()
    {
        // Earlier releases also wrote createdAt, lastModified and version, which nothing reads any more
        File.WriteAllText(_configFilePath, """
            {
              "sites": [ { "name": "Legacy", "applicationPath": "/volume1/web/legacy" } ],
              "createdAt": "2026-01-01T00:00:00Z",
              "lastModified": "2026-01-02T00:00:00Z",
              "version": "1.0"
            }
            """);

        var site = Assert.Single(await CreateService().GetAllSitesAsync());

        Assert.Equal("Legacy", site.Name);
    }

    #endregion

    #region AddSiteAsync

    [Fact]
    public async Task AddSiteAsync_AddsNewSite()
    {
        // Arrange
        SetupEmptyConfig();
        var service = CreateService();
        var newSite = new WebSiteConfiguration
        {
            Name = "NewSite",
            ApplicationPath = "/volume1/web/new"
        };

        // Act
        await service.AddSiteAsync(newSite);

        // Assert
        Assert.NotEqual(Guid.Empty, newSite.Id);

        var loaded = await service.GetAllSitesAsync();
        var loadedList = loaded.ToList();
        Assert.Single(loadedList);
        Assert.Equal("NewSite", loadedList[0].Name);
    }

    [Fact]
    public async Task AddSiteAsync_Throws_WhenDuplicateName()
    {
        // Arrange
        var existingSite = new WebSiteConfiguration
        {
            Id = Guid.NewGuid(),
            Name = "ExistingSite",
            ApplicationPath = "/volume1/web/existing"
        };
        SetupConfigWithSites([existingSite]);
        var service = CreateService();

        var duplicateSite = new WebSiteConfiguration
        {
            Name = "ExistingSite",
            ApplicationPath = "/volume1/web/duplicate"
        };

        // Act & Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddSiteAsync(duplicateSite));
        Assert.Contains("already exists", exception.Message);
    }

    #endregion

    #region UpdateSiteAsync

    [Fact]
    public async Task UpdateSiteAsync_UpdatesExistingSite()
    {
        // Arrange
        var existingSite = new WebSiteConfiguration
        {
            Id = Guid.NewGuid(),
            Name = "OriginalName",
            ApplicationPath = "/volume1/web/original"
        };
        SetupConfigWithSites([existingSite]);
        var service = CreateService();

        var updatedSite = new WebSiteConfiguration
        {
            Id = existingSite.Id,
            Name = "UpdatedName",
            ApplicationPath = "/volume1/web/updated"
        };

        // Act
        await service.UpdateSiteAsync(updatedSite);

        // Assert
        var loaded = Assert.Single(await service.GetAllSitesAsync());
        Assert.Equal(existingSite.Id, loaded.Id);
        Assert.Equal("UpdatedName", loaded.Name);
        Assert.Equal("/volume1/web/updated", loaded.ApplicationPath);
    }

    [Fact]
    public async Task UpdateSiteAsync_Throws_WhenNotFound()
    {
        // Arrange
        SetupEmptyConfig();
        var service = CreateService();
        var site = new WebSiteConfiguration
        {
            Id = Guid.NewGuid(),
            Name = "NonExistent"
        };

        // Act & Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateSiteAsync(site));
        Assert.Contains("not found", exception.Message);
    }

    #endregion

    #region AtomicWrite

    [Fact]
    public async Task SaveConfiguration_UsesAtomicWrite_AndProducesValidJson()
    {
        // Arrange
        SetupEmptyConfig();
        var service = CreateService();
        string tempFilePath = _configFilePath + WebSitesConfigurationService.ConfigurationTempExtension;

        // Act
        var newSite = new WebSiteConfiguration
        {
            Name = "AtomicTest",
            ApplicationPath = "/volume1/web/atomic"
        };
        await service.AddSiteAsync(newSite);

        // Assert - config file exists and is valid JSON
        Assert.True(File.Exists(_configFilePath));
        var jsonContent = File.ReadAllText(_configFilePath);
        var loadedConfig = System.Text.Json.JsonSerializer.Deserialize<WebSitesConfiguration>(jsonContent, WebSitesConfigurationService.IndentedJsonOptions);
        Assert.NotNull(loadedConfig);
        Assert.Single(loadedConfig!.Sites);
        Assert.Equal("AtomicTest", loadedConfig.Sites[0].Name);

        // Assert - temp file was cleaned up
        Assert.False(File.Exists(tempFilePath), "Temp file should be cleaned up after atomic write");
    }

    [Fact]
    public async Task SaveConfiguration_LeavesTheFileReadableByItsOwnerOnly()
    {
        // Environment values, connection strings among them: the default umask left the file readable by every account
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        const UnixFileMode openToAll = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        var tempFilePath = _configFilePath + WebSitesConfigurationService.ConfigurationTempExtension;

        // A file an older release wrote, and the temporary file a crash left behind: both open to every account
        SetupEmptyConfig();
        File.SetUnixFileMode(_configFilePath, openToAll);
        File.WriteAllText(tempFilePath, String.Empty);
        File.SetUnixFileMode(tempFilePath, openToAll);

        await CreateService().AddSiteAsync(new WebSiteConfiguration { Name = "Secret", ApplicationPath = "/volume1/web/secret" });

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(_configFilePath));
    }

    #endregion

    #region RemoveSiteAsync

    [Fact]
    public async Task RemoveSiteAsync_RemovesExistingSite()
    {
        // Arrange
        var siteId = Guid.NewGuid();
        var sites = new List<WebSiteConfiguration>
        {
            new() { Id = siteId, Name = "ToRemove", ApplicationPath = "/volume1/web/remove" },
            new() { Id = Guid.NewGuid(), Name = "Keep", ApplicationPath = "/volume1/web/keep" }
        };
        SetupConfigWithSites(sites);
        var service = CreateService();

        // Act
        await service.RemoveSiteAsync(siteId);

        // Assert
        var loaded = await service.GetAllSitesAsync();
        var loadedList = loaded.ToList();
        Assert.Single(loadedList);
        Assert.Equal("Keep", loadedList[0].Name);
    }

    [Fact]
    public async Task RemoveSiteAsync_Throws_WhenNotFound()
    {
        // Arrange
        SetupEmptyConfig();
        var service = CreateService();

        // Act & Assert
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RemoveSiteAsync(Guid.NewGuid()));
        Assert.Contains("not found", exception.Message);
    }

    #endregion

    #region Unreadable File

    [Theory]
    [InlineData("{ this is not json")]
    [InlineData("")]
    [InlineData(" \n\t ")]
    [InlineData("null")]
    public async Task GetAllSitesAsync_WhenTheFileIsCorrupted_FailsAndLeavesTheFileAlone(string damaged)
    {
        // The file is the only copy of the truth: an unreadable one must not load as empty, stopping every site silently
        // and letting the next write persist that emptiness. Empty is how a power cut leaves a file whose data never
        // reached the disk; the application writes neither it nor null.
        File.WriteAllText(_configFilePath, damaged);

        var service = CreateService();

        await Assert.ThrowsAnyAsync<Exception>(() => service.GetAllSitesAsync());

        // Untouched: nothing renamed aside, nothing to hunt for, the bytes still there to be fixed.
        Assert.Equal(damaged, File.ReadAllText(_configFilePath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.bak"));
    }

    [Theory]
    [InlineData("{ this is not json")]
    [InlineData("")]
    [InlineData(" \n\t ")]
    [InlineData("null")]
    public async Task AddSiteAsync_WhenTheFileIsCorrupted_RefusesToWriteOverIt(string damaged)
    {
        // The destructive half: a load that answers "empty" makes the next write look legitimate.
        File.WriteAllText(_configFilePath, damaged);

        var service = CreateService();

        await Assert.ThrowsAnyAsync<Exception>(
            () => service.AddSiteAsync(new WebSiteConfiguration { Name = "New", ApplicationPath = _tempDir, InternalPort = 5001, HostName = "new.local" }));

        Assert.Equal(damaged, File.ReadAllText(_configFilePath));
    }

    [Fact]
    public async Task GetAllSitesAsync_AfterAFailedLoad_AnswersOnceTheFileIsFixed()
    {
        // The load runs under the lock: a throw that kept it would hang every later call, the repaired file never read
        File.WriteAllText(_configFilePath, "{ this is not json");

        var service = CreateService();

        await Assert.ThrowsAnyAsync<Exception>(() => service.GetAllSitesAsync());

        File.Delete(_configFilePath);

        Assert.Empty(await service.GetAllSitesAsync().WaitAsync(TimeSpan.FromSeconds(5)));
    }

    #endregion

    #region Failed Save

    [Fact]
    public async Task RemoveSiteAsync_WhenTheSaveFails_LeavesTheSiteRetrievableAndTheRemovalRetryable()
    {
        // Every mutator changes the cache before writing: a failed write must not leave it describing a file never written.
        var site = new WebSiteConfiguration { Name = "Doomed", ApplicationPath = _tempDir, InternalPort = 5001, HostName = "doomed.local" };
        var bystander = new WebSiteConfiguration { Name = "Bystander", ApplicationPath = _tempDir, InternalPort = 5002, HostName = "bystander.local" };

        SetupEmptyConfig();

        var service = CreateService();

        await service.AddSiteAsync(site);
        await service.AddSiteAsync(bystander);

        // A directory where the atomic save wants its temporary file: the write fails and the real
        // configuration file is left untouched.
        var obstruction = _configFilePath + WebSitesConfigurationService.ConfigurationTempExtension;

        Directory.CreateDirectory(obstruction);

        await Assert.ThrowsAnyAsync<Exception>(() => service.RemoveSiteAsync(site.Id));

        // The disk still has it, so the service must still report it.
        Assert.Contains(await service.GetAllSitesAsync(), s => s.Name == "Doomed");

        // And nothing else may have moved: dropping the cache instead passes the assertion above, not this one.
        Assert.Contains(await service.GetAllSitesAsync(), s => s.Name == "Bystander");

        // And once whatever blocked the write is gone, the removal must actually work.
        Directory.Delete(obstruction);

        await service.RemoveSiteAsync(site.Id);

        Assert.DoesNotContain(await service.GetAllSitesAsync(), s => s.Name == "Doomed");
        Assert.DoesNotContain("Doomed", File.ReadAllText(_configFilePath), StringComparison.Ordinal);
        Assert.Contains("Bystander", File.ReadAllText(_configFilePath), StringComparison.Ordinal);
    }

    #endregion
}

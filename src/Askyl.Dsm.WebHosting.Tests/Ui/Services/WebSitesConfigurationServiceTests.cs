using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.JSON;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.Extensions.Logging;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

[Trait("Category", "FileSystem")]
public class WebSitesConfigurationServiceTests : IDisposable
{
    readonly Mock<ILogger<ILogWebSitesConfigurationService>> _logger;
    readonly string _configFilePath;
    readonly string _tempDir;

    public WebSitesConfigurationServiceTests()
    {
        _logger = new Mock<ILogger<ILogWebSitesConfigurationService>>();
        _tempDir = Path.Combine(Path.GetTempPath(), $"asm_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _configFilePath = Path.Combine(_tempDir, WebSiteConstants.ConfigurationFileName);
    }

    WebSitesConfigurationService CreateService()
    {
        return new WebSitesConfigurationService(_logger.Object, _tempDir);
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
    public async Task GetAllSitesAsync_ASiteSavedBeforeTheGarbageCollectorSetting_GetsLowMemory()
    {
        // A websites.json from 0.8.4 or earlier has no such field: those sites must get the NAS's default
        EnsureConfigFileDeleted();
        File.WriteAllText(_configFilePath, $$"""{ "Sites": [ { "Id": "{{Guid.NewGuid()}}", "Name": "Older" } ] }""");
        var service = CreateService();

        var site = (await service.GetAllSitesAsync()).Single();

        Assert.Equal(GarbageCollectorMode.LowMemory, site.GarbageCollector);
    }

    #endregion

    #region GetSiteAsync

    [Fact]
    public async Task GetSiteAsync_ReturnsSite_WhenExists()
    {
        // Arrange
        var siteId = Guid.NewGuid();
        var sites = new List<WebSiteConfiguration>
        {
            new() { Id = siteId, Name = "TestSite", ApplicationPath = "/volume1/web/test" }
        };
        SetupConfigWithSites(sites);
        var service = CreateService();

        // Act
        var result = await service.GetSiteAsync(siteId);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("TestSite", result.Name);
        Assert.Equal(siteId, result.Id);
    }

    [Fact]
    public async Task GetSiteAsync_ReturnsNull_WhenNotFound()
    {
        // Arrange
        SetupEmptyConfig();
        var service = CreateService();

        // Act
        var result = await service.GetSiteAsync(Guid.NewGuid());

        // Assert
        Assert.Null(result);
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
        var loaded = await service.GetSiteAsync(existingSite.Id);
        Assert.NotNull(loaded);
        Assert.Equal("UpdatedName", loaded!.Name);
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
        string tempFilePath = _configFilePath + WebSiteConstants.ConfigurationTempExtension;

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
        var loadedConfig = System.Text.Json.JsonSerializer.Deserialize<WebSitesConfiguration>(jsonContent, JsonOptionsCache.WriteIndented);
        Assert.NotNull(loadedConfig);
        Assert.Single(loadedConfig!.Sites);
        Assert.Equal("AtomicTest", loadedConfig.Sites[0].Name);

        // Assert - temp file was cleaned up
        Assert.False(File.Exists(tempFilePath), "Temp file should be cleaned up after atomic write");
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

    [Fact]
    public async Task GetAllSitesAsync_WhenTheFileIsCorrupted_FailsAndLeavesTheFileAlone()
    {
        // The file is the only copy of the truth: an unreadable one must not load as empty, stopping every site silently
        // and letting the next write persist that emptiness.
        const string damaged = "{ this is not json";

        File.WriteAllText(_configFilePath, damaged);

        var service = CreateService();

        await Assert.ThrowsAnyAsync<Exception>(() => service.GetAllSitesAsync());

        // Untouched: nothing renamed aside, nothing to hunt for, the bytes still there to be fixed.
        Assert.Equal(damaged, File.ReadAllText(_configFilePath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.bak"));
    }

    [Fact]
    public async Task AddSiteAsync_WhenTheFileIsCorrupted_RefusesToWriteOverIt()
    {
        // The destructive half: a load that answers "empty" makes the next write look legitimate.
        const string damaged = "{ this is not json";

        File.WriteAllText(_configFilePath, damaged);

        var service = CreateService();

        await Assert.ThrowsAnyAsync<Exception>(
            () => service.AddSiteAsync(new WebSiteConfiguration { Name = "New", ApplicationPath = _tempDir, InternalPort = 5001, HostName = "new.local" }));

        Assert.Equal(damaged, File.ReadAllText(_configFilePath));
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
        var obstruction = _configFilePath + WebSiteConstants.ConfigurationTempExtension;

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

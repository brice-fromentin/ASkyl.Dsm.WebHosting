using System.Text.Json;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.JSON;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Logging;

namespace Askyl.Dsm.WebHosting.Ui.Services;

public class WebSitesConfigurationService(ILogger<ILogWebSitesConfigurationService> logger, string? configurationDirectory = null)
{
    #region Fields

    private readonly SemaphoreSlim _lock = new(1, 1);

    private readonly string _configurationFilePath = Path.Combine(configurationDirectory ?? AppContext.BaseDirectory, WebSiteConstants.ConfigurationFileName);

    private WebSitesConfiguration? _cachedConfiguration;

    private volatile bool _initialized = false;

    #endregion

    #region Initialization

    /// <summary>
    /// Initializes the service and loads the configuration once; runs under <c>_lock</c>.
    /// </summary>
    private async Task EnsureInitializedAndLoadedAsync(CancellationToken cancellationToken)
    {
        if (!_initialized)
        {
            await EnsureServiceInitializationAsync();
        }

        if (_cachedConfiguration == null)
        {
            _cachedConfiguration = await LoadConfigurationAsync(cancellationToken);
            logger.ConfigurationLoadedAndCached(_cachedConfiguration.Sites.Count);
        }
    }

    /// <summary>
    /// Validates critical paths and initializes the service.
    /// </summary>
    private async Task EnsureServiceInitializationAsync()
    {
        var baseDirectory = AppContext.BaseDirectory;

        if (!Directory.Exists(baseDirectory))
        {
            throw new DirectoryNotFoundException($"Application base directory does not exist: {baseDirectory}");
        }

        // The configuration file is saved here
        try
        {
            var testPath = Path.Combine(baseDirectory, ApplicationConstants.WriteTestFileName);
            File.WriteAllText(testPath, "");
            File.Delete(testPath);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new UnauthorizedAccessException($"Insufficient permissions to write to application directory: {baseDirectory}", ex);
        }

        logger.ServiceInitializationCompleted(baseDirectory);
        _initialized = true;
    }

    #endregion

    #region Configuration Management

    private async Task<WebSitesConfiguration> LoadConfigurationAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_configurationFilePath))
        {
            logger.ConfigurationFileNotFound();
            return new();
        }

        try
        {
            var jsonContent = await File.ReadAllTextAsync(_configurationFilePath, cancellationToken);

            if (String.IsNullOrWhiteSpace(jsonContent))
            {
                logger.ConfigurationFileEmpty();
                return new();
            }

            var collection = JsonSerializer.Deserialize<WebSitesConfiguration>(jsonContent, JsonOptionsCache.WriteIndented);

            if (collection is null)
            {
                logger.ConfigurationDeserializationNull();
                return new();
            }

            logger.ConfigurationLoadedSuccessfully(collection.Sites.Count);
            return collection;
        }
        catch (JsonException jsonEx)
        {
            logger.ConfigurationCorrupted(jsonEx);

            throw;
        }
        catch (Exception ex)
        {
            logger.FailedToLoadConfiguration(ex, _configurationFilePath);

            throw;
        }
    }

    private async Task SaveConfigurationAsync(WebSitesConfiguration collection, CancellationToken cancellationToken)
    {
        string tempPath = _configurationFilePath + WebSiteConstants.ConfigurationTempExtension;

        try
        {
            collection.LastModified = DateTime.UtcNow;
            var jsonContent = JsonSerializer.Serialize(collection, JsonOptionsCache.WriteIndented);

            await File.WriteAllTextAsync(tempPath, jsonContent, cancellationToken);
            File.Move(tempPath, _configurationFilePath, true);

            logger.ConfigurationSaved(_configurationFilePath);
        }
        catch (Exception ex)
        {
            logger.FailedToSaveConfiguration(ex, _configurationFilePath);

            // The cache is kept, not dropped: each mutator undoes its own change, so it still matches the file
            throw;
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    #endregion

    #region Site Retrieval

    public async Task<WebSiteConfiguration?> GetSiteAsync(Guid siteId, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);

        try
        {
            await EnsureInitializedAndLoadedAsync(cancellationToken);
            return _cachedConfiguration!.Sites.FirstOrDefault(s => s.Id == siteId);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<IEnumerable<WebSiteConfiguration>> GetAllSitesAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);

        try
        {
            await EnsureInitializedAndLoadedAsync(cancellationToken);
            return [.. _cachedConfiguration!.Sites];
        }
        finally
        {
            _lock.Release();
        }
    }

    #endregion

    #region Site Modification

    public async Task AddSiteAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);

        try
        {
            await EnsureInitializedAndLoadedAsync(cancellationToken);

            if (_cachedConfiguration!.Sites.Any(s => s.Name == site.Name))
            {
                throw new InvalidOperationException($"Site with name '{site.Name}' already exists");
            }

            site.Id = Guid.NewGuid();
            _cachedConfiguration.Sites.Add(site);

            try
            {
                await SaveConfigurationAsync((WebSitesConfiguration)_cachedConfiguration, cancellationToken);
            }
            catch
            {
                _cachedConfiguration.Sites.Remove(site);

                throw;
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task UpdateSiteAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);

        try
        {
            await EnsureInitializedAndLoadedAsync(cancellationToken);
            var existingSiteIndex = _cachedConfiguration!.Sites.FindIndex(s => s.Id == site.Id);

            if (existingSiteIndex == -1)
            {
                throw new InvalidOperationException($"Site with Id '{site.Id}' not found");
            }

            if (_cachedConfiguration.Sites.Any(s => s.Name == site.Name && s.Id != site.Id))
            {
                throw new InvalidOperationException($"Site with name '{site.Name}' already exists");
            }

            var previousSite = _cachedConfiguration.Sites[existingSiteIndex];

            _cachedConfiguration.Sites[existingSiteIndex] = site;

            try
            {
                await SaveConfigurationAsync((WebSitesConfiguration)_cachedConfiguration, cancellationToken);
            }
            catch
            {
                _cachedConfiguration.Sites[existingSiteIndex] = previousSite;

                throw;
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task RemoveSiteAsync(Guid siteId, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);

        try
        {
            await EnsureInitializedAndLoadedAsync(cancellationToken);
            var siteIndex = _cachedConfiguration!.Sites.FindIndex(s => s.Id == siteId);

            if (siteIndex < 0)
            {
                throw new InvalidOperationException($"Site with Id '{siteId}' not found");
            }

            var site = _cachedConfiguration.Sites[siteIndex];

            _cachedConfiguration.Sites.RemoveAt(siteIndex);

            try
            {
                await SaveConfigurationAsync((WebSitesConfiguration)_cachedConfiguration, cancellationToken);
            }
            catch
            {
                _cachedConfiguration.Sites.Insert(siteIndex, site);

                throw;
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    #endregion
}

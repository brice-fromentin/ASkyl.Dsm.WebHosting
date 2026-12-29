using System.Text.Json;
using Askyl.Dsm.WebHosting.Ui.Constants.JSON;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;

namespace Askyl.Dsm.WebHosting.Ui.Services;

public partial class WebSitesConfigurationService(ILogger<WebSitesConfigurationService> logger, string? configurationDirectory = null)
{
    #region Constants

    internal static readonly JsonSerializerOptions IndentedJsonOptions = new(JsonOptionsCache.Options) { WriteIndented = true };

    internal const string ConfigurationFileName = "websites.json";

    /// <summary>
    /// Temporary file of the atomic write.
    /// </summary>
    internal const string ConfigurationTempExtension = ".tmp";

    private const string NullConfigurationMessage = "The configuration file holds null";

    /// <summary>
    /// Owner-only: the file holds environment values, connection strings among them.
    /// </summary>
    private const UnixFileMode ConfigurationFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    #endregion

    #region Fields

    private readonly SemaphoreSlim _lock = new(1, 1);

    private readonly string _configurationFilePath = Path.Combine(configurationDirectory ?? AppContext.BaseDirectory, ConfigurationFileName);

    private WebSitesConfiguration? _cachedConfiguration;

    #endregion

    #region Initialization

    /// <summary>
    /// Loads the configuration once; runs under <c>_lock</c>. An unwritable folder surfaces at the first save.
    /// </summary>
    private async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        if (_cachedConfiguration == null)
        {
            _cachedConfiguration = await LoadConfigurationAsync(cancellationToken);
            LogConfigurationLoadedAndCached(_cachedConfiguration.Sites.Count);
        }
    }

    #endregion

    #region Configuration Management

    private async Task<WebSitesConfiguration> LoadConfigurationAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_configurationFilePath))
        {
            LogConfigurationFileNotFound();
            return new();
        }

        try
        {
            var jsonContent = await File.ReadAllTextAsync(_configurationFilePath, cancellationToken);

            // An empty file, the shape a power cut leaves, fails here as invalid JSON: loaded as "no sites", the next save
            // would replace every site. The application writes neither it nor null
            var collection = JsonSerializer.Deserialize<WebSitesConfiguration>(jsonContent, IndentedJsonOptions)
                ?? throw new JsonException(NullConfigurationMessage);

            LogConfigurationLoadedSuccessfully(collection.Sites.Count);
            return collection;
        }
        catch (JsonException jsonEx)
        {
            LogConfigurationCorrupted(jsonEx);

            throw;
        }
        catch (Exception ex)
        {
            LogFailedToLoadConfiguration(ex, _configurationFilePath);

            throw;
        }
    }

    private async Task SaveConfigurationAsync(WebSitesConfiguration collection, CancellationToken cancellationToken)
    {
        string tempPath = _configurationFilePath + ConfigurationTempExtension;

        try
        {
            // On the disk before the rename: renamed first, a power cut can leave websites.json empty
            await using (var stream = File.Create(tempPath))
            {
                // On the handle, before any content: it also closes a temporary file a crash left behind
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(stream.SafeFileHandle, ConfigurationFileMode);
                }

                await JsonSerializer.SerializeAsync(stream, collection, IndentedJsonOptions, cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, _configurationFilePath, true);

            LogConfigurationSaved(_configurationFilePath);
        }
        catch (Exception ex)
        {
            LogFailedToSaveConfiguration(ex, _configurationFilePath);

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

    public async Task<IEnumerable<WebSiteConfiguration>> GetAllSitesAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);

        try
        {
            await EnsureLoadedAsync(cancellationToken);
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
            await EnsureLoadedAsync(cancellationToken);

            if (_cachedConfiguration!.Sites.Any(s => s.Name == site.Name))
            {
                throw new InvalidOperationException($"Site with name '{site.Name}' already exists");
            }

            site.Id = Guid.NewGuid();
            _cachedConfiguration.Sites.Add(site);

            try
            {
                await SaveConfigurationAsync(_cachedConfiguration, cancellationToken);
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
            await EnsureLoadedAsync(cancellationToken);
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
                await SaveConfigurationAsync(_cachedConfiguration, cancellationToken);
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
            await EnsureLoadedAsync(cancellationToken);
            var siteIndex = _cachedConfiguration!.Sites.FindIndex(s => s.Id == siteId);

            if (siteIndex < 0)
            {
                throw new InvalidOperationException($"Site with Id '{siteId}' not found");
            }

            var site = _cachedConfiguration.Sites[siteIndex];

            _cachedConfiguration.Sites.RemoveAt(siteIndex);

            try
            {
                await SaveConfigurationAsync(_cachedConfiguration, cancellationToken);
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

    #region Logging

    /// <summary>
    /// Logs that configuration was loaded and cached with site count.
    /// </summary>
    [LoggerMessage(EventId = 1900001, Level = LogLevel.Information, Message = "Configuration loaded and cached. Found {SiteCount} sites")]
    private partial void LogConfigurationLoadedAndCached(int siteCount);

    // 1900002 (ServiceInitializationCompleted) was removed in 0.9.0: never reuse it, compare-logs.sh matches events across builds

    /// <summary>
    /// Logs that configuration file was not found and empty collection created.
    /// </summary>
    [LoggerMessage(EventId = 1900003, Level = LogLevel.Information, Message = "Configuration file not found, creating empty collection")]
    private partial void LogConfigurationFileNotFound();

    // 1900004 (ConfigurationFileEmpty) and 1900005 (ConfigurationDeserializationNull) were removed in 0.9.0, when an empty or
    // null file became corrupted: never reuse them

    /// <summary>
    /// Logs successful configuration load with site count.
    /// </summary>
    [LoggerMessage(EventId = 1900006, Level = LogLevel.Debug, Message = "Configuration loaded successfully with {SiteCount} sites")]
    private partial void LogConfigurationLoadedSuccessfully(int siteCount);

    /// <summary>
    /// Logs that configuration file is corrupted (invalid JSON).
    /// </summary>
    [LoggerMessage(EventId = 1900007, Level = LogLevel.Error, Message = "Configuration file is corrupted (invalid JSON). It is left untouched and no site is loaded — repair or restore it, then restart")]
    private partial void LogConfigurationCorrupted(Exception ex);

    /// <summary>
    /// Logs failure to load configuration from file path.
    /// </summary>
    [LoggerMessage(EventId = 1900008, Level = LogLevel.Error, Message = "Failed to load configuration from {FilePath}")]
    private partial void LogFailedToLoadConfiguration(Exception ex, string filePath);

    /// <summary>
    /// Logs successful configuration save to file path.
    /// </summary>
    [LoggerMessage(EventId = 1900009, Level = LogLevel.Information, Message = "Configuration saved successfully to {FilePath}")]
    private partial void LogConfigurationSaved(string filePath);

    /// <summary>
    /// Logs failure to save configuration to file path.
    /// </summary>
    [LoggerMessage(EventId = 1900010, Level = LogLevel.Error, Message = "Failed to save configuration to {FilePath}")]
    private partial void LogFailedToSaveConfiguration(Exception ex, string filePath);

    #endregion
}

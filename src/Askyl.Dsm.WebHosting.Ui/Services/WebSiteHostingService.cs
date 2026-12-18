using System.Collections.Concurrent;
using System.Net.NetworkInformation;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.Network;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Globalization.Validators;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using FluentValidation;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Hosts the websites: their configuration, their DSM rule and their process.
/// </summary>
public class WebSiteHostingService(
    ILogger<WebSiteHostingService> logger,
    ILoggerFactory loggerFactory,
    IProcessRunner processRunner,
    WebSitesConfigurationService configService,
    IServiceScopeFactory scopeFactory,
    IAssemblyRuntimeDetector assemblyRuntimeDetector,
    IValidator<WebSiteConfiguration> configurationValidator,
    ILocalizer localizer) : BackgroundService, IWebSiteHostingService
{
    private const int EnvVarKeyMaxLength = 256;

    private const int EnvVarValueMaxLength = 4096;

    /// <summary>
    /// Sites get the first free port from here to <see cref="WebSiteConstants.ReservedPortLast"/>, assigned by the server.
    /// </summary>
    internal const int FirstSitePort = WebSiteConstants.ReservedPortFirst + 1;

    #region Fields

    private readonly ConcurrentDictionary<Guid, SiteEntry> _sites = new();

    /// <summary>
    /// Serializes adds, edits and removals: two of them at once could claim one address or lose a rule being moved.
    /// </summary>
    private readonly SemaphoreSlim _lock = new(1, 1);

    #endregion

    #region Nested Types

    /// <summary>
    /// A site and its lifecycle manager.
    /// </summary>
    private sealed class SiteEntry(WebSiteInstance instance, SiteLifecycleManager lifecycleManager)
    {
        public WebSiteInstance Instance { get; } = instance;
        public SiteLifecycleManager LifecycleManager { get; set; } = lifecycleManager;
    }

    #endregion

    #region Public API

    /// <summary>
    /// All sites, with their current runtime state.
    /// </summary>
    public async Task<ApiResult<List<WebSiteInstance>>> GetAllWebsitesAsync(CancellationToken cancellationToken = default)
    {
        var instances = new List<WebSiteInstance>();

        foreach (var entry in _sites.Values)
        {
            var runtimeState = await entry.LifecycleManager.GetRuntimeStateAsync();
            UpdateInstanceRuntimeState(entry.Instance, runtimeState);
            // The components get the live instance, not a copy: safe only while the UI never mutates it (the site dialog
            // edits a clone of its configuration)
            instances.Add(entry.Instance);
        }

        return ApiResult<List<WebSiteInstance>>.CreateSuccess(instances);
    }

    /// <summary>
    /// Adds a new website configuration and creates an instance.
    /// </summary>
    public async Task<ApiResult<SavedWebSite>> AddWebsiteAsync(WebSiteConfiguration configuration, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);

        try
        {
            // Before the readability check, which may have the user grant folder access for nothing
            var unloadedResult = await ValidateEverySiteLoadedAsync(configuration, cancellationToken);

            if (unloadedResult is not null)
            {
                return unloadedResult;
            }

            var sharedRuleResult = ValidateRuleNotShared(configuration, Guid.Empty);

            if (sharedRuleResult is not null)
            {
                return sharedRuleResult;
            }

            var validationResult = await ValidateConfigurationAsync(configuration, cancellationToken);

            if (validationResult is not null)
            {
                return validationResult;
            }

            var envVarResult = ValidateEnvironmentVariables(configuration.AdditionalEnvironmentVariables);

            if (envVarResult is not null)
            {
                return envVarResult;
            }

            try
            {
                // Assigned here, never taken from the client: the rule created next points at it
                configuration.InternalPort = await FreeInternalPortAsync(configuration, cancellationToken);

                if (configuration.InternalPort == 0)
                {
                    logger.NoFreeInternalPort(configuration.Name);
                    return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.NoFreeInternalPort]);
                }

                var proxyResult = await CreateReverseProxyRuleAsync(configuration, cancellationToken);

                if (!proxyResult.Success)
                {
                    logger.ReverseProxyCreationFailedAdd(configuration.Name);
                    return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.FailedToCreateReverseProxy, proxyResult.Message ?? localizer[LK.Error.Unknown]]);
                }

                try
                {
                    await configService.AddSiteAsync(configuration, cancellationToken);
                }
                catch
                {
                    // Remove the rule created above, or it stays in DSM unseen; not one found in place, which may be another
                    // site's. Token None: the cleanup must run even when the caller cancelled.
                    if (proxyResult.Value == true)
                    {
                        await DeleteReverseProxyRuleAsync(configuration, CancellationToken.None);
                    }

                    throw;
                }

                var instance = await AddInstanceAsync(configuration);

                var result = AttachRuntimeInfo(instance, configuration.ApplicationRealPath);

                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) // Service contract requires returning a result rather than rethrowing.
            {
                logger.ErrorAddingWebsite(ex, configuration.Name);
                return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.OperationFailed]);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Updates an existing website configuration and refreshes the instance.
    /// </summary>
    public async Task<ApiResult<SavedWebSite>> UpdateWebsiteAsync(WebSiteConfiguration configuration, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);

        try
        {
            if (!_sites.TryGetValue(configuration.Id, out var entry))
            {
                logger.InstanceNotFoundUpdate(configuration.Name);
                return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.InstanceNotFound]);
            }

            var existingInstance = entry.Instance;

            // What DSM's rule is found by, and restored to if saving fails
            var previousConfiguration = existingInstance.Configuration;

            // Assigned when the site was added, and kept: the client has no say in it
            configuration.InternalPort = previousConfiguration.InternalPort;

            // Before the readability check, which may have the user grant folder access for nothing
            var sharedRuleResult = ValidateRuleNotShared(configuration, configuration.Id);

            if (sharedRuleResult is not null)
            {
                return sharedRuleResult;
            }

            var validationResult = await ValidateConfigurationAsync(configuration, cancellationToken);

            if (validationResult is not null)
            {
                return validationResult;
            }

            var envVarResult = ValidateEnvironmentVariables(configuration.AdditionalEnvironmentVariables);

            if (envVarResult is not null)
            {
                return envVarResult;
            }

            try
            {
                var proxyResult = await UpdateReverseProxyRuleAsync(previousConfiguration, configuration, cancellationToken);

                if (!proxyResult.Success)
                {
                    logger.ReverseProxyUpdateFailed(configuration.Name);
                    return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.FailedToUpdateReverseProxy, proxyResult.Message ?? localizer[LK.Error.Unknown]]);
                }

                try
                {
                    await configService.UpdateSiteAsync(configuration, cancellationToken);
                }
                catch
                {
                    // DSM already follows the new configuration: point it back to the one on disk
                    await UpdateReverseProxyRuleAsync(configuration, previousConfiguration, CancellationToken.None);

                    throw;
                }

                await UpdateInstanceAsync(entry, configuration);

                return AttachRuntimeInfo(existingInstance, configuration.ApplicationRealPath);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) // Service contract requires returning a result rather than rethrowing.
            {
                logger.ErrorUpdatingWebsite(ex, configuration.Name);
                return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.OperationFailed]);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Removes a website by ID.
    /// </summary>
    public async Task<ApiResult> RemoveWebsiteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);

        try
        {
            return await RemoveInstanceAsync(id, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Starts a website and waits for its process.
    /// </summary>
    public async Task<ApiResult> StartWebsiteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (!_sites.TryGetValue(id, out var entry))
        {
            logger.CannotStartSiteNotFound(id);
            return ApiResult.CreateFailure(localizer[LK.Error.SiteNotFound, id]);
        }

        var result = await entry.LifecycleManager.StartAsync();

        if (result.Success)
        {
            var runtimeState = await entry.LifecycleManager.GetRuntimeStateAsync();
            UpdateInstanceRuntimeState(entry.Instance, runtimeState);
        }

        return result;
    }

    /// <summary>
    /// Stops a website and waits for its process to exit.
    /// </summary>
    public async Task<ApiResult> StopWebsiteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (!_sites.TryGetValue(id, out var entry))
        {
            logger.CannotStopSiteNotFound(id);
            return ApiResult.CreateFailure(localizer[LK.Error.SiteNotFound, id]);
        }

        var result = await entry.LifecycleManager.StopAsync();

        if (result.Success)
        {
            var runtimeState = await entry.LifecycleManager.GetRuntimeStateAsync();
            UpdateInstanceRuntimeState(entry.Instance, runtimeState);
        }

        return result;
    }

    #endregion

    #region Service Lifecycle

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await InitializeAllInstancesAsync();
        await StartEligibleSitesAsync();

        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.HostingServiceStarted();

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Expected when service is stopping
        }
    }

    public override async Task StopAsync(CancellationToken stoppingToken)
    {
        logger.StoppingAllWebsites();
        await StopAllSitesAsync(stoppingToken);
        await base.StopAsync(stoppingToken);
    }

    #endregion

    #region Initialization

    private async Task InitializeAllInstancesAsync()
    {
        IEnumerable<WebSiteConfiguration> allSites;

        // An unreadable configuration must not stop the host: the interface and the logs stay reachable while it is
        // repaired, and no site starts from it
        try
        {
            allSites = await configService.GetAllSitesAsync();
        }
        catch (Exception ex)
        {
            logger.InstanceInitializationSkipped(ex);

            return;
        }

        foreach (var site in allSites)
        {
            var instance = new WebSiteInstance(site);

            if (!String.IsNullOrEmpty(site.ApplicationRealPath))
            {
                var runtimeInfo = assemblyRuntimeDetector.Detect(site.ApplicationRealPath);
                instance.RequiredFramework = runtimeInfo?.Channel;
            }

            var lifecycleManager = new SiteLifecycleManager(loggerFactory.CreateLogger<SiteLifecycleManager>(), localizer, processRunner, assemblyRuntimeDetector, site);
            _sites[instance.Id] = new SiteEntry(instance, lifecycleManager);

            logger.InstanceCreated(site.Name);
        }

        logger.AllInstancesInitialized(_sites.Count);
    }

    private async Task StartEligibleSitesAsync()
    {
        var eligible = _sites.Values.Where(e => e.Instance.Configuration.IsEnabled && e.Instance.Configuration.AutoStart).ToList();
        var results = await Task.WhenAll(eligible.Select(e => StartWebsiteAsync(e.Instance.Id)));

        // Names, not the results' messages: those are localized for a browser, and each cause is logged already
        List<string> failed = [.. eligible.Where((_, index) => !results[index].Success).Select(e => e.Instance.Configuration.Name)];

        if (failed.Count != 0)
        {
            logger.SitesFailedToStart(failed.Count, String.Join(", ", failed));
        }
    }

    #endregion

    #region Instance Management

    private async Task<WebSiteInstance> AddInstanceAsync(WebSiteConfiguration configuration)
    {
        var instance = new WebSiteInstance(configuration);
        var lifecycleManager = new SiteLifecycleManager(loggerFactory.CreateLogger<SiteLifecycleManager>(), localizer, processRunner, assemblyRuntimeDetector, configuration);
        _sites[instance.Id] = new SiteEntry(instance, lifecycleManager);

        logger.InstanceAdded(configuration.Name);

        if (configuration.IsEnabled && configuration.AutoStart)
        {
            await StartWebsiteAsync(instance.Id);
        }

        return instance;
    }

    private async Task UpdateInstanceAsync(SiteEntry entry, WebSiteConfiguration newConfiguration)
    {
        var existingInstance = entry.Instance;

        var wasRunning = existingInstance.IsRunning;
        var oldConfiguration = existingInstance.Configuration;
        var requiresRestart = ConfigurationRequiresRestart(oldConfiguration, newConfiguration);

        // Before the stop below, so a site disabled by this edit stops with its new name and timeout
        if (!requiresRestart)
        {
            entry.LifecycleManager.Configuration = newConfiguration;
        }

        if (wasRunning && (!newConfiguration.IsEnabled || requiresRestart))
        {
            logger.StoppingSiteDisabledOrRestart(newConfiguration.Name);
            await StopWebsiteAsync(existingInstance.Id);
        }

        existingInstance.Configuration = newConfiguration;

        // Disposing the manager kills its process: recreate it only for a change its process depends on
        if (requiresRestart)
        {
            entry.LifecycleManager.Dispose();
            entry.LifecycleManager = new SiteLifecycleManager(loggerFactory.CreateLogger<SiteLifecycleManager>(), localizer, processRunner, assemblyRuntimeDetector, newConfiguration);
        }

        logger.InstanceUpdated(newConfiguration.Name);

        if (newConfiguration.IsEnabled && !existingInstance.IsRunning && (wasRunning || newConfiguration.AutoStart))
        {
            await StartWebsiteAsync(existingInstance.Id);
        }
    }

    private static bool ConfigurationRequiresRestart(WebSiteConfiguration oldConfig, WebSiteConfiguration newConfig)
    {
        return oldConfig.ApplicationPath != newConfig.ApplicationPath
            || oldConfig.Environment != newConfig.Environment
            || oldConfig.AdditionalEnvironmentVariables.Count != newConfig.AdditionalEnvironmentVariables.Count
            || !oldConfig.AdditionalEnvironmentVariables.All(
                kvp => newConfig.AdditionalEnvironmentVariables.TryGetValue(kvp.Key, out var value)
                    && value == kvp.Value);
    }

    #endregion

    #region Instance Lifecycle Operations

    private async Task<ApiResult> RemoveInstanceAsync(Guid instanceId, CancellationToken cancellationToken)
    {
        if (!_sites.TryGetValue(instanceId, out var entry))
        {
            logger.CannotRemoveInstanceNotFound(instanceId);
            return ApiResult.CreateFailure(localizer[LK.Error.InstanceNotFound]);
        }

        var instance = entry.Instance;
        var siteName = instance.Configuration.Name;

        try
        {
            if (instance.IsRunning)
            {
                var stopResult = await entry.LifecycleManager.StopAsync();

                if (!stopResult.Success)
                {
                    logger.FailedToStopBeforeDeletion(siteName);
                    // Continue with cleanup anyway
                }
            }

            // Best effort: a refusal is logged, the removal goes on and its result names the rule left in DSM
            var proxyDeleteResult = await DeleteReverseProxyRuleAsync(instance.Configuration, cancellationToken);

            if (!proxyDeleteResult.Success)
            {
                logger.ReverseProxyDeletionFailed(siteName);
            }

            // Must succeed before the site leaves memory
            try
            {
                await configService.RemoveSiteAsync(instance.Configuration.Id, cancellationToken);
            }
            catch
            {
                // The site stays: give it its rule back, unless the deletion failed and it still has it.
                // Token None: the restore must run even when the caller cancelled.
                if (proxyDeleteResult.Success)
                {
                    await CreateReverseProxyRuleAsync(instance.Configuration, CancellationToken.None);
                }

                throw;
            }

            _ = _sites.TryRemove(instanceId, out var removedEntry);
            removedEntry?.LifecycleManager.Dispose();

            logger.InstanceRemoved(siteName);

            return proxyDeleteResult.Success
                ? ApiResult.CreateSuccess()
                : ApiResult.CreateSuccess(localizer[LK.Home.ReverseProxyRuleLeft, RuleAddress(instance.Configuration)]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.FailedToRemoveSite(ex, siteName);
            return ApiResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    /// <summary>
    /// The address DSM lists a site's rule under, as the administrator finds it there.
    /// </summary>
    private static string RuleAddress(WebSiteConfiguration configuration)
        => $"{(configuration.Protocol == ProtocolType.HTTP ? Uri.UriSchemeHttp : Uri.UriSchemeHttps)}{Uri.SchemeDelimiter}{configuration.HostName}:{configuration.PublicPort}";

    /// <summary>
    /// Copies the lifecycle manager's runtime state onto the instance.
    /// </summary>
    private static void UpdateInstanceRuntimeState(WebSiteInstance instance, WebSiteRuntimeState runtimeState)
    {
        instance.IsRunning = runtimeState.IsRunning;
    }

    #endregion

    #region Bulk Operations

    private async Task StopAllSitesAsync(CancellationToken cancellationToken)
    {
        var stopTasks = _sites.Values.Select(
            async entry =>
            {
                try
                {
                    await entry.LifecycleManager.StopAsync(cancellationToken);
                }
                finally
                {
                    entry.LifecycleManager.Dispose();
                }
            }).ToList();
        await Task.WhenAll(stopTasks);

        _sites.Clear();
    }

    #endregion

    #region Reverse Proxy Management

    /// <summary>
    /// Creates a reverse proxy rule for the specified website configuration.
    /// </summary>
    /// <returns>On success, whether the rule was created rather than found in place.</returns>
    private async Task<ApiResult<bool>> CreateReverseProxyRuleAsync(WebSiteConfiguration configuration, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var reverseProxyManager = scope.ServiceProvider.GetRequiredService<IReverseProxyManagerService>();
            var created = await reverseProxyManager.CreateAsync(configuration, cancellationToken);
            logger.ReverseProxyRuleCreated(configuration.Name);
            return ApiResult<bool>.CreateSuccess(created);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.FailedToCreateReverseProxyRule(ex, configuration.Name);
            return ApiResult<bool>.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    /// <summary>
    /// Updates the reverse proxy rule of the previous configuration for the specified website configuration.
    /// </summary>
    private async Task<ApiResult> UpdateReverseProxyRuleAsync(WebSiteConfiguration previous, WebSiteConfiguration configuration, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var reverseProxyManager = scope.ServiceProvider.GetRequiredService<IReverseProxyManagerService>();
            await reverseProxyManager.UpdateAsync(previous, configuration, cancellationToken);
            logger.ReverseProxyRuleUpdated(configuration.Name);
            return ApiResult.CreateSuccess();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.FailedToUpdateReverseProxyRule(ex, configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    /// <summary>
    /// Deletes a reverse proxy rule for the specified website configuration.
    /// </summary>
    private async Task<ApiResult> DeleteReverseProxyRuleAsync(WebSiteConfiguration configuration, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var reverseProxyManager = scope.ServiceProvider.GetRequiredService<IReverseProxyManagerService>();
            await reverseProxyManager.DeleteAsync(configuration, cancellationToken);
            logger.ReverseProxyRuleDeleted(configuration.Name);
            return ApiResult.CreateSuccess();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.FailedToDeleteReverseProxyRule(ex, configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Detects the required .NET runtime from the assembly. A success whatever it finds: the site is saved by then, and
    /// a failure would tell the dialog to save it again.
    /// </summary>
    private ApiResult<SavedWebSite> AttachRuntimeInfo(WebSiteInstance instance, string applicationPath)
    {
        var runtimeInfo = assemblyRuntimeDetector.Detect(applicationPath);

        // Also when undetectable: an edit's previous channel would make the dialog offer a framework nothing needs
        instance.RequiredFramework = runtimeInfo?.Channel;

        var warning = runtimeInfo switch
        {
            null => RuntimeWarning.DetectionFailed,
            { IsCompatible: false } => RuntimeWarning.FrameworkMissing,
            _ => RuntimeWarning.None
        };

        return ApiResult<SavedWebSite>.CreateSuccess(new(instance, warning));
    }

    /// <summary>
    /// Runs the shared validation rules; null when the configuration is valid.
    /// </summary>
    private async Task<ApiResult<SavedWebSite>?> ValidateConfigurationAsync(WebSiteConfiguration configuration, CancellationToken cancellationToken)
    {
        var validation = await configurationValidator.ValidateAsync(configuration, cancellationToken);

        return validation.IsValid ? ValidateApplicationReadable(configuration) : ApiResult<SavedWebSite>.CreateFailure(validation.ToMessage());
    }

    /// <summary>
    /// Refuses another site's host name, protocol and public port: DSM refuses that rule (4154), and the package finds its
    /// rules by that address alone.
    /// <paramref name="siteId"/> is left out: the edited site, or <c>Guid.Empty</c> for a new one, whose id is the client's.
    /// </summary>
    private ApiResult<SavedWebSite>? ValidateRuleNotShared(WebSiteConfiguration configuration, Guid siteId)
    {
        var other = _sites.Values.FirstOrDefault(entry => entry.Instance.Id != siteId && HasSameAddress(entry.Instance.Configuration, configuration));

        return other is null ? null : ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.ReverseProxyRuleShared, other.Instance.Configuration.Name], ApiErrorCode.AddressInUse);
    }

    /// <summary>
    /// Refuses an add while the configuration holds sites this process never loaded, being unreadable at startup or
    /// repaired since: their addresses and ports are unknown here, so the add could take one of their rules over.
    /// </summary>
    private async Task<ApiResult<SavedWebSite>?> ValidateEverySiteLoadedAsync(WebSiteConfiguration configuration, CancellationToken cancellationToken)
    {
        Exception? failure = null;

        try
        {
            var saved = await configService.GetAllSitesAsync(cancellationToken);

            if (saved.All(site => _sites.ContainsKey(site.Id)))
            {
                return null;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failure = ex;
        }

        logger.SitesNotLoaded(failure, configuration.Name);
        return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.SitesNotLoaded]);
    }

    private static bool HasSameAddress(WebSiteConfiguration first, WebSiteConfiguration second)
        => String.Equals(first.HostName, second.HostName, StringComparison.OrdinalIgnoreCase)
            && first.PublicPort == second.PublicPort
            && first.Protocol == second.Protocol;

    /// <summary>
    /// The first site port no site holds, nothing listens on and no other DSM rule forwards to, the package's or not, or 0
    /// when the package's range is full; throws when DSM does not list its rules. A stopped site keeps its port.
    /// </summary>
    private async Task<int> FreeInternalPortAsync(WebSiteConfiguration configuration, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var reverseProxyManager = scope.ServiceProvider.GetRequiredService<IReverseProxyManagerService>();
        var forwarded = await reverseProxyManager.GetBackendPortsOfOtherRulesAsync(configuration, cancellationToken);

        var held = _sites.Values.Select(entry => entry.Instance.Configuration.InternalPort)
            .Concat(IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(endpoint => endpoint.Port))
            .Concat(forwarded)
            .ToHashSet();

        return FirstFreeSitePort(held);
    }

    internal static int FirstFreeSitePort(IReadOnlySet<int> held)
        => Enumerable.Range(FirstSitePort, WebSiteConstants.ReservedPortLast - FirstSitePort + 1)
            .FirstOrDefault(port => !held.Contains(port));

    /// <summary>
    /// Refuses an application this process cannot open: its sites run under the same account. Opening the file measures
    /// the real access (ACL, share traversal, Linux mode) without reimplementing DSM's rules.
    /// </summary>
    private ApiResult<SavedWebSite>? ValidateApplicationReadable(WebSiteConfiguration configuration)
    {
        if (String.IsNullOrEmpty(configuration.ApplicationRealPath))
        {
            return null;
        }

        try
        {
            File.OpenRead(configuration.ApplicationRealPath).Dispose();
        }
        catch (UnauthorizedAccessException)
        {
            logger.ApplicationNotReadable(configuration.Name, configuration.ApplicationRealPath);
            return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.ApplicationNotReadable, configuration.ApplicationPath], ApiErrorCode.ApplicationNotReadable);
        }
        catch (IOException)
        {
            // Missing: a local run has no NAS path
        }

        return null;
    }

    /// <summary>
    /// Bounds environment variable keys and values; null when they are valid.
    /// </summary>
    private ApiResult<SavedWebSite>? ValidateEnvironmentVariables(Dictionary<string, string> environmentVariables)
    {
        if (environmentVariables is null || environmentVariables.Count == 0)
        {
            return null;
        }

        foreach (var kvp in environmentVariables)
        {
            if (String.IsNullOrWhiteSpace(kvp.Key) || kvp.Key.Length > EnvVarKeyMaxLength)
            {
                return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Validation.EnvVarKeyTooLong, kvp.Key, EnvVarKeyMaxLength]);
            }

            if (kvp.Value?.Length > EnvVarValueMaxLength)
            {
                return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Validation.EnvVarValueTooLong, kvp.Key, EnvVarValueMaxLength]);
            }
        }

        return null;
    }

    #endregion
}

using System.Collections.Concurrent;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Globalization.Validators;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Tools.Threading;
using FluentValidation;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Background service that manages website instances and their lifecycle.
/// Orchestrates instance management by delegating to SiteLifecycleManager for process operations.
/// </summary>
public class WebSiteHostingService(
    ILogger<ILogWebSiteHostingService> logger,
    ILoggerFactory loggerFactory,
    IProcessRunner processRunner,
    WebSitesConfigurationService configService,
    IServiceScopeFactory scopeFactory,
    IAssemblyRuntimeDetector assemblyRuntimeDetector,
    IVersionsDetectorService versionsDetector,
    IValidator<WebSiteConfiguration> configurationValidator,
    ILocalizer localizer) : BackgroundService, IWebSiteHostingService, ISemaphoreOwner
{
    #region Fields

    private readonly ConcurrentDictionary<Guid, SiteEntry> _sites = new();

    /// <summary>
    /// Held by an add, an edit or a removal from start to end: two adds or edits sent at once could otherwise both
    /// claim one address, and a removal during an edit would delete the rule at the address the edit is leaving.
    /// </summary>
    public SemaphoreSlim Semaphore { get; } = new(1, 1);

    #endregion

    #region Nested Types

    /// <summary>
    /// Pairs a website instance with its lifecycle manager, eliminating parallel dictionary synchronization.
    /// </summary>
    private sealed class SiteEntry(WebSiteInstance instance, SiteLifecycleManager lifecycleManager)
    {
        public WebSiteInstance Instance { get; } = instance;
        public SiteLifecycleManager LifecycleManager { get; set; } = lifecycleManager;
    }

    #endregion

    #region Public API

    /// <summary>
    /// Gets all website instances with their current runtime status.
    /// Updates runtime state from lifecycle managers before returning.
    /// </summary>
    public async Task<WebSiteInstancesResult> GetAllWebsitesAsync(CancellationToken cancellationToken = default)
    {
        var instances = new List<WebSiteInstance>();

        foreach (var entry in _sites.Values)
        {
            var runtimeState = await entry.LifecycleManager.GetRuntimeStateAsync();
            UpdateInstanceRuntimeState(entry.Instance, runtimeState);
            instances.Add(entry.Instance); // Serialized as base type — Process excluded
        }

        return WebSiteInstancesResult.CreateSuccess(instances);
    }

    /// <summary>
    /// Adds a new website configuration and creates an instance.
    /// </summary>
    public async Task<WebSiteInstanceResult> AddWebsiteAsync(WebSiteConfiguration configuration, CancellationToken cancellationToken = default)
    {
        using var @lock = await SemaphoreLock.AcquireAsync(this, cancellationToken: cancellationToken);

        // Before the readability check, which can have the user grant folder access to a site refused anyway
        var sharedRuleResult = ValidateRuleNotShared(configuration, Guid.Empty);

        if (sharedRuleResult is not null)
        {
            return sharedRuleResult;
        }

        // Validate the whole configuration before any side effects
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
            // STEP 1: Create reverse proxy rule (CRITICAL - must succeed). Validation has already proven the
            // application readable; the access it takes was granted beforehand, with the user's consent
            // (IFileSystemService.GrantSiteAccessAsync)
            var proxyResult = await CreateReverseProxyRuleAsync(configuration, cancellationToken);

            if (!proxyResult.Success)
            {
                logger.ReverseProxyCreationFailedAdd(configuration.Name, proxyResult.Message);
                return WebSiteInstanceResult.CreateFailure(localizer[LK.Error.FailedToCreateReverseProxy, proxyResult.Message ?? localizer[LK.Error.Unknown]]);
            }

            // STEP 2: Add website configuration (persistent storage)
            try
            {
                await configService.AddSiteAsync(configuration, cancellationToken);
            }
            catch
            {
                // The rule created at step 1 lives in DSM, which this application never lists, so one
                // left behind is invisible from here and has to be removed by hand. A duplicate name
                // reaches this every time: AddSiteAsync rejects it, and the rule was already created.
                // Compensation stops at persistence on purpose — once the configuration is on disk,
                // DSM and disk agree, and deleting the rule would break a site that survives a restart.
                // CancellationToken.None so the cleanup still runs when the caller cancelled — which
                // persistence now observes, since it is handed the token rather than defaulting it.
                // Only a rule this add created: one found in place may be another site's, unlisted while
                // websites.json cannot be read.
                if (proxyResult.Value == true)
                {
                    await DeleteReverseProxyRuleAsync(configuration, CancellationToken.None);
                }

                throw;
            }

            // STEP 3: Create instance
            var instance = await AddInstanceAsync(configuration);

            // STEP 4: Detect framework from assembly and warn if incompatible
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
            return WebSiteInstanceResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    /// <summary>
    /// Updates an existing website configuration and refreshes the instance.
    /// </summary>
    public async Task<WebSiteInstanceResult> UpdateWebsiteAsync(WebSiteConfiguration configuration, CancellationToken cancellationToken = default)
    {
        using var @lock = await SemaphoreLock.AcquireAsync(this, cancellationToken: cancellationToken);

        if (!_sites.TryGetValue(configuration.Id, out var entry))
        {
            logger.InstanceNotFoundUpdate(configuration.Name);
            return WebSiteInstanceResult.CreateFailure(localizer[LK.Error.InstanceNotFound]);
        }

        var existingInstance = entry.Instance;

        // Captured before step 3 replaces it on the instance: it is what DSM's rule is found by, and
        // must be pointed back at if the new configuration never reaches the disk.
        var previousConfiguration = existingInstance.Configuration;

        // Before the readability check, which can have the user grant folder access to a site refused anyway
        var sharedRuleResult = ValidateRuleNotShared(configuration, configuration.Id);

        if (sharedRuleResult is not null)
        {
            return sharedRuleResult;
        }

        // Validate the whole configuration before any side effects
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
            // STEP 1: Update reverse proxy rule (CRITICAL - must succeed)
            var proxyResult = await UpdateReverseProxyRuleAsync(previousConfiguration, configuration, cancellationToken);

            if (!proxyResult.Success)
            {
                logger.ReverseProxyUpdateFailed(configuration.Name, proxyResult.Message);
                return WebSiteInstanceResult.CreateFailure(localizer[LK.Error.FailedToUpdateReverseProxy, proxyResult.Message ?? localizer[LK.Error.Unknown]]);
            }

            // STEP 2: Update configuration (persistent storage)
            try
            {
                await configService.UpdateSiteAsync(configuration, cancellationToken);
            }
            catch
            {
                // Step 1 already pointed DSM at the new configuration. Leaving it there would route
                // traffic by a configuration that is not the one on disk, and a restart would reload
                // the old one without touching DSM.
                await UpdateReverseProxyRuleAsync(configuration, previousConfiguration, CancellationToken.None);

                throw;
            }

            // STEP 3: Update instance
            await UpdateInstanceAsync(entry, configuration);

            // STEP 4: Detect framework from assembly and warn if incompatible
            return AttachRuntimeInfo(existingInstance, configuration.ApplicationRealPath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) // Service contract requires returning a result rather than rethrowing.
        {
            logger.ErrorUpdatingWebsite(ex, configuration.Name);
            return WebSiteInstanceResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    /// <summary>
    /// Removes a website by ID.
    /// </summary>
    public async Task<ApiResult> RemoveWebsiteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var @lock = await SemaphoreLock.AcquireAsync(this, cancellationToken: cancellationToken);

        return await RemoveInstanceAsync(id, cancellationToken);
    }

    /// <summary>
    /// Starts a website by ID. Synchronous — waits for process to start and update runtime state.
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
    /// Stops a website by ID. Synchronous — waits for SIGTERM signal and process exit (typically 1-3 seconds).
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
        await versionsDetector.RefreshCacheAsync(cancellationToken);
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

        // An unreadable configuration used to surface as an empty one, which stopped every site without
        // saying so and let the next write erase the file. It now throws, and this is the one place that
        // has to absorb it: the host still comes up, so the interface and the log archive stay reachable
        // while the file is repaired, and no site is started from a configuration nobody could read.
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

            // Detect framework from assembly
            if (!String.IsNullOrEmpty(site.ApplicationRealPath))
            {
                var runtimeInfo = assemblyRuntimeDetector.Detect(site.ApplicationRealPath);
                instance.RequiredFramework = runtimeInfo?.Channel;
            }

            var lifecycleManager = new SiteLifecycleManager(loggerFactory.CreateLogger<ILogSiteLifecycleManager>(), localizer, processRunner, assemblyRuntimeDetector, site);
            _sites[instance.Id] = new SiteEntry(instance, lifecycleManager);

            logger.InstanceCreated(site.Name);
        }

        logger.AllInstancesInitialized(_sites.Count);
    }

    private async Task StartEligibleSitesAsync()
    {
        var results = await Task.WhenAll(
            _sites.Values
                .Where(e => e.Instance.Configuration.IsEnabled && e.Instance.Configuration.AutoStart)
                .Select(e => StartWebsiteAsync(e.Instance.Id)));

        var failures = results.Where(r => !r.Success).ToList();

        if (failures.Count != 0)
        {
            logger.SitesFailedToStart(failures.Count, String.Join(", ", failures.Select(f => f.Message)));
        }
    }

    #endregion

    #region Instance Management

    public async Task<WebSiteInstance> AddInstanceAsync(WebSiteConfiguration configuration)
    {
        var instance = new WebSiteInstance(configuration);
        var lifecycleManager = new SiteLifecycleManager(loggerFactory.CreateLogger<ILogSiteLifecycleManager>(), localizer, processRunner, assemblyRuntimeDetector, configuration);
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

        if (wasRunning && (!newConfiguration.IsEnabled || requiresRestart))
        {
            logger.StoppingSiteDisabledOrRestart(newConfiguration.Name);
            await StopWebsiteAsync(existingInstance.Id);
        }

        existingInstance.Configuration = newConfiguration;

        // Recreating the manager disposes it, and disposal force-kills a live process. Only the fields
        // covered by ConfigurationRequiresRestart are captured by the manager, so for any other change
        // the existing one is still current — recreating unconditionally hard-killed a running site on
        // an update deliberately classified as needing no restart, and raced the replacement process
        // onto the same port because disposal completes asynchronously.
        if (requiresRestart)
        {
            entry.LifecycleManager.Dispose();
            entry.LifecycleManager = new SiteLifecycleManager(loggerFactory.CreateLogger<ILogSiteLifecycleManager>(), localizer, processRunner, assemblyRuntimeDetector, newConfiguration);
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
            || oldConfig.InternalPort != newConfig.InternalPort
            || oldConfig.Environment != newConfig.Environment
            || oldConfig.AdditionalEnvironmentVariables.Count != newConfig.AdditionalEnvironmentVariables.Count
            || !oldConfig.AdditionalEnvironmentVariables.All(
                kvp => newConfig.AdditionalEnvironmentVariables.TryGetValue(kvp.Key, out var value)
                    && value == kvp.Value);
    }

    #endregion

    #region Instance Lifecycle Operations

    public async Task<ApiResult> RemoveInstanceAsync(Guid instanceId, CancellationToken cancellationToken = default)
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
            // Stop lifecycle manager if running (without removing from dictionary yet)
            if (instance.IsRunning)
            {
                var stopResult = await entry.LifecycleManager.StopAsync();

                if (!stopResult.Success && stopResult.ErrorCode != ApiErrorCode.NotFound)
                {
                    logger.FailedToStopBeforeDeletion(stopResult.Message);
                    // Continue with cleanup anyway
                }
            }

            // Delete reverse proxy rule (best effort - log but don't fail if it errors)
            var proxyDeleteResult = await DeleteReverseProxyRuleAsync(instance.Configuration, cancellationToken);

            if (!proxyDeleteResult.Success)
            {
                logger.ReverseProxyDeletionFailed(siteName, proxyDeleteResult.Message);
            }

            // Remove configuration (persistent storage) — MUST succeed before removing from memory
            try
            {
                await configService.RemoveSiteAsync(instance.Configuration.Id, cancellationToken);
            }
            catch
            {
                // The site is still on disk, still in memory and still running, so DSM has to describe
                // it again — otherwise the removal that failed has silently made the site unreachable.
                // Guarded on the deletion having succeeded: recreating a rule that is still there is a
                // different operation with an unverified outcome, and the log already carries that case.
                // CancellationToken.None so the restore still runs when the caller cancelled.
                if (proxyDeleteResult.Success)
                {
                    await CreateReverseProxyRuleAsync(instance.Configuration, CancellationToken.None);
                }

                throw;
            }

            // Safe to remove from memory now — persistent config is gone
            _ = _sites.TryRemove(instanceId, out var removedEntry);
            removedEntry?.LifecycleManager.Dispose();

            logger.InstanceRemoved(siteName);
            return ApiResult.CreateSuccess();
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
    /// Updates the runtime state of a WebSiteInstance from WebSiteRuntimeState.
    /// Helper method for synchronizing instance state with lifecycle manager state.
    /// </summary>
    private static void UpdateInstanceRuntimeState(WebSiteInstance instance, WebSiteRuntimeState runtimeState)
    {
        instance.IsRunning = runtimeState.IsRunning;
        instance.Process = runtimeState.ProcessDetails;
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
    private async Task<ApiResultBool> CreateReverseProxyRuleAsync(WebSiteConfiguration configuration, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var reverseProxyManager = scope.ServiceProvider.GetRequiredService<IReverseProxyManagerService>();
            var created = await reverseProxyManager.CreateAsync(configuration, cancellationToken);
            logger.ReverseProxyRuleCreated(configuration.Name);
            return ApiResultBool.CreateSuccess(created);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.FailedToCreateReverseProxyRule(ex, configuration.Name);
            return ApiResultBool.CreateFailure(localizer[LK.Error.OperationFailed]);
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
    /// Detects the required .NET runtime from the assembly and attaches a warning if incompatible or undetectable.
    /// </summary>
    private WebSiteInstanceResult AttachRuntimeInfo(WebSiteInstance instance, string applicationPath)
    {
        var runtimeInfo = assemblyRuntimeDetector.Detect(applicationPath);

        if (runtimeInfo is null)
        {
            return WebSiteInstanceResult.CreateSuccess(instance, localizer[LK.Error.RuntimeDetectionFailed]);
        }

        instance.RequiredFramework = runtimeInfo.Channel;

        if (!runtimeInfo.IsCompatible)
        {
            return WebSiteInstanceResult.CreateSuccess(instance, localizer[LK.Error.RuntimeNotInstalled, runtimeInfo.Channel]);
        }

        return WebSiteInstanceResult.CreateSuccess(instance);
    }

    /// <summary>
    /// Runs the shared FluentValidation rules over the configuration.
    /// Returns a failure result carrying the localized messages, or null if the input is valid.
    /// </summary>
    private async Task<WebSiteInstanceResult?> ValidateConfigurationAsync(WebSiteConfiguration configuration, CancellationToken cancellationToken)
    {
        var validation = await configurationValidator.ValidateAsync(configuration, cancellationToken);

        return validation.IsValid ? ValidateApplicationReadable(configuration) : WebSiteInstanceResult.CreateFailure(validation.ToMessage());
    }

    /// <summary>
    /// Refuses a configuration whose host name, protocol and public port another site has: DSM refuses a second rule
    /// for them (4154), and a site that also has the other's internal port would silently share its rule.
    /// </summary>
    /// <param name="configuration">The configuration to check.</param>
    /// <param name="siteId">The site it belongs to, left out of the comparison; <c>Guid.Empty</c> for a new site, whose id
    /// comes from the client.</param>
    private WebSiteInstanceResult? ValidateRuleNotShared(WebSiteConfiguration configuration, Guid siteId)
    {
        var other = _sites.Values.FirstOrDefault(entry => entry.Instance.Id != siteId && HasSameAddress(entry.Instance.Configuration, configuration));

        return other is null ? null : WebSiteInstanceResult.CreateFailure(localizer[LK.Error.ReverseProxyRuleShared, other.Instance.Configuration.Name]);
    }

    private static bool HasSameAddress(WebSiteConfiguration first, WebSiteConfiguration second)
        => String.Equals(first.HostName, second.HostName, StringComparison.OrdinalIgnoreCase)
            && first.PublicPort == second.PublicPort
            && first.Protocol == second.Protocol;

    /// <summary>
    /// Refuses an application this process cannot open: sites run under its account, so they could not either.
    /// Opening the file measures the effective access — the folder's ACL, traversal of the shared folder above it and
    /// Linux permissions alike — where reading DSM's ACLs would have to reimplement all three.
    /// </summary>
    private WebSiteInstanceResult? ValidateApplicationReadable(WebSiteConfiguration configuration)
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
            return new(false, localizer[LK.Error.ApplicationNotReadable, configuration.ApplicationPath], null, ApiErrorCode.ApplicationNotReadable);
        }
        catch (IOException)
        {
            // A missing file keeps the behaviour it always had: a local run has no NAS path to find
        }

        return null;
    }

    /// <summary>
    /// Validates environment variable keys and values to prevent resource exhaustion.
    /// Returns a failure result if validation fails, or null if all checks pass.
    /// </summary>
    private WebSiteInstanceResult? ValidateEnvironmentVariables(Dictionary<string, string> environmentVariables)
    {
        if (environmentVariables is null || environmentVariables.Count == 0)
        {
            return null;
        }

        foreach (var kvp in environmentVariables)
        {
            if (String.IsNullOrWhiteSpace(kvp.Key) || kvp.Key.Length > ValidationConstants.EnvVarKeyMaxLength)
            {
                return WebSiteInstanceResult.CreateFailure(localizer[LK.Validation.EnvVarKeyTooLong, kvp.Key, ValidationConstants.EnvVarKeyMaxLength]);
            }

            if (kvp.Value?.Length > ValidationConstants.EnvVarValueMaxLength)
            {
                return WebSiteInstanceResult.CreateFailure(localizer[LK.Validation.EnvVarValueTooLong, kvp.Key, ValidationConstants.EnvVarValueMaxLength]);
            }
        }

        return null;
    }

    #endregion
}

using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Net.NetworkInformation;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Constants.Network;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Globalization.Validators;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Hosts the websites: their configuration, their DSM account and rule, and their process. Holds no DSM session: an
/// operation that reaches DSM does so only through the caller's own services, passed in, and with no other.
/// </summary>
public partial class WebSiteHostingService(
    ILogger<WebSiteHostingService> logger,
    ILoggerFactory loggerFactory,
    ISiteKeepers keepers,
    WebSitesConfigurationService configService,
    IAssemblyRuntimeDetector assemblyRuntimeDetector,
    ILocalizer localizer,
    TimeProvider timeProvider) : BackgroundService, IWebSiteHostingService
{
    #region Constants

    /// <summary>
    /// Sites get the first free port from here to <see cref="WebSiteConstants.ReservedPortLast"/>, assigned by the server.
    /// </summary>
    internal const int FirstSitePort = WebSiteConstants.ReservedPortFirst + 1;

    #endregion

    #region Fields

    private readonly ConcurrentDictionary<Guid, SiteEntry> _sites = new();

    /// <summary>
    /// Serializes adds, edits, removals and requested starts, which may repair an account: two of them at once could claim
    /// one address, lose a rule being moved, or write over each other's permissions on a shared folder.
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
        public SiteLifecycleManager LifecycleManager { get; } = lifecycleManager;
    }

    #endregion

    #region Public API

    /// <summary>
    /// All sites, with their current runtime state.
    /// </summary>
    public Task<ApiResult<List<WebSiteInstance>>> GetAllWebsitesAsync(CancellationToken cancellationToken = default)
    {
        var instances = new List<WebSiteInstance>();

        foreach (var entry in _sites.Values)
        {
            var runtimeState = entry.LifecycleManager.GetRuntimeState();
            UpdateInstanceRuntimeState(entry.Instance, runtimeState);
            // The components get the live instance, not a copy: safe only while the UI never mutates it (the site dialog
            // edits a clone of its configuration)
            instances.Add(entry.Instance);
        }

        return Task.FromResult(ApiResult<List<WebSiteInstance>>.CreateSuccess(instances));
    }

    /// <summary>
    /// Adds a new website configuration and creates an instance.
    /// </summary>
    public async Task<ApiResult<SavedWebSite>> AddWebsiteAsync(
        WebSiteConfiguration configuration, IReverseProxyManagerService reverseProxy, ISiteAccountService accounts,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        // Stored as the live site: the caller's object stays the caller's, as the site dialog keeps and binds its own
        configuration = configuration.Clone();
        await _lock.WaitAsync(cancellationToken);

        try
        {
            var unloadedResult = await ValidateEverySiteLoadedAsync(configuration, cancellationToken);

            if (unloadedResult is not null)
            {
                return unloadedResult;
            }

            var sharedNameResult = ValidateNameNotShared(configuration, Guid.Empty);

            if (sharedNameResult is not null)
            {
                return sharedNameResult;
            }

            var sharedRuleResult = ValidateRuleNotShared(configuration, Guid.Empty);

            if (sharedRuleResult is not null)
            {
                return sharedRuleResult;
            }

            var validationResult = ValidateConfiguration(configuration, Guid.Empty);

            if (validationResult is not null)
            {
                return validationResult;
            }

            // Assigned here, never taken from the client, as the port is
            configuration.Account = SiteAccountService.CreateAccountName(configuration.Name);
            var undoesAccount = false;

            try
            {
                // Before DSM gives the site an account: the rule created next points at it
                configuration.InternalPort = await FreeInternalPortAsync(configuration, reverseProxy, cancellationToken);

                if (configuration.InternalPort == 0)
                {
                    LogNoFreeInternalPort(configuration.Name);
                    return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.NoFreeInternalPort]);
                }

                undoesAccount = true;
                progress?.Report(localizer[LK.Loading.PreparingAccount]);
                var prepared = await accounts.PrepareAsync(configuration, cancellationToken);

                if (!prepared.Success)
                {
                    return ApiResult<SavedWebSite>.CreateFailure(prepared.Message ?? localizer[LK.Error.OperationFailed]);
                }

                var unreadableResult = await ValidateApplicationReadableAsync(configuration);

                if (unreadableResult is not null)
                {
                    return unreadableResult;
                }

                progress?.Report(localizer[LK.Loading.SavingRule]);
                var proxyResult = await CreateReverseProxyRuleAsync(configuration, reverseProxy, cancellationToken);

                if (!proxyResult.Success)
                {
                    LogReverseProxyCreationFailedAdd(configuration.Name);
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
                        await DeleteReverseProxyRuleAsync(configuration, reverseProxy, CancellationToken.None);
                    }

                    throw;
                }

                undoesAccount = false;
                var (instance, started) = await AddInstanceAsync(configuration, accounts, progress);

                return DescribeSave(instance, configuration, started);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) // Service contract requires returning a result rather than rethrowing.
            {
                LogErrorAddingWebsite(ex, configuration.Name);
                return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.OperationFailed]);
            }
            finally
            {
                // Token None: an account left behind belongs to no site, whatever ended the add
                if (undoesAccount)
                {
                    await accounts.RemoveAsync(configuration, CancellationToken.None);
                }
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
    public async Task<ApiResult<SavedWebSite>> UpdateWebsiteAsync(
        WebSiteConfiguration configuration, IReverseProxyManagerService reverseProxy, ISiteAccountService accounts,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        // Stored as the live site: the caller's object stays the caller's, as the site dialog keeps and binds its own
        configuration = configuration.Clone();
        await _lock.WaitAsync(cancellationToken);

        try
        {
            if (!_sites.TryGetValue(configuration.Id, out var entry))
            {
                LogInstanceNotFoundUpdate(configuration.Name);
                return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.InstanceNotFound]);
            }

            var existingInstance = entry.Instance;

            // What DSM's rule is found by, and restored to if saving fails
            var previousConfiguration = existingInstance.Configuration;

            // Assigned when the site was added, and kept: the client has no say in it
            configuration.InternalPort = previousConfiguration.InternalPort;
            configuration.Account = previousConfiguration.Account;

            var sharedNameResult = ValidateNameNotShared(configuration, configuration.Id);

            if (sharedNameResult is not null)
            {
                return sharedNameResult;
            }

            var sharedRuleResult = ValidateRuleNotShared(configuration, configuration.Id);

            if (sharedRuleResult is not null)
            {
                return sharedRuleResult;
            }

            var validationResult = ValidateConfiguration(configuration, configuration.Id);

            if (validationResult is not null)
            {
                return validationResult;
            }

            var moves = configuration.ApplicationRealPath != previousConfiguration.ApplicationRealPath;
            var wasRunning = entry.LifecycleManager.GetRuntimeState().IsRunning;
            var updated = false;

            try
            {
                if (moves)
                {
                    // Before its account loses the folder it writes in
                    progress?.Report(localizer[LK.Loading.StoppingWebsite, configuration.Name]);
                    await entry.LifecycleManager.StopAsync(keepKeeper: true, cancellationToken);
                }

                await StopIfAccountGoneAsync(entry, cancellationToken);

                progress?.Report(localizer[LK.Loading.PreparingAccount]);

                // Neither step for a site left disabled: a folder that is gone, or closed to the package, would forbid it
                var prepared = moves ? await accounts.MoveAsync(previousConfiguration, configuration, cancellationToken)
                    : configuration.IsEnabled ? await accounts.PrepareAsync(configuration, cancellationToken)
                    : ApiResult.CreateSuccess();

                if (!prepared.Success)
                {
                    return ApiResult<SavedWebSite>.CreateFailure(prepared.Message ?? localizer[LK.Error.OperationFailed]);
                }

                var unreadableResult = moves || configuration.IsEnabled ? await ValidateApplicationReadableAsync(configuration) : null;

                if (unreadableResult is not null)
                {
                    return unreadableResult;
                }

                progress?.Report(localizer[LK.Loading.SavingRule]);
                var proxyResult = await UpdateReverseProxyRuleAsync(previousConfiguration, configuration, reverseProxy, cancellationToken);

                if (!proxyResult.Success)
                {
                    LogReverseProxyUpdateFailed(configuration.Name);
                    return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.FailedToUpdateReverseProxy, proxyResult.Message ?? localizer[LK.Error.Unknown]]);
                }

                try
                {
                    await configService.UpdateSiteAsync(configuration, cancellationToken);
                }
                catch
                {
                    // DSM already follows the new configuration: point it back to the one on disk
                    await UpdateReverseProxyRuleAsync(configuration, previousConfiguration, reverseProxy, CancellationToken.None);

                    throw;
                }

                updated = true;
                var started = await UpdateInstanceAsync(entry, configuration, wasRunning, accounts, progress);

                return DescribeSave(existingInstance, configuration, started);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) // Service contract requires returning a result rather than rethrowing.
            {
                LogErrorUpdatingWebsite(ex, configuration.Name);
                return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.OperationFailed]);
            }
            finally
            {
                // The site stays as it was: its account gets the previous folder back
                if (moves && !updated)
                {
                    await accounts.MoveAsync(configuration, previousConfiguration, CancellationToken.None);
                }

                if (wasRunning && !updated && !entry.LifecycleManager.GetRuntimeState().IsRunning)
                {
                    progress?.Report(localizer[LK.Loading.StartingWebsite, previousConfiguration.Name]);
                    await StartInstanceAsync(entry, accounts, CancellationToken.None);
                }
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
    public async Task<ApiResult> RemoveWebsiteAsync(
        Guid id, IReverseProxyManagerService reverseProxy, ISiteAccountService accounts,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);

        try
        {
            return await RemoveInstanceAsync(id, reverseProxy, accounts, progress, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Starts a website, whose keeper DSM brings with the caller's session. Its account gets back first what it may have
    /// lost: an application deployed by replacing its folder is closed to it.
    /// </summary>
    public async Task<ApiResult> StartWebsiteAsync(Guid id, ISiteAccountService accounts, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);

        try
        {
            if (!_sites.TryGetValue(id, out var entry))
            {
                LogCannotStartSiteNotFound(id);
                return ApiResult.CreateFailure(localizer[LK.Error.SiteNotFound, id]);
            }

            await StopIfAccountGoneAsync(entry, cancellationToken);
            var prepared = await accounts.PrepareAsync(entry.Instance.Configuration, cancellationToken);

            return prepared.Success ? await StartInstanceAsync(entry, accounts, cancellationToken) : prepared;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Stops a website and waits for its process to exit.
    /// </summary>
    public async Task<ApiResult> StopWebsiteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        if (!_sites.TryGetValue(id, out var entry))
        {
            LogCannotStopSiteNotFound(id);
            return ApiResult.CreateFailure(localizer[LK.Error.SiteNotFound, id]);
        }

        var result = await entry.LifecycleManager.StopAsync(cancellationToken: cancellationToken);

        if (result.Success)
        {
            UpdateInstanceRuntimeState(entry.Instance, entry.LifecycleManager.GetRuntimeState());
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
        LogHostingServiceStarted();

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
        LogStoppingAllWebsites();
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
            LogInstanceInitializationSkipped(ex);

            return;
        }

        foreach (var site in allSites)
        {
            var instance = new WebSiteInstance(site);

            if (!String.IsNullOrEmpty(site.ApplicationRealPath))
            {
                var runtimeInfo = assemblyRuntimeDetector.Detect(site.ApplicationRealPath, site.AdditionalEnvironmentVariables);
                instance.RequiredFramework = runtimeInfo?.Channel;
            }

            _sites[instance.Id] = new SiteEntry(instance, CreateLifecycleManager(site));

            LogInstanceCreated(site.Name);
        }

        LogAllInstancesInitialized(_sites.Count);
    }

    private async Task StartEligibleSitesAsync()
    {
        var eligible = _sites.Values.Where(e => e.Instance.Configuration.IsEnabled && e.Instance.Configuration.AutoStart).ToList();

        // DSM's task brings every site's keeper, when the NAS starts and with each start asked for: one that arrives for a
        // site left stopped is sent away. Not the others, whose keeper may already be waiting: heard before the start below, it was sent away too
        await Task.WhenAll(_sites.Values.Except(eligible).Select(e => e.LifecycleManager.ConnectAsync()));

        var results = await Task.WhenAll(eligible.Select(e => StartInstanceAsync(e, accounts: null)));

        // Names, not the results' messages: those are localized for a browser, and each cause is logged already
        List<string> failed = [.. eligible.Where((_, index) => !results[index].Success).Select(e => e.Instance.Configuration.Name)];

        if (failed.Count != 0)
        {
            LogSitesFailedToStart(failed.Count, String.Join(", ", failed));
        }
    }

    #endregion

    #region Instance Management

    /// <summary>
    /// Starts a site through its lifecycle manager; without the caller's session, once DSM has run its task by itself.
    /// </summary>
    private async Task<ApiResult> StartInstanceAsync(SiteEntry entry, ISiteAccountService? accounts, CancellationToken cancellationToken = default)
    {
        var configuration = entry.Instance.Configuration;

        // The dialog's rule, for the Start button too: a disabled site never starts
        if (!configuration.IsEnabled)
        {
            LogCannotStartSiteDisabled(configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.SiteDisabled, configuration.Name]);
        }

        var result = await entry.LifecycleManager.StartAsync(accounts is null ? null : () => accounts.LaunchAsync(configuration, cancellationToken));

        if (result.Success)
        {
            UpdateInstanceRuntimeState(entry.Instance, entry.LifecycleManager.GetRuntimeState());
        }

        return result;
    }

    /// <summary>
    /// An account deleted in DSM is made again with a new folder: what still runs would wait at the pipes of the old one.
    /// </summary>
    private async Task StopIfAccountGoneAsync(SiteEntry entry, CancellationToken cancellationToken)
    {
        if (!keepers.HasAccount(entry.Instance.Configuration.Account))
        {
            await entry.LifecycleManager.StopAsync(cancellationToken: cancellationToken);
        }
    }

    private async Task<(WebSiteInstance Instance, ApiResult Started)> AddInstanceAsync(WebSiteConfiguration configuration, ISiteAccountService accounts, IProgress<string>? progress)
    {
        var started = ApiResult.CreateSuccess();
        var instance = new WebSiteInstance(configuration);
        var entry = new SiteEntry(instance, CreateLifecycleManager(configuration));
        _sites[instance.Id] = entry;

        LogInstanceAdded(configuration.Name);

        if (configuration.IsEnabled && configuration.AutoStart)
        {
            progress?.Report(localizer[LK.Loading.StartingWebsite, configuration.Name]);
            started = await StartInstanceAsync(entry, accounts);
        }
        else
        {
            // The start of another site brings its keeper all the same, which would wait for ever
            await entry.LifecycleManager.ConnectAsync();
        }

        return (instance, started);
    }

    /// <summary>
    /// Has the site follow what was saved. <paramref name="wasRunning"/> says whether it ran before the edit, which may
    /// have stopped it.
    /// </summary>
    private async Task<ApiResult> UpdateInstanceAsync(
        SiteEntry entry, WebSiteConfiguration newConfiguration, bool wasRunning, ISiteAccountService accounts, IProgress<string>? progress)
    {
        var existingInstance = entry.Instance;
        var started = ApiResult.CreateSuccess();

        // The process's state, not the instance's copy: a site that died or restarted since the last read has changed it
        wasRunning |= entry.LifecycleManager.GetRuntimeState().IsRunning;
        var requiresRestart = ConfigurationRequiresRestart(existingInstance.Configuration, newConfiguration);
        var starts = newConfiguration.IsEnabled && (wasRunning || newConfiguration.AutoStart);

        // Before the stop below, so a site disabled by this edit stops with its new name and timeout
        if (!requiresRestart)
        {
            entry.LifecycleManager.Configuration = newConfiguration;
        }

        // Whatever it reads as when its process has to change: a stop already under way, or a restart waiting its delay,
        // does not show, and would leave the old command running
        if (requiresRestart || (wasRunning && !newConfiguration.IsEnabled))
        {
            LogStoppingSiteDisabledOrRestart(newConfiguration.Name);
            progress?.Report(localizer[LK.Loading.StoppingWebsite, newConfiguration.Name]);
            await entry.LifecycleManager.StopAsync(keepKeeper: starts);
        }

        existingInstance.Configuration = newConfiguration;
        entry.LifecycleManager.Configuration = newConfiguration;

        LogInstanceUpdated(newConfiguration.Name);

        if (starts && !entry.LifecycleManager.GetRuntimeState().IsRunning)
        {
            progress?.Report(localizer[LK.Loading.StartingWebsite, newConfiguration.Name]);
            started = await StartInstanceAsync(entry, accounts);
        }

        // Returned to the dialog, which decides from it whether to start the site
        UpdateInstanceRuntimeState(existingInstance, entry.LifecycleManager.GetRuntimeState());

        return started;
    }

    private SiteLifecycleManager CreateLifecycleManager(WebSiteConfiguration configuration)
        => new(loggerFactory.CreateLogger<SiteLifecycleManager>(), localizer, keepers, assemblyRuntimeDetector, timeProvider, configuration);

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

    private async Task<ApiResult> RemoveInstanceAsync(
        Guid instanceId, IReverseProxyManagerService reverseProxy, ISiteAccountService accounts,
        IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (!_sites.TryGetValue(instanceId, out var entry))
        {
            LogCannotRemoveInstanceNotFound(instanceId);
            return ApiResult.CreateFailure(localizer[LK.Error.InstanceNotFound]);
        }

        var instance = entry.Instance;
        var siteName = instance.Configuration.Name;

        try
        {
            // Whatever it reads as: a stopped site succeeds, and one waiting out its automatic restart loses it, or the restart
            // could start it during the DSM call below and the disposal kill it
            progress?.Report(localizer[LK.Loading.StoppingWebsite, siteName]);
            var stopResult = await entry.LifecycleManager.StopAsync();

            if (!stopResult.Success)
            {
                LogFailedToStopBeforeDeletion(siteName);
                // Continue with cleanup anyway
            }

            // Best effort: a refusal is logged, the removal goes on and its result names the rule left in DSM
            progress?.Report(localizer[LK.Loading.DeletingRule]);
            var proxyDeleteResult = await DeleteReverseProxyRuleAsync(instance.Configuration, reverseProxy, cancellationToken);

            if (!proxyDeleteResult.Success)
            {
                LogReverseProxyDeletionFailed(siteName);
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
                    await CreateReverseProxyRuleAsync(instance.Configuration, reverseProxy, CancellationToken.None);
                }

                throw;
            }

            _ = _sites.TryRemove(instanceId, out var removedEntry);

            if (removedEntry is not null)
            {
                // Before the account's folder goes: the pipes to its keeper are there
                await removedEntry.LifecycleManager.DisposeAsync();
            }

            // Last, once nothing can bring the site back. Token None: what is left would belong to no site
            progress?.Report(localizer[LK.Loading.DeletingAccount]);
            var accountRemoved = await accounts.RemoveAsync(instance.Configuration, CancellationToken.None);

            LogInstanceRemoved(siteName);

            List<string> left = [];

            if (!proxyDeleteResult.Success)
            {
                left.Add(localizer[LK.Home.ReverseProxyRuleLeft, RuleAddress(instance.Configuration)]);
            }

            if (!accountRemoved)
            {
                left.Add(localizer[LK.Home.SiteAccountLeft, instance.Configuration.Account]);
            }

            return left.Count == 0 ? ApiResult.CreateSuccess() : ApiResult.CreateSuccess(String.Join(' ', left));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogFailedToRemoveSite(ex, siteName);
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
                    await entry.LifecycleManager.StopAsync(keepKeeper: true, cancellationToken);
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
    private async Task<ApiResult<bool>> CreateReverseProxyRuleAsync(WebSiteConfiguration configuration, IReverseProxyManagerService reverseProxy, CancellationToken cancellationToken)
    {
        try
        {
            var created = await reverseProxy.CreateAsync(configuration, cancellationToken);
            LogReverseProxyRuleCreated(configuration.Name);
            return ApiResult<bool>.CreateSuccess(created);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogFailedToCreateReverseProxyRule(ex, configuration.Name);
            return ApiResult<bool>.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    /// <summary>
    /// Updates the reverse proxy rule of the previous configuration for the specified website configuration.
    /// </summary>
    private async Task<ApiResult> UpdateReverseProxyRuleAsync(
        WebSiteConfiguration previous, WebSiteConfiguration configuration, IReverseProxyManagerService reverseProxy, CancellationToken cancellationToken)
    {
        try
        {
            await reverseProxy.UpdateAsync(previous, configuration, cancellationToken);
            LogReverseProxyRuleUpdated(configuration.Name);
            return ApiResult.CreateSuccess();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogFailedToUpdateReverseProxyRule(ex, configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    /// <summary>
    /// Deletes a reverse proxy rule for the specified website configuration.
    /// </summary>
    private async Task<ApiResult> DeleteReverseProxyRuleAsync(WebSiteConfiguration configuration, IReverseProxyManagerService reverseProxy, CancellationToken cancellationToken)
    {
        try
        {
            await reverseProxy.DeleteAsync(configuration, cancellationToken);
            LogReverseProxyRuleDeleted(configuration.Name);
            return ApiResult.CreateSuccess();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogFailedToDeleteReverseProxyRule(ex, configuration.Name);
            return ApiResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Detects the required .NET runtime from the assembly. A success whatever it finds: the site is saved by then, and
    /// a failure would tell the dialog to save it again.
    /// </summary>
    private ApiResult<SavedWebSite> DescribeSave(WebSiteInstance instance, WebSiteConfiguration configuration, ApiResult started)
    {
        var runtimeInfo = assemblyRuntimeDetector.Detect(configuration.ApplicationRealPath, configuration.AdditionalEnvironmentVariables);

        // Also when undetectable: an edit's previous channel would make the dialog offer a framework nothing needs
        instance.RequiredFramework = runtimeInfo?.Channel;

        var warning = runtimeInfo switch
        {
            null => RuntimeWarning.DetectionFailed,
            { IsCompatible: false } => RuntimeWarning.FrameworkMissing,
            _ => RuntimeWarning.None
        };

        return ApiResult<SavedWebSite>.CreateSuccess(new(instance, warning, started.Success ? null : started.Message));
    }

    /// <summary>
    /// Runs the configuration's own rules, the site dialog's; null when the configuration is valid.
    /// </summary>
    private ApiResult<SavedWebSite>? ValidateConfiguration(WebSiteConfiguration configuration, Guid siteId)
    {
        List<ValidationResult> refusals = [];

        return Validator.TryValidateObject(configuration, new(configuration), refusals)
            ? ValidateFolderNotShared(configuration, siteId)
            : ApiResult<SavedWebSite>.CreateFailure(refusals.ToMessage());
    }

    /// <summary>
    /// Refuses a folder that is another site's, holds it or lies in it: each site writes in its own, so neither could be
    /// kept out of the other's.
    /// <paramref name="siteId"/> is left out: the edited site, or <c>Guid.Empty</c> for a new one, whose id is the client's.
    /// </summary>
    private ApiResult<SavedWebSite>? ValidateFolderNotShared(WebSiteConfiguration configuration, Guid siteId)
    {
        var folder = FolderOf(configuration);
        var other = _sites.Values.FirstOrDefault(entry => entry.Instance.Id != siteId
            && FolderOf(entry.Instance.Configuration) is var otherFolder
            && (folder.StartsWith(otherFolder, StringComparison.Ordinal) || otherFolder.StartsWith(folder, StringComparison.Ordinal)));

        return other is null || configuration.ApplicationRealPath.Length == 0
            ? null
            : ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.SiteFolderShared, other.Instance.Configuration.Name]);
    }

    /// <summary>
    /// With its final separator, or /sites/blog would hold /sites/blog2.
    /// </summary>
    private static string FolderOf(WebSiteConfiguration configuration)
        => Path.GetDirectoryName(configuration.ApplicationRealPath) + Path.DirectorySeparatorChar;

    /// <summary>
    /// Refuses another site's name before any DSM write: the configuration holds one site per name, and its own refusal,
    /// once the rule was written, read as a generic failure.
    /// <paramref name="siteId"/> is left out: the edited site, or <c>Guid.Empty</c> for a new one, whose id is the client's.
    /// </summary>
    private ApiResult<SavedWebSite>? ValidateNameNotShared(WebSiteConfiguration configuration, Guid siteId)
        => _sites.Values.Any(entry => entry.Instance.Id != siteId && entry.Instance.Configuration.Name == configuration.Name)
            ? ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.SiteNameInUse], ApiErrorCode.NameInUse)
            : null;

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

        LogSitesNotLoaded(failure, configuration.Name);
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
    private async Task<int> FreeInternalPortAsync(WebSiteConfiguration configuration, IReverseProxyManagerService reverseProxy, CancellationToken cancellationToken)
    {
        var forwarded = await reverseProxy.GetBackendPortsOfOtherRulesAsync(configuration, cancellationToken);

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
    /// Refuses an application this process cannot open, though DSM has just been asked for it: the runtime it needs is
    /// read here. Opening the file measures the real access without reimplementing DSM's rules.
    /// </summary>
    private async Task<ApiResult<SavedWebSite>?> ValidateApplicationReadableAsync(WebSiteConfiguration configuration)
    {
        // A local run has no NAS path to open
        if (String.IsNullOrEmpty(configuration.ApplicationRealPath) || !keepers.IsAvailable)
        {
            return null;
        }

        try
        {
            await SiteFile.CheckReadableAsync(configuration.ApplicationRealPath);
        }
        catch (UnauthorizedAccessException)
        {
            LogApplicationNotReadable(configuration.Name, configuration.ApplicationRealPath);
            return ApiResult<SavedWebSite>.CreateFailure(localizer[LK.Error.ApplicationNotReadable, configuration.ApplicationPath]);
        }
        catch (IOException)
        {
            // Missing: the start says so, and the site is saved all the same
        }

        return null;
    }

    #endregion

    #region Logging

    /// <summary>
    /// Logs reverse proxy creation failure during website addition; the cause is logged where it happened.
    /// </summary>
    [LoggerMessage(EventId = 1800002, Level = LogLevel.Error, Message = "Reverse proxy creation failed for '{SiteName}'")]
    private partial void LogReverseProxyCreationFailedAdd(string siteName);

    /// <summary>
    /// Logs error during website addition.
    /// </summary>
    [LoggerMessage(EventId = 1800003, Level = LogLevel.Error, Message = "Error adding website: {SiteName}")]
    private partial void LogErrorAddingWebsite(Exception ex, string siteName);

    /// <summary>
    /// Logs that no instance was found for site during update.
    /// </summary>
    [LoggerMessage(EventId = 1800004, Level = LogLevel.Error, Message = "Instance not found for site: {SiteName}")]
    private partial void LogInstanceNotFoundUpdate(string siteName);

    /// <summary>
    /// Logs reverse proxy update failure during website update; the cause is logged where it happened.
    /// </summary>
    [LoggerMessage(EventId = 1800006, Level = LogLevel.Error, Message = "Reverse proxy update failed for '{SiteName}'")]
    private partial void LogReverseProxyUpdateFailed(string siteName);

    /// <summary>
    /// Logs error during website update.
    /// </summary>
    [LoggerMessage(EventId = 1800007, Level = LogLevel.Error, Message = "Error updating website: {SiteName}")]
    private partial void LogErrorUpdatingWebsite(Exception ex, string siteName);

    /// <summary>
    /// Logs that site cannot be started (not found).
    /// </summary>
    [LoggerMessage(EventId = 1800008, Level = LogLevel.Warning, Message = "Cannot start site: site with ID {InstanceId} not found")]
    private partial void LogCannotStartSiteNotFound(Guid instanceId);

    /// <summary>
    /// Logs that site cannot be stopped (not found).
    /// </summary>
    [LoggerMessage(EventId = 1800009, Level = LogLevel.Warning, Message = "Cannot stop site: site with ID {InstanceId} not found")]
    private partial void LogCannotStopSiteNotFound(Guid instanceId);

    /// <summary>
    /// Logs that the WebSite hosting service has started.
    /// </summary>
    [LoggerMessage(EventId = 1800010, Level = LogLevel.Information, Message = "WebSite hosting service started")]
    private partial void LogHostingServiceStarted();

    /// <summary>
    /// Logs stopping of all websites.
    /// </summary>
    [LoggerMessage(EventId = 1800011, Level = LogLevel.Information, Message = "Stopping all websites")]
    private partial void LogStoppingAllWebsites();

    /// <summary>
    /// Logs instance creation for a site.
    /// </summary>
    [LoggerMessage(EventId = 1800012, Level = LogLevel.Information, Message = "Instance created for site: {SiteName}")]
    private partial void LogInstanceCreated(string siteName);

    /// <summary>
    /// Logs total instances initialized.
    /// </summary>
    [LoggerMessage(EventId = 1800013, Level = LogLevel.Information, Message = "All instances initialized: {Count} sites")]
    private partial void LogAllInstancesInitialized(int count);

    /// <summary>
    /// Logs the sites autostart could not start, by name; each cause is logged by its lifecycle manager.
    /// </summary>
    [LoggerMessage(EventId = 1800014, Level = LogLevel.Warning, Message = "{Count} site(s) failed to start: {SiteNames}")]
    private partial void LogSitesFailedToStart(int count, string siteNames);

    /// <summary>
    /// Logs instance addition for a site.
    /// </summary>
    [LoggerMessage(EventId = 1800015, Level = LogLevel.Information, Message = "Instance added for site: {SiteName}")]
    private partial void LogInstanceAdded(string siteName);

    /// <summary>
    /// Logs site stopping due to disable or restart requirement.
    /// </summary>
    [LoggerMessage(EventId = 1800016, Level = LogLevel.Information, Message = "Stopping site: {SiteName} (disabled or restart required)")]
    private partial void LogStoppingSiteDisabledOrRestart(string siteName);

    /// <summary>
    /// Logs instance update for a site.
    /// </summary>
    [LoggerMessage(EventId = 1800017, Level = LogLevel.Information, Message = "Instance updated for site: {SiteName}")]
    private partial void LogInstanceUpdated(string siteName);

    /// <summary>
    /// Logs that instance cannot be removed (not found).
    /// </summary>
    [LoggerMessage(EventId = 1800018, Level = LogLevel.Warning, Message = "Cannot remove instance: instance {InstanceId} not found")]
    private partial void LogCannotRemoveInstanceNotFound(Guid instanceId);

    /// <summary>
    /// Logs failure to stop a site before its deletion; the cause is logged by its lifecycle manager.
    /// </summary>
    [LoggerMessage(EventId = 1800019, Level = LogLevel.Warning, Message = "Failed to stop site '{SiteName}' before deletion")]
    private partial void LogFailedToStopBeforeDeletion(string siteName);

    /// <summary>
    /// Logs reverse proxy deletion failure (non-blocking); the cause is logged where it happened.
    /// </summary>
    [LoggerMessage(EventId = 1800020, Level = LogLevel.Warning, Message = "Reverse proxy deletion failed for '{SiteName}' (site will be removed anyway)")]
    private partial void LogReverseProxyDeletionFailed(string siteName);

    /// <summary>
    /// Logs instance removal for a site.
    /// </summary>
    [LoggerMessage(EventId = 1800021, Level = LogLevel.Information, Message = "Instance removed for site: {SiteName}")]
    private partial void LogInstanceRemoved(string siteName);

    /// <summary>
    /// Logs error during site removal.
    /// </summary>
    [LoggerMessage(EventId = 1800022, Level = LogLevel.Error, Message = "Failed to remove site: {SiteName}")]
    private partial void LogFailedToRemoveSite(Exception ex, string siteName);

    /// <summary>
    /// Logs successful reverse proxy rule creation.
    /// </summary>
    [LoggerMessage(EventId = 1800025, Level = LogLevel.Information, Message = "Reverse proxy rule created for site '{SiteName}'")]
    private partial void LogReverseProxyRuleCreated(string siteName);

    /// <summary>
    /// Logs error creating reverse proxy rule.
    /// </summary>
    [LoggerMessage(EventId = 1800026, Level = LogLevel.Error, Message = "Failed to create reverse proxy rule for '{SiteName}'")]
    private partial void LogFailedToCreateReverseProxyRule(Exception ex, string siteName);

    /// <summary>
    /// Logs successful reverse proxy rule update.
    /// </summary>
    [LoggerMessage(EventId = 1800027, Level = LogLevel.Information, Message = "Reverse proxy rule updated for '{SiteName}'")]
    private partial void LogReverseProxyRuleUpdated(string siteName);

    /// <summary>
    /// Logs error updating reverse proxy rule.
    /// </summary>
    [LoggerMessage(EventId = 1800028, Level = LogLevel.Error, Message = "Failed to update reverse proxy rule for '{SiteName}'")]
    private partial void LogFailedToUpdateReverseProxyRule(Exception ex, string siteName);

    /// <summary>
    /// Logs successful reverse proxy rule deletion.
    /// </summary>
    [LoggerMessage(EventId = 1800029, Level = LogLevel.Information, Message = "Reverse proxy rule deleted for site '{SiteName}'")]
    private partial void LogReverseProxyRuleDeleted(string siteName);

    /// <summary>
    /// Logs error deleting reverse proxy rule.
    /// </summary>
    [LoggerMessage(EventId = 1800030, Level = LogLevel.Error, Message = "Failed to delete reverse proxy rule for '{SiteName}'")]
    private partial void LogFailedToDeleteReverseProxyRule(Exception ex, string siteName);

    /// <summary>
    /// Logs that no instance could be initialized because the configuration could not be read.
    /// </summary>
    [LoggerMessage(EventId = 1800031, Level = LogLevel.Error, Message = "No website was initialized: the configuration could not be read. The host starts so the interface and logs stay reachable, and no write is attempted over an unreadable file")]
    private partial void LogInstanceInitializationSkipped(Exception ex);

    /// <summary>
    /// Logs a site refused because the package's account cannot read its application.
    /// </summary>
    [LoggerMessage(EventId = 1800032, Level = LogLevel.Warning, Message = "Site '{SiteName}' refused: the package's account cannot read {Path}")]
    private partial void LogApplicationNotReadable(string siteName, string path);

    /// <summary>
    /// Logs a site refused because every port of the package's range is held by a site or a listening process.
    /// </summary>
    [LoggerMessage(EventId = 1800033, Level = LogLevel.Warning, Message = "Site '{SiteName}' refused: every port of the package's range is taken")]
    private partial void LogNoFreeInternalPort(string siteName);

    /// <summary>
    /// Logs a site refused because the configuration holds sites this process did not load at startup.
    /// </summary>
    [LoggerMessage(EventId = 1800034, Level = LogLevel.Warning, Message = "Site '{SiteName}' refused: the configuration holds sites this process did not load at startup; restart the package once it is readable")]
    private partial void LogSitesNotLoaded(Exception? exception, string siteName);

    /// <summary>
    /// Logs a start refused because the site is disabled.
    /// </summary>
    [LoggerMessage(EventId = 1800035, Level = LogLevel.Warning, Message = "Cannot start site '{SiteName}': it is disabled")]
    private partial void LogCannotStartSiteDisabled(string siteName);

    #endregion
}

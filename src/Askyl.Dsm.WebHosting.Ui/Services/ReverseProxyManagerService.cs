using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.Network;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.ReverseProxy;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters.Core.AppPortal.ReverseProxy;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses.Core.AppPortal.ReverseProxy;
using Askyl.Dsm.WebHosting.Tools.Extensions;

namespace Askyl.Dsm.WebHosting.Ui.Services;

public partial class ReverseProxyManagerService(
    ILogger<ReverseProxyManagerService> logger,
    IDsmSession dsmSession) : IReverseProxyManagerService
{
    #region Constants

    /// <summary>
    /// Marks the rules this package manages.
    /// </summary>
    internal const string DescriptionPrefix = "ADWH - ";

    /// <summary>
    /// DSM's WebSocket pair, as its rule editor adds it (this and the next three); DSM's nginx.conf maps
    /// $connection_upgrade to "close" for a request asking for no upgrade.
    /// </summary>
    private const string UpgradeHeaderName = "Upgrade";

    private const string UpgradeHeaderValue = "$http_upgrade";

    private const string ConnectionHeaderName = "Connection";

    private const string ConnectionHeaderValue = "$connection_upgrade";

    internal const int ErrorCodeNotFound = 404;

    private static readonly ReverseProxyCustomHeader[] WebSocketHeaders =
    [
        new() { Name = UpgradeHeaderName, Value = UpgradeHeaderValue },
        new() { Name = ConnectionHeaderName, Value = ConnectionHeaderValue }
    ];

    #endregion

    #region Public API

    /// <summary>
    /// Creates a reverse proxy for the specified site with idempotency check.
    /// </summary>
    /// <returns>Whether this call created the rule, rather than finding one of the package's already in place.</returns>
    public async Task<bool> CreateAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default)
    {
        logger.CreatingReverseProxy(site.Name);

        var existingProxy = await FindByCompositeKeyAsync(site, cancellationToken);

        if (existingProxy is not null)
        {
            logger.ReverseProxyAlreadyExists(site.Name, existingProxy.UUID);

            // Left by an uninstall, or a removal DSM refused: it carries that site's name, HSTS and port, not this one's
            await UpdateAsync(site, site, cancellationToken);

            return false;
        }

        var description = GetDescription(site.Name);
        var proxy = new ReverseProxy
        {
            Description = description,
            Frontend = new(site.HostName, site.PublicPort, (int)site.Protocol, new(SendsHsts(site))),
            Backend = new(WebSiteConstants.SiteHost, site.InternalPort, (int)ProtocolType.HTTP),
            CustomizeHeaders = WithWebSocketHeaders([])
        };

        var createParams = new ReverseProxyCreateParameters(proxy);

        var response = await dsmSession.ExecuteAsync<ApiResponseBase<object>>(createParams, cancellationToken);

        if (!response.IsValid())
        {
            logger.FailedToCreateReverseProxy(site.Name, response?.Error?.Code);
            throw new InvalidOperationException($"Failed to create reverse proxy for site '{site.Name}'");
        }

        // Read back rather than trusting the response's UUID
        var createdProxy = await FindByCompositeKeyAsync(site, cancellationToken);

        if (createdProxy is null)
        {
            logger.ReverseProxyCreationNotVerified(site.Name);
            throw new InvalidOperationException($"Reverse proxy creation succeeded but could not verify existence for site '{site.Name}'");
        }

        logger.ReverseProxyCreated(site.Name, createdProxy.UUID);

        return true;
    }

    /// <summary>
    /// Points the reverse proxy of the previous configuration at the given one.
    /// </summary>
    public async Task UpdateAsync(WebSiteConfiguration previous, WebSiteConfiguration config, CancellationToken cancellationToken = default)
    {
        logger.UpdatingReverseProxy(config.Name);

        // The rule carries the previous key, or already the new one when DSM is ahead of the disk: an update whose
        // answer was lost, or a rule edited in DSM by hand. Required: a refused list read as a rule gone
        var allProxies = await GetAllReverseProxiesAsync(cancellationToken, required: true);
        var proxy = FindByCompositeKey(allProxies, previous)
            ?? FindByCompositeKey(allProxies, config)
            ?? throw new InvalidOperationException($"Reverse proxy not found for site '{config.Name}'. You may need to recreate it.");

        var updatedProxy = proxy with
        {
            Description = GetDescription(config.Name),
            // Completes the rules created before 0.8.6, leaving the headers set in DSM as they are; null if DSM lists one so
            CustomizeHeaders = WithWebSocketHeaders(proxy.CustomizeHeaders ?? []),
            // Copied, not rebuilt: a rebuilt frontend dropped the access control profile set on the rule in DSM (measured)
            Frontend = proxy.Frontend with
            {
                Fqdn = config.HostName,
                Port = config.PublicPort,
                Protocol = (int)config.Protocol,
                Https = (proxy.Frontend.Https ?? new()) with { Hsts = SendsHsts(config) }
            },
            Backend = new(WebSiteConstants.SiteHost, config.InternalPort, (int)ProtocolType.HTTP)
        };

        var updateParams = new ReverseProxyUpdateParameters(updatedProxy);

        var response = await dsmSession.ExecuteAsync<ApiResponseBase<object>>(updateParams, cancellationToken);

        if (!response.IsValid())
        {
            var exception = new InvalidOperationException($"Failed to update reverse proxy for site '{config.Name}'. API error code: {response?.Error?.Code}");
            logger.FailedToUpdateReverseProxy(exception, config.Name);
            throw exception;
        }

        logger.ReverseProxyUpdated(config.Name);
    }

    /// <summary>
    /// Deletes a reverse proxy using composite key lookup.
    /// </summary>
    public async Task DeleteAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(site);

        // Required: an empty list from a refusal would read as no rule to delete, and the rule would stay unannounced
        var proxy = await FindByCompositeKeyAsync(site, cancellationToken, required: true);

        if (proxy?.UUID is not { } uuid)
        {
            logger.NoReverseProxyToDelete(site.Name);
            return;
        }

        logger.DeletingReverseProxy(uuid, site.Name);

        try
        {
            await DeleteByUuidAsync(uuid, site.Name, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.FailedToDeleteReverseProxy(ex, uuid, site.Name);
            throw;
        }
    }

    /// <summary>
    /// Every rule at another address, the package's or one made in DSM: a site given its port would answer its host name
    /// too. Its own address is left out: a package rule there is taken over, any other makes DSM refuse the create (4154).
    /// </summary>
    public async Task<IReadOnlySet<int>> GetBackendPortsOfOtherRulesAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default)
    {
        var allProxies = await GetAllReverseProxiesAsync(cancellationToken, required: true);

        return allProxies.Where(p => !IsAtAddress(p, site)).Select(p => p.Backend.Port).ToHashSet();
    }

    #endregion

    #region Helper Methods

    /// <summary>
    /// Finds the site's rule by its address: no UUID is stored.
    /// </summary>
    private async Task<ReverseProxy?> FindByCompositeKeyAsync(WebSiteConfiguration config, CancellationToken cancellationToken, bool required = false)
    {
        var allProxies = await GetAllReverseProxiesAsync(cancellationToken, required);

        return FindByCompositeKey(allProxies, config);
    }

    /// <summary>
    /// Only among the package's own rules, told by their description: one made in DSM is never reused, moved or deleted.
    /// The address alone finds it, DSM holding one rule per host name, public port and protocol (4154): the internal
    /// port is the server's, and a rule an uninstall left points at an older one.
    /// </summary>
    private static ReverseProxy? FindByCompositeKey(List<ReverseProxy> proxies, WebSiteConfiguration config)
        => proxies.FirstOrDefault(p => IsPackageRule(p) && IsAtAddress(p, config));

    /// <summary>
    /// The headers with DSM's WebSocket pair added where missing: without it, a site's WebSocket never gets through the rule.
    /// A header of the same name set in DSM is kept as it is.
    /// </summary>
    private static List<ReverseProxyCustomHeader> WithWebSocketHeaders(List<ReverseProxyCustomHeader> headers)
        => [.. headers, .. WebSocketHeaders.Where(pair => !headers.Any(header => String.Equals(header.Name, pair.Name, StringComparison.OrdinalIgnoreCase)))];

    /// <summary>
    /// HSTS only over HTTPS: the dialog greys it out over HTTP, where a browser ignores it anyway.
    /// </summary>
    private static bool SendsHsts(WebSiteConfiguration config) => config.EnableHSTS && config.Protocol == ProtocolType.HTTPS;

    private static bool IsPackageRule(ReverseProxy proxy)
        => proxy.Description?.StartsWith(DescriptionPrefix, StringComparison.Ordinal) == true;

    private static bool IsAtAddress(ReverseProxy proxy, WebSiteConfiguration config)
        => String.Equals(proxy.Frontend.Fqdn, config.HostName, StringComparison.OrdinalIgnoreCase)
            && proxy.Frontend.Port == config.PublicPort
            && proxy.Frontend.Protocol == (int)config.Protocol;

    /// <summary>
    /// Gets all reverse proxies from DSM.
    /// </summary>
    private async Task<List<ReverseProxy>> GetAllReverseProxiesAsync(CancellationToken cancellationToken, bool required = false)
    {
        var parameters = new ReverseProxyListParameters();
        var response = await dsmSession.ExecuteAsync<ReverseProxyListResponse>(parameters, cancellationToken);

        // Nothing else reports it: the DSM client leaves the severity of a refusal to its callers
        if (response?.Success != true)
        {
            logger.FailedToListReverseProxies(response?.Error?.Code);

            // A create that misses meets DSM's refusal next; an update, a delete or a set of ports to avoid has nothing
            // behind it
            if (required)
            {
                throw new InvalidOperationException("DSM refused to list its reverse proxy rules");
            }
        }

        return response?.Data?.Entries ?? [];
    }

    /// <summary>
    /// Deletes a reverse proxy by UUID.
    /// </summary>
    private async Task DeleteByUuidAsync(Guid uuid, string siteName, CancellationToken cancellationToken)
    {
        var deleteParams = new ReverseProxyDeleteParameters();
        deleteParams.Parameters.Add(uuid);

        var deleteResponse = await dsmSession.ExecuteAsync<ApiResponseBase<object>>(deleteParams, cancellationToken);

        if (!deleteResponse.IsValid())
        {
            if (deleteResponse?.Error?.Code == ErrorCodeNotFound)
            {
                logger.ReverseProxyAlreadyDeleted(siteName);
                return;
            }

            throw new InvalidOperationException($"Failed to delete reverse proxy for site '{siteName}'. API error code: {deleteResponse?.Error?.Code}");
        }

        logger.ReverseProxyDeleted(uuid);
    }

    /// <summary>
    /// Gets the description for a reverse proxy entry.
    /// </summary>
    private static string GetDescription(string siteName) => $"{DescriptionPrefix}{siteName}";

    #endregion
}

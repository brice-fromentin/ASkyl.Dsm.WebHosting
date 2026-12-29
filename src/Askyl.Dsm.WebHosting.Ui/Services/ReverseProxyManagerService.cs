using System.Globalization;
using System.Text.Json.Nodes;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Constants.Network;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.Certificate;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.ReverseProxy;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.AppPortal.ReverseProxy;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Parameters.Core.Certificate;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Core.AppPortal.ReverseProxy;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Core.Certificate;
using Askyl.Dsm.WebHosting.Ui.Tools.Extensions;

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

    /// <summary>
    /// How DSM names a rule among a certificate's services: this subscriber, and the rule's UUID as the service.
    /// </summary>
    private const string CertificateSubscriber = "ReverseProxy";

    private const string SubscriberKey = "subscriber";

    private const string ServiceKey = "service";

    /// <summary>
    /// OpenSSL's date, "Jan  1 00:00:00 2027 GMT": a one-digit day is padded with a space.
    /// </summary>
    private const string CertificateDateFormat = "MMM d HH:mm:ss yyyy 'GMT'";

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
        LogCreatingReverseProxy(site.Name);

        var existingProxy = await FindByCompositeKeyAsync(site, cancellationToken);

        if (existingProxy is not null)
        {
            LogReverseProxyAlreadyExists(site.Name, existingProxy.UUID);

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
            LogFailedToCreateReverseProxy(site.Name, response?.Error?.Code);
            throw new InvalidOperationException($"Failed to create reverse proxy for site '{site.Name}'");
        }

        // Read back rather than trusting the response's UUID
        var createdProxy = await FindByCompositeKeyAsync(site, cancellationToken);

        if (createdProxy is null)
        {
            LogReverseProxyCreationNotVerified(site.Name);
            throw new InvalidOperationException($"Reverse proxy creation succeeded but could not verify existence for site '{site.Name}'");
        }

        LogReverseProxyCreated(site.Name, createdProxy.UUID);

        return true;
    }

    /// <summary>
    /// Points the reverse proxy of the previous configuration at the given one.
    /// </summary>
    public async Task UpdateAsync(WebSiteConfiguration previous, WebSiteConfiguration config, CancellationToken cancellationToken = default)
    {
        LogUpdatingReverseProxy(config.Name);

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
            LogFailedToUpdateReverseProxy(exception, config.Name);
            throw exception;
        }

        LogReverseProxyUpdated(config.Name);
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
            LogNoReverseProxyToDelete(site.Name);
            return;
        }

        LogDeletingReverseProxy(uuid, site.Name);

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
            LogFailedToDeleteReverseProxy(ex, uuid, site.Name);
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

    /// <summary>
    /// Read from DSM each time, nothing being stored: a certificate chosen in DSM's own screen shows too.
    /// </summary>
    public async Task<SiteCertificates> GetCertificatesAsync(WebSiteConfiguration? site, CancellationToken cancellationToken = default)
    {
        try
        {
            var certificates = await ListCertificatesAsync(cancellationToken);
            var bound = site is { Protocol: ProtocolType.HTTPS } ? (await FindBindingAsync(certificates, site, cancellationToken)).Certificate : null;

            return new([.. certificates.Where(certificate => !certificate.IsBroken || certificate == bound).Select(ToDsmCertificate)], bound?.Id);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogFailedToReadCertificates(ex);
            throw;
        }
    }

    /// <summary>
    /// Does nothing when the rule already has the certificate: DSM reloads its web server on each change.
    /// </summary>
    public async Task AssignCertificateAsync(WebSiteConfiguration site, string certificateId, CancellationToken cancellationToken = default)
    {
        try
        {
            var (current, service) = await FindBindingAsync(await ListCertificatesAsync(cancellationToken), site, cancellationToken);

            if (current.Id == certificateId)
            {
                return;
            }

            var parameters = new CertificateServiceSetParameters();
            parameters.Parameters.Add(new(service, current.Id, certificateId));

            var response = await dsmSession.ExecuteAsync<CertificateServiceSetResponse>(parameters, cancellationToken);

            // DSM answers success for a certificate it does not know, and only lists the setting it refused (measured)
            if (response?.Success != true || response.Data?.ErrorSettings is { Count: > 0 })
            {
                throw new InvalidOperationException($"DSM did not assign the certificate. API error code: {response?.Error?.Code}");
            }

            LogCertificateAssigned(site.Name, certificateId, current.Id);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            LogFailedToAssignCertificate(ex, site.Name, certificateId);
            throw;
        }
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
            LogFailedToListReverseProxies(response?.Error?.Code);

            // A create that misses meets DSM's refusal next; an update, a delete or a set of ports to avoid has nothing
            // behind it
            if (required)
            {
                throw new InvalidOperationException("DSM refused to list its reverse proxy rules");
            }
        }

        return response?.Data?.Entries ?? [];
    }

    private async Task<List<CertificateEntry>> ListCertificatesAsync(CancellationToken cancellationToken)
    {
        var response = await dsmSession.ExecuteAsync<CertificateListResponse>(new CertificateListParameters(), cancellationToken);

        return response is { Success: true, Data: { } data }
            ? data.Certificates
            : throw new InvalidOperationException($"DSM refused to list its certificates. API error code: {response?.Error?.Code}");
    }

    /// <summary>
    /// The certificate of an HTTPS site's rule, and the rule as DSM lists it there. Throws rather than finding none: a rule
    /// moved in DSM would show the default as the site's certificate.
    /// </summary>
    private async Task<(CertificateEntry Certificate, JsonObject Service)> FindBindingAsync(List<CertificateEntry> certificates, WebSiteConfiguration site, CancellationToken cancellationToken)
    {
        var rule = await FindByCompositeKeyAsync(site, cancellationToken, required: true)
            ?? throw new InvalidOperationException($"Reverse proxy not found for site '{site.Name}'");

        foreach (var certificate in certificates)
        {
            var service = certificate.Services.FirstOrDefault(service => service[SubscriberKey]?.ToString() == CertificateSubscriber
                && Guid.TryParse(service[ServiceKey]?.ToString(), out var uuid) && uuid == rule.UUID);

            if (service is not null)
            {
                return (certificate, service);
            }
        }

        throw new InvalidOperationException($"DSM lists no certificate for the reverse proxy of site '{site.Name}'");
    }

    private static DsmCertificate ToDsmCertificate(CertificateEntry certificate)
    {
        // The host name first, as in DSM's own screen: it is what tells which certificate suits the site
        string?[] issuedTo = [certificate.Subject?.CommonName, .. certificate.Subject?.AlternativeNames ?? []];
        var name = issuedTo.FirstOrDefault(candidate => !String.IsNullOrWhiteSpace(candidate)) ?? certificate.Id;

        if (!String.IsNullOrWhiteSpace(certificate.Description) && !String.Equals(certificate.Description, name, StringComparison.OrdinalIgnoreCase))
        {
            name = $"{name} ({certificate.Description})";
        }

        var dated = DateTime.TryParseExact(certificate.ValidTill, CertificateDateFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.AllowInnerWhite | DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var validTill);

        return new(certificate.Id, name, dated ? validTill : null, certificate.IsDefault);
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
                LogReverseProxyAlreadyDeleted(siteName);
                return;
            }

            throw new InvalidOperationException($"Failed to delete reverse proxy for site '{siteName}'. API error code: {deleteResponse?.Error?.Code}");
        }

        LogReverseProxyDeleted(uuid);
    }

    /// <summary>
    /// Gets the description for a reverse proxy entry.
    /// </summary>
    private static string GetDescription(string siteName) => $"{DescriptionPrefix}{siteName}";

    #endregion

    #region Logging

    /// <summary>
    /// Logs creation of a reverse proxy for a site.
    /// </summary>
    [LoggerMessage(EventId = 1700001, Level = LogLevel.Information, Message = "Creating reverse proxy for site {SiteName}")]
    private partial void LogCreatingReverseProxy(string siteName);

    /// <summary>
    /// Logs that a reverse proxy already exists for the site (idempotency).
    /// </summary>
    [LoggerMessage(EventId = 1700002, Level = LogLevel.Warning, Message = "Reverse proxy already exists for site {SiteName} with UUID {Uuid}.")]
    private partial void LogReverseProxyAlreadyExists(string siteName, Guid? uuid);

    /// <summary>
    /// Logs failure to create a reverse proxy with API error code.
    /// </summary>
    [LoggerMessage(EventId = 1700003, Level = LogLevel.Error, Message = "Failed to create reverse proxy for site {SiteName}. API error code: {ApiErrorCode}")]
    private partial void LogFailedToCreateReverseProxy(string siteName, int? apiErrorCode);

    /// <summary>
    /// Logs that reverse proxy creation succeeded but verification failed.
    /// </summary>
    [LoggerMessage(EventId = 1700004, Level = LogLevel.Error, Message = "Reverse proxy creation succeeded but could not verify existence for site {SiteName}")]
    private partial void LogReverseProxyCreationNotVerified(string siteName);

    /// <summary>
    /// Logs successful reverse proxy creation with UUID.
    /// </summary>
    [LoggerMessage(EventId = 1700005, Level = LogLevel.Information, Message = "Reverse proxy created successfully for site {SiteName} with UUID {Uuid}")]
    private partial void LogReverseProxyCreated(string siteName, Guid? uuid);

    /// <summary>
    /// Logs update of a reverse proxy for a site.
    /// </summary>
    [LoggerMessage(EventId = 1700006, Level = LogLevel.Information, Message = "Updating reverse proxy for site {SiteName}")]
    private partial void LogUpdatingReverseProxy(string siteName);

    /// <summary>
    /// Logs successful reverse proxy update.
    /// </summary>
    [LoggerMessage(EventId = 1700007, Level = LogLevel.Information, Message = "Reverse proxy updated successfully for site {SiteName}")]
    private partial void LogReverseProxyUpdated(string siteName);

    /// <summary>
    /// Logs that no reverse proxy was found for deletion.
    /// </summary>
    [LoggerMessage(EventId = 1700008, Level = LogLevel.Information, Message = "No reverse proxy found for site {SiteName}. Nothing to delete.")]
    private partial void LogNoReverseProxyToDelete(string siteName);

    /// <summary>
    /// Logs deletion of a reverse proxy by UUID.
    /// </summary>
    [LoggerMessage(EventId = 1700009, Level = LogLevel.Information, Message = "Deleting reverse proxy {Uuid} for site {SiteName}")]
    private partial void LogDeletingReverseProxy(Guid? uuid, string siteName);

    /// <summary>
    /// Logs successful reverse proxy deletion.
    /// </summary>
    [LoggerMessage(EventId = 1700010, Level = LogLevel.Information, Message = "Deleted reverse proxy {Uuid} successfully")]
    private partial void LogReverseProxyDeleted(Guid? uuid);

    /// <summary>
    /// Logs that reverse proxy was already deleted (idempotent delete).
    /// </summary>
    [LoggerMessage(EventId = 1700013, Level = LogLevel.Information, Message = "Reverse proxy for site {SiteName} already deleted (idempotent)")]
    private partial void LogReverseProxyAlreadyDeleted(string siteName);

    /// <summary>
    /// Logs failure to update a reverse proxy.
    /// </summary>
    [LoggerMessage(EventId = 1700011, Level = LogLevel.Error, Message = "Failed to update reverse proxy for site {SiteName}")]
    private partial void LogFailedToUpdateReverseProxy(Exception ex, string siteName);

    /// <summary>
    /// Logs failure to delete a reverse proxy.
    /// </summary>
    [LoggerMessage(EventId = 1700012, Level = LogLevel.Error, Message = "Failed to delete reverse proxy {Uuid} for site {SiteName}")]
    private partial void LogFailedToDeleteReverseProxy(Exception ex, Guid? uuid, string siteName);

    /// <summary>
    /// Logs that DSM refused or failed the reverse proxy list, which then reads as empty.
    /// </summary>
    [LoggerMessage(EventId = 1700014, Level = LogLevel.Error, Message = "Failed to list reverse proxies (DSM error code {ErrorCode}); treating the list as empty")]
    private partial void LogFailedToListReverseProxies(int? errorCode);

    /// <summary>
    /// Logs that DSM's certificates, or the one a site's rule has, could not be read.
    /// </summary>
    [LoggerMessage(EventId = 1700015, Level = LogLevel.Error, Message = "Failed to read DSM's certificates")]
    private partial void LogFailedToReadCertificates(Exception ex);

    /// <summary>
    /// Logs that a site's reverse proxy moved to another certificate.
    /// </summary>
    [LoggerMessage(EventId = 1700016, Level = LogLevel.Information, Message = "Certificate {CertificateId} assigned to site {SiteName} in place of {PreviousId}")]
    private partial void LogCertificateAssigned(string siteName, string certificateId, string previousId);

    /// <summary>
    /// Logs that a certificate could not be assigned; no DSM error code when it listed the setting as refused.
    /// </summary>
    [LoggerMessage(EventId = 1700017, Level = LogLevel.Error, Message = "Failed to assign certificate {CertificateId} to site {SiteName}")]
    private partial void LogFailedToAssignCertificate(Exception ex, string siteName, string certificateId);

    #endregion
}

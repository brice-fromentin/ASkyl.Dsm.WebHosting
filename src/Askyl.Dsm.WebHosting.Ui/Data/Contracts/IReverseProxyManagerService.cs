using Askyl.Dsm.WebHosting.Data.Domain.WebSites;

namespace Askyl.Dsm.WebHosting.Data.Contracts;

public interface IReverseProxyManagerService
{
    Task<bool> CreateAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default);

    Task UpdateAsync(WebSiteConfiguration previous, WebSiteConfiguration site, CancellationToken cancellationToken = default);

    Task DeleteAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default);

    /// <summary>
    /// The ports DSM's rules at another address than the site's forward to, the package's or not; throws when DSM does
    /// not list them.
    /// </summary>
    Task<IReadOnlySet<int>> GetBackendPortsOfOtherRulesAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default);
}

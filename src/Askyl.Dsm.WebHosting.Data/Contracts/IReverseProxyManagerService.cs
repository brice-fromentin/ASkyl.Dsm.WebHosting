using Askyl.Dsm.WebHosting.Data.Domain.WebSites;

namespace Askyl.Dsm.WebHosting.Data.Contracts;

public interface IReverseProxyManagerService
{
    Task<bool> CreateAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default);

    Task UpdateAsync(WebSiteConfiguration previous, WebSiteConfiguration site, CancellationToken cancellationToken = default);

    Task DeleteAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default);

    /// <summary>
    /// The ports the package's rules at another address than the site's forward to.
    /// </summary>
    Task<IReadOnlySet<int>> GetBackendPortsOfOtherRulesAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default);
}

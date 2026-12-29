using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;

namespace Askyl.Dsm.WebHosting.Ui.Data.Contracts;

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

    /// <summary>
    /// DSM's certificates, and the one the site's rule is bound to (none for no site or an HTTP site); throws when DSM does
    /// not list them, or not the rule of an HTTPS site.
    /// </summary>
    Task<SiteCertificates> GetCertificatesAsync(WebSiteConfiguration? site, CancellationToken cancellationToken = default);

    /// <summary>
    /// Binds the site's rule to the certificate, unless it already is; throws when DSM does not.
    /// </summary>
    Task AssignCertificateAsync(WebSiteConfiguration site, string certificateId, CancellationToken cancellationToken = default);
}

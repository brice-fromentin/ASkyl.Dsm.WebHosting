using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;

namespace Askyl.Dsm.WebHosting.Ui.Data.Contracts;

/// <summary>
/// The sites' rules in DSM's reverse proxy, each found by its address: protocol, host name and public port.
/// </summary>
public interface IReverseProxyManagerService
{
    /// <summary>
    /// Creates the site's rule. False when one was already at its address: it is taken over, with the site's settings.
    /// Throws when DSM refuses.
    /// </summary>
    Task<bool> CreateAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gives the site's rule its new settings, whether DSM has it at the previous address or already at the new one. Throws
    /// when there is none, or when DSM refuses.
    /// </summary>
    Task UpdateAsync(WebSiteConfiguration previous, WebSiteConfiguration site, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes the site's rule; nothing to do when there is none. Throws when DSM refuses, or does not list its rules.
    /// </summary>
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

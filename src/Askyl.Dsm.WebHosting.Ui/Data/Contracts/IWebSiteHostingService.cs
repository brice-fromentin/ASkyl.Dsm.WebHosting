using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Data.Results;

namespace Askyl.Dsm.WebHosting.Ui.Data.Contracts;

/// <summary>
/// Service for managing website instances and their lifecycle. The operations that reach DSM take the caller's own
/// <see cref="IReverseProxyManagerService"/>, the only way they reach it: the service holds no session of its own.
/// </summary>
public interface IWebSiteHostingService
{
    /// <summary>
    /// Gets all website instances with their current runtime status.
    /// </summary>
    Task<ApiResult<List<WebSiteInstance>>> GetAllWebsitesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a new website configuration and creates an instance.
    /// </summary>
    Task<ApiResult<SavedWebSite>> AddWebsiteAsync(WebSiteConfiguration configuration, IReverseProxyManagerService reverseProxy, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates an existing website configuration and refreshes the instance.
    /// </summary>
    Task<ApiResult<SavedWebSite>> UpdateWebsiteAsync(WebSiteConfiguration configuration, IReverseProxyManagerService reverseProxy, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops a website and deletes it, with its rule in DSM. A rule DSM keeps does not bring the site back: the result, a
    /// success, names it.
    /// </summary>
    Task<ApiResult> RemoveWebsiteAsync(Guid id, IReverseProxyManagerService reverseProxy, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a website; refuses one that is disabled.
    /// </summary>
    Task<ApiResult> StartWebsiteAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops a website, which gets its own timeout to finish; a success when it is stopped already.
    /// </summary>
    Task<ApiResult> StopWebsiteAsync(Guid id, CancellationToken cancellationToken = default);
}

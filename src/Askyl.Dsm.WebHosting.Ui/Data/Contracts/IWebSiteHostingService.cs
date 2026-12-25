using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Data.Results;

namespace Askyl.Dsm.WebHosting.Data.Contracts;

/// <summary>
/// Service for managing website instances and their lifecycle. The operations that reach DSM take the caller's own
/// <see cref="IReverseProxyManagerService"/> and <see cref="ISiteAccountService"/>, the only way they reach it: the
/// service holds no session of its own.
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
    Task<ApiResult<SavedWebSite>> AddWebsiteAsync(WebSiteConfiguration configuration, IReverseProxyManagerService reverseProxy, ISiteAccountService accounts, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates an existing website configuration and refreshes the instance.
    /// </summary>
    Task<ApiResult<SavedWebSite>> UpdateWebsiteAsync(WebSiteConfiguration configuration, IReverseProxyManagerService reverseProxy, ISiteAccountService accounts, CancellationToken cancellationToken = default);

    Task<ApiResult> RemoveWebsiteAsync(Guid id, IReverseProxyManagerService reverseProxy, ISiteAccountService accounts, CancellationToken cancellationToken = default);

    Task<ApiResult> StartWebsiteAsync(Guid id, ISiteAccountService accounts, CancellationToken cancellationToken = default);

    Task<ApiResult> StopWebsiteAsync(Guid id, CancellationToken cancellationToken = default);
}

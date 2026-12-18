using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Data.Results;

namespace Askyl.Dsm.WebHosting.Data.Contracts;

/// <summary>
/// Service for managing website instances and their lifecycle.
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
    Task<ApiResult<WebSiteInstance>> AddWebsiteAsync(WebSiteConfiguration configuration, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates an existing website configuration and refreshes the instance.
    /// </summary>
    Task<ApiResult<WebSiteInstance>> UpdateWebsiteAsync(WebSiteConfiguration configuration, CancellationToken cancellationToken = default);

    Task<ApiResult> RemoveWebsiteAsync(Guid id, CancellationToken cancellationToken = default);

    Task<ApiResult> StartWebsiteAsync(Guid id, CancellationToken cancellationToken = default);

    Task<ApiResult> StopWebsiteAsync(Guid id, CancellationToken cancellationToken = default);
}

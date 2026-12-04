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
    Task<WebSiteInstancesResult> GetAllWebsitesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds a new website configuration and creates an instance.
    /// </summary>
    Task<WebSiteInstanceResult> AddWebsiteAsync(WebSiteConfiguration configuration, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates an existing website configuration and refreshes the instance.
    /// </summary>
    Task<WebSiteInstanceResult> UpdateWebsiteAsync(WebSiteConfiguration configuration, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes a website by ID.
    /// </summary>
    Task<ApiResult> RemoveWebsiteAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a website by ID.
    /// </summary>
    Task<ApiResult> StartWebsiteAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops a website by ID.
    /// </summary>
    Task<ApiResult> StopWebsiteAsync(Guid id, CancellationToken cancellationToken = default);
}

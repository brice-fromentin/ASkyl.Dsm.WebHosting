using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Data.Results;

namespace Askyl.Dsm.WebHosting.Ui.Data.Contracts;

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
    /// <param name="configuration">The site to add.</param>
    /// <param name="reverseProxy">With the caller's session.</param>
    /// <param name="accounts">With the caller's session.</param>
    /// <param name="progress">Told what is under way, in the caller's language: DSM can take long over each step.</param>
    /// <param name="cancellationToken">Ends the wait for DSM.</param>
    Task<ApiResult<SavedWebSite>> AddWebsiteAsync(
        WebSiteConfiguration configuration, IReverseProxyManagerService reverseProxy, ISiteAccountService accounts,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates an existing website configuration and refreshes the instance.
    /// </summary>
    /// <inheritdoc cref="AddWebsiteAsync" path="/param"/>
    Task<ApiResult<SavedWebSite>> UpdateWebsiteAsync(
        WebSiteConfiguration configuration, IReverseProxyManagerService reverseProxy, ISiteAccountService accounts,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops a website and deletes it, with its rule and its account in DSM. What DSM keeps does not bring the site back: the
    /// result, a success, names it.
    /// </summary>
    /// <param name="id">The site to delete.</param>
    /// <inheritdoc cref="AddWebsiteAsync" path="/param[@name!='configuration']"/>
    Task<ApiResult> RemoveWebsiteAsync(
        Guid id, IReverseProxyManagerService reverseProxy, ISiteAccountService accounts,
        IProgress<string>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a website; refuses one that is disabled. The account and its permissions are prepared again first, with the
    /// caller's session.
    /// </summary>
    Task<ApiResult> StartWebsiteAsync(Guid id, ISiteAccountService accounts, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stops a website, which gets its own timeout to finish; a success when it is stopped already.
    /// </summary>
    Task<ApiResult> StopWebsiteAsync(Guid id, CancellationToken cancellationToken = default);
}

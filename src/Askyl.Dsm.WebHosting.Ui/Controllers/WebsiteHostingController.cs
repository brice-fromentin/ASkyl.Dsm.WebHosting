using Askyl.Dsm.WebHosting.Constants.WebApi;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Askyl.Dsm.WebHosting.Ui.Controllers;

/// <summary>
/// Website management (CRUD and start/stop).
/// </summary>
/// <remarks>No antiforgery token: the SameSite=Strict session cookie, validated against DSM, is the CSRF defense.</remarks>
[ApiController]
[Route(WebsiteHostingRoutes.ControllerBaseRoute)]
[AuthorizeSession]
public class WebsiteHostingController(IWebSiteHostingService hostingService) : ControllerBase
{
    /// <summary>
    /// Gets all websites with their current runtime status.
    /// </summary>
    [HttpGet(WebsiteHostingRoutes.AllRoute)]
    public async Task<ActionResult<List<WebSiteInstance>>> GetAllWebsitesAsync(CancellationToken cancellationToken)
        => Ok(await hostingService.GetAllWebsitesAsync(cancellationToken));

    /// <summary>
    /// Adds a new website.
    /// </summary>
    [HttpPost(WebsiteHostingRoutes.AddRoute)]
    public async Task<ActionResult<WebSiteInstance>> AddWebsite([FromBody] WebSiteConfiguration configuration, CancellationToken cancellationToken)
        => Ok(await hostingService.AddWebsiteAsync(configuration, cancellationToken));

    /// <summary>
    /// Updates an existing website.
    /// </summary>
    [HttpPost(WebsiteHostingRoutes.UpdateRoute)]
    public async Task<ActionResult<WebSiteInstance>> UpdateWebsite([FromBody] WebSiteConfiguration configuration, CancellationToken cancellationToken)
        => Ok(await hostingService.UpdateWebsiteAsync(configuration, cancellationToken));

    /// <summary>
    /// Removes a website.
    /// </summary>
    [HttpDelete(WebsiteHostingRoutes.RemoveRoute + "/{id}")]
    public async Task<ActionResult<ApiResult>> RemoveWebsite(Guid id, CancellationToken cancellationToken)
        => Ok(await hostingService.RemoveWebsiteAsync(id, cancellationToken));

    /// <summary>
    /// Starts a website.
    /// </summary>
    [HttpPost(WebsiteHostingRoutes.StartRoute + "/{id}")]
    public async Task<ActionResult<ApiResult>> StartWebsite(Guid id, CancellationToken cancellationToken)
        => Ok(await hostingService.StartWebsiteAsync(id, cancellationToken));

    /// <summary>
    /// Stops a website.
    /// </summary>
    [HttpPost(WebsiteHostingRoutes.StopRoute + "/{id}")]
    public async Task<ActionResult<ApiResult>> StopWebsite(Guid id, CancellationToken cancellationToken)
        => Ok(await hostingService.StopWebsiteAsync(id, cancellationToken));
}

using Askyl.Dsm.WebHosting.Constants.WebApi;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.FileSystem;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Askyl.Dsm.WebHosting.Ui.Controllers;

/// <summary>
/// File system operations through DSM's FileStation API.
/// </summary>
/// <remarks>No antiforgery token: the SameSite=Strict session cookie, validated against DSM, is the CSRF defense.</remarks>
[ApiController]
[Route(FileManagementRoutes.ControllerBaseRoute)]
[AuthorizeSession]
public class FileManagementController(IFileSystemService fileSystemService) : ControllerBase
{
    /// <summary>
    /// Gets the shared folders from DSM.
    /// </summary>
    [HttpGet(FileManagementRoutes.SharedFoldersRoute)]
    public async Task<ActionResult<SharedFoldersResult>> GetSharedFoldersAsync(CancellationToken cancellationToken)
        => Ok(await fileSystemService.GetSharedFoldersAsync(cancellationToken));

    /// <summary>
    /// Gets the contents of a directory, or only its subdirectories.
    /// </summary>
    [HttpGet(FileManagementRoutes.DirectoryContentsRoute)]
    public async Task<ActionResult<DirectoryContentsResult>> GetDirectoryContentsAsync(string path, [FromQuery] bool directoryOnly, CancellationToken cancellationToken)
        => Ok(await fileSystemService.GetDirectoryContentsAsync(path, directoryOnly, cancellationToken));

    /// <summary>
    /// Grants DSM's http group the access a site's folder needs, once the user has agreed to it.
    /// </summary>
    [HttpPost(FileManagementRoutes.SiteAccessRoute)]
    public async Task<ActionResult<ApiResult>> GrantSiteAccessAsync([FromBody] SiteAccessRequest request, CancellationToken cancellationToken)
        => Ok(await fileSystemService.GrantSiteAccessAsync(request, cancellationToken));
}

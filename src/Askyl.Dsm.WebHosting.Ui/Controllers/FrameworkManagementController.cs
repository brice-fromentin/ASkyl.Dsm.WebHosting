using Askyl.Dsm.WebHosting.Constants.WebApi;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Askyl.Dsm.WebHosting.Ui.Controllers;

/// <summary>
/// ASP.NET framework installation and uninstallation.
/// </summary>
/// <remarks>No antiforgery token: the SameSite=Strict session cookie, validated against DSM, is the CSRF defense.</remarks>
[ApiController]
[Route(FrameworkManagementRoutes.ControllerBaseRoute)]
[AuthorizeSession]
public class FrameworkManagementController(IFrameworkManagementService managementService) : ControllerBase
{
    /// <summary>
    /// Installs the specified ASP.NET framework version.
    /// </summary>
    [HttpPost(FrameworkManagementRoutes.InstallRoute)]
    public async Task<ActionResult<InstallationResult>> InstallFramework([FromBody] InstallFramework model, CancellationToken cancellationToken)
        => Ok(await managementService.InstallFrameworkAsync(model.Version, model.Channel, cancellationToken));

    /// <summary>
    /// Uninstalls the specified ASP.NET framework version.
    /// </summary>
    [HttpPost(FrameworkManagementRoutes.UninstallRoute + "/{version}")]
    public async Task<ActionResult<InstallationResult>> UninstallFramework(string version, CancellationToken cancellationToken)
        => Ok(await managementService.UninstallFrameworkAsync(version, cancellationToken));
}

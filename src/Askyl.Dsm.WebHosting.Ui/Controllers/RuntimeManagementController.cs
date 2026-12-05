using Askyl.Dsm.WebHosting.Constants.WebApi;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Ui.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Askyl.Dsm.WebHosting.Ui.Controllers;

/// <summary>
/// Runtime queries (.NET versions, ASP.NET channels).
/// </summary>
/// <remarks>No antiforgery token: the SameSite=Strict session cookie, validated against DSM, is the CSRF defense.</remarks>
[ApiController]
[Route(RuntimeManagementRoutes.ControllerBaseRoute)]
[AuthorizeSession]
public class RuntimeManagementController(IDotnetVersionService dotnetVersionService) : ControllerBase
{
    /// <summary>
    /// Gets the installed .NET versions.
    /// </summary>
    [HttpGet(RuntimeManagementRoutes.VersionsRoute)]
    public async Task<ActionResult<List<FrameworkInfo>>> GetInstalledVersionsAsync(CancellationToken cancellationToken)
        => Ok(await dotnetVersionService.GetInstalledVersionsAsync(cancellationToken));

    /// <summary>
    /// Whether a channel (e.g. "8.0") is installed.
    /// </summary>
    [HttpGet(RuntimeManagementRoutes.ChannelInstalledRoute + "/{productVersion}")]
    public async Task<ActionResult<bool>> IsChannelInstalled(string productVersion, CancellationToken cancellationToken)
        => Ok(await dotnetVersionService.IsChannelInstalledAsync(productVersion, cancellationToken: cancellationToken));

    /// <summary>
    /// Whether a version (e.g. "8.0.1") is installed.
    /// </summary>
    [HttpGet(RuntimeManagementRoutes.VersionInstalledRoute + "/{version}")]
    public async Task<ActionResult<bool>> IsVersionInstalled(string version, CancellationToken cancellationToken)
        => Ok(await dotnetVersionService.IsVersionInstalledAsync(version, cancellationToken: cancellationToken));

    /// <summary>
    /// Gets the available ASP.NET channels.
    /// </summary>
    [HttpGet(RuntimeManagementRoutes.ChannelsRoute)]
    public async Task<ActionResult<List<AspNetCoreReleaseInfo>>> GetChannelsAsync(CancellationToken cancellationToken)
        => Ok(await dotnetVersionService.GetChannelsAsync(cancellationToken));

    /// <summary>
    /// Gets a channel's ASP.NET releases with their installation status.
    /// </summary>
    [HttpGet(RuntimeManagementRoutes.ReleasesWithStatusRoute + "/{productVersion}")]
    public async Task<ActionResult<List<AspNetRelease>>> GetReleasesWithStatusAsync(string productVersion, CancellationToken cancellationToken)
        => Ok(await dotnetVersionService.GetReleasesWithStatusAsync(productVersion, cancellationToken));
}

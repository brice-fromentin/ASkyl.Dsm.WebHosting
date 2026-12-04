using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.WebApi;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Askyl.Dsm.WebHosting.Ui.Controllers;

/// <summary>
/// Log archive download.
/// </summary>
/// <remarks>No antiforgery token: the SameSite=Strict session cookie, validated against DSM, is the CSRF defense.</remarks>
[ApiController]
[Route(LogDownloadRoutes.ControllerBaseRoute)]
[AuthorizeSession]
public class LogDownloadController(ILogDownloadService logDownloadService) : ControllerBase
{
    /// <summary>
    /// Downloads a ZIP archive of the application, package and debug logs.
    /// </summary>
    [HttpGet(LogDownloadRoutes.LogsRoute)]
    public async Task<FileResult> DownloadLogs(CancellationToken cancellationToken)
        => File(await logDownloadService.CreateLogZipStreamAsync(cancellationToken), "application/zip", $"adwh-logs-{DateTime.Now:yyyy-MM-dd_HHmmss}{LogConstants.ZipFileExtension}");
}

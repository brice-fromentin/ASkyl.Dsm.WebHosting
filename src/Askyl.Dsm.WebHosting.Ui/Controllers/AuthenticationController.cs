using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.WebApi;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Authentication;
using Askyl.Dsm.WebHosting.Data.Results;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Askyl.Dsm.WebHosting.Ui.Controllers;

/// <summary>
/// Sign-in, sign-out and session status.
/// </summary>
[ApiController]
[Route(AuthenticationRoutes.ControllerBaseRoute)]
public class AuthenticationController(IAuthenticationService authService) : ControllerBase
{
    /// <summary>
    /// Whether the current session is authenticated.
    /// </summary>
    [HttpGet(AuthenticationRoutes.StatusRoute)]
    public async Task<ActionResult<bool>> IsAuthenticatedAsync(CancellationToken cancellationToken)
        => Ok(await authService.IsAuthenticatedAsync(cancellationToken));

    /// <summary>
    /// Signs in to DSM and keeps the SID in the server-side session.
    /// </summary>
    [HttpPost(AuthenticationRoutes.LoginRoute)]
    [EnableRateLimiting(ApplicationConstants.RateLimitPolicyLogin)]
    public async Task<ActionResult<AuthenticationResult>> Login([FromBody] LoginCredentials model, CancellationToken cancellationToken)
        => Ok(await authService.LoginAsync(model.Login, model.Password, model.OtpCode, cancellationToken));

    /// <summary>
    /// Logs out the current user and clears the server-side session.
    /// </summary>
    [HttpPost(AuthenticationRoutes.LogoutRoute)]
    public async Task<ActionResult<ApiResult>> LogoutAsync(CancellationToken cancellationToken)
        => Ok(await authService.LogoutAsync(cancellationToken));
}

using Askyl.Dsm.WebHosting.Data.Contracts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Askyl.Dsm.WebHosting.Ui.Authorization;

/// <summary>
/// Authorizes only a server-side session that DSM still confirms (cached), so one expired or revoked on the NAS fails.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public class AuthorizeSessionAttribute : Attribute, IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var authService = context.HttpContext.RequestServices.GetRequiredService<IAuthenticationService>();
        var result = await authService.IsAuthenticatedAsync(context.HttpContext.RequestAborted);

        if (result.Value != true)
        {
            // Not Forbid: ForbidResult challenges, and with no authentication scheme registered it throws (a 500)
            context.Result = new UnauthorizedResult();
        }
    }
}

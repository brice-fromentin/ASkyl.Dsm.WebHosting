using Askyl.Dsm.WebHosting.Data.Results;

namespace Askyl.Dsm.WebHosting.Data.Contracts;

/// <summary>
/// Facade service for authentication operations.
/// </summary>
public interface IAuthenticationService
{
    /// <summary>
    /// Signs in to DSM and stores the SID in the server-side session.
    /// </summary>
    Task<AuthenticationResult> LoginAsync(string login, string password, string? otpCode, CancellationToken cancellationToken = default);

    /// <summary>
    /// Logs out the current user and clears session state.
    /// </summary>
    Task<ApiResult> LogoutAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates the session against DSM, cached for the validation TTL; an invalid session is cleared locally.
    /// </summary>
    Task<ApiResultBool> IsAuthenticatedAsync(CancellationToken cancellationToken = default);
}

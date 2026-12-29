using Askyl.Dsm.WebHosting.Ui.Data.Results;

namespace Askyl.Dsm.WebHosting.Ui.Data.Contracts;

/// <summary>
/// Facade service for authentication operations.
/// </summary>
public interface IAuthenticationService
{
    /// <summary>
    /// Signs in to DSM and stores the SID in the server-side session.
    /// </summary>
    /// <returns>On success, the one-shot ticket the browser redeems for its session cookie.</returns>
    Task<ApiResult<string>> LoginAsync(string login, string password, string? otpCode, CancellationToken cancellationToken = default);

    /// <summary>
    /// Logs out the current user and clears session state.
    /// </summary>
    Task<ApiResult> LogoutAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates the session against DSM, cached for the validation TTL; an invalid session is cleared locally.
    /// </summary>
    Task<ApiResult<bool>> IsAuthenticatedAsync(CancellationToken cancellationToken = default);
}

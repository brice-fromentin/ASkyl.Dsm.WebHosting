using Askyl.Dsm.WebHosting.Data.Domain.Authentication;
using Askyl.Dsm.WebHosting.Data.DsmApi.Parameters;
using Askyl.Dsm.WebHosting.Data.DsmApi.Responses;
using Askyl.Dsm.WebHosting.Data.Results;

namespace Askyl.Dsm.WebHosting.Data.Contracts;

/// <summary>
/// Per-user DSM session: authentication, validation and API calls carrying its SID.
/// </summary>
public interface IDsmSession
{
    /// <summary>
    /// Whether a session exists locally: tells a caller who never signed in from one whose session was rejected.
    /// </summary>
    bool HasSession { get; }

    /// <summary>
    /// User's language in DSM format (e.g. "enu", "fra").
    /// </summary>
    string? UserLanguage { get; }

    /// <summary>
    /// User's date format in PHP-style format string.
    /// </summary>
    string? UserDateFormat { get; }

    /// <summary>
    /// User's time format in PHP-style format string.
    /// </summary>
    string? UserTimeFormat { get; }

    /// <summary>
    /// Signs in, stores the SID in the session and fetches the user's preferences; rejects non-administrators.
    /// </summary>
    /// <returns>On failure <see cref="ApiErrorCode.Unauthorized"/> or <see cref="ApiErrorCode.Forbidden"/>, without a message: the caller localizes it.</returns>
    Task<ApiResult> ConnectAsync(LoginCredentials model, CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates whether the current DSM session is still active on the server.
    /// </summary>
    Task<bool> ValidateSessionAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Revokes the session on the NAS, then clears local state, so an abandoned SID cannot be replayed.
    /// </summary>
    Task DisconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Clears local state without contacting the NAS: only for a SID already known to be dead.
    /// </summary>
    void Disconnect();

    /// <summary>
    /// Executes an API call with the session's SID attached.
    /// </summary>
    Task<R?> ExecuteAsync<R>(IApiParameters parameters, CancellationToken cancellationToken = default) where R : IApiResponse;

    /// <summary>
    /// Executes an API call without response data, with the session's SID attached.
    /// </summary>
    Task<ApiResponseBase<object>?> ExecuteSimpleAsync(IApiParameters parameters, CancellationToken cancellationToken = default);
}

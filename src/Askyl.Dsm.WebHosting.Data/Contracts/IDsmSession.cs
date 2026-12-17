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
    /// Signs in to DSM, rejects non-administrators, and returns the one-shot ticket that opens the session.
    /// </summary>
    /// <returns>On failure <see cref="ApiErrorCode.Unauthorized"/> or <see cref="ApiErrorCode.Forbidden"/>, without a message: the caller localizes it.</returns>
    Task<SessionTicketResult> ConnectAsync(LoginCredentials model, CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates whether the current DSM session is still active on the server.
    /// </summary>
    Task<bool> ValidateSessionAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Revokes the session on the NAS, then ends it in the server-side store for every tab, so an abandoned SID cannot be replayed.
    /// </summary>
    Task DisconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends the session in the server-side store, for every tab, without contacting the NAS: only for a SID already known to be dead.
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

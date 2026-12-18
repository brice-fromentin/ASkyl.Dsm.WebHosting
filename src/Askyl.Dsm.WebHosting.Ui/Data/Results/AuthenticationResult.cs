using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.Results;

/// <summary>
/// Result of a login attempt.
/// </summary>
public sealed class AuthenticationResult : ApiResult
{
    [JsonConstructor]
    private AuthenticationResult() : base() { }

    private AuthenticationResult(bool success, string? message, string? sessionTicket, ApiErrorCode errorCode)
        : base(success, message, errorCode)
    {
        SessionTicket = sessionTicket;
    }

    /// <summary>
    /// The one-shot ticket the browser redeems for its session cookie; never serialized.
    /// </summary>
    [JsonIgnore]
    public string? SessionTicket { get; init; }

    [JsonIgnore]
    public bool IsAuthenticated => Success;

    /// <summary>
    /// Creates a successful result carrying the ticket that opens the session.
    /// </summary>
    public static AuthenticationResult CreateAuthenticated(string sessionTicket)
        => new(true, null, sessionTicket, ApiErrorCode.None);

    /// <summary>
    /// Creates a login failure other than an unreachable DSM.
    /// </summary>
    public static AuthenticationResult CreateNotAuthenticated(string message)
        => new(false, message, null, ApiErrorCode.Failure);

    /// <summary>
    /// Creates a failure for a login that never reached DSM.
    /// </summary>
    public static AuthenticationResult CreateDsmUnreachable(string message)
        => new(false, message, null, ApiErrorCode.DsmUnreachable);
}

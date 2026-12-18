using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.Results;

/// <summary>
/// A sign-in's outcome: the one-shot ticket that opens the session, or why there is none.
/// </summary>
public sealed class SessionTicketResult(bool success, string? message, string? value, ApiErrorCode errorCode = default)
    : ApiResultData<string>(success, message, value, errorCode)
{
    [JsonConstructor]
    private SessionTicketResult() : this(false, null, default!, ApiErrorCode.Failure) { }

    public static SessionTicketResult CreateSuccess(string ticket)
        => new(true, null, ticket, ApiErrorCode.None);

    public static SessionTicketResult CreateFailure(ApiErrorCode errorCode)
        => new(false, null, null, errorCode);
}

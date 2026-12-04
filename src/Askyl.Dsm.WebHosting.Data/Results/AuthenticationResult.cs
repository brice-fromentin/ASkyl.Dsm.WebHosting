using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.Results;

/// <summary>
/// Result of a login attempt.
/// </summary>
public sealed class AuthenticationResult : ApiResult
{
    [JsonConstructor]
    private AuthenticationResult() : base() { }

    private AuthenticationResult(bool success, string? message, string? culture, string? dateFormat, string? timeFormat, ApiErrorCode errorCode)
        : base(success, message, errorCode)
    {
        Culture = culture;
        DateFormat = dateFormat;
        TimeFormat = timeFormat;
    }

    /// <summary>
    /// The culture (e.g. "en-US") the server chose from the user's preference or the system's; set only on success.
    /// </summary>
    public string? Culture { get; init; }

    /// <summary>
    /// DSM's UserSettings.Personal.dateFormat as a .NET format (e.g. "yyyy/MM/dd"); null if unavailable.
    /// </summary>
    public string? DateFormat { get; init; }

    /// <summary>
    /// DSM's UserSettings.Personal.timeFormat as a .NET format (e.g. "H:mm"); null if unavailable.
    /// </summary>
    public string? TimeFormat { get; init; }

    [JsonIgnore]
    public bool IsAuthenticated => Success;

    /// <summary>
    /// Creates a successful result; a null culture lets the client fall back to the browser's.
    /// </summary>
    public static AuthenticationResult CreateAuthenticated(string? message, string? culture, string? dateFormat = null, string? timeFormat = null)
        => new(true, message, culture, dateFormat, timeFormat, ApiErrorCode.None);

    /// <summary>
    /// Creates a login failure other than an unreachable DSM.
    /// </summary>
    public static AuthenticationResult CreateNotAuthenticated(string message)
        => new(false, message, null, null, null, ApiErrorCode.Failure);

    /// <summary>
    /// Creates a failure for a login that never reached DSM.
    /// </summary>
    public static AuthenticationResult CreateDsmUnreachable(string message)
        => new(false, message, null, null, null, ApiErrorCode.DsmUnreachable);
}

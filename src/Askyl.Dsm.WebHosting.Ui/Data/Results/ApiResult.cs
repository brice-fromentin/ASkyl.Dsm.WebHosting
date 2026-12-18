using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.Results;

/// <summary>
/// Non-generic result type for operations that don't return data.
/// </summary>
public class ApiResult(bool success, string? message, ApiErrorCode errorCode = default)
{
    [JsonConstructor]
    protected ApiResult() : this(false, null, ApiErrorCode.Failure) { }

    public bool Success { get; init; } = success;

    /// <summary>
    /// May be set on success as well as on failure.
    /// </summary>
    public string? Message { get; init; } = message;

    public ApiErrorCode ErrorCode { get; init; } = errorCode != default ? errorCode : (success ? ApiErrorCode.None : ApiErrorCode.Failure);

    public static ApiResult CreateSuccess(string? message = null)
        => new(true, message, ApiErrorCode.None);

    public static ApiResult CreateFailure(string message)
        => new(false, message, ApiErrorCode.Failure);
}

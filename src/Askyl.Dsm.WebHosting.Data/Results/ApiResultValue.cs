using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.Results;

/// <summary>
/// Result of an operation that returns a single value type.
/// </summary>
public abstract class ApiResultValue<T>(bool success, string? message, T? value, ApiErrorCode errorCode = default)
    where T : struct
{
    [JsonConstructor]
    protected ApiResultValue() : this(false, null, default!, ApiErrorCode.Failure) { }

    public bool Success { get; init; } = success;

    /// <summary>
    /// May be set on success as well as on failure.
    /// </summary>
    public string? Message { get; init; } = message;

    public ApiErrorCode ErrorCode { get; init; } = errorCode != default ? errorCode : (success ? ApiErrorCode.None : ApiErrorCode.Failure);

    /// <summary>
    /// Null when the operation failed.
    /// </summary>
    public T? Value { get; init; } = value;
}

using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.Results;

/// <summary>
/// Result of an operation that returns a list of items.
/// </summary>
public abstract class ApiResultItems<TItem>(bool success, string? message, List<TItem>? value, ApiErrorCode errorCode = default)
    where TItem : class
{
    [JsonConstructor]
    protected ApiResultItems() : this(false, null, default!, ApiErrorCode.Failure) { }

    public bool Success { get; init; } = success;

    /// <summary>
    /// May be set on success as well as on failure.
    /// </summary>
    public string? Message { get; init; } = message;

    public ApiErrorCode ErrorCode { get; init; } = errorCode != default ? errorCode : (success ? ApiErrorCode.None : ApiErrorCode.Failure);

    /// <summary>
    /// Null when the operation failed.
    /// </summary>
    public List<TItem>? Value { get; init; } = value;
}

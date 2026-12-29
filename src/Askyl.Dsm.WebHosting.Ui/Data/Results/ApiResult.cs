namespace Askyl.Dsm.WebHosting.Ui.Data.Results;

/// <summary>
/// An operation's outcome, returned rather than thrown so the page shows its message.
/// </summary>
public class ApiResult(bool success, string? message, ApiErrorCode errorCode)
{
    public bool Success { get; } = success;

    /// <summary>
    /// May be set on success as well as on failure.
    /// </summary>
    public string? Message { get; } = message;

    public ApiErrorCode ErrorCode { get; } = errorCode;

    public static ApiResult CreateSuccess(string? message = null) => new(true, message, ApiErrorCode.None);

    public static ApiResult CreateFailure(string? message, ApiErrorCode errorCode = ApiErrorCode.Failure) => new(false, message, errorCode);
}

/// <summary>
/// An operation's outcome and, on success, its value. A class, not a record: a record's ToString would print the value,
/// a sign-in ticket included.
/// </summary>
public class ApiResult<T>(bool success, string? message, ApiErrorCode errorCode, T? value) : ApiResult(success, message, errorCode)
{
    /// <summary>
    /// The type's default when the operation failed.
    /// </summary>
    public T? Value { get; } = value;

    public static ApiResult<T> CreateSuccess(T value, string? message = null) => new(true, message, ApiErrorCode.None, value);

    public static new ApiResult<T> CreateFailure(string? message, ApiErrorCode errorCode = ApiErrorCode.Failure) => new(false, message, errorCode, default);
}

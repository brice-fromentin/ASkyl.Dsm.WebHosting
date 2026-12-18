using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.Results;

public sealed class ApiResultBool(bool success, string? message, bool value, ApiErrorCode errorCode = default)
    : ApiResultValue<bool>(success, message, value, errorCode)
{
    [JsonConstructor]
    private ApiResultBool() : this(false, null, false, ApiErrorCode.Failure) { }

    public static ApiResultBool CreateSuccess(bool value, string? message = null)
        => new(true, message, value, ApiErrorCode.None);

    public static ApiResultBool CreateFailure(string message)
        => new(false, message, false, ApiErrorCode.Failure);
}

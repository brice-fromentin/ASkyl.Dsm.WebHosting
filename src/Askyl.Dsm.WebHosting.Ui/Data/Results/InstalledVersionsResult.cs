using System.Text.Json.Serialization;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;

namespace Askyl.Dsm.WebHosting.Data.Results;

public sealed class InstalledVersionsResult(bool success, string? message, List<FrameworkInfo>? value, ApiErrorCode errorCode = default)
    : ApiResultItems<FrameworkInfo>(success, message, value, errorCode)
{
    [JsonConstructor]
    private InstalledVersionsResult() : this(false, null, default!, ApiErrorCode.Failure) { }

    public static InstalledVersionsResult CreateSuccess(List<FrameworkInfo> value, string? message = null)
        => new(true, message, value, ApiErrorCode.None);

    public static InstalledVersionsResult CreateFailure(string message)
        => new(false, message, null, ApiErrorCode.Failure);
}

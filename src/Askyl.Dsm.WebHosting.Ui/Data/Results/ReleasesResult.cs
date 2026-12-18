using System.Text.Json.Serialization;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;

namespace Askyl.Dsm.WebHosting.Data.Results;

public sealed class ReleasesResult(bool success, string? message, List<AspNetRelease>? value, ApiErrorCode errorCode = default)
    : ApiResultItems<AspNetRelease>(success, message, value, errorCode)
{
    [JsonConstructor]
    private ReleasesResult() : this(false, null, default!, ApiErrorCode.Failure) { }

    public static ReleasesResult CreateSuccess(List<AspNetRelease> value, string? message = null)
        => new(true, message, value, ApiErrorCode.None);

    public static ReleasesResult CreateFailure(string message)
        => new(false, message, null, ApiErrorCode.Failure);
}

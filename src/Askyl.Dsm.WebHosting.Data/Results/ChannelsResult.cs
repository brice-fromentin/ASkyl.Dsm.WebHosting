using System.Text.Json.Serialization;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;

namespace Askyl.Dsm.WebHosting.Data.Results;

public sealed class ChannelsResult(bool success, string? message, List<AspNetCoreReleaseInfo>? value, ApiErrorCode errorCode = default)
    : ApiResultItems<AspNetCoreReleaseInfo>(success, message, value, errorCode)
{
    [JsonConstructor]
    private ChannelsResult() : this(false, null, default!, ApiErrorCode.Failure) { }

    public static ChannelsResult CreateSuccess(List<AspNetCoreReleaseInfo> value, string? message = null)
        => new(true, message, value, ApiErrorCode.None);

    public static ChannelsResult CreateFailure(string message)
        => new(false, message, null, ApiErrorCode.Failure);
}

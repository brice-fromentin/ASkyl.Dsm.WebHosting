using System.Text.Json.Serialization;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;

namespace Askyl.Dsm.WebHosting.Data.Results;

public sealed class WebSiteInstancesResult(bool success, string? message, List<WebSiteInstance>? value, ApiErrorCode errorCode = default)
    : ApiResultItems<WebSiteInstance>(success, message, value, errorCode)
{
    [JsonConstructor]
    private WebSiteInstancesResult() : this(false, null, default!, ApiErrorCode.Failure) { }

    public static WebSiteInstancesResult CreateSuccess(List<WebSiteInstance> value, string? message = null)
        => new(true, message, value, ApiErrorCode.None);

    public static WebSiteInstancesResult CreateFailure(string message)
        => new(false, message, null, ApiErrorCode.Failure);
}

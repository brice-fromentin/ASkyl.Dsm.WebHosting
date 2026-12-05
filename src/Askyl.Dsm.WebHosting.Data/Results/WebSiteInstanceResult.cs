using System.Text.Json.Serialization;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;

namespace Askyl.Dsm.WebHosting.Data.Results;

public sealed class WebSiteInstanceResult(bool success, string? message, WebSiteInstance? value, ApiErrorCode errorCode = default)
    : ApiResultData<WebSiteInstance>(success, message, value, errorCode)
{
    [JsonConstructor]
    private WebSiteInstanceResult() : this(false, null, default!, ApiErrorCode.Failure) { }

    /// <summary>
    /// A success may carry a warning as its message.
    /// </summary>
    public static WebSiteInstanceResult CreateSuccess(WebSiteInstance value, string? message = null)
        => new(true, message, value, ApiErrorCode.None);

    public static WebSiteInstanceResult CreateFailure(string message)
        => new(false, message, null, ApiErrorCode.Failure);
}

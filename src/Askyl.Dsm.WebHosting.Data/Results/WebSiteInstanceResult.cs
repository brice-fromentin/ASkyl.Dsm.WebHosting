using System.Text.Json.Serialization;
using Askyl.Dsm.WebHosting.Data.Domain.WebSites;

namespace Askyl.Dsm.WebHosting.Data.Results;

public sealed class WebSiteInstanceResult(bool success, string? message, WebSiteInstance? value, ApiErrorCode errorCode = default)
    : ApiResultData<WebSiteInstance>(success, message, value, errorCode)
{
    [JsonConstructor]
    private WebSiteInstanceResult() : this(false, null, default!, ApiErrorCode.Failure) { }

    /// <summary>
    /// Set on a success only: the site is saved, and this says what its runtime lacks.
    /// </summary>
    public RuntimeWarning RuntimeWarning { get; init; }

    public static WebSiteInstanceResult CreateSuccess(WebSiteInstance value, RuntimeWarning runtimeWarning = RuntimeWarning.None)
        => new(true, null, value, ApiErrorCode.None) { RuntimeWarning = runtimeWarning };

    public static WebSiteInstanceResult CreateFailure(string message)
        => new(false, message, null, ApiErrorCode.Failure);
}

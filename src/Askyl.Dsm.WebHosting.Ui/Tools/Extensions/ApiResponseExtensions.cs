using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses;

namespace Askyl.Dsm.WebHosting.Ui.Tools.Extensions;

/// <summary>
/// Validation helpers for DSM API responses.
/// </summary>
public static class ApiResponseExtensions
{
    /// <summary>
    /// True when the response succeeded and, if <paramref name="hasData"/>, carries data.
    /// </summary>
    public static bool IsValid<E>(this ApiResponseBase<E>? response, bool hasData = false) where E : class, new()
        => response?.Success == true && (!hasData || response.Data is not null);
}

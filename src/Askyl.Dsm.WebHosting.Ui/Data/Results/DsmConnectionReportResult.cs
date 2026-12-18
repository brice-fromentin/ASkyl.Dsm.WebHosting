using System.Text.Json.Serialization;
using Askyl.Dsm.WebHosting.Data.Domain.Diagnostics;

namespace Askyl.Dsm.WebHosting.Data.Results;

public sealed class DsmConnectionReportResult(bool success, string? message, DsmConnectionReport? value, ApiErrorCode errorCode = default)
    : ApiResultData<DsmConnectionReport>(success, message, value, errorCode)
{
    [JsonConstructor]
    private DsmConnectionReportResult() : this(false, null, default!, ApiErrorCode.Failure) { }

    public static DsmConnectionReportResult CreateSuccess(DsmConnectionReport value)
        => new(true, null, value, ApiErrorCode.None);

    public static DsmConnectionReportResult CreateFailure(string message)
        => new(false, message, null, ApiErrorCode.Failure);
}

using System.Text.Json.Serialization;
using Askyl.Dsm.WebHosting.Data.Domain.FileSystem;

namespace Askyl.Dsm.WebHosting.Data.Results;

public sealed class DirectoryContentsResult(bool success, string? message, List<FsEntry>? value, ApiErrorCode errorCode = default)
    : ApiResultItems<FsEntry>(success, message, value, errorCode)
{
    [JsonConstructor]
    private DirectoryContentsResult() : this(false, null, default!, ApiErrorCode.Failure) { }

    public static DirectoryContentsResult CreateSuccess(List<FsEntry> value, string? message = null)
        => new(true, message, value, ApiErrorCode.None);

    public static DirectoryContentsResult CreateFailure(string message)
        => new(false, message, null, ApiErrorCode.Failure);
}

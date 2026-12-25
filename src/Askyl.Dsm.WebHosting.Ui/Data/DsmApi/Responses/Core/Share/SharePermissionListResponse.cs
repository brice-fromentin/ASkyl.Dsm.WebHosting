using System.Text.Json.Serialization;
using Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core.Share;

namespace Askyl.Dsm.WebHosting.Data.DsmApi.Responses.Core.Share;

public class SharePermissionListResponse : ApiResponseBase<SharePermissionList>
{
}

public class SharePermissionList
{
    [JsonPropertyName("shares")]
    public List<SharePermission> Shares { get; init; } = [];
}

using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.DsmApi.Responses.Core.User;

public class CoreUserCreateResponse : ApiResponseBase<CoreUserCreated>
{
}

public class CoreUserCreated
{
    [JsonPropertyName("uid")]
    public int? Uid { get; init; }
}

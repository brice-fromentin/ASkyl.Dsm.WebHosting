using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Core.User;

/// <summary>
/// Response of SYNO.Core.User.get for one user: {"data":{"users":[{"name":…,"uid":…}]},"success":true}.
/// </summary>
public class CoreUserGetResponse : ApiResponseBase<CoreUserGetData>
{
}

public class CoreUserGetData
{
    [JsonPropertyName("users")]
    public List<CoreUserGetUser> Users { get; set; } = [];
}

public class CoreUserGetUser
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = String.Empty;

    [JsonPropertyName("uid")]
    public int Uid { get; set; }
}

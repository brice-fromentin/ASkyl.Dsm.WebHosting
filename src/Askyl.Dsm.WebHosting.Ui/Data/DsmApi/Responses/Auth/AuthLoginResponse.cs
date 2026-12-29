using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Auth;

public class AuthLoginResponse : ApiResponseBase<AuthLogin>
{
}

public class AuthLogin
{
    [JsonPropertyName("sid")]
    public string Sid { get; set; } = String.Empty;

    /// <summary>
    /// The device token DSM gives the client at every login, present or not in the request.
    /// </summary>
    [JsonPropertyName("device_id")]
    public string? Did { get; set; }
}

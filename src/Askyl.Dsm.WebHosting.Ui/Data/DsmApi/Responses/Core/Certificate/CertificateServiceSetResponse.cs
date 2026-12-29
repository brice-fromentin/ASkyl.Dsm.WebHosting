using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Core.Certificate;

public class CertificateServiceSetResponse : ApiResponseBase<CertificateServiceSetResult>
{
}

public class CertificateServiceSetResult
{
    /// <summary>
    /// The settings DSM refused while still answering success (an unknown certificate id, measured).
    /// </summary>
    [JsonPropertyName("err_settings")]
    public List<JsonObject>? ErrorSettings { get; init; }
}

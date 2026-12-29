using System.Text.Json.Serialization;
using Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.Certificate;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Core.Certificate;

public class CertificateListResponse : ApiResponseBase<CertificateList>
{
}

public class CertificateList
{
    [JsonPropertyName("certificates")]
    public List<CertificateEntry> Certificates { get; init; } = [];
}

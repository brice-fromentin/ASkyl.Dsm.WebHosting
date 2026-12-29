using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.Certificate;

public class CertificateEntry
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = "";

    [JsonPropertyName("desc")]
    public string? Description { get; init; }

    [JsonPropertyName("subject")]
    public CertificateSubject? Subject { get; init; }

    /// <summary>
    /// OpenSSL's form, "Oct 27 14:45:29 2027 GMT".
    /// </summary>
    [JsonPropertyName("valid_till")]
    public string? ValidTill { get; init; }

    [JsonPropertyName("is_default")]
    public bool IsDefault { get; init; }

    [JsonPropertyName("is_broken")]
    public bool IsBroken { get; init; }

    /// <summary>
    /// Kept as DSM gives them: a binding is changed by sending its object back unchanged.
    /// </summary>
    [JsonPropertyName("services")]
    public List<JsonObject> Services { get; init; } = [];
}

public class CertificateSubject
{
    [JsonPropertyName("common_name")]
    public string? CommonName { get; init; }

    [JsonPropertyName("sub_alt_name")]
    public List<string>? AlternativeNames { get; init; }
}

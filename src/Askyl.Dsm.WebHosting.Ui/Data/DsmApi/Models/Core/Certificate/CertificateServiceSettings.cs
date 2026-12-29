using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.Certificate;

public class CertificateServiceSettings : List<CertificateServiceSetting>
{
}

/// <summary>
/// One service moved from <paramref name="OldId"/> to <paramref name="Id"/>; <paramref name="Service"/> is the object
/// CRT list gave, sent back unchanged as DSM's own screen does.
/// </summary>
public record CertificateServiceSetting(
    [property: JsonPropertyName("service")] JsonObject Service,
    [property: JsonPropertyName("old_id")] string OldId,
    [property: JsonPropertyName("id")] string Id);

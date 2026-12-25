using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.DsmApi.Models.Core.User;

public record CoreUserDeleteEntry
{
    [JsonPropertyName("name")]
    public List<string> Names { get; init; } = [];
}

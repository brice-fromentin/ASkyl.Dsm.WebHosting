using System.Text.Json;
using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Constants.JSON;

public static class JsonOptionsCache
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 64
    };

    public static readonly JsonSerializerOptions WriteIndented = new(Options) { WriteIndented = true };
}

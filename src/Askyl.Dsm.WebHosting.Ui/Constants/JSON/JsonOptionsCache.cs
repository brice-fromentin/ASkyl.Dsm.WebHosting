using System.Text.Json;
using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Ui.Constants.JSON;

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
}

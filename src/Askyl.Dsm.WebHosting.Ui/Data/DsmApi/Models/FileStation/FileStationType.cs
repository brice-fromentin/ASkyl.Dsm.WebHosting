using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.DsmApi.Models.FileStation;

public enum FileStationType
{
    [JsonPropertyName("file")]
    File,

    [JsonPropertyName("dir")]
    Directory
}

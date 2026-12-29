using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.FileStation;

public enum FileStationType
{
    [JsonPropertyName("file")]
    File,

    [JsonPropertyName("dir")]
    Directory
}

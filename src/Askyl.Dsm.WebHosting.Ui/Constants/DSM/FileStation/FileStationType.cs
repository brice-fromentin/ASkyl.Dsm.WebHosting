using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Constants.DSM.FileStation;

public enum FileStationType
{
    [JsonPropertyName("file")]
    File,

    [JsonPropertyName("dir")]
    Directory
}

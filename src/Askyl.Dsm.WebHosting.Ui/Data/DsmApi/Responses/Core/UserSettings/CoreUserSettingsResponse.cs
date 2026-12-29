using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Responses.Core.UserSettings;

/// <summary>
/// Response of SYNO.Core.UserSettings.get (about 1400 lines); only its Personal section is read.
/// </summary>
public class CoreUserSettingsResponse : ApiResponseBase<CoreUserSettingsData>
{
}

public class CoreUserSettingsData
{
    [JsonPropertyName("Personal")]
    public CoreUserSettingsPersonal? Personal { get; set; }
}

public class CoreUserSettingsPersonal
{
    /// <summary>
    /// DSM language code (e.g. "enu", "fra"), or "def" when the user has not chosen one.
    /// </summary>
    [JsonPropertyName("lang")]
    public string? Lang { get; set; }

    /// <summary>
    /// PHP-style format (e.g. "Y/m/d", "d/m/Y").
    /// </summary>
    [JsonPropertyName("dateFormat")]
    public string? DateFormat { get; set; }

    /// <summary>
    /// PHP-style format (e.g. "H:i", "h:i a").
    /// </summary>
    [JsonPropertyName("timeFormat")]
    public string? TimeFormat { get; set; }
}

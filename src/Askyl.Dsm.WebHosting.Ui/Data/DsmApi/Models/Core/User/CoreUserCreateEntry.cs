using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.User;

public record CoreUserCreateEntry
{
    #region Constants

    /// <summary>
    /// Disabled from its creation: nobody signs in to DSM with it, while systemd still runs a site as it (measured).
    /// </summary>
    private const string ExpiredNow = "now";

    #endregion

    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    [JsonPropertyName("password")]
    public string Password { get; init; } = "";

    [JsonPropertyName("description")]
    public string Description { get; init; } = "";

    [JsonPropertyName("expired")]
    public string Expired { get; init; } = ExpiredNow;
}

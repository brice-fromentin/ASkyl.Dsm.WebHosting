using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Core.Share;

/// <summary>
/// What one account may do in one shared folder, as DSM's own account editor shows it; <see cref="IsDenied"/> is its
/// "No access", which wins over the account's groups.
/// </summary>
public record SharePermission
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = "";

    [JsonPropertyName("is_readonly")]
    public bool IsReadOnly { get; init; }

    [JsonPropertyName("is_writable")]
    public bool IsWritable { get; init; }

    [JsonPropertyName("is_deny")]
    public bool IsDenied { get; init; }

    [JsonPropertyName("is_custom")]
    public bool IsCustom { get; init; }
}

public record SharePermissionQuery
{
    #region Constants

    private const string LocalUser = "local_user";

    /// <summary>
    /// The shared folders DSM's own account editor lists, those it can set: not an encrypted one that is locked ("enc"), nor
    /// one whose volume is missing.
    /// </summary>
    internal static readonly string[] Settable = ["dec", "local", "usb", "sata", "cluster", "c2", "cold_storage", "worm"];

    #endregion

    [JsonPropertyName("name")]
    public string Account { get; init; } = "";

    [JsonPropertyName("user_group_type")]
    public string AccountType { get; init; } = LocalUser;

    /// <summary>
    /// The kinds of shared folders to list; null for all of them.
    /// </summary>
    [JsonPropertyName("share_type")]
    public string[]? ShareTypes { get; init; }

    /// <summary>
    /// The permissions to set, shares left out keeping theirs; null in a listing.
    /// </summary>
    [JsonPropertyName("permissions")]
    public List<SharePermission>? Permissions { get; init; }
}

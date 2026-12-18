using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Data.Results;

/// <summary>
/// Result type for framework/runtime installation operations.
/// </summary>
public sealed class InstallationResult(bool success, string? message, string? version, DateTime? installedAt, ApiErrorCode errorCode = default)
    : ApiResult(success, message, errorCode)
{
    [JsonConstructor]
    private InstallationResult() : this(false, null, null, null, ApiErrorCode.Failure) { }

    public string? Version { get; init; } = version;

    public DateTime? InstalledAt { get; init; } = installedAt;

    /// <summary>
    /// Creates a success for the version installed or uninstalled.
    /// </summary>
    /// <param name="message">Required: with a default, a message-only call compiled and sent the message as the version.</param>
    public static InstallationResult CreateSuccess(string version, string message)
        => new(true, message, version, DateTime.UtcNow, ApiErrorCode.None);

    /// <summary>
    /// Hides the inherited factory, which compiled here with one argument and returned no version.
    /// </summary>
    [Obsolete("Use CreateSuccess(version, message).", error: true)]
    public static new ApiResult CreateSuccess(string? message = null) => ApiResult.CreateSuccess(message);

    public static new InstallationResult CreateFailure(string message)
        => new(false, message, null, null, ApiErrorCode.Failure);
}

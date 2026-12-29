namespace Askyl.Dsm.WebHosting.Ui.Data.Domain.Runtime;

/// <summary>
/// Mirrors ReleaseType from Microsoft.Deployment.DotNet.Releases, so it casts directly without the data model depending on it.
/// </summary>
public enum AspNetCoreReleaseType
{
    /// <summary>
    /// Long Term Support.
    /// </summary>
    LTS = 0,

    /// <summary>
    /// Standard Term Support.
    /// </summary>
    STS = 1,

    /// <summary>
    /// The release type is unknown and could not be parsed.
    /// </summary>
    Unknown = 99
}

/// <summary>
/// An ASP.NET Core release, or a channel alone.
/// </summary>
public sealed class AspNetCoreReleaseInfo(
    string version,
    string productVersion,
    DateTimeOffset? releaseDate = null,
    bool isSecurity = false,
    bool isLts = false,
    AspNetCoreReleaseType releaseType = AspNetCoreReleaseType.Unknown)
{
    /// <summary>
    /// The release version (e.g. "8.0.1"); empty for a channel alone.
    /// </summary>
    public string Version { get; init; } = version ?? throw new ArgumentNullException(nameof(version));

    /// <summary>
    /// The channel (e.g. "8.0").
    /// </summary>
    public string ProductVersion { get; init; } = productVersion ?? throw new ArgumentNullException(nameof(productVersion));

    public DateTimeOffset? ReleaseDate { get; init; } = releaseDate;

    public bool IsSecurity { get; init; } = isSecurity;

    public bool IsLts { get; init; } = isLts;

    public AspNetCoreReleaseType ReleaseType { get; init; } = releaseType;

    /// <summary>
    /// A channel without a release, to list the available channels.
    /// </summary>
    public static AspNetCoreReleaseInfo CreateChannel(string productVersion, bool isLts, AspNetCoreReleaseType releaseType)
        => new(String.Empty, productVersion, null, false, isLts, releaseType);

    /// <summary>
    /// Displayed by the UI.
    /// </summary>
    public override string ToString()
        => IsLts ? $"{ProductVersion} (LTS)" : ProductVersion;
}

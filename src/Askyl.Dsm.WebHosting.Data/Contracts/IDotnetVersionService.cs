using Askyl.Dsm.WebHosting.Constants.Runtime;
using Askyl.Dsm.WebHosting.Data.Results;

namespace Askyl.Dsm.WebHosting.Data.Contracts;

/// <summary>
/// Facade service for .NET version management operations.
/// </summary>
public interface IDotnetVersionService
{
    /// <summary>
    /// Gets the installed .NET frameworks.
    /// </summary>
    Task<InstalledVersionsResult> GetInstalledVersionsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks whether a channel (e.g. "8.0") of a framework type is installed.
    /// </summary>
    Task<ApiResultBool> IsChannelInstalledAsync(string channel, string frameworkType = DotNetFrameworkTypes.AspNetCore, CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks whether a version (e.g. "8.0.1") of a framework type is installed.
    /// </summary>
    Task<ApiResultBool> IsVersionInstalledAsync(string version, string frameworkType = DotNetFrameworkTypes.AspNetCore, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the available ASP.NET Core channels.
    /// </summary>
    Task<ChannelsResult> GetChannelsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a channel's ASP.NET Core releases with their installation status.
    /// </summary>
    Task<ReleasesResult> GetReleasesWithStatusAsync(string channel, CancellationToken cancellationToken = default);

    /// <summary>
    /// Re-runs dotnet --info; call after an install or uninstall.
    /// </summary>
    Task RefreshCacheAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a string is a .NET version such as "8.0" or "8.0.1".
    /// </summary>
    bool IsValidVersionFormat(string version);
}

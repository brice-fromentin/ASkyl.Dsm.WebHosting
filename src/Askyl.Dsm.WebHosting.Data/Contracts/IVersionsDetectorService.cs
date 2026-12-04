using Askyl.Dsm.WebHosting.Constants.Runtime;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;

namespace Askyl.Dsm.WebHosting.Data.Contracts;

/// <summary>
/// Provides version detection for installed .NET frameworks and runtimes.
/// </summary>
public interface IVersionsDetectorService
{
    /// <summary>
    /// Gets the installed .NET frameworks, cached after the first call.
    /// </summary>
    Task<List<FrameworkInfo>> GetInstalledVersionsAsync();

    /// <summary>
    /// Checks whether a channel (e.g. "8.0") is installed.
    /// </summary>
    bool IsChannelInstalled(string channel, string frameworkType = DotNetFrameworkTypes.AspNetCore);

    /// <summary>
    /// Checks whether a version (e.g. "8.0.5") is installed.
    /// </summary>
    bool IsVersionInstalled(string version, string frameworkType = DotNetFrameworkTypes.AspNetCore);

    /// <summary>
    /// Re-runs dotnet --info; call after an install or uninstall.
    /// </summary>
    Task RefreshCacheAsync(CancellationToken cancellationToken = default);
}

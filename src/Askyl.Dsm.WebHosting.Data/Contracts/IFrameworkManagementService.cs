using Askyl.Dsm.WebHosting.Data.Results;

namespace Askyl.Dsm.WebHosting.Data.Contracts;

/// <summary>
/// Facade service for framework (ASP.NET) installation and uninstallation operations.
/// </summary>
public interface IFrameworkManagementService
{
    /// <summary>
    /// Installs an ASP.NET Core version (e.g. "8.0.1") of a channel (e.g. "8.0").
    /// </summary>
    Task<InstallationResult> InstallFrameworkAsync(string version, string channel, CancellationToken cancellationToken = default);

    /// <summary>
    /// Uninstalls an ASP.NET Core version.
    /// </summary>
    Task<InstallationResult> UninstallFrameworkAsync(string version, CancellationToken cancellationToken = default);
}

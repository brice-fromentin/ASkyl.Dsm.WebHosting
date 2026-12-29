using Askyl.Dsm.WebHosting.Ui.Data.Domain.Runtime;

namespace Askyl.Dsm.WebHosting.Ui.Data.Contracts;

/// <summary>
/// Service for downloading and managing .NET runtime releases.
/// </summary>
public interface IDownloaderService
{
    /// <summary>
    /// Downloads an ASP.NET Core runtime version (e.g. "8.0.5") into a directory and returns the file's path.
    /// </summary>
    Task<string> DownloadVersionToAsync(string version, string? channelVersion, string destinationDirectory, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the available ASP.NET Core runtime releases, optionally of one channel.
    /// </summary>
    Task<IReadOnlyList<AspNetCoreReleaseInfo>> GetAspNetCoreReleasesAsync(string? channel = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the available ASP.NET Core runtime channels.
    /// </summary>
    Task<IReadOnlyList<AspNetCoreReleaseInfo>> GetAspNetCoreChannelsAsync(CancellationToken cancellationToken = default);
}

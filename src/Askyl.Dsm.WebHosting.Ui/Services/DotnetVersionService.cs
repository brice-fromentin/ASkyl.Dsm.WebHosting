using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Constants.Runtime;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Logging;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// IDotnetVersionService over VersionsDetector and Downloader; server-side only, as it reads the file system.
/// </summary>
public partial class DotnetVersionService(ILogger<ILogDotnetVersionService> logger, ILocalizer localizer, IVersionsDetectorService versionsDetector, IDownloaderService downloader) : IDotnetVersionService
{
    [GeneratedRegex(RuntimeConstants.VersionPattern)]
    private static partial Regex VersionPattern();

    public async Task<InstalledVersionsResult> GetInstalledVersionsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var versions = await versionsDetector.GetInstalledVersionsAsync();
            return InstalledVersionsResult.CreateSuccess(versions);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.FailedToGetInstalledVersions(ex);
            return InstalledVersionsResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    public async Task<ApiResultBool> IsChannelInstalledAsync(string channel, string frameworkType = DotNetFrameworkTypes.AspNetCore, CancellationToken cancellationToken = default)
    {
        try
        {
            var isInstalled = versionsDetector.IsChannelInstalled(channel, frameworkType);
            return ApiResultBool.CreateSuccess(isInstalled);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.FailedToCheckChannelInstalled(ex, channel);
            return ApiResultBool.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    public async Task<ApiResultBool> IsVersionInstalledAsync(string version, string frameworkType = DotNetFrameworkTypes.AspNetCore, CancellationToken cancellationToken = default)
    {
        try
        {
            var isInstalled = versionsDetector.IsVersionInstalled(version, frameworkType);
            return ApiResultBool.CreateSuccess(isInstalled);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.FailedToCheckVersionInstalled(ex, version);
            return ApiResultBool.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    /// <summary>
    /// Re-runs dotnet --info; call after an install or uninstall.
    /// </summary>
    public async Task RefreshCacheAsync(CancellationToken cancellationToken = default)
    {
        await versionsDetector.RefreshCacheAsync(cancellationToken);
    }

    public async Task<ChannelsResult> GetChannelsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            logger.QueryingChannels();

            await GetInstalledVersionsAsync(cancellationToken);

            var channels = await downloader.GetAspNetCoreChannelsAsync(cancellationToken);

            var channelList = channels.ToList();
            return ChannelsResult.CreateSuccess(channelList);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            // Microsoft's release index is the likeliest failure: named, it reads as something to retry, not a defect
            logger.FailedToGetChannels(ex);
            return ChannelsResult.CreateFailure(localizer[LK.Error.DotnetReleaseServiceUnreachable]);
        }
        catch (Exception ex)
        {
            logger.FailedToGetChannels(ex);
            return ChannelsResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    public async Task<ReleasesResult> GetReleasesWithStatusAsync(string channel, CancellationToken cancellationToken = default)
    {
        try
        {
            logger.QueryingReleases(channel);

            var releases = await downloader.GetAspNetCoreReleasesAsync(channel, cancellationToken);

            var releaseList = new List<AspNetRelease>();

            foreach (var release in releases)
            {
                var isInstalledResult = await IsVersionInstalledAsync(release.Version, DotNetFrameworkTypes.AspNetCore);
                var isInstalled = isInstalledResult.Value ?? false;
                releaseList.Add(AspNetRelease.Create(release, isInstalled));
            }

            return ReleasesResult.CreateSuccess(releaseList);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            // Microsoft's release index is the likeliest failure: named, it reads as something to retry, not a defect
            logger.FailedToGetReleases(ex, channel);
            return ReleasesResult.CreateFailure(localizer[LK.Error.DotnetReleaseServiceUnreachable]);
        }
        catch (Exception ex)
        {
            logger.FailedToGetReleases(ex, channel);
            return ReleasesResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    public bool IsValidVersionFormat(string version)
        => !String.IsNullOrWhiteSpace(version) && VersionPattern().IsMatch(version);
}

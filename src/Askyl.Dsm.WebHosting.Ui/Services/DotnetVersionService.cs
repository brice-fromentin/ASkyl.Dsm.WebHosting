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

    public async Task<ChannelsResult> GetChannelsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            logger.QueryingChannels();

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

            // The runtimes folder read once for the whole list, not once per release
            var installed = (await versionsDetector.GetInstalledVersionsAsync()).Where(framework => framework.Type == DotNetFrameworkTypes.AspNetCore)
                                                                                  .Select(framework => framework.Version)
                                                                                  .ToHashSet(StringComparer.Ordinal);

            return ReleasesResult.CreateSuccess([.. releases.Select(release => AspNetRelease.Create(release, installed.Contains(release.Version)))]);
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

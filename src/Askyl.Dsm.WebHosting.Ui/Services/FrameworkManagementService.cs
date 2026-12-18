using Askyl.Dsm.WebHosting.Constants.Runtime;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;

namespace Askyl.Dsm.WebHosting.Ui.Services;

public class FrameworkManagementService(
    IDotnetVersionService dotnetVersionService,
    PlatformInfoService platformInfo,
    IDownloaderService downloader,
    IFileManagerService fileManager,
    IArchiveExtractorService archiveExtractor,
    ILogger<ILogFrameworkManagementService> logger,
    ILocalizer localizer) : IFrameworkManagementService
{
    public async Task<InstallationResult> InstallFrameworkAsync(string version, string channel, CancellationToken cancellationToken = default)
    {
        if (String.IsNullOrEmpty(version))
        {
            logger.InstallFailedVersionRequired();
            return InstallationResult.CreateFailure(localizer[LK.Validation.VersionRequired]);
        }

        // Checked here, or a malformed version fails later as a generic error instead of saying what is wrong
        if (!dotnetVersionService.IsValidVersionFormat(version))
        {
            return InstallationResult.CreateFailure(localizer[LK.Validation.InvalidVersionFormat]);
        }

        string? archive = null;

        try
        {
            archive = await downloader.DownloadVersionToAsync(version, channel, cancellationToken);

            archiveExtractor.Decompress(archive);

            logger.FrameworkInstalled(version);
            return InstallationResult.CreateSuccess(version, localizer[LK.Success.InstallationCompleted]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.FrameworkInstallError(ex, version);
            return InstallationResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
        finally
        {
            // Extracted or not, the archive only takes disk space: the next install downloads it again, its hash checked
            DeleteArchive(archive);
        }
    }

    private void DeleteArchive(string? archive)
    {
        if (archive is null)
        {
            return;
        }

        try
        {
            File.Delete(archive);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.ArchiveDeletionFailed(exception, archive);
        }
    }

    public async Task<InstallationResult> UninstallFrameworkAsync(string version, CancellationToken cancellationToken = default)
    {
        if (String.IsNullOrEmpty(version))
        {
            logger.UninstallFailedVersionRequired();
            return InstallationResult.CreateFailure(localizer[LK.Validation.VersionRequired]);
        }

        if (!dotnetVersionService.IsValidVersionFormat(version))
        {
            return InstallationResult.CreateFailure(localizer[LK.Validation.InvalidVersionFormat]);
        }

        try
        {
            if (await IsLastReleaseOfChannelAsync(version, cancellationToken))
            {
                logger.LastReleaseUninstallRefused(version, platformInfo.ChannelVersion);
                return InstallationResult.CreateFailure(localizer[LK.Error.OperationFailed]);
            }

            fileManager.DeleteDirectory($"host/fxr/{version}");
            fileManager.DeleteDirectory($"shared/Microsoft.AspNetCore.App/{version}");
            fileManager.DeleteDirectory($"shared/Microsoft.NETCore.App/{version}");

            logger.FrameworkUninstalled(version);
            return InstallationResult.CreateSuccess(version, localizer[LK.Success.UninstallationCompleted]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.FrameworkUninstallError(ex, version);
            return InstallationResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    /// <summary>
    /// Whether the version is the only installed release of the configured channel, which the package itself runs on.
    /// The channel is never blank: <see cref="PlatformInfoService"/> refuses to start without it.
    /// </summary>
    private async Task<bool> IsLastReleaseOfChannelAsync(string version, CancellationToken cancellationToken)
    {
        var configuredChannel = platformInfo.ChannelVersion;

        var installedResult = await dotnetVersionService.GetInstalledVersionsAsync(cancellationToken);

        // Fails closed: a runtimes folder that cannot be read must not let the package's own last runtime go
        if (!installedResult.Success || installedResult.Value is not { } installed)
        {
            return true;
        }

        var channelPrefix = $"{configuredChannel}.";

        var releasesInChannel = installed.Where(f => f.Type == DotNetFrameworkTypes.AspNetCore && f.Version.StartsWith(channelPrefix, StringComparison.OrdinalIgnoreCase))
                                      .Select(f => f.Version)
                                      .Distinct(StringComparer.OrdinalIgnoreCase)
                                      .ToList();

        return releasesInChannel.Count <= 1 && releasesInChannel.Contains(version, StringComparer.OrdinalIgnoreCase);
    }
}

using Askyl.Dsm.WebHosting.Constants.Runtime;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Exceptions;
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

            await dotnetVersionService.RefreshCacheAsync(cancellationToken);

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
            await EnsureUninstallAllowedForChannelAsync(version, cancellationToken);

            fileManager.DeleteDirectory($"host/fxr/{version}");
            fileManager.DeleteDirectory($"shared/Microsoft.AspNetCore.App/{version}");
            fileManager.DeleteDirectory($"shared/Microsoft.NETCore.App/{version}");

            await dotnetVersionService.RefreshCacheAsync(cancellationToken);

            logger.FrameworkUninstalled(version);
            return InstallationResult.CreateSuccess(version, localizer[LK.Success.UninstallationCompleted]);
        }
        catch (LastReleaseUninstallException ex)
        {
            logger.UninstallFailed(ex);
            return InstallationResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
        catch (MissingChannelConfigurationException ex)
        {
            logger.UninstallFailed(ex);
            return InstallationResult.CreateFailure(localizer[LK.Error.OperationFailed]);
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

    private async Task EnsureUninstallAllowedForChannelAsync(string version, CancellationToken cancellationToken)
    {
        var configuredChannel = platformInfo.ChannelVersion;

        if (String.IsNullOrWhiteSpace(configuredChannel))
        {
            throw new MissingChannelConfigurationException();
        }

        var installedResult = await dotnetVersionService.GetInstalledVersionsAsync(cancellationToken);
        var installed = installedResult.Value ?? [];

        var channelPrefix = $"{configuredChannel}.";

        var releasesInChannel = installed.Where(f => f.Type == DotNetFrameworkTypes.AspNetCore && f.Version.StartsWith(channelPrefix, StringComparison.OrdinalIgnoreCase))
                                      .Select(f => f.Version)
                                      .Distinct(StringComparer.OrdinalIgnoreCase)
                                      .ToList();

        if (releasesInChannel.Count <= 1 && releasesInChannel.Contains(version, StringComparer.OrdinalIgnoreCase))
        {
            throw new LastReleaseUninstallException(version, configuredChannel);
        }
    }
}

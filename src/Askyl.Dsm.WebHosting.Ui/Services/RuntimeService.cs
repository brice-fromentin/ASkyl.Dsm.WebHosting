using System.Formats.Tar;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.Runtime;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Lists, installs and uninstalls the ASP.NET Core runtimes in the runtimes folder beside the application. Microsoft's
/// release index and the downloads go through <see cref="IDownloaderService"/>, the one part the tests fake.
/// </summary>
public sealed partial class RuntimeService(ILogger<RuntimeService> logger, ILocalizer localizer, IConfiguration configuration, IDownloaderService downloader)
{
    #region Constants

    /// <summary>
    /// Under the runtimes root: one folder per framework, holding one folder per installed version.
    /// </summary>
    internal const string SharedFrameworksFolder = "shared";

    internal const string NetCoreFrameworkName = "Microsoft.NETCore.App";

    internal const string AspNetCoreFrameworkName = "Microsoft.AspNetCore.App";

    /// <summary>
    /// Under the runtimes root: the host resolver, one folder per installed version.
    /// </summary>
    internal const string HostFxrFolder = "host/fxr";

    private const string SettingsFileName = "appsettings.json";

    private const string RuntimesRootPath = "../runtimes";

    internal const string DownloadsFolder = "downloads";

    /// <summary>
    /// Where an archive is extracted before its folders are renamed into place, inside the runtimes folder: one file system.
    /// </summary>
    internal const string ExtractionFolder = ".extracting";

    /// <summary>
    /// Each framework type listed and its folder, in the order they are listed.
    /// </summary>
    private static readonly (string Type, string Folder)[] Frameworks =
    [
        (DotNetFrameworkTypes.Runtime, NetCoreFrameworkName),
        (DotNetFrameworkTypes.AspNetCore, AspNetCoreFrameworkName)
    ];

    /// <summary>
    /// The folders an installation adds a version folder to, and an uninstallation deletes it from.
    /// </summary>
    private static readonly string[] VersionParentFolders =
    [
        HostFxrFolder,
        Path.Combine(SharedFrameworksFolder, AspNetCoreFrameworkName),
        Path.Combine(SharedFrameworksFolder, NetCoreFrameworkName)
    ];

    private const char PrereleaseSeparator = '-';

    #endregion

    // One extraction or uninstall at a time: they share the extraction folder and the version folders. Never held over a
    // download, which no deadline bounds: one stalled would hold every later install
    private readonly SemaphoreSlim _operationLock = new(1, 1);

    /// <summary>
    /// major.minor[.patch] with an optional prerelease suffix such as <c>-rc.2.26504.105</c>.
    /// </summary>
    /// <remarks>
    /// Guards the uninstall's recursive deletes, which build paths from it: no separator, dot-only segment or whitespace
    /// passes, and <c>\z</c> because <c>$</c> also matches before a final newline.
    /// </remarks>
    [GeneratedRegex(@"^\d+\.\d+(\.\d+)?(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?\z")]
    private static partial Regex VersionPattern();

    /// <summary>
    /// A version folder's name as the .NET host lists it: three numeric parts and an optional prerelease suffix.
    /// </summary>
    [GeneratedRegex(@"^\d+\.\d+\.\d+(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?\z")]
    private static partial Regex VersionFolderRegex();

    /// <summary>
    /// The application's folder, beside which the runtimes folder lies; a test points it at a temporary tree.
    /// </summary>
    internal string ApplicationDirectory { get; init; } = AppContext.BaseDirectory;

    /// <summary>
    /// Where installs land: beside the application folder, which the working directory matches only on the NAS.
    /// </summary>
    private string RuntimesRoot => Path.GetFullPath(Path.Combine(ApplicationDirectory, RuntimesRootPath));

    /// <summary>
    /// The configured channel, which the package itself runs on.
    /// </summary>
    private string ConfiguredChannel
    {
        get
        {
            var channel = configuration[ApplicationConstants.ChannelVersionKey];

            return String.IsNullOrWhiteSpace(channel)
                ? throw new InvalidOperationException($"Required setting '{ApplicationConstants.ChannelVersionKey}' is missing or empty in '{SettingsFileName}'. The application cannot function without a configured .NET channel version.")
                : channel;
        }
    }

    /// <summary>
    /// The installed frameworks, read from their version folders on every call.
    /// </summary>
    public Task<ApiResult<List<FrameworkInfo>>> GetInstalledVersionsAsync()
    {
        try
        {
            return Task.FromResult(ApiResult<List<FrameworkInfo>>.CreateSuccess(ListFrameworks()));
        }
        catch (Exception ex)
        {
            logger.FailedToGetInstalledVersions(ex);
            return Task.FromResult(ApiResult<List<FrameworkInfo>>.CreateFailure(localizer[LK.Error.OperationFailed]));
        }
    }

    /// <summary>
    /// Whether an ASP.NET Core release of a channel (e.g. "8.0") is installed.
    /// </summary>
    public bool IsChannelInstalled(string channel)
        => ListFrameworks().Any(x => x.Type == DotNetFrameworkTypes.AspNetCore && x.Version.StartsWith(channel + "."));

    /// <summary>
    /// The available ASP.NET Core channels.
    /// </summary>
    public async Task<ApiResult<List<AspNetCoreReleaseInfo>>> GetChannelsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            logger.QueryingChannels();

            var channels = await downloader.GetAspNetCoreChannelsAsync(cancellationToken);

            var channelList = channels.ToList();
            return ApiResult<List<AspNetCoreReleaseInfo>>.CreateSuccess(channelList);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            // Microsoft's release index is the likeliest failure: named, it reads as something to retry, not a defect
            logger.FailedToGetChannels(ex);
            return ApiResult<List<AspNetCoreReleaseInfo>>.CreateFailure(localizer[LK.Error.DotnetReleaseServiceUnreachable]);
        }
        catch (Exception ex)
        {
            logger.FailedToGetChannels(ex);
            return ApiResult<List<AspNetCoreReleaseInfo>>.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    /// <summary>
    /// A channel's ASP.NET Core releases, each with whether it is installed.
    /// </summary>
    public async Task<ApiResult<List<AspNetRelease>>> GetReleasesWithStatusAsync(string channel, CancellationToken cancellationToken = default)
    {
        try
        {
            logger.QueryingReleases(channel);

            var releases = await downloader.GetAspNetCoreReleasesAsync(channel, cancellationToken);

            // The runtimes folder read once for the whole list, not once per release
            var installed = ListFrameworks().Where(framework => framework.Type == DotNetFrameworkTypes.AspNetCore)
                                            .Select(framework => framework.Version)
                                            .ToHashSet(StringComparer.Ordinal);

            return ApiResult<List<AspNetRelease>>.CreateSuccess([.. releases.Select(release => AspNetRelease.Create(release, installed.Contains(release.Version)))]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException ex)
        {
            // Microsoft's release index is the likeliest failure: named, it reads as something to retry, not a defect
            logger.FailedToGetReleases(ex, channel);
            return ApiResult<List<AspNetRelease>>.CreateFailure(localizer[LK.Error.DotnetReleaseServiceUnreachable]);
        }
        catch (Exception ex)
        {
            logger.FailedToGetReleases(ex, channel);
            return ApiResult<List<AspNetRelease>>.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
    }

    /// <summary>
    /// Downloads an ASP.NET Core version (e.g. "8.0.1") of a channel (e.g. "8.0") and extracts it into the runtimes folder.
    /// </summary>
    public async Task<ApiResult> InstallFrameworkAsync(string version, string channel, CancellationToken cancellationToken = default)
    {
        if (String.IsNullOrEmpty(version))
        {
            logger.InstallFailedVersionRequired();
            return ApiResult.CreateFailure(localizer[LK.Validation.VersionRequired]);
        }

        // Checked here, or a malformed version fails later as a generic error instead of saying what is wrong
        if (!IsValidVersionFormat(version))
        {
            return ApiResult.CreateFailure(localizer[LK.Validation.InvalidVersionFormat]);
        }

        string? downloads = null;

        try
        {
            // A folder of its own: two installs of one version at once wrote one archive and deleted it under each other
            downloads = CreateDirectory(Path.Combine(RuntimesRoot, DownloadsFolder, Guid.NewGuid().ToString("N")));
            var archive = await downloader.DownloadVersionToAsync(version, channel, downloads, cancellationToken);

            await _operationLock.WaitAsync(cancellationToken);

            try
            {
                Extract(archive);
            }
            finally
            {
                _operationLock.Release();
            }

            logger.FrameworkInstalled(version);
            return ApiResult.CreateSuccess(localizer[LK.Success.InstallationCompleted]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.FrameworkInstallError(ex, version);
            return ApiResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
        finally
        {
            // Extracted or not, the archive only takes disk space: the next install downloads it again, its hash checked
            DeleteDownloads(downloads);
        }
    }

    /// <summary>
    /// Deletes an ASP.NET Core version's folders, unless it is the configured channel's only installed release.
    /// </summary>
    public async Task<ApiResult> UninstallFrameworkAsync(string version, CancellationToken cancellationToken = default)
    {
        if (String.IsNullOrEmpty(version))
        {
            logger.UninstallFailedVersionRequired();
            return ApiResult.CreateFailure(localizer[LK.Validation.VersionRequired]);
        }

        if (!IsValidVersionFormat(version))
        {
            return ApiResult.CreateFailure(localizer[LK.Validation.InvalidVersionFormat]);
        }

        await _operationLock.WaitAsync(cancellationToken);

        try
        {
            if (await IsLastReleaseOfChannelAsync(version))
            {
                logger.LastReleaseUninstallRefused(version, ConfiguredChannel);
                return ApiResult.CreateFailure(localizer[LK.Error.OperationFailed]);
            }

            DeleteVersionFolders(version);

            logger.FrameworkUninstalled(version);
            return ApiResult.CreateSuccess(localizer[LK.Success.UninstallationCompleted]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.FrameworkUninstallError(ex, version);
            return ApiResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
        finally
        {
            _operationLock.Release();
        }
    }

    /// <summary>
    /// Whether a string is a .NET version such as "8.0", "8.0.1" or a prerelease; the first guard in front of the
    /// recursive deletes of an uninstallation.
    /// </summary>
    internal static bool IsValidVersionFormat(string version)
        => !String.IsNullOrWhiteSpace(version) && VersionPattern().IsMatch(version);

    /// <summary>
    /// Deletes the version's folder from each of <see cref="VersionParentFolders"/>; a missing one is skipped.
    /// </summary>
    internal void DeleteVersionFolders(string version)
    {
        // The second guard, behind IsValidVersionFormat: the version names one folder, never a path, so no delete leaves its parent
        if (!String.Equals(Path.GetFileName(version), version, StringComparison.Ordinal) || version is "." or "..")
        {
            throw new ArgumentException($"Invalid version folder '{version}'", nameof(version));
        }

        foreach (var parent in VersionParentFolders)
        {
            var path = Path.Combine(RuntimesRoot, parent, version);

            if (Directory.Exists(path))
            {
                logger.DeletingDirectory(path);
                Directory.Delete(path, true);
            }
            else
            {
                logger.DirectoryNotFoundSkippingDeletion(path);
            }
        }
    }

    /// <summary>
    /// Whether the version is the only installed stable release of the configured channel, which the package itself runs
    /// on. A prerelease does not count: 10.0.0-rc.2 sorts below the 10.0.0 the package references, so it cannot run it.
    /// </summary>
    private async Task<bool> IsLastReleaseOfChannelAsync(string version)
    {
        var configuredChannel = ConfiguredChannel;

        var installedResult = await GetInstalledVersionsAsync();

        // Fails closed: a runtimes folder that cannot be read must not let the package's own last runtime go
        if (!installedResult.Success || installedResult.Value is not { } installed)
        {
            return true;
        }

        var channelPrefix = $"{configuredChannel}.";

        var releasesInChannel = installed.Where(f => f.Type == DotNetFrameworkTypes.AspNetCore && f.Version.StartsWith(channelPrefix, StringComparison.OrdinalIgnoreCase)
                                                     && !f.Version.Contains(PrereleaseSeparator))
                                      .Select(f => f.Version)
                                      .Distinct(StringComparer.OrdinalIgnoreCase)
                                      .ToList();

        return releasesInChannel.Count <= 1 && releasesInChannel.Contains(version, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Extracts a runtime archive aside, then renames its folders into the runtimes folder: the sites and the application
    /// read installed versions from there, and must never see one half extracted.
    /// </summary>
    private void Extract(string archive)
    {
        var targetDirectory = CreateDirectory(RuntimesRoot);
        var extraction = Path.Combine(targetDirectory, ExtractionFolder);

        try
        {
            // An install interrupted before its renames left it behind
            DeleteExtraction(extraction);
            Directory.CreateDirectory(extraction);

            using (var archiveStream = File.OpenRead(archive))
            using (var gzipStream = new GZipStream(archiveStream, CompressionMode.Decompress))
            {
                // .NET's own extraction refuses an entry that would land outside the target, a sibling folder included,
                // which a prefix check on a target without its trailing separator let through
                TarFile.ExtractToDirectory(gzipStream, extraction, overwriteFiles: true);
            }

            MergeInto(extraction, targetDirectory);
            logger.ArchiveExtracted(archive, targetDirectory);
        }
        catch (InvalidDataException exception)
        {
            logger.ArchiveExtractionCorrupted(exception, archive);
            throw;
        }
        catch (UnauthorizedAccessException exception)
        {
            logger.ArchiveExtractionPermissionDenied(exception, targetDirectory);
            throw;
        }
        catch (IOException exception)
        {
            logger.ArchiveExtractionIoError(exception, archive);
            throw;
        }
        finally
        {
            try
            {
                DeleteExtraction(extraction);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left for the next install, which removes it first: the outcome above is the one to report
            }
        }
    }

    /// <summary>
    /// Moves what <paramref name="source"/> holds into <paramref name="target"/> by renames, replacing files: a folder the
    /// target lacks, such as a new version's, arrives whole in one rename. The ASP.NET Core framework's comes last, as
    /// the shared frameworks after the host: its version folder is what counts as installed.
    /// </summary>
    /// <remarks>
    /// A folder the target has is merged file by file, not atomically: only reinstalling an installed version gets there,
    /// which the releases dialog does not offer (it offers Uninstall), and its files are the same.
    /// </remarks>
    private static void MergeInto(string source, string target)
    {
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Move(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var folder in Directory.EnumerateDirectories(source).OrderBy(folder => RenameOrder(Path.GetFileName(folder))))
        {
            var destination = Path.Combine(target, Path.GetFileName(folder));

            if (Directory.Exists(destination))
            {
                MergeInto(folder, destination);
            }
            else
            {
                Directory.Move(folder, destination);
            }
        }
    }

    private static int RenameOrder(string name)
        => name == AspNetCoreFrameworkName ? 2 : name == SharedFrameworksFolder ? 1 : 0;

    private static void DeleteExtraction(string extraction)
    {
        if (Directory.Exists(extraction))
        {
            Directory.Delete(extraction, recursive: true);
        }
    }

    private void DeleteDownloads(string? downloads)
    {
        if (downloads is null)
        {
            return;
        }

        try
        {
            Directory.Delete(downloads, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.ArchiveDeletionFailed(exception, downloads);
        }
    }

    private string CreateDirectory(string path)
    {
        logger.EnsuringDirectoryExists(path);
        Directory.CreateDirectory(path);

        return path;
    }

    /// <summary>
    /// The frameworks in the runtimes folder; a missing folder lists none.
    /// </summary>
    private List<FrameworkInfo> ListFrameworks()
    {
        var sharedPath = Path.Combine(RuntimesRoot, SharedFrameworksFolder);

        return [.. Frameworks.SelectMany(framework => ListVersions(Path.Combine(sharedPath, framework.Folder))
                                                       .Select(version => new FrameworkInfo(framework.Type, version)))];
    }

    /// <summary>
    /// The version folders of one framework, sorted; anything else is skipped, such as a macOS AppleDouble <c>._10.0.1</c> file.
    /// </summary>
    private static IEnumerable<string> ListVersions(string frameworkPath)
    {
        var folder = new DirectoryInfo(frameworkPath);

        if (!folder.Exists)
        {
            return [];
        }

        return folder.EnumerateDirectories().Select(directory => directory.Name).Where(name => VersionFolderRegex().IsMatch(name)).Order();
    }
}

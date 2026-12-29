using System.Formats.Tar;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Constants.Runtime;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Microsoft.Deployment.DotNet.Releases;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Lists, installs and uninstalls the ASP.NET Core runtimes in the runtimes folder beside the application. Microsoft's
/// release index and the downloads go through <see cref="IDownloaderService"/>, the one part the tests fake.
/// </summary>
public sealed partial class RuntimeService(ILogger<RuntimeService> logger, ILocalizer localizer, IConfiguration configuration, IDownloaderService downloader)
{
    #region Constants

    /// <summary>
    /// A download older than this was left by an install the application never finished; one still running is minutes old.
    /// </summary>
    private static readonly TimeSpan StaleDownloadAge = TimeSpan.FromDays(1);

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
            LogFailedToGetInstalledVersions(ex);
            return Task.FromResult(ApiResult<List<FrameworkInfo>>.CreateFailure(localizer[LK.Error.OperationFailed]));
        }
    }

    /// <summary>
    /// Whether an installed ASP.NET Core release can run an application that asks for <paramref name="version"/> (e.g.
    /// "8.0.0", or a channel such as "8.0"), as .NET's host chooses one under the application's
    /// <paramref name="rollForward"/> policy: never a lower release (a prerelease sorts below its release); by default,
    /// <c>Minor</c>, any of the same major; a newer major too under <c>Major</c> and <c>LatestMajor</c>; the same minor
    /// only under <c>LatestPatch</c>; the exact release only under <c>Disable</c>.
    /// </summary>
    public bool CanRun(string version, string? rollForward)
    {
        // A channel, as a target framework gives it, asks for its first release
        var requested = Version.TryParse(version, out var channel) && channel.Build < 0
            ? new ReleaseVersion(channel.Major, channel.Minor, 0, null, null)
            : new ReleaseVersion(version);
        var policy = Enum.TryParse<RollForwardPolicy>(rollForward, ignoreCase: true, out var declared) ? declared : RollForwardPolicy.Minor;

        return ListFrameworks().Where(framework => framework.Type == DotNetFrameworkTypes.AspNetCore)
                               .Any(framework => CanRollForward(requested, new ReleaseVersion(framework.Version), policy));
    }

    /// <summary>
    /// The available ASP.NET Core channels.
    /// </summary>
    public async Task<ApiResult<List<AspNetCoreReleaseInfo>>> GetChannelsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            LogQueryingChannels();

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
            LogFailedToGetChannels(ex);
            return ApiResult<List<AspNetCoreReleaseInfo>>.CreateFailure(localizer[LK.Error.DotnetReleaseServiceUnreachable]);
        }
        catch (Exception ex)
        {
            LogFailedToGetChannels(ex);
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
            LogQueryingReleases(channel);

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
            LogFailedToGetReleases(ex, channel);
            return ApiResult<List<AspNetRelease>>.CreateFailure(localizer[LK.Error.DotnetReleaseServiceUnreachable]);
        }
        catch (Exception ex)
        {
            LogFailedToGetReleases(ex, channel);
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
            LogInstallFailedVersionRequired();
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
            DeleteStaleDownloads(Path.Combine(RuntimesRoot, DownloadsFolder));

            // A folder of its own: two installs of one version at once wrote one archive and deleted it under each other
            downloads = CreateDirectory(Path.Combine(RuntimesRoot, DownloadsFolder, Guid.NewGuid().ToString("N")));
            var archive = await downloader.DownloadVersionToAsync(version, channel, downloads, cancellationToken);

            await _operationLock.WaitAsync(cancellationToken);

            try
            {
                // Off the caller's thread: on a circuit, tens of seconds of extraction froze that tab's rendering, the
                // install overlay's elapsed-seconds counter included
                await Task.Run(() => Extract(archive), CancellationToken.None);
            }
            finally
            {
                _operationLock.Release();
            }

            LogFrameworkInstalled(version);
            return ApiResult.CreateSuccess(localizer[LK.Success.InstallationCompleted]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogFrameworkInstallError(ex, version);
            return ApiResult.CreateFailure(localizer[LK.Error.OperationFailed]);
        }
        finally
        {
            // Extracted or not, the archive only takes disk space: the next install downloads it again, its hash checked
            DeleteDownloads(downloads);
        }
    }

    /// <summary>
    /// Deletes an ASP.NET Core version's folders, unless the interface runs on it or it is the configured channel's only
    /// installed release.
    /// </summary>
    public async Task<ApiResult> UninstallFrameworkAsync(string version, CancellationToken cancellationToken = default)
    {
        if (String.IsNullOrEmpty(version))
        {
            LogUninstallFailedVersionRequired();
            return ApiResult.CreateFailure(localizer[LK.Validation.VersionRequired]);
        }

        if (!IsValidVersionFormat(version))
        {
            return ApiResult.CreateFailure(localizer[LK.Validation.InvalidVersionFormat]);
        }

        await _operationLock.WaitAsync(cancellationToken);

        try
        {
            // The interface runs on it until the package restarts, even beside a newer patch: the framework files it has not
            // loaded yet would be gone
            if (String.Equals(version, Environment.Version.ToString(), StringComparison.Ordinal))
            {
                LogRunningRuntimeUninstallRefused(version);
                return ApiResult.CreateFailure(localizer[LK.Error.RuntimeKeptOnPurpose, version]);
            }

            if (IsLastReleaseOfChannel(version))
            {
                LogLastReleaseUninstallRefused(version, ConfiguredChannel);
                return ApiResult.CreateFailure(localizer[LK.Error.RuntimeKeptOnPurpose, version]);
            }

            DeleteVersionFolders(version);

            LogFrameworkUninstalled(version);
            return ApiResult.CreateSuccess(localizer[LK.Success.UninstallationCompleted]);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogFrameworkUninstallError(ex, version);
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
                LogDeletingDirectory(path);
                Directory.Delete(path, true);
            }
            else
            {
                LogDirectoryNotFoundSkippingDeletion(path);
            }
        }
    }

    /// <summary>
    /// Whether a stable ASP.NET Core release of <paramref name="channel"/> (e.g. "8.0") other than
    /// <paramref name="version"/> is installed: without one, the channel's sites have nothing left to start on once
    /// <paramref name="version"/> goes.
    /// </summary>
    public bool HasOtherReleaseOfChannel(string version, string channel)
        => StableReleasesOf(channel).Any(release => !String.Equals(release, version, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether the version is the only installed stable release of the configured channel, which the package itself runs
    /// on. A runtimes folder that cannot be read throws, so the uninstall fails closed.
    /// </summary>
    private bool IsLastReleaseOfChannel(string version)
    {
        var releasesInChannel = StableReleasesOf(ConfiguredChannel);

        return releasesInChannel.Count <= 1 && releasesInChannel.Contains(version, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The installed stable ASP.NET Core releases of a channel. A prerelease does not count: 10.0.0-rc.2 sorts below the
    /// 10.0.0 an application references, so it cannot run it.
    /// </summary>
    private List<string> StableReleasesOf(string channel)
        => [.. ListFrameworks().Where(f => f.Type == DotNetFrameworkTypes.AspNetCore && f.Version.StartsWith($"{channel}.", StringComparison.OrdinalIgnoreCase)
                                           && !f.Version.Contains(PrereleaseSeparator))
                               .Select(f => f.Version)
                               .Distinct(StringComparer.OrdinalIgnoreCase)];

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
            LogArchiveExtracted(archive, targetDirectory);
        }
        catch (InvalidDataException exception)
        {
            LogArchiveExtractionCorrupted(exception, archive);
            throw;
        }
        catch (UnauthorizedAccessException exception)
        {
            LogArchiveExtractionPermissionDenied(exception, targetDirectory);
            throw;
        }
        catch (IOException exception)
        {
            LogArchiveExtractionIoError(exception, archive);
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

    /// <summary>
    /// Removes what an install stopped mid-download left: its folder is deleted only when the install ends, which an
    /// application stopping on the way never reaches. A recent entry may belong to an install still downloading.
    /// </summary>
    private void DeleteStaleDownloads(string downloads)
    {
        if (!Directory.Exists(downloads))
        {
            return;
        }

        var staleBefore = DateTime.UtcNow - StaleDownloadAge;

        foreach (var entry in new DirectoryInfo(downloads).EnumerateFileSystemInfos().Where(entry => entry.LastWriteTimeUtc < staleBefore))
        {
            try
            {
                if (entry is DirectoryInfo folder)
                {
                    folder.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                LogArchiveDeletionFailed(exception, entry.FullName);
            }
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
            LogArchiveDeletionFailed(exception, downloads);
        }
    }

    private string CreateDirectory(string path)
    {
        LogEnsuringDirectoryExists(path);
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

    private static bool CanRollForward(ReleaseVersion requested, ReleaseVersion installed, RollForwardPolicy policy)
    {
        var precedence = installed.ComparePrecedenceTo(requested);

        return policy switch
        {
            RollForwardPolicy.Disable => precedence == 0,
            RollForwardPolicy.LatestPatch => precedence >= 0 && installed.Major == requested.Major && installed.Minor == requested.Minor,
            RollForwardPolicy.Major or RollForwardPolicy.LatestMajor => precedence >= 0,
            _ => precedence >= 0 && installed.Major == requested.Major
        };
    }

    /// <summary>
    /// The values of a runtimeconfig's <c>rollForward</c>, named as .NET's host reads them; <c>Minor</c> when absent.
    /// </summary>
    private enum RollForwardPolicy
    {
        Minor,
        LatestPatch,
        LatestMinor,
        Major,
        LatestMajor,
        Disable
    }

    #region Logging

    /// <summary>
    /// Logs directory existence check.
    /// </summary>
    [LoggerMessage(EventId = 1200003, Level = LogLevel.Debug, Message = "Ensuring directory exists: {DirectoryPath}")]
    private partial void LogEnsuringDirectoryExists(string directoryPath);

    /// <summary>
    /// Logs directory deletion.
    /// </summary>
    [LoggerMessage(EventId = 1200004, Level = LogLevel.Information, Message = "Deleting directory: {DirectoryPath}")]
    private partial void LogDeletingDirectory(string directoryPath);

    /// <summary>
    /// Logs skipped directory deletion (directory does not exist).
    /// </summary>
    [LoggerMessage(EventId = 1200005, Level = LogLevel.Debug, Message = "Directory does not exist, skipping deletion: {DirectoryPath}")]
    private partial void LogDirectoryNotFoundSkippingDeletion(string directoryPath);

    /// <summary>
    /// Logs a failed install attempt due to missing version parameter.
    /// </summary>
    [LoggerMessage(EventId = 1400001, Level = LogLevel.Warning, Message = "Install failed - Version is required")]
    private partial void LogInstallFailedVersionRequired();

    /// <summary>
    /// Logs successful ASP.NET Core installation.
    /// </summary>
    [LoggerMessage(EventId = 1400002, Level = LogLevel.Information, Message = "ASP.NET Core {Version} installed successfully")]
    private partial void LogFrameworkInstalled(string version);

    /// <summary>
    /// Logs an error during ASP.NET Core installation.
    /// </summary>
    [LoggerMessage(EventId = 1400003, Level = LogLevel.Error, Message = "Error while installing ASP.NET Core {Version}")]
    private partial void LogFrameworkInstallError(Exception ex, string version);

    /// <summary>
    /// Logs a failed uninstall attempt due to missing version parameter.
    /// </summary>
    [LoggerMessage(EventId = 1400004, Level = LogLevel.Warning, Message = "Uninstall failed - Version is required")]
    private partial void LogUninstallFailedVersionRequired();

    /// <summary>
    /// Logs successful ASP.NET Core uninstallation.
    /// </summary>
    [LoggerMessage(EventId = 1400005, Level = LogLevel.Information, Message = "ASP.NET Core {Version} uninstalled successfully")]
    private partial void LogFrameworkUninstalled(string version);

    /// <summary>
    /// Logs an uninstall refused because the version is its channel's only installed release.
    /// </summary>
    [LoggerMessage(EventId = 1400006, Level = LogLevel.Warning, Message = "Cannot uninstall ASP.NET Core {Version}: it is the only installed release of channel {Channel}")]
    private partial void LogLastReleaseUninstallRefused(string version, string channel);

    /// <summary>
    /// Logs an uninstall refused because the interface itself runs on that version.
    /// </summary>
    [LoggerMessage(EventId = 1400009, Level = LogLevel.Warning, Message = "Cannot uninstall ASP.NET Core {Version}: the interface runs on it until the package restarts")]
    private partial void LogRunningRuntimeUninstallRefused(string version);

    /// <summary>
    /// Logs an error during ASP.NET Core uninstallation.
    /// </summary>
    [LoggerMessage(EventId = 1400007, Level = LogLevel.Error, Message = "Error while uninstalling ASP.NET Core {Version}")]
    private partial void LogFrameworkUninstallError(Exception ex, string version);

    /// <summary>
    /// Logs a downloaded runtime archive left on disk because it could not be deleted after the installation.
    /// </summary>
    [LoggerMessage(EventId = 1400008, Level = LogLevel.Warning, Message = "Could not delete the runtime archive's folder {Folder}")]
    private partial void LogArchiveDeletionFailed(Exception exception, string folder);

    /// <summary>
    /// Logs failure to retrieve installed .NET versions.
    /// </summary>
    [LoggerMessage(EventId = 1500001, Level = LogLevel.Error, Message = "Failed to retrieve installed .NET versions")]
    private partial void LogFailedToGetInstalledVersions(Exception ex);

    /// <summary>
    /// Logs querying available .NET channels.
    /// </summary>
    [LoggerMessage(EventId = 1500004, Level = LogLevel.Debug, Message = "Querying available .NET channels")]
    private partial void LogQueryingChannels();

    /// <summary>
    /// Logs failure to retrieve available .NET channels.
    /// </summary>
    [LoggerMessage(EventId = 1500005, Level = LogLevel.Error, Message = "Failed to retrieve available .NET channels")]
    private partial void LogFailedToGetChannels(Exception ex);

    /// <summary>
    /// Logs querying releases for a specific .NET channel.
    /// </summary>
    [LoggerMessage(EventId = 1500006, Level = LogLevel.Debug, Message = "Querying releases for channel {Channel}")]
    private partial void LogQueryingReleases(string channel);

    /// <summary>
    /// Logs failure to retrieve releases for a specific .NET channel.
    /// </summary>
    [LoggerMessage(EventId = 1500007, Level = LogLevel.Error, Message = "Failed to retrieve releases for channel {Channel}")]
    private partial void LogFailedToGetReleases(Exception ex, string channel);

    /// <summary>
    /// Logs successful archive extraction.
    /// </summary>
    [LoggerMessage(EventId = 2100003, Level = LogLevel.Debug, Message = "Successfully extracted archive: {InputFile} to {TargetDirectory}")]
    private partial void LogArchiveExtracted(string inputFile, string targetDirectory);

    /// <summary>
    /// Logs archive extraction failure due to corruption or invalid format.
    /// </summary>
    [LoggerMessage(EventId = 2100004, Level = LogLevel.Error, Message = "Failed to extract archive. The file may be corrupted or not in valid tar.gz format: {InputFile}")]
    private partial void LogArchiveExtractionCorrupted(Exception ex, string inputFile);

    /// <summary>
    /// Logs archive extraction failure due to permission denial.
    /// </summary>
    [LoggerMessage(EventId = 2100005, Level = LogLevel.Error, Message = "Permission denied when extracting archive to target directory: {TargetDirectory}")]
    private partial void LogArchiveExtractionPermissionDenied(Exception ex, string targetDirectory);

    /// <summary>
    /// Logs archive extraction failure due to I/O error.
    /// </summary>
    [LoggerMessage(EventId = 2100006, Level = LogLevel.Error, Message = "I/O error occurred while extracting archive: {InputFile}")]
    private partial void LogArchiveExtractionIoError(Exception ex, string inputFile);

    #endregion
}

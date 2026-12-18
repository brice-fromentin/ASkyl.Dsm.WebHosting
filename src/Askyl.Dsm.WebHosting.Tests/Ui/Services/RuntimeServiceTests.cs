using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.Runtime;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

/// <summary>
/// Runs on a temporary tree shaped like the package's, <c>app/</c> beside <c>runtimes/</c>, with real archives; only
/// Microsoft's release index and the download, behind <see cref="IDownloaderService"/>, are faked.
/// </summary>
[Trait("Category", "FileSystem")]
[UnsupportedOSPlatform("windows")]
public sealed class RuntimeServiceTests : IDisposable
{
    const string ArchiveName = "aspnetcore-runtime.tar.gz";

    static readonly string AspNetCore = Path.Combine(RuntimeConstants.SharedFrameworksFolder, RuntimeConstants.AspNetCoreFrameworkName);
    static readonly string NetCore = Path.Combine(RuntimeConstants.SharedFrameworksFolder, RuntimeConstants.NetCoreFrameworkName);

    readonly string _work = Directory.CreateTempSubdirectory("adwh-runtimes-").FullName;
    readonly Mock<IDownloaderService> _downloader = new();
    readonly Mock<ILocalizer> _localizer = new();

    public RuntimeServiceTests()
    {
        _localizer.Setup(l => l[LK.Validation.VersionRequired]).Returns("Version is required");
        _localizer.Setup(l => l[LK.Validation.InvalidVersionFormat]).Returns("Invalid version format");
        _localizer.Setup(l => l[LK.Error.OperationFailed]).Returns("Operation failed");
        _localizer.Setup(l => l[LK.Error.DotnetReleaseServiceUnreachable]).Returns("Release service unreachable");
        _localizer.Setup(l => l[LK.Success.InstallationCompleted]).Returns("Installation completed");
        _localizer.Setup(l => l[LK.Success.UninstallationCompleted]).Returns("Uninstallation completed");
    }

    string Runtimes => Path.Combine(_work, "runtimes");

    string Downloads => Path.Combine(Runtimes, InfrastructureConstants.Downloads);

    public void Dispose() => Directory.Delete(_work, recursive: true);

    RuntimeService CreateService(string? channel = "8.0")
        => new(Mock.Of<ILogger<RuntimeService>>(), _localizer.Object, new ConfigurationBuilder().AddInMemoryCollection([new(ApplicationConstants.ChannelVersionKey, channel)]).Build(), _downloader.Object)
        {
            ApplicationDirectory = Path.Combine(_work, "app")
        };

    #region GetInstalledVersionsAsync

    [Fact]
    public async Task GetInstalledVersionsAsync_ListsTheVersionFoldersBesideTheApplication()
    {
        // Out of order on purpose: the listing sorts, runtime first, each framework by version as text
        CreateVersions(AspNetCore, "9.0.5", "10.0.1", "10.0.0-rc.2.25502.107");
        CreateVersions(NetCore, "9.0.5", "8.0.11", "10.0.1");

        var result = await CreateService().GetInstalledVersionsAsync();

        Assert.True(result.Success);
        Assert.Equal(
            [
                $"{DotNetFrameworkTypes.Runtime} 10.0.1",
                $"{DotNetFrameworkTypes.Runtime} 8.0.11",
                $"{DotNetFrameworkTypes.Runtime} 9.0.5",
                $"{DotNetFrameworkTypes.AspNetCore} 10.0.0-rc.2.25502.107",
                $"{DotNetFrameworkTypes.AspNetCore} 10.0.1",
                $"{DotNetFrameworkTypes.AspNetCore} 9.0.5"
            ],
            result.Value!.Select(framework => $"{framework.Type} {framework.Version}"));
    }

    [Fact]
    public async Task GetInstalledVersionsAsync_SkipsWhatIsNotAVersionFolder()
    {
        // A macOS AppleDouble file was seen beside the NAS's runtimes; the host lists no folder that is not a version either
        var aspNetCore = CreateVersions(AspNetCore, "10.0.1", "10.0", "staging");
        File.WriteAllText(Path.Combine(aspNetCore, "._10.0.1"), String.Empty);

        var result = await CreateService().GetInstalledVersionsAsync();

        Assert.Equal(["10.0.1"], result.Value!.Select(framework => framework.Version));
    }

    [Fact]
    public async Task GetInstalledVersionsAsync_WithoutARuntimesFolder_ListsNone()
    {
        var result = await CreateService().GetInstalledVersionsAsync();

        Assert.True(result.Success);
        Assert.Empty(result.Value!);
    }

    [Fact]
    public async Task GetInstalledVersionsAsync_WithOneFrameworkFolderMissing_ListsTheOther()
    {
        CreateVersions(NetCore, "10.0.1");

        var result = await CreateService().GetInstalledVersionsAsync();

        Assert.Equal([$"{DotNetFrameworkTypes.Runtime} 10.0.1"], result.Value!.Select(framework => $"{framework.Type} {framework.Version}"));
    }

    [Fact]
    public async Task GetInstalledVersionsAsync_AnUnreadableFolder_SaysOperationFailed()
    {
        CreateVersions(NetCore, "8.0.5");

        await WithModeAsync(Path.Combine(Runtimes, NetCore), UnixFileMode.None, async () =>
        {
            var result = await CreateService().GetInstalledVersionsAsync();

            Assert.False(result.Success);
            Assert.Equal("Operation failed", result.Message);
        });
    }

    #endregion

    #region IsChannelInstalled

    [Fact]
    public void IsChannelInstalled_OnlyForAnAspNetCoreReleaseOfTheChannel()
    {
        CreateVersions(AspNetCore, "8.0.5");
        CreateVersions(NetCore, "9.0.1");

        var service = CreateService();

        Assert.True(service.IsChannelInstalled("8.0"));
        Assert.False(service.IsChannelInstalled("9.0"));
        Assert.False(service.IsChannelInstalled("8.1"));
    }

    #endregion

    #region IsValidVersionFormat

    // Previews and release candidates are listed in the releases dialog and must install and uninstall
    [Theory]
    [InlineData("8.0")]
    [InlineData("8.0.5")]
    [InlineData("11.0.0-preview.7.26381.103")]
    [InlineData("11.0.0-rc.2.26504.105")]
    public void IsValidVersionFormat_AVersion_ReturnsTrue(string version)
    {
        Assert.True(RuntimeService.IsValidVersionFormat(version));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("invalid")]
    [InlineData("8.0.rc1")]
    public void IsValidVersionFormat_NotAVersion_ReturnsFalse(string version)
    {
        Assert.False(RuntimeService.IsValidVersionFormat(version));
    }

    [Fact]
    public void IsValidVersionFormat_Null_ReturnsFalse()
    {
        Assert.False(RuntimeService.IsValidVersionFormat(null!));
    }

    // The check guards the three recursive deletes on uninstall: whatever the prerelease suffix allows, no input
    // may carry a separator, a dot-only segment, whitespace or a trailing newline into those paths
    [Theory]
    [InlineData("..")]
    [InlineData("../../etc")]
    [InlineData("10.0/../..")]
    [InlineData("10.0.0-preview/../../etc")]
    [InlineData("10.0.0-..")]
    [InlineData("10.0.0-preview..1")]
    [InlineData("10.0.0-.preview")]
    [InlineData("10.0.0-preview.")]
    [InlineData("10.0.0-")]
    [InlineData("10.0.0-pre view")]
    [InlineData("10.0.0-rc;rm")]
    [InlineData("10.0 ")]
    [InlineData("10.0\n")]
    [InlineData("10.0.0-rc.1\n")]
    [InlineData("10.0\n.1")]
    public void IsValidVersionFormat_PathOrShellLikeInput_ReturnsFalse(string version)
    {
        Assert.False(RuntimeService.IsValidVersionFormat(version));
    }

    #endregion

    #region GetChannelsAsync

    [Fact]
    public async Task GetChannelsAsync_ReturnsChannels()
    {
        _downloader.Setup(d => d.GetAspNetCoreChannelsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new("8.0.5", "8.0", null, false, true, AspNetCoreReleaseType.LTS),
                new("9.0.0", "9.0", null, false, false, AspNetCoreReleaseType.STS)
            ]);

        var result = await CreateService().GetChannelsAsync();

        Assert.True(result.Success);
        Assert.Equal(["8.0", "9.0"], result.Value!.Select(channel => channel.ProductVersion));
    }

    [Fact]
    public async Task GetChannelsAsync_WhenTheReleaseServiceIsUnreachable_SaysSoRatherThanOperationFailed()
    {
        // A refused outbound connection (seen in a deployment log) is worth a retry, not a generic "the operation failed".
        _downloader.Setup(d => d.GetAspNetCoreChannelsAsync(It.IsAny<CancellationToken>()))
                   .ThrowsAsync(new HttpRequestException("Resource temporarily unavailable", new SocketException(11)));

        var result = await CreateService().GetChannelsAsync();

        Assert.False(result.Success);
        Assert.Equal("Release service unreachable", result.Message);
    }

    [Fact]
    public async Task GetChannelsAsync_WhenSomethingElseFails_StillSaysOperationFailed()
    {
        // Only an HttpRequestException names connectivity: any other failure stays a generic one.
        _downloader.Setup(d => d.GetAspNetCoreChannelsAsync(It.IsAny<CancellationToken>()))
                   .ThrowsAsync(new InvalidOperationException("no products returned"));

        var result = await CreateService().GetChannelsAsync();

        Assert.False(result.Success);
        Assert.Equal("Operation failed", result.Message);
    }

    #endregion

    #region GetReleasesWithStatusAsync

    [Fact]
    public async Task GetReleasesWithStatusAsync_ReturnsReleasesWithStatus()
    {
        _downloader.Setup(d => d.GetAspNetCoreReleasesAsync("8.0", It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new("8.0.5", "8.0", null, false, true, AspNetCoreReleaseType.LTS),
                new("8.0.3", "8.0", null, false, true, AspNetCoreReleaseType.LTS)
            ]);
        // 8.0.3 only as the .NET runtime: an ASP.NET Core release is installed through its own folder alone
        CreateVersions(AspNetCore, "8.0.5");
        CreateVersions(NetCore, "8.0.3");

        var result = await CreateService().GetReleasesWithStatusAsync("8.0");

        Assert.True(result.Success);
        Assert.Equal(2, result.Value!.Count);
        Assert.True(result.Value[0].IsInstalled);
        Assert.False(result.Value[1].IsInstalled);
    }

    [Fact]
    public async Task GetReleasesWithStatusAsync_ReturnsFailure_WhenExceptionThrown()
    {
        _downloader.Setup(d => d.GetAspNetCoreReleasesAsync("8.0", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Network error"));

        var result = await CreateService().GetReleasesWithStatusAsync("8.0");

        Assert.False(result.Success);
        Assert.Equal("Operation failed", result.Message);
    }

    [Fact]
    public async Task GetReleasesWithStatusAsync_WhenTheReleaseServiceIsUnreachable_SaysSoRatherThanOperationFailed()
    {
        _downloader.Setup(d => d.GetAspNetCoreReleasesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                   .ThrowsAsync(new HttpRequestException("Resource temporarily unavailable", new SocketException(11)));

        var result = await CreateService().GetReleasesWithStatusAsync("9.0");

        Assert.False(result.Success);
        Assert.Equal("Release service unreachable", result.Message);
    }

    #endregion

    #region InstallFrameworkAsync

    [Fact]
    public async Task InstallFrameworkAsync_ReturnsFailure_WhenVersionEmpty()
    {
        var result = await CreateService().InstallFrameworkAsync(String.Empty, "8.0");

        Assert.False(result.Success);
        Assert.Equal("Version is required", result.Message);
    }

    [Fact]
    public async Task InstallFrameworkAsync_ReturnsFailure_WhenVersionNull()
    {
        var result = await CreateService().InstallFrameworkAsync(null!, "8.0");

        Assert.False(result.Success);
        Assert.Equal("Version is required", result.Message);
    }

    [Fact]
    public async Task InstallFrameworkAsync_ReturnsFailure_WhenInvalidVersionFormat()
    {
        // Install must check the version format as uninstall does, not fail later with a generic "operation failed".
        var result = await CreateService().InstallFrameworkAsync("invalid", "8.0");

        Assert.False(result.Success);
        Assert.Equal("Invalid version format", result.Message);

        // Refusing before any work is what makes the message worth having: the download is not attempted.
        _downloader.Verify(
            d => d.DownloadVersionToAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task InstallFrameworkAsync_ExtractsTheArchiveIntoTheRuntimesFolder_ThenDeletesIt()
    {
        DownloadsArchive(path => WriteArchive(path, "host/fxr/8.0.5/", "shared/Microsoft.AspNetCore.App/8.0.5/marker.txt"));

        var result = await CreateService().InstallFrameworkAsync("8.0.5", "8.0");

        Assert.True(result.Success);
        Assert.Equal("Installation completed", result.Message);
        Assert.Equal("8.0.5", result.Version);
        Assert.True(Directory.Exists(Path.Combine(Runtimes, RuntimeConstants.HostFxrFolder, "8.0.5")));
        Assert.Equal("content", File.ReadAllText(Path.Combine(Runtimes, AspNetCore, "8.0.5", "marker.txt")));
        _downloader.Verify(d => d.DownloadVersionToAsync("8.0.5", "8.0", Downloads, It.IsAny<CancellationToken>()), Times.Once);

        // Extracted, the archive is only disk space on the NAS
        Assert.False(File.Exists(Path.Combine(Downloads, ArchiveName)));
    }

    [Fact]
    public async Task InstallFrameworkAsync_DeletesTheArchive_WhenExtractionFails()
    {
        DownloadsArchive(path => File.WriteAllText(path, "not a tar.gz"));

        var result = await CreateService().InstallFrameworkAsync("8.0.5", "8.0");

        // Kept, it would only take space: the next install downloads it again, its hash checked
        Assert.False(result.Success);
        Assert.Equal("Operation failed", result.Message);
        Assert.False(File.Exists(Path.Combine(Downloads, ArchiveName)));
    }

    [Fact]
    public async Task InstallFrameworkAsync_ReturnsFailure_WhenDownloadThrows()
    {
        _downloader.Setup(d => d.DownloadVersionToAsync("8.0.5", "8.0", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Network error"));

        var result = await CreateService().InstallFrameworkAsync("8.0.5", "8.0");

        Assert.False(result.Success);
        Assert.Equal("Operation failed", result.Message);
    }

    [Fact]
    public async Task InstallFrameworkAsync_AnEntryEscapingTheRuntimesFolder_IsRefused()
    {
        DownloadsArchive(path => WriteArchive(path, "../escaped.txt"));

        var result = await CreateService().InstallFrameworkAsync("8.0.5", "8.0");

        Assert.False(result.Success);
        Assert.False(File.Exists(Path.Combine(_work, "escaped.txt")));
    }

    [Fact]
    public async Task InstallFrameworkAsync_AnEntryIntoASiblingFolder_IsRefused()
    {
        // A folder whose name starts with the target's, where a prefix check without a separator lets an entry in; its
        // folder listed first, as a real archive lists it: a missing parent would fail the write and hide the hole
        DownloadsArchive(path => WriteArchive(path, "../runtimes-sibling/", "../runtimes-sibling/evil.txt"));

        var result = await CreateService().InstallFrameworkAsync("8.0.5", "8.0");

        Assert.False(result.Success);
        Assert.False(File.Exists(Path.Combine(_work, "runtimes-sibling", "evil.txt")));
    }

    #endregion

    #region UninstallFrameworkAsync

    [Fact]
    public async Task UninstallFrameworkAsync_ReturnsFailure_WhenVersionEmpty()
    {
        var result = await CreateService().UninstallFrameworkAsync(String.Empty);

        Assert.False(result.Success);
        Assert.Equal("Version is required", result.Message);
    }

    [Fact]
    public async Task UninstallFrameworkAsync_ReturnsFailure_WhenInvalidVersionFormat()
    {
        var result = await CreateService().UninstallFrameworkAsync("invalid");

        Assert.False(result.Success);
        Assert.Equal("Invalid version format", result.Message);
    }

    [Fact]
    public async Task UninstallFrameworkAsync_DeletesTheVersionsThreeFolders()
    {
        Install("8.0.3", "8.0.5");

        var result = await CreateService().UninstallFrameworkAsync("8.0.3");

        Assert.True(result.Success);
        Assert.Equal("Uninstallation completed", result.Message);
        Assert.Equal("8.0.3", result.Version);
        Assert.Equal([false, false, false], VersionFolders("8.0.3").Select(Directory.Exists));
        Assert.Equal([true, true, true], VersionFolders("8.0.5").Select(Directory.Exists));
    }

    [Fact]
    public async Task UninstallFrameworkAsync_SkipsAFolderThatIsMissing()
    {
        Install("8.0.3", "8.0.5");
        Directory.Delete(Path.Combine(Runtimes, RuntimeConstants.HostFxrFolder, "8.0.3"));

        var result = await CreateService().UninstallFrameworkAsync("8.0.3");

        Assert.True(result.Success);
        Assert.Equal([false, false, false], VersionFolders("8.0.3").Select(Directory.Exists));
    }

    [Fact]
    public async Task UninstallFrameworkAsync_ReturnsFailure_WhenLastReleaseInChannel()
    {
        Install("8.0.5");

        var result = await CreateService().UninstallFrameworkAsync("8.0.5");

        Assert.False(result.Success);
        Assert.Equal("Operation failed", result.Message);
        Assert.Equal([true, true, true], VersionFolders("8.0.5").Select(Directory.Exists));
    }

    [Fact]
    public async Task UninstallFrameworkAsync_ReturnsFailure_WhenTheInstalledReleasesCannotBeListed()
    {
        // An unreadable runtimes folder, where the release may well be the channel's last
        Install("8.0.5");

        await WithModeAsync(Path.Combine(Runtimes, NetCore), UnixFileMode.None, async () =>
        {
            var result = await CreateService().UninstallFrameworkAsync("8.0.5");

            Assert.False(result.Success);
            Assert.True(Directory.Exists(Path.Combine(Runtimes, RuntimeConstants.HostFxrFolder, "8.0.5")));
            Assert.True(Directory.Exists(Path.Combine(Runtimes, AspNetCore, "8.0.5")));
        });
    }

    [Fact]
    public async Task UninstallFrameworkAsync_WithoutAConfiguredChannel_DeletesNothing()
    {
        Install("8.0.3", "8.0.5");

        var result = await CreateService(channel: null).UninstallFrameworkAsync("8.0.3");

        Assert.False(result.Success);
        Assert.Equal("Operation failed", result.Message);
        Assert.Equal([true, true, true], VersionFolders("8.0.3").Select(Directory.Exists));
    }

    [Fact]
    public async Task UninstallFrameworkAsync_ReturnsFailure_WhenAFolderCannotBeDeleted()
    {
        Install("8.0.3", "8.0.5");

        await WithModeAsync(Path.Combine(Runtimes, RuntimeConstants.HostFxrFolder), UnixFileMode.UserRead | UnixFileMode.UserExecute, async () =>
        {
            var result = await CreateService().UninstallFrameworkAsync("8.0.3");

            Assert.False(result.Success);
            Assert.Equal("Operation failed", result.Message);
        });
    }

    // Behind IsValidVersionFormat, the deletes refuse a version that is a path
    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("../8.0.3")]
    public void DeleteVersionFolders_AVersionThatIsAPath_DeletesNothing(string version)
    {
        Install("8.0.3");

        Assert.Throws<ArgumentException>(() => CreateService().DeleteVersionFolders(version));

        Assert.Equal([true, true, true], VersionFolders("8.0.3").Select(Directory.Exists));
    }

    [Fact]
    public void DeleteVersionFolders_ARootedVersion_DeletesNothing()
    {
        // Combined with a rooted path, a parent folder is dropped: the delete would land wherever it names
        var outside = Directory.CreateDirectory(Path.Combine(_work, "outside")).FullName;

        Assert.Throws<ArgumentException>(() => CreateService().DeleteVersionFolders(outside));

        Assert.True(Directory.Exists(outside));
    }

    #endregion

    #region Helpers

    string CreateVersions(string framework, params string[] versions)
    {
        var frameworkPath = Path.Combine(Runtimes, framework);

        foreach (var version in versions)
        {
            Directory.CreateDirectory(Path.Combine(frameworkPath, version));
        }

        return frameworkPath;
    }

    /// <summary>
    /// The three folders an installed ASP.NET Core version occupies.
    /// </summary>
    string[] VersionFolders(string version)
        => [Path.Combine(Runtimes, RuntimeConstants.HostFxrFolder, version), Path.Combine(Runtimes, AspNetCore, version), Path.Combine(Runtimes, NetCore, version)];

    void Install(params string[] versions)
    {
        foreach (var folder in versions.SelectMany(VersionFolders))
        {
            Directory.CreateDirectory(folder);
        }
    }

    /// <summary>
    /// The fake download writes the archive into the folder it is given, as the release library does.
    /// </summary>
    void DownloadsArchive(Action<string> write)
        => _downloader.Setup(d => d.DownloadVersionToAsync("8.0.5", "8.0", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                      .ReturnsAsync((string _, string? _, string directory, CancellationToken _) =>
                      {
                          var archive = Path.Combine(directory, ArchiveName);
                          write(archive);
                          return archive;
                      });

    static void WriteArchive(string path, params string[] entries)
    {
        using var stream = File.Create(path);
        using var gzip = new GZipStream(stream, CompressionLevel.Fastest);
        using var tar = new TarWriter(gzip);

        foreach (var entry in entries)
        {
            tar.WriteEntry(entry.EndsWith('/')
                ? new PaxTarEntry(TarEntryType.Directory, entry)
                : new PaxTarEntry(TarEntryType.RegularFile, entry) { DataStream = new MemoryStream("content"u8.ToArray()) });
        }
    }

    /// <summary>
    /// Runs <paramref name="test"/> with <paramref name="folder"/> set to <paramref name="mode"/>, restored afterwards.
    /// </summary>
    static async Task WithModeAsync(string folder, UnixFileMode mode, Func<Task> test)
    {
        File.SetUnixFileMode(folder, mode);

        try
        {
            // Root writes there anyway: the test would prove nothing
            Assert.Throws<UnauthorizedAccessException>(() => Directory.CreateDirectory(Path.Combine(folder, "probe")));
            await test();
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    #endregion
}

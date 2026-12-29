using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Askyl.Dsm.WebHosting.Tests.Tools.Runtime;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Constants.Runtime;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Ui.Data.Results;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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
    #region Constants

    const string ArchiveName = "aspnetcore-runtime.tar.gz";

    static readonly string AspNetCore = Path.Combine(RuntimeService.SharedFrameworksFolder, RuntimeService.AspNetCoreFrameworkName);
    static readonly string NetCore = Path.Combine(RuntimeService.SharedFrameworksFolder, RuntimeService.NetCoreFrameworkName);

    #endregion

    readonly string _work = Directory.CreateTempSubdirectory("adwh-runtimes-").FullName;
    readonly Mock<IDownloaderService> _downloader = new();
    readonly Localizer _localizer = new();

    string Runtimes => Path.Combine(_work, "runtimes");

    string Downloads => Path.Combine(Runtimes, RuntimeService.DownloadsFolder);

    public void Dispose() => Directory.Delete(_work, recursive: true);

    RuntimeService CreateService(string? channel = "8.0", ILogger<RuntimeService>? logger = null)
        => new(logger ?? NullLogger<RuntimeService>.Instance, _localizer, new ConfigurationBuilder().AddInMemoryCollection([new(ApplicationConstants.ChannelVersionKey, channel)]).Build(), _downloader.Object)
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
            Assert.Equal(_localizer[LK.Error.OperationFailed], result.Message);
        });
    }

    #endregion

    #region CanRun

    [Fact]
    public void CanRun_OnlyOnAnInstalledAspNetCoreRelease()
    {
        // The roll-forward rule itself is covered through AssemblyRuntimeDetectorTests, on runtimeconfig files
        CreateVersions(AspNetCore, "8.0.5");
        CreateVersions(NetCore, "9.0.1");

        var service = CreateService();

        Assert.True(service.CanRun("8.0", null));
        Assert.False(service.CanRun("9.0", null));
        Assert.False(service.CanRun("9.0.0", "Major"));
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
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("invalid")]
    [InlineData("8.0.rc1")]
    public void IsValidVersionFormat_NotAVersion_ReturnsFalse(string? version)
    {
        Assert.False(RuntimeService.IsValidVersionFormat(version!));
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
        Assert.Equal(_localizer[LK.Error.DotnetReleaseServiceUnreachable], result.Message);
    }

    [Fact]
    public async Task GetChannelsAsync_WhenSomethingElseFails_StillSaysOperationFailed()
    {
        // Only an HttpRequestException names connectivity: any other failure stays a generic one.
        _downloader.Setup(d => d.GetAspNetCoreChannelsAsync(It.IsAny<CancellationToken>()))
                   .ThrowsAsync(new InvalidOperationException("no products returned"));

        var result = await CreateService().GetChannelsAsync();

        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.OperationFailed], result.Message);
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
        Assert.Equal(_localizer[LK.Error.OperationFailed], result.Message);
    }

    [Fact]
    public async Task GetReleasesWithStatusAsync_WhenTheReleaseServiceIsUnreachable_SaysSoRatherThanOperationFailed()
    {
        _downloader.Setup(d => d.GetAspNetCoreReleasesAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                   .ThrowsAsync(new HttpRequestException("Resource temporarily unavailable", new SocketException(11)));

        var result = await CreateService().GetReleasesWithStatusAsync("9.0");

        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.DotnetReleaseServiceUnreachable], result.Message);
    }

    #endregion

    #region InstallFrameworkAsync

    [Theory]
    [InlineData("", LK.Validation.VersionRequired)]
    [InlineData(null, LK.Validation.VersionRequired)]
    // Install must check the version format as uninstall does, not fail later with a generic "operation failed".
    [InlineData("invalid", LK.Validation.InvalidVersionFormat)]
    public async Task InstallFrameworkAsync_RefusesAMissingOrMalformedVersion(string? version, string message)
    {
        var result = await CreateService().InstallFrameworkAsync(version!, "8.0");

        Assert.False(result.Success);
        Assert.Equal(_localizer[message], result.Message);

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
        Assert.Equal(_localizer[LK.Success.InstallationCompleted], result.Message);
        Assert.True(Directory.Exists(Path.Combine(Runtimes, RuntimeService.HostFxrFolder, "8.0.5")));
        Assert.Equal("content", File.ReadAllText(Path.Combine(Runtimes, AspNetCore, "8.0.5", "marker.txt")));
        _downloader.Verify(d => d.DownloadVersionToAsync("8.0.5", "8.0", It.Is<string>(folder => Path.GetDirectoryName(folder) == Downloads), It.IsAny<CancellationToken>()), Times.Once);

        // Extracted, the archive is only disk space on the NAS, and its folder with it
        Assert.Empty(Directory.EnumerateFileSystemEntries(Downloads));
        Assert.False(Directory.Exists(Path.Combine(Runtimes, RuntimeService.ExtractionFolder)));
    }

    [Fact]
    public async Task InstallFrameworkAsync_AnArchiveMatchingItsHash_Installs()
    {
        var archive = ArchiveBytes("shared/Microsoft.AspNetCore.App/8.0.5/marker.txt");
        ServesArchive(archive, Convert.ToHexStringLower(SHA512.HashData(archive)));

        var result = await CreateService().InstallFrameworkAsync("8.0.5", "8.0");

        Assert.True(result.Success);
        Assert.Equal("content", File.ReadAllText(Path.Combine(Runtimes, AspNetCore, "8.0.5", "marker.txt")));
    }

    [Fact]
    public async Task InstallFrameworkAsync_AnArchiveNotMatchingItsHash_IsRefused_AndNothingIsExtracted()
    {
        // Whatever served it, a mirror or a proxy: only the archive Microsoft's release index describes may be extracted
        var archive = ArchiveBytes("shared/Microsoft.AspNetCore.App/8.0.5/marker.txt");
        ServesArchive(archive, Convert.ToHexStringLower(SHA512.HashData([.. archive, 0])));

        var result = await CreateService().InstallFrameworkAsync("8.0.5", "8.0");

        Assert.False(result.Success);
        Assert.False(Directory.Exists(Path.Combine(Runtimes, AspNetCore, "8.0.5")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Downloads));
    }

    [Fact]
    public async Task InstallFrameworkAsync_ExtractsOffTheCallersSynchronizationContext()
    {
        // On a circuit the caller's context is the circuit's: extracting on it, tens of seconds on a NAS, froze that tab's
        // rendering, the install overlay's elapsed-seconds counter included
        DownloadsArchive(path => WriteArchive(path, "shared/Microsoft.AspNetCore.App/8.0.5/marker.txt"));
        var logger = new ContextRecordingLogger();
        var service = CreateService(logger: logger);
        var circuit = new CircuitContext();
        var previous = SynchronizationContext.Current;
        Task<ApiResult> install;
        SynchronizationContext.SetSynchronizationContext(circuit);

        try
        {
            install = service.InstallFrameworkAsync("8.0.5", "8.0");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        Assert.True((await install).Success);

        // 2100003: the archive extracted, logged at the end of the extraction
        Assert.True(logger.Contexts.TryGetValue(2100003, out var extractedOn));
        Assert.NotSame(circuit, extractedOn);
    }

    [Fact]
    public async Task InstallFrameworkAsync_RemovesWhatAnInterruptedInstallLeft_KeepsARecentDownload()
    {
        // An install stopped mid-download, the application with it, never reaches the finally that deletes its folder; a
        // recent folder may belong to an install still downloading
        var stale = Directory.CreateDirectory(Path.Combine(Downloads, "stale")).FullName;
        File.WriteAllText(Path.Combine(stale, ArchiveName), "partial");
        Directory.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-2));
        var recent = Directory.CreateDirectory(Path.Combine(Downloads, "recent")).FullName;
        DownloadsArchive(path => WriteArchive(path, "shared/Microsoft.AspNetCore.App/8.0.5/marker.txt"));

        var result = await CreateService().InstallFrameworkAsync("8.0.5", "8.0");

        Assert.True(result.Success);
        Assert.False(Directory.Exists(stale));
        Assert.True(Directory.Exists(recent));
    }

    [Fact]
    public async Task InstallFrameworkAsync_AnArchiveCutShort_LeavesNoVersionHalfInstalled()
    {
        // The sites and the application read installed versions from the runtimes folder: what the archive held before
        // the cut must not appear there
        DownloadsArchive(path =>
        {
            using (var stream = File.Create(path))
            using (var gzip = new GZipStream(stream, CompressionLevel.Fastest))
            using (var tar = new TarWriter(gzip))
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "shared/Microsoft.AspNetCore.App/8.0.5/first.txt") { DataStream = new MemoryStream("content"u8.ToArray()) });
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "shared/Microsoft.AspNetCore.App/8.0.5/second.bin") { DataStream = new MemoryStream(RandomNumberGenerator.GetBytes(256 * 1024)) });
            }

            using var cut = File.OpenWrite(path);
            cut.SetLength(cut.Length / 2);
        });

        var result = await CreateService().InstallFrameworkAsync("8.0.5", "8.0");

        Assert.False(result.Success);
        Assert.False(Directory.Exists(Path.Combine(Runtimes, AspNetCore, "8.0.5")));
        Assert.False(Directory.Exists(Path.Combine(Runtimes, RuntimeService.ExtractionFolder)));
    }

    [Fact]
    public async Task InstallFrameworkAsync_OverAnInstalledVersion_ReplacesItsFiles()
    {
        // Installing again repairs a version, the dotnet host at the top included, as extracting in place did
        Install("8.0.5");
        File.WriteAllText(Path.Combine(Runtimes, AspNetCore, "8.0.5", "marker.txt"), "stale");
        File.WriteAllText(Path.Combine(Runtimes, "dotnet"), "stale");
        DownloadsArchive(path => WriteArchive(path, "dotnet", "shared/Microsoft.AspNetCore.App/8.0.5/marker.txt"));

        var result = await CreateService().InstallFrameworkAsync("8.0.5", "8.0");

        Assert.True(result.Success);
        Assert.Equal("content", File.ReadAllText(Path.Combine(Runtimes, AspNetCore, "8.0.5", "marker.txt")));
        Assert.Equal("content", File.ReadAllText(Path.Combine(Runtimes, "dotnet")));
    }

    [Fact]
    public async Task InstallFrameworkAsync_TwoAtOnce_DownloadTogether_AndBothInstall()
    {
        // Two tabs installing one version wrote one archive path, and the first to extract deleted the other's archive.
        // Their downloads also overlap: a download holding up the other would let a stalled one hold every install
        var downloading = 0;
        var bothDownloading = new TaskCompletionSource();
        _downloader.Setup(d => d.DownloadVersionToAsync("8.0.5", "8.0", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                   .Returns(async (string _, string? _, string directory, CancellationToken _) =>
                   {
                       if (Interlocked.Increment(ref downloading) == 2)
                       {
                           bothDownloading.SetResult();
                       }

                       await bothDownloading.Task.WaitAsync(TimeSpan.FromSeconds(5));
                       var archive = Path.Combine(directory, ArchiveName);
                       WriteArchive(archive, "shared/Microsoft.AspNetCore.App/8.0.5/marker.txt");
                       return archive;
                   });
        var service = CreateService();

        var results = await Task.WhenAll(service.InstallFrameworkAsync("8.0.5", "8.0"), service.InstallFrameworkAsync("8.0.5", "8.0"));

        Assert.All(results, result => Assert.True(result.Success));
        Assert.Equal("content", File.ReadAllText(Path.Combine(Runtimes, AspNetCore, "8.0.5", "marker.txt")));
    }

    [Fact]
    public async Task InstallFrameworkAsync_ARenameFailing_NeverLeavesTheAspNetCoreFolderIn()
    {
        // Its version folder is what counts as installed, so it is renamed last: a rename failing before it leaves the
        // version not installed rather than half there
        DownloadsArchive(path => WriteArchive(path, "shared/Microsoft.NETCore.App/8.0.5/lib.so", "shared/Microsoft.AspNetCore.App/8.0.5/marker.txt"));
        Directory.CreateDirectory(Path.Combine(Runtimes, NetCore));
        File.WriteAllText(Path.Combine(Runtimes, NetCore, "8.0.5"), "a file where the version folder goes");

        var result = await CreateService().InstallFrameworkAsync("8.0.5", "8.0");

        Assert.False(result.Success);
        Assert.False(Directory.Exists(Path.Combine(Runtimes, AspNetCore, "8.0.5")));
    }

    [Fact]
    public async Task InstallFrameworkAsync_DeletesTheArchive_WhenExtractionFails()
    {
        DownloadsArchive(path => File.WriteAllText(path, "not a tar.gz"));

        var result = await CreateService().InstallFrameworkAsync("8.0.5", "8.0");

        // Kept, it would only take space: the next install downloads it again, its hash checked
        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.OperationFailed], result.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Downloads));
    }

    [Fact]
    public async Task InstallFrameworkAsync_ReturnsFailure_WhenDownloadThrows()
    {
        _downloader.Setup(d => d.DownloadVersionToAsync("8.0.5", "8.0", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Network error"));

        var result = await CreateService().InstallFrameworkAsync("8.0.5", "8.0");

        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.OperationFailed], result.Message);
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

    [Theory]
    [InlineData("", LK.Validation.VersionRequired)]
    [InlineData("invalid", LK.Validation.InvalidVersionFormat)]
    public async Task UninstallFrameworkAsync_RefusesAMissingOrMalformedVersion(string version, string message)
    {
        var result = await CreateService().UninstallFrameworkAsync(version);

        Assert.False(result.Success);
        Assert.Equal(_localizer[message], result.Message);
    }

    [Fact]
    public async Task UninstallFrameworkAsync_DeletesTheVersionsThreeFolders()
    {
        Install("8.0.3", "8.0.5");

        var result = await CreateService().UninstallFrameworkAsync("8.0.3");

        Assert.True(result.Success);
        Assert.Equal(_localizer[LK.Success.UninstallationCompleted], result.Message);
        Assert.Equal([false, false, false], VersionFolders("8.0.3").Select(Directory.Exists));
        Assert.Equal([true, true, true], VersionFolders("8.0.5").Select(Directory.Exists));
    }

    [Fact]
    public async Task UninstallFrameworkAsync_SkipsAFolderThatIsMissing()
    {
        Install("8.0.3", "8.0.5");
        Directory.Delete(Path.Combine(Runtimes, RuntimeService.HostFxrFolder, "8.0.3"));

        var result = await CreateService().UninstallFrameworkAsync("8.0.3");

        Assert.True(result.Success);
        Assert.Equal([false, false, false], VersionFolders("8.0.3").Select(Directory.Exists));
    }

    [Fact]
    public async Task UninstallFrameworkAsync_RefusesTheChannelsLastRelease_SayingItIsKeptOnPurpose()
    {
        // A refusal by design: "the operation failed" made the administrator look for something broken
        Install("8.0.5");

        var result = await CreateService().UninstallFrameworkAsync("8.0.5");

        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.RuntimeKeptOnPurpose, "8.0.5"], result.Message);
        Assert.Equal([true, true, true], VersionFolders("8.0.5").Select(Directory.Exists));
    }

    [Fact]
    public async Task UninstallFrameworkAsync_RefusesTheRuntimeTheInterfaceRunsOn_ThoughANewerPatchIsInstalled()
    {
        // Started before the newer patch arrived, the interface keeps loading framework files from its own until restarted
        var running = Environment.Version;
        var newer = new Version(running.Major, running.Minor, running.Build + 1).ToString();
        Install(running.ToString(), newer);
        var logger = new CapturingLogger<RuntimeService>();

        var result = await CreateService($"{running.Major}.{running.Minor}", logger).UninstallFrameworkAsync(running.ToString());

        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.RuntimeKeptOnPurpose, running.ToString()], result.Message);
        Assert.Contains(1400009, logger.EventIds);
        Assert.Equal([true, true, true], VersionFolders(running.ToString()).Select(Directory.Exists));
    }

    [Fact]
    public async Task UninstallFrameworkAsync_RefusesTheLastStableRelease_ThoughAPrereleaseOfTheChannelRemains()
    {
        // 8.0.0-rc.2 sorts below the 8.0.0 the package references: left alone, the package could not start again
        Install("8.0.5", "8.0.0-rc.2.23502.2");

        var result = await CreateService().UninstallFrameworkAsync("8.0.5");

        Assert.False(result.Success);
        Assert.Equal([true, true, true], VersionFolders("8.0.5").Select(Directory.Exists));
    }

    [Fact]
    public async Task UninstallFrameworkAsync_RemovesAPrerelease_BesideTheLastStableRelease()
    {
        Install("8.0.5", "8.0.0-rc.2.23502.2");

        var result = await CreateService().UninstallFrameworkAsync("8.0.0-rc.2.23502.2");

        Assert.True(result.Success);
        Assert.Equal([false, false, false], VersionFolders("8.0.0-rc.2.23502.2").Select(Directory.Exists));
    }

    [Fact]
    public async Task UninstallFrameworkAsync_ReturnsFailure_WhenTheInstalledReleasesCannotBeListed()
    {
        // An unreadable runtimes folder, where the release may well be the channel's last
        Install("8.0.5");

        await WithModeAsync(Path.Combine(Runtimes, NetCore), UnixFileMode.None, async () =>
        {
            var result = await CreateService().UninstallFrameworkAsync("8.0.5");

            // A failure, not a refusal by design: nothing says the release is the last one
            Assert.False(result.Success);
            Assert.Equal(_localizer[LK.Error.OperationFailed], result.Message);
            Assert.True(Directory.Exists(Path.Combine(Runtimes, RuntimeService.HostFxrFolder, "8.0.5")));
            Assert.True(Directory.Exists(Path.Combine(Runtimes, AspNetCore, "8.0.5")));
        });
    }

    [Fact]
    public async Task UninstallFrameworkAsync_WithoutAConfiguredChannel_DeletesNothing()
    {
        Install("8.0.3", "8.0.5");

        var result = await CreateService(channel: null).UninstallFrameworkAsync("8.0.3");

        Assert.False(result.Success);
        Assert.Equal(_localizer[LK.Error.OperationFailed], result.Message);
        Assert.Equal([true, true, true], VersionFolders("8.0.3").Select(Directory.Exists));
    }

    [Fact]
    public async Task UninstallFrameworkAsync_ReturnsFailure_WhenAFolderCannotBeDeleted()
    {
        Install("8.0.3", "8.0.5");

        await WithModeAsync(Path.Combine(Runtimes, RuntimeService.HostFxrFolder), UnixFileMode.UserRead | UnixFileMode.UserExecute, async () =>
        {
            var result = await CreateService().UninstallFrameworkAsync("8.0.3");

            Assert.False(result.Success);
            Assert.Equal(_localizer[LK.Error.OperationFailed], result.Message);
        });
    }

    [Fact]
    public void HasOtherReleaseOfChannel_CountsOnlyAnotherStableReleaseOfTheSameChannel()
    {
        // A prerelease sorts below the release its sites reference, and another channel's release is no substitute
        Install("9.0.4", "9.0.0-rc.2.24473.5", "8.0.5");
        var service = CreateService();

        Assert.False(service.HasOtherReleaseOfChannel("9.0.4", "9.0"));

        Install("9.0.3");

        Assert.True(service.HasOtherReleaseOfChannel("9.0.4", "9.0"));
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
        => [Path.Combine(Runtimes, RuntimeService.HostFxrFolder, version), Path.Combine(Runtimes, AspNetCore, version), Path.Combine(Runtimes, NetCore, version)];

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

    /// <summary>
    /// A caller's context as a circuit's is one: what is posted to it runs with it current.
    /// </summary>
    sealed class CircuitContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
            => base.Post(_ =>
            {
                var previous = Current;
                SetSynchronizationContext(this);

                try
                {
                    d(state);
                }
                finally
                {
                    SetSynchronizationContext(previous);
                }
            }, null);
    }

    /// <summary>
    /// Records the synchronization context each event is logged on.
    /// </summary>
    sealed class ContextRecordingLogger : ILogger<RuntimeService>
    {
        public Dictionary<int, SynchronizationContext?> Contexts { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Contexts[eventId.Id] = SynchronizationContext.Current;
    }

    /// <summary>
    /// The real download serves the install, from a fake server: only Microsoft's release lookup is left out.
    /// </summary>
    void ServesArchive(byte[] archive, string sha512)
    {
        var downloader = DownloaderServiceTests.Serving(new ByteArrayContent(archive), TimeProvider.System);

        _downloader.Setup(d => d.DownloadVersionToAsync("8.0.5", "8.0", It.IsAny<string>(), It.IsAny<CancellationToken>()))
                   .Returns((string _, string? _, string directory, CancellationToken token)
                       => downloader.DownloadFileToAsync(new Uri($"https://example.invalid/{ArchiveName}"), ArchiveName, sha512, directory, token));
    }

    byte[] ArchiveBytes(params string[] entries)
    {
        var path = Path.Combine(_work, ArchiveName);
        WriteArchive(path, entries);

        return File.ReadAllBytes(path);
    }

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

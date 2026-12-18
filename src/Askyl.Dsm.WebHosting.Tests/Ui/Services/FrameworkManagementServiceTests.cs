using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.Runtime;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;
using Askyl.Dsm.WebHosting.Data.Results;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.Extensions.Logging;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

[Trait("Category", "FileSystem")]
[Collection(AppSettingsFileCollection.Name)]
public class FrameworkManagementServiceTests : IDisposable
{
    readonly Mock<IDotnetVersionService> _dotnetVersionService;
    readonly PlatformInfoService _platformInfo;
    readonly Mock<IDownloaderService> _downloader;
    readonly Mock<IFileManagerService> _fileManager;
    readonly Mock<IArchiveExtractorService> _archiveExtractor;
    readonly Mock<ILogger<ILogFrameworkManagementService>> _logger;
    readonly Mock<ILocalizer> _localizer;
    readonly string _settingsFilePath;

    public FrameworkManagementServiceTests()
    {
        _dotnetVersionService = new Mock<IDotnetVersionService>();
        _downloader = new Mock<IDownloaderService>();
        _fileManager = new Mock<IFileManagerService>();
        _archiveExtractor = new Mock<IArchiveExtractorService>();
        _logger = new Mock<ILogger<ILogFrameworkManagementService>>();
        _localizer = new Mock<ILocalizer>();
        _localizer.Setup(l => l[LK.Validation.VersionRequired]).Returns("Version is required");
        _localizer.Setup(l => l[LK.Validation.InvalidVersionFormat]).Returns("Invalid version format");
        _localizer.Setup(l => l[LK.Error.OperationFailed]).Returns("Operation failed");
        _localizer.Setup(l => l[LK.Success.InstallationCompleted]).Returns("Installation completed");
        _localizer.Setup(l => l[LK.Success.UninstallationCompleted]).Returns("Uninstallation completed");

        _settingsFilePath = Path.Combine(AppContext.BaseDirectory, ApplicationConstants.SettingsFileName);
        var settingsContent = @"{ ""Download"": { ""ChannelVersion"": ""8.0"" } }";
        File.WriteAllText(_settingsFilePath, settingsContent);

        _platformInfo = new PlatformInfoService(Mock.Of<ILogger<ILogPlatformInfoService>>());
    }

    FrameworkManagementService CreateService()
    {
        return new FrameworkManagementService(
            _dotnetVersionService.Object,
            _platformInfo,
            _downloader.Object,
            _fileManager.Object,
            _archiveExtractor.Object,
            _logger.Object,
            _localizer.Object);
    }

    public void Dispose()
    {
        try
        {
            if (File.Exists(_settingsFilePath))
            {
                File.Delete(_settingsFilePath);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    #region InstallFrameworkAsync

    [Fact]
    public async Task InstallFrameworkAsync_ReturnsFailure_WhenVersionEmpty()
    {
        // Arrange
        var service = CreateService();

        // Act
        var result = await service.InstallFrameworkAsync(String.Empty, "8.0");

        // Assert
        Assert.False(result.Success);
        Assert.Equal("Version is required", result.Message);
    }

    [Fact]
    public async Task InstallFrameworkAsync_ReturnsFailure_WhenVersionNull()
    {
        // Arrange
        var service = CreateService();

        // Act
        var result = await service.InstallFrameworkAsync(null!, "8.0");

        // Assert
        Assert.False(result.Success);
        Assert.Equal("Version is required", result.Message);
    }

    [Fact]
    public async Task InstallFrameworkAsync_ReturnsFailure_WhenInvalidVersionFormat()
    {
        // Install must check the version format as uninstall does, not fail later with a generic "operation failed".
        _dotnetVersionService.Setup(d => d.IsValidVersionFormat("invalid")).Returns(false);

        var service = CreateService();

        // Act
        var result = await service.InstallFrameworkAsync("invalid", "8.0");

        // Assert
        Assert.False(result.Success);
        Assert.Equal("Invalid version format", result.Message);

        // Refusing before any work is what makes the message worth having: the download is not attempted.
        _downloader.Verify(
            d => d.DownloadVersionToAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task InstallFrameworkAsync_Success_DownloadsExtractsAndRefreshes()
    {
        // Arrange: a path nothing holds, since the service deletes the archive once extracted
        var archive = Path.Combine(Path.GetTempPath(), $"adwh-{Guid.NewGuid():N}.tar.gz");
        _dotnetVersionService.Setup(d => d.IsValidVersionFormat("8.0.5")).Returns(true);
        _downloader.Setup(d => d.DownloadVersionToAsync("8.0.5", "8.0", It.IsAny<CancellationToken>()))
            .ReturnsAsync(archive);

        var service = CreateService();

        // Act
        var result = await service.InstallFrameworkAsync("8.0.5", "8.0");

        // Assert
        Assert.True(result.Success);
        Assert.Equal("Installation completed", result.Message);
        Assert.Equal("8.0.5", result.Version);
        _downloader.Verify(d => d.DownloadVersionToAsync("8.0.5", "8.0", It.IsAny<CancellationToken>()), Times.Once);
        _archiveExtractor.Verify(a => a.Decompress(archive), Times.Once);
    }

    [Fact]
    public async Task InstallFrameworkAsync_DeletesTheArchive_OnceExtracted()
    {
        var archive = Path.GetTempFileName();
        _dotnetVersionService.Setup(d => d.IsValidVersionFormat("8.0.5")).Returns(true);
        _downloader.Setup(d => d.DownloadVersionToAsync("8.0.5", "8.0", It.IsAny<CancellationToken>())).ReturnsAsync(archive);

        try
        {
            var result = await CreateService().InstallFrameworkAsync("8.0.5", "8.0");

            // Extracted, the archive is only disk space on the NAS
            Assert.True(result.Success);
            Assert.False(File.Exists(archive));
        }
        finally
        {
            File.Delete(archive);
        }
    }

    [Fact]
    public async Task InstallFrameworkAsync_DeletesTheArchive_WhenExtractionFails()
    {
        var archive = Path.GetTempFileName();
        _dotnetVersionService.Setup(d => d.IsValidVersionFormat("8.0.5")).Returns(true);
        _downloader.Setup(d => d.DownloadVersionToAsync("8.0.5", "8.0", It.IsAny<CancellationToken>())).ReturnsAsync(archive);
        _archiveExtractor.Setup(a => a.Decompress(archive)).Throws(new InvalidDataException("Corrupted archive"));

        try
        {
            var result = await CreateService().InstallFrameworkAsync("8.0.5", "8.0");

            // Kept, it would only take space: the next install downloads it again, its hash checked
            Assert.False(result.Success);
            Assert.False(File.Exists(archive));
        }
        finally
        {
            File.Delete(archive);
        }
    }

    [Fact]
    public async Task InstallFrameworkAsync_ReturnsFailure_WhenDownloadThrows()
    {
        // Arrange
        _dotnetVersionService.Setup(d => d.IsValidVersionFormat("8.0.5")).Returns(true);
        _downloader.Setup(d => d.DownloadVersionToAsync("8.0.5", "8.0", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Network error"));

        var service = CreateService();

        // Act
        var result = await service.InstallFrameworkAsync("8.0.5", "8.0");

        // Assert
        Assert.False(result.Success);
        Assert.Equal("Operation failed", result.Message);
    }

    #endregion

    #region UninstallFrameworkAsync

    [Fact]
    public async Task UninstallFrameworkAsync_ReturnsFailure_WhenVersionEmpty()
    {
        // Arrange
        var service = CreateService();

        // Act
        var result = await service.UninstallFrameworkAsync(String.Empty);

        // Assert
        Assert.False(result.Success);
        Assert.Equal("Version is required", result.Message);
    }

    [Fact]
    public async Task UninstallFrameworkAsync_ReturnsFailure_WhenInvalidVersionFormat()
    {
        // Arrange
        _dotnetVersionService.Setup(d => d.IsValidVersionFormat("invalid")).Returns(false);
        var service = CreateService();

        // Act
        var result = await service.UninstallFrameworkAsync("invalid");

        // Assert
        Assert.False(result.Success);
        Assert.Equal("Invalid version format", result.Message);
    }

    [Fact]
    public async Task UninstallFrameworkAsync_Success_DeletesDirectoriesAndRefreshes()
    {
        // Arrange
        _dotnetVersionService.Setup(d => d.IsValidVersionFormat("8.0.3")).Returns(true);
        _dotnetVersionService.Setup(d => d.GetInstalledVersionsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(InstalledVersionsResult.CreateSuccess(
            [
                new FrameworkInfo { Type = DotNetFrameworkTypes.AspNetCore, Version = "8.0.3" },
                new FrameworkInfo { Type = DotNetFrameworkTypes.AspNetCore, Version = "8.0.5" }
            ]));

        var service = CreateService();

        // Act
        var result = await service.UninstallFrameworkAsync("8.0.3");

        // Assert
        Assert.True(result.Success);
        Assert.Equal("Uninstallation completed", result.Message);
        Assert.Equal("8.0.3", result.Version);
        _fileManager.Verify(f => f.DeleteDirectory($"host/fxr/8.0.3"), Times.Once);
        _fileManager.Verify(f => f.DeleteDirectory($"shared/Microsoft.AspNetCore.App/8.0.3"), Times.Once);
        _fileManager.Verify(f => f.DeleteDirectory($"shared/Microsoft.NETCore.App/8.0.3"), Times.Once);
    }

    [Fact]
    public async Task UninstallFrameworkAsync_ReturnsFailure_WhenLastReleaseInChannel()
    {
        // Arrange
        _dotnetVersionService.Setup(d => d.IsValidVersionFormat("8.0.5")).Returns(true);
        _dotnetVersionService.Setup(d => d.GetInstalledVersionsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(InstalledVersionsResult.CreateSuccess(
            [
                new FrameworkInfo { Type = DotNetFrameworkTypes.AspNetCore, Version = "8.0.5" }
            ]));

        var service = CreateService();

        // Act
        var result = await service.UninstallFrameworkAsync("8.0.5");

        // Assert
        Assert.False(result.Success);
        Assert.Equal("Operation failed", result.Message);
        _fileManager.Verify(f => f.DeleteDirectory(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task UninstallFrameworkAsync_ReturnsFailure_WhenTheInstalledReleasesCannotBeListed()
    {
        // Arrange: an unreadable runtimes folder, where the release may well be the channel's last
        _dotnetVersionService.Setup(d => d.IsValidVersionFormat("8.0.5")).Returns(true);
        _dotnetVersionService.Setup(d => d.GetInstalledVersionsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(InstalledVersionsResult.CreateFailure("Operation failed"));

        var service = CreateService();

        // Act
        var result = await service.UninstallFrameworkAsync("8.0.5");

        // Assert
        Assert.False(result.Success);
        _fileManager.Verify(f => f.DeleteDirectory(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task UninstallFrameworkAsync_ReturnsFailure_WhenExceptionThrown()
    {
        // Arrange
        _dotnetVersionService.Setup(d => d.IsValidVersionFormat("8.0.3")).Returns(true);
        _dotnetVersionService.Setup(d => d.GetInstalledVersionsAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Disk error"));

        var service = CreateService();

        // Act
        var result = await service.UninstallFrameworkAsync("8.0.3");

        // Assert
        Assert.False(result.Success);
        Assert.Equal("Operation failed", result.Message);
    }

    #endregion
}

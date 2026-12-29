using System.IO.Compression;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Ui.Services;

public class LogDownloadServiceTests
{
    readonly Mock<IFileReader> _fileReader;

    public LogDownloadServiceTests()
    {
        _fileReader = new Mock<IFileReader>();
    }

    LogDownloadService CreateService(string? varDirectory = null)
        => new(NullLogger<LogDownloadService>.Instance, _fileReader.Object, new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { [ApplicationConstants.VarDirectoryVariable] = varDirectory }).Build());

    // The archive as the browser receives it, read back from memory
    async Task<ZipArchive> WriteArchiveAsync(string? varDirectory = null)
    {
        var destination = new MemoryStream();
        await CreateService(varDirectory).WriteLogArchiveAsync(destination);
        destination.Position = 0;

        return new ZipArchive(destination, ZipArchiveMode.Read);
    }

    #region Archive Creation - No Files

    [Fact]
    public async Task WriteLogArchiveAsync_NoFiles_WritesAValidEmptyZip()
    {
        _fileReader.Setup(f => f.DirectoryExists(It.IsAny<string>())).Returns(false);

        using var archive = await WriteArchiveAsync();

        Assert.Empty(archive.Entries);
    }

    #endregion

    #region Archive Creation - With Directory Logs

    [Fact]
    public async Task WriteLogArchiveAsync_WithLogDirectory_ContainsDirectoryEntries()
    {
        // Arrange
        var logDir = Path.Combine(AppContext.BaseDirectory, "logs");
        var logFile1 = Path.Combine(logDir, "app.log");
        var logFile2 = Path.Combine(logDir, "sub", "nested.log");

        _fileReader.Setup(f => f.FileExists(It.IsAny<string>())).Returns(false);
        _fileReader.Setup(f => f.DirectoryExists(logDir)).Returns(true);
        _fileReader.Setup(f => f.DirectoryExists(It.Is<string>(p => p != logDir))).Returns(false);
        _fileReader.Setup(f => f.GetFiles(logDir, "*", true))
                      .Returns([logFile1, logFile2]);

        _fileReader.Setup(f => f.OpenRead(logFile1)).Returns(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("log file 1")));
        _fileReader.Setup(f => f.OpenRead(logFile2)).Returns(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("log file 2")));

        // Act
        using var archive = await WriteArchiveAsync();

        // Assert
        Assert.Equal(2, archive.Entries.Count);
    }

    [Fact]
    public async Task WriteLogArchiveAsync_OnTheNas_ArchivesTheLogsOfTheVarFolder()
    {
        // The application's logs went with target at every upgrade; in var, they sit beside the scripts' own, the hosted
        // sites' output in a file of its own
        var varDirectory = Path.Combine(Path.GetTempPath(), "package-var");
        var logDir = Path.Combine(varDirectory, LogConstants.LogsDirectoryName);
        var scriptLog = Path.Combine(logDir, "install.log");
        var applicationLog = Path.Combine(logDir, "adwh-20261218.txt");
        var siteOutputLog = Path.Combine(logDir, "sites-20261218.txt");

        _fileReader.Setup(f => f.DirectoryExists(It.IsAny<string>())).Returns(false);
        _fileReader.Setup(f => f.DirectoryExists(logDir)).Returns(true);
        _fileReader.Setup(f => f.GetFiles(logDir, "*", true)).Returns([scriptLog, applicationLog, siteOutputLog]);
        _fileReader.Setup(f => f.OpenRead(scriptLog)).Returns(new MemoryStream("install"u8.ToArray()));
        _fileReader.Setup(f => f.OpenRead(applicationLog)).Returns(new MemoryStream("application"u8.ToArray()));
        _fileReader.Setup(f => f.OpenRead(siteOutputLog)).Returns(new MemoryStream("site"u8.ToArray()));

        using var archive = await WriteArchiveAsync(varDirectory);

        Assert.Equal(["logs/adwh-20261218.txt", "logs/install.log", "logs/sites-20261218.txt"], archive.Entries.Select(entry => entry.FullName).Order());
    }

    #endregion
}

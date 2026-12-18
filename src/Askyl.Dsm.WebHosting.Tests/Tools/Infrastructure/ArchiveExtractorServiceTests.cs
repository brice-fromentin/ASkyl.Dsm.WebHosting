using System.Formats.Tar;
using System.IO.Compression;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Microsoft.Extensions.Logging;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;

[Trait("Category", "FileSystem")]
public class ArchiveExtractorServiceTests : IDisposable
{
    private readonly string _tempBase;
    private readonly string _tempExtract;

    public ArchiveExtractorServiceTests()
    {
        _tempBase = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        _tempExtract = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempBase);
        Directory.CreateDirectory(_tempExtract);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempBase))
            {
                Directory.Delete(_tempBase, true);
            }
        }
        catch
        {
            // Best-effort cleanup
        }

        try
        {
            if (Directory.Exists(_tempExtract))
            {
                Directory.Delete(_tempExtract, true);
            }

            if (Directory.Exists(SiblingFolder))
            {
                Directory.Delete(SiblingFolder, true);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private ArchiveExtractorService CreateService()
    {
        var fileManager = new Mock<IFileManagerService>();
        fileManager.Setup(f => f.GetDirectory(String.Empty)).Returns(_tempExtract);
        var logger = new Mock<ILogger<ILogArchiveExtractorService>>();
        return new(fileManager.Object, logger.Object);
    }

    #region Valid Archive Extraction

    [Fact]
    public void Decompress_ValidArchive_ExtractsFiles()
    {
        // Arrange
        var archivePath = CreateValidArchive();
        var service = CreateService();

        // Act
        service.Decompress(archivePath);

        // Assert
        var extractedFile = Path.Combine(_tempExtract, "testfile.txt");
        Assert.True(File.Exists(extractedFile));
        Assert.Equal("test content", File.ReadAllText(extractedFile));
    }

    [Fact]
    public void Decompress_ValidArchive_ExtractsDirectories()
    {
        // Arrange
        var archivePath = CreateArchiveWithDirectory();
        var service = CreateService();

        // Act
        service.Decompress(archivePath);

        // Assert
        var extractedDir = Path.Combine(_tempExtract, "subdir");
        Assert.True(Directory.Exists(extractedDir));
    }

    #endregion

    #region Zip Slip Protection

    // A folder beside the target, whose name starts with the target's: a prefix check without a separator lets it in
    string SiblingFolder => _tempExtract + "-sibling";

    [Fact]
    public void Decompress_EntryEscapingTheTarget_RefusesTheArchive()
    {
        var archivePath = CreateArchiveWithEntry("../../escaped.txt");
        var service = CreateService();

        Assert.Throws<IOException>(() => service.Decompress(archivePath));

        Assert.False(File.Exists(Path.GetFullPath(Path.Combine(_tempExtract, "../../escaped.txt"))));
    }

    [Fact]
    public void Decompress_EntryIntoASiblingFolder_RefusesTheArchive()
    {
        // Its folder first, as a real archive lists it: a missing parent would fail the write and hide the hole
        var sibling = Path.GetFileName(SiblingFolder);
        var archivePath = CreateArchiveWithEntry($"../{sibling}/evil.txt", $"../{sibling}/");
        var service = CreateService();

        Assert.Throws<IOException>(() => service.Decompress(archivePath));

        Assert.False(File.Exists(Path.Combine(SiblingFolder, "evil.txt")));
    }

    #endregion

    #region Error Handling

    [Fact]
    public void Decompress_NullInput_ThrowsArgumentException()
    {
        // Arrange
        var service = CreateService();

        // Act & Assert
        Assert.Throws<ArgumentException>(() => service.Decompress(null!));
    }

    [Fact]
    public void Decompress_EmptyInput_ThrowsArgumentException()
    {
        // Arrange
        var service = CreateService();

        // Act & Assert
        Assert.Throws<ArgumentException>(() => service.Decompress(""));
    }

    [Fact]
    public void Decompress_NonExistentFile_ThrowsFileNotFoundException()
    {
        // Arrange
        var service = CreateService();

        // Act & Assert
        Assert.Throws<FileNotFoundException>(() => service.Decompress("/nonexistent/file.tar.gz"));
    }

    #endregion

    #region Helper Methods

    private string CreateValidArchive()
    {
        var archivePath = Path.Combine(_tempBase, "test.tar.gz");
        var tempFile = Path.Combine(_tempBase, "testfile.txt");
        File.WriteAllText(tempFile, "test content");

        using var stream = new FileStream(archivePath, FileMode.Create);
        using var gzip = new GZipStream(stream, CompressionLevel.Optimal);
        using var tar = new TarWriter(gzip);

        tar.WriteEntry(tempFile, "testfile.txt");

        File.Delete(tempFile);
        return archivePath;
    }

    private string CreateArchiveWithDirectory()
    {
        var archivePath = Path.Combine(_tempBase, "testdir.tar.gz");
        var dirPath = Path.Combine(_tempBase, "subdir");
        Directory.CreateDirectory(dirPath);

        using var stream = new FileStream(archivePath, FileMode.Create);
        using var gzip = new GZipStream(stream, CompressionLevel.Optimal);
        using var tar = new TarWriter(gzip);

        tar.WriteEntry(dirPath, "subdir");

        Directory.Delete(dirPath);
        return archivePath;
    }

    private string CreateArchiveWithEntry(string entryName, string? directoryEntry = null)
    {
        var archivePath = Path.Combine(_tempBase, "entry.tar.gz");
        var sourceFile = Path.Combine(_tempBase, "source.txt");
        File.WriteAllText(sourceFile, "content");

        using var stream = new FileStream(archivePath, FileMode.Create);
        using var gzip = new GZipStream(stream, CompressionLevel.Optimal);
        using var tar = new TarWriter(gzip);

        if (directoryEntry is not null)
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, directoryEntry));
        }

        tar.WriteEntry(sourceFile, entryName);

        File.Delete(sourceFile);
        return archivePath;
    }

    #endregion
}

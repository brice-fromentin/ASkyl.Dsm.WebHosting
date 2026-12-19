using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Globalization;
using Askyl.Dsm.WebHosting.Tools.Runtime;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Runtime;

[Trait("Category", "FileSystem")]
public class AssemblyRuntimeDetectorTests : IDisposable
{
    private readonly AssemblyRuntimeDetector _detector;
    private readonly string _tempDir;

    public AssemblyRuntimeDetectorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"asl_wh_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        // The runtimes a site is checked against: those beside the application folder, here the temporary one's
        var runtimes = new RuntimeService(NullLogger<RuntimeService>.Instance, new Localizer(), new ConfigurationBuilder().Build(), Mock.Of<IDownloaderService>())
        {
            ApplicationDirectory = Path.Combine(_tempDir, "app")
        };

        _detector = new(NullLogger<AssemblyRuntimeDetector>.Instance, runtimes);
    }

    private void InstallAspNetCore(string version)
        => Directory.CreateDirectory(Path.Combine(_tempDir, "runtimes", RuntimeService.SharedFrameworksFolder, RuntimeService.AspNetCoreFrameworkName, version));

    private void WriteRuntimeConfig(string assemblyPath, string frameworkVersion, string? tfm = null)
    {
        var directory = Path.GetDirectoryName(assemblyPath) ?? String.Empty;
        var configPath = Path.Combine(directory, "App.runtimeconfig.json");

        var actualTfm = tfm ?? "net8.0";

        var json =
            $$"""
            {
              "runtimeOptions": {
                "tfm": "{{actualTfm}}",
                "framework": {
                  "name": "Microsoft.AspNetCore.App",
                  "version": "{{frameworkVersion}}"
                }
              }
            }
            """;

        File.WriteAllText(configPath, json);
    }

    private void WriteTfmOnlyRuntimeConfig(string assemblyPath, string tfm)
    {
        var directory = Path.GetDirectoryName(assemblyPath) ?? String.Empty;
        var configPath = Path.Combine(directory, "App.runtimeconfig.json");

        var json =
            $$"""
            {
              "runtimeOptions": {
                "tfm": "{{tfm}}"
              }
            }
            """;

        File.WriteAllText(configPath, json);
    }

    #region Detect - Valid assemblies

    [Theory]
    [InlineData("8.0", "8.0.5", "8.0", true)]       // A net8 application, its runtime installed
    [InlineData("9.0", "8.0.5", "9.0", false)]      // A net9 application where only 8.0 is installed
    [InlineData("10.0.8", "10.0.1", "10.0", true)]  // A full version in the runtimeconfig, normalized to its channel
    public void Detect_TheFrameworkVersion_GivesTheChannelAndWhetherItIsInstalled(string frameworkVersion, string installed, string channel, bool compatible)
    {
        // Arrange
        var path = Path.Combine(_tempDir, "App.dll");
        File.WriteAllText(path, "fake dll");
        WriteRuntimeConfig(path, frameworkVersion);
        InstallAspNetCore(installed);

        // Act
        var result = _detector.Detect(path);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(channel, result.Channel);
        Assert.Equal(compatible, result.IsCompatible);
    }

    [Theory]
    [InlineData("{ invalid json content")]                 // Malformed JSON
    [InlineData("""{"otherKey": "value"}""")]               // No runtimeOptions key
    [InlineData("""{"runtimeOptions": {"tfm": "net"}}""")]  // A TFM without version digits
    public void Detect_AnUnusableRuntimeConfig_ReturnsNull(string runtimeConfig)
    {
        // Arrange
        var path = Path.Combine(_tempDir, "App.dll");
        File.WriteAllText(path, "fake dll");
        File.WriteAllText(Path.Combine(_tempDir, "App.runtimeconfig.json"), runtimeConfig);

        // Act
        var result = _detector.Detect(path);

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public void Detect_WithTfmFallback_ExtractsChannelFromTfm()
    {
        // Arrange
        var path = Path.Combine(_tempDir, "App.dll");
        File.WriteAllText(path, "fake dll");
        WriteTfmOnlyRuntimeConfig(path, "net8.0");
        InstallAspNetCore("8.0.5");

        // Act
        var result = _detector.Detect(path);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("8.0", result.Channel);
        Assert.True(result.IsCompatible);
    }

    #endregion

    #region Detect - Edge cases

    [Fact]
    public void Detect_NonExistentFile_ReturnsNull()
    {
        // Act
        var result = _detector.Detect("/nonexistent/path/App.dll");

        // Assert
        Assert.Null(result);
    }

    [Theory]
    [InlineData("App.dll", "fake dll")]                 // No .runtimeconfig.json written beside it
    [InlineData("fake.dll", "this is not a .NET app")]  // Not a .NET file
    [InlineData("empty.dll", "")]                       // An empty file
    public void Detect_WithoutARuntimeConfig_ReturnsNull(string fileName, string content)
    {
        // Arrange
        var path = Path.Combine(_tempDir, fileName);
        File.WriteAllText(path, content);

        // Act
        var result = _detector.Detect(path);

        // Assert
        Assert.Null(result);
    }

    #endregion

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}

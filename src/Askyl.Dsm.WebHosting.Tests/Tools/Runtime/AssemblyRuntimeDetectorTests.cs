using System.Text;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Tools.Runtime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Runtime;

[Trait("Category", "FileSystem")]
public class AssemblyRuntimeDetectorTests : IDisposable
{
    #region Constants

    private static readonly Dictionary<string, string> NoVariables = [];

    #endregion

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

    private void WriteRuntimeConfig(string assemblyPath, string frameworkVersion, string? tfm = null, string? rollForward = null)
    {
        var directory = Path.GetDirectoryName(assemblyPath) ?? String.Empty;
        var configPath = Path.Combine(directory, "App.runtimeconfig.json");

        var actualTfm = tfm ?? "net8.0";
        var rollForwardProperty = rollForward is null ? String.Empty : $"\"rollForward\": \"{rollForward}\",";

        var json =
            $$"""
            {
              "runtimeOptions": {
                "tfm": "{{actualTfm}}",
                {{rollForwardProperty}}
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
    [InlineData("10.0.8", "10.0.9", "10.0", true)]  // A full version in the runtimeconfig, normalized to its channel
    public void Detect_TheFrameworkVersion_GivesTheChannelAndWhetherItIsInstalled(string frameworkVersion, string installed, string channel, bool compatible)
    {
        // Arrange
        var path = Path.Combine(_tempDir, "App.dll");
        File.WriteAllText(path, "fake dll");
        WriteRuntimeConfig(path, frameworkVersion);
        InstallAspNetCore(installed);

        // Act
        var result = _detector.Detect(path, NoVariables);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(channel, result.Channel);
        Assert.Equal(compatible, result.IsCompatible);
    }

    // .NET's roll-forward rule, as the host applies it to the version and the policy the runtimeconfig declares
    [Theory]
    [InlineData("8.0.0", null, "9.0.4", false)]                     // Minor, the default: never another major
    [InlineData("8.0.0", null, "8.1.0", true)]                      // ... but a newer minor of its own
    [InlineData("8.0.0", "Major", "9.0.4", true)]                   // A newer major once its own is missing
    [InlineData("8.0.0", "LatestMajor", "9.0.4", true)]
    [InlineData("8.0.0", "major", "9.0.4", true)]                   // The host reads the value whatever its case
    [InlineData("8.0.0", "LatestMinor", "9.0.4", false)]
    [InlineData("8.0.0", "LatestPatch", "8.1.0", false)]            // Its own minor only
    [InlineData("8.0.0", "LatestPatch", "8.0.4", true)]
    [InlineData("8.0.0", "Disable", "8.0.4", false)]                // The exact release only
    [InlineData("8.0.0", "Disable", "8.0.0", true)]
    [InlineData("9.0.0", "Major", "8.0.5", false)]                  // Never a lower release
    [InlineData("8.0.5", null, "8.0.3", false)]                     // Not even a lower patch
    [InlineData("10.0.0", null, "10.0.0-rc.2.25502.107", false)]    // A prerelease sorts below its release
    [InlineData("10.0.0-rc.2.25502.107", null, "10.0.0-rc.2.25502.107", true)]
    public void Detect_AppliesTheRollForwardPolicyTheApplicationDeclares(string frameworkVersion, string? rollForward, string installed, bool compatible)
    {
        // An application rolling forward to a newer major was judged "runtime missing", and refused a start that works
        var path = Path.Combine(_tempDir, "App.dll");
        File.WriteAllText(path, "fake dll");
        WriteRuntimeConfig(path, frameworkVersion, rollForward: rollForward);
        InstallAspNetCore(installed);

        var result = _detector.Detect(path, NoVariables);

        Assert.NotNull(result);
        Assert.Equal(compatible, result.IsCompatible);
    }

    // DOTNET_ROLL_FORWARD in the site's variables overrides the runtimeconfig's policy, as .NET's host applies it
    [Theory]
    [InlineData(null, "Major", true)]               // A newer major, where the runtimeconfig keeps the default
    [InlineData("Major", "LatestPatch", false)]     // The variable wins the other way too
    [InlineData("Major", "", true)]                 // An empty value sets nothing
    public void Detect_AppliesTheRollForwardTheSitesVariablesSet(string? declared, string variable, bool compatible)
    {
        // Set in the site's variables, it was ignored: a site .NET runs was judged "runtime missing", and refused its start
        var path = Path.Combine(_tempDir, "App.dll");
        File.WriteAllText(path, "fake dll");
        WriteRuntimeConfig(path, "8.0.0", rollForward: declared);
        InstallAspNetCore("9.0.4");

        var result = _detector.Detect(path, new Dictionary<string, string> { [AssemblyRuntimeDetector.RollForwardVariable] = variable });

        Assert.NotNull(result);
        Assert.Equal(compatible, result.IsCompatible);
    }

    [Fact]
    public void Detect_ARuntimeConfigBeginningWithAByteOrderMark_IsRead()
    {
        // Windows editors write one, .NET's host skips it: the site was started without its runtime ever being checked
        var path = Path.Combine(_tempDir, "App.dll");
        File.WriteAllText(path, "fake dll");
        WriteRuntimeConfig(path, "8.0.0");
        var configPath = Path.Combine(_tempDir, "App.runtimeconfig.json");
        File.WriteAllText(configPath, File.ReadAllText(configPath), Encoding.UTF8);

        var result = _detector.Detect(path, NoVariables);

        Assert.Equal("8.0", result?.Channel);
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
        var result = _detector.Detect(path, NoVariables);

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
        var result = _detector.Detect(path, NoVariables);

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
        var result = _detector.Detect("/nonexistent/path/App.dll", NoVariables);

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
        var result = _detector.Detect(path, NoVariables);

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

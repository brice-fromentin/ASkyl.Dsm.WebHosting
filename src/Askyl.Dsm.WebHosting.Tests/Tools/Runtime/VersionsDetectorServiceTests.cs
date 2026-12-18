using Askyl.Dsm.WebHosting.Constants.Runtime;
using Askyl.Dsm.WebHosting.Tools.Runtime;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Runtime;

/// <summary>
/// Lists a temporary folder tree shaped like the package's: <c>app/</c> beside <c>runtimes/shared/&lt;framework&gt;/&lt;version&gt;</c>.
/// </summary>
public sealed class VersionsDetectorServiceTests : IDisposable
{
    private readonly string _work = Directory.CreateTempSubdirectory("adwh-versions-").FullName;

    private string Application => Path.Combine(_work, "app");

    private string Shared => Path.Combine(_work, "runtimes", RuntimeConstants.SharedFrameworksFolder);

    public void Dispose() => Directory.Delete(_work, recursive: true);

    [Fact]
    public void ListFrameworks_ListsTheVersionFoldersBesideTheApplication()
    {
        // Out of order on purpose: the listing sorts, runtime first, each framework by version as text
        CreateVersions(RuntimeConstants.AspNetCoreFrameworkName, "9.0.5", "10.0.1", "10.0.0-rc.2.25502.107");
        CreateVersions(RuntimeConstants.NetCoreFrameworkName, "9.0.5", "8.0.11", "10.0.1");

        var frameworks = VersionsDetectorService.ListFrameworks(Application);

        Assert.Equal(
            [
                $"{DotNetFrameworkTypes.Runtime} 10.0.1",
                $"{DotNetFrameworkTypes.Runtime} 8.0.11",
                $"{DotNetFrameworkTypes.Runtime} 9.0.5",
                $"{DotNetFrameworkTypes.AspNetCore} 10.0.0-rc.2.25502.107",
                $"{DotNetFrameworkTypes.AspNetCore} 10.0.1",
                $"{DotNetFrameworkTypes.AspNetCore} 9.0.5"
            ],
            frameworks.Select(framework => $"{framework.Type} {framework.Version}"));
    }

    [Fact]
    public void ListFrameworks_SkipsWhatIsNotAVersionFolder()
    {
        // A macOS AppleDouble file was seen beside the NAS's runtimes; the host lists no folder that is not a version either
        var aspNetCore = CreateVersions(RuntimeConstants.AspNetCoreFrameworkName, "10.0.1", "10.0", "staging");
        File.WriteAllText(Path.Combine(aspNetCore, "._10.0.1"), String.Empty);

        var frameworks = VersionsDetectorService.ListFrameworks(Application);

        Assert.Equal(["10.0.1"], frameworks.Select(framework => framework.Version));
    }

    [Fact]
    public void ListFrameworks_WithoutARuntimesFolder_ListsNone()
    {
        Assert.Empty(VersionsDetectorService.ListFrameworks(Application));
    }

    [Fact]
    public void ListFrameworks_WithOneFrameworkFolderMissing_ListsTheOther()
    {
        CreateVersions(RuntimeConstants.NetCoreFrameworkName, "10.0.1");

        var frameworks = VersionsDetectorService.ListFrameworks(Application);

        Assert.Equal([$"{DotNetFrameworkTypes.Runtime} 10.0.1"], frameworks.Select(framework => $"{framework.Type} {framework.Version}"));
    }

    private string CreateVersions(string framework, params string[] versions)
    {
        var frameworkPath = Path.Combine(Shared, framework);

        foreach (var version in versions)
        {
            Directory.CreateDirectory(Path.Combine(frameworkPath, version));
        }

        return frameworkPath;
    }
}

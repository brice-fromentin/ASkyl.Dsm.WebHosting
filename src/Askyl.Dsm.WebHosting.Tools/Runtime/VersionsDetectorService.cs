using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Constants.Runtime;
using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Data.Domain.Runtime;

namespace Askyl.Dsm.WebHosting.Tools.Runtime;

/// <summary>
/// Lists the installed .NET frameworks from their version folders under <c>runtimes/shared</c>, read on every call.
/// </summary>
public sealed partial class VersionsDetectorService : IVersionsDetectorService
{
    /// <summary>
    /// Each framework type listed and its folder, in the order they are listed.
    /// </summary>
    private static readonly (string Type, string Folder)[] Frameworks =
    [
        (DotNetFrameworkTypes.Runtime, RuntimeConstants.NetCoreFrameworkName),
        (DotNetFrameworkTypes.AspNetCore, RuntimeConstants.AspNetCoreFrameworkName)
    ];

    [GeneratedRegex(RuntimeConstants.InstalledVersionFolderPattern)]
    private static partial Regex VersionFolderRegex();

    /// <inheritdoc/>
    public Task<List<FrameworkInfo>> GetInstalledVersionsAsync() => Task.FromResult(ListFrameworks(AppContext.BaseDirectory));

    /// <inheritdoc/>
    public bool IsChannelInstalled(string channel, string frameworkType = DotNetFrameworkTypes.AspNetCore)
        => ListFrameworks(AppContext.BaseDirectory).Any(x => x.Type == frameworkType && x.Version.StartsWith(channel + "."));

    /// <inheritdoc/>
    public bool IsVersionInstalled(string version, string frameworkType = DotNetFrameworkTypes.AspNetCore)
        => ListFrameworks(AppContext.BaseDirectory).Any(x => x.Type == frameworkType && x.Version == version);

    /// <summary>
    /// The frameworks in the runtimes folder beside <paramref name="applicationDirectory"/>, where installs land (the
    /// working directory matches it only on the NAS); a missing folder lists none.
    /// </summary>
    internal static List<FrameworkInfo> ListFrameworks(string applicationDirectory)
    {
        var sharedPath = Path.GetFullPath(Path.Combine(applicationDirectory, ApplicationConstants.RuntimesRootPath, RuntimeConstants.SharedFrameworksFolder));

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

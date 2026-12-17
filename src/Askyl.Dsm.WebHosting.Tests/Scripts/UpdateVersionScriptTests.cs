using System.Diagnostics;
using System.Runtime.Versioning;
using Askyl.Dsm.WebHosting.Tests.Ui;

namespace Askyl.Dsm.WebHosting.Tests.Scripts;

/// <summary>
/// Runs a copy of update-version.sh over a fake repository, so the real version files are never touched.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class UpdateVersionScriptTests : IDisposable
{
    private const string Current = "0.8.5";

    private readonly string _root = Directory.CreateTempSubdirectory("adwh-version-").FullName;

    private string Props => Path.Combine(_root, "src", "Directory.Build.props");

    private string Info => Path.Combine(_root, "src", "spk-project", "INFO");

    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData("0.8.6")]
    [InlineData("0.9.0")]
    [InlineData("1.0.0")]
    [InlineData("0.10.0")]
    public async Task AVersionThatGoesUp_IsWritten(string version)
    {
        var (exitCode, output) = await RunAsync(version);

        Assert.True(exitCode == 0, output);
        Assert.Contains($"<Version>{version}</Version>", await File.ReadAllTextAsync(Props));
        Assert.Contains($"version=\"{version}\"", await File.ReadAllTextAsync(Info));
    }

    [Theory]
    [InlineData("0.8.5")]
    [InlineData("0.8.4")]
    [InlineData("0.7.9")]
    [InlineData("0.08.5")]
    public async Task AVersionThatDoesNotGoUp_IsRefusedAndNothingChanges(string version)
    {
        var (exitCode, output) = await RunAsync(version);

        Assert.True(exitCode != 0, output);
        Assert.Contains($"<Version>{Current}</Version>", await File.ReadAllTextAsync(Props));
        Assert.Contains($"version=\"{Current}\"", await File.ReadAllTextAsync(Info));
    }

    private async Task<(int ExitCode, string Output)> RunAsync(string version)
    {
        var scripts = Directory.CreateDirectory(Path.Combine(_root, "src", "scripts")).FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(Info)!);
        var script = Path.Combine(scripts, "update-version.sh");
        File.Copy(Path.Combine(UiSourceAuditTests.SourceRoot(), "scripts", "update-version.sh"), script, true);
        await File.WriteAllTextAsync(Props, $"<Project><PropertyGroup><Version>{Current}</Version><AssemblyVersion>{Current}.0</AssemblyVersion></PropertyGroup></Project>\n");
        await File.WriteAllTextAsync(Info, $"package=\"AskylWebHosting\"\nversion=\"{Current}\"\n");

        var startInfo = new ProcessStartInfo("bash") { RedirectStandardError = true, RedirectStandardOutput = true, ArgumentList = { script, version } };

        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        return (process.ExitCode, $"{await output}\n{await error}");
    }
}

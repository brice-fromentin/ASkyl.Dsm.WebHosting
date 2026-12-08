using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.Versioning;
using Askyl.Dsm.WebHosting.Tests.Ui;

namespace Askyl.Dsm.WebHosting.Tests.Packaging;

/// <summary>
/// Runs the package's real preupgrade and postupgrade over a fake package, replacing target in between as DSM does.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class UpgradeScriptsTests : IDisposable
{
    private const string UserInstalled = "9.0.22";
    private const string StaleBackup = "8.0.1";
    private const string Marker = "marker";

    private static readonly string[] FrameworkFolders = ["host/fxr", "shared/Microsoft.NETCore.App", "shared/Microsoft.AspNetCore.App"];

    private readonly string _work = Directory.CreateTempSubdirectory("adwh-upgrade-").FullName;

    private string Target => Path.Combine(_work, "target");

    private string Var => Path.Combine(_work, "var");

    public void Dispose() => Directory.Delete(_work, true);

    [Theory]
    [InlineData("10.0.14", "10.0.15", false)]
    [InlineData("10.0.14", "11.0.0", true)]
    [InlineData("10.0.14", "10.0.14", true)]
    public async Task Upgrade_KeepsRuntimesInstalledFromTheApplication(string oldBundled, string newBundled, bool oldBundledKept)
    {
        // The old package, its runtime extracted, plus one installed from the application
        await InstallPackageAsync(oldBundled);

        foreach (var folder in FrameworkFolders)
        {
            Directory.CreateDirectory(Path.Combine(Target, "runtimes", folder, UserInstalled));
            await File.WriteAllTextAsync(Path.Combine(Target, "runtimes", folder, UserInstalled, Marker), UserInstalled);
        }

        // Left in var by an upgrade that stopped half-way, possibly before an uninstall
        Directory.CreateDirectory(Path.Combine(Var, "upgrade-backup", "runtimes", "shared", "Microsoft.NETCore.App", StaleBackup));

        await RunScriptAsync("preupgrade");
        Directory.Delete(Target, true);
        await InstallPackageAsync(newBundled);
        await RunScriptAsync("postupgrade");

        var log = await File.ReadAllTextAsync(Path.Combine(Var, "logs", "install.log"));

        foreach (var folder in FrameworkFolders)
        {
            var runtimes = Path.Combine(Target, "runtimes", folder);

            Assert.True(File.Exists(Path.Combine(runtimes, UserInstalled, Marker)), $"{folder}/{UserInstalled} lost\n{log}");
            Assert.True(Directory.Exists(Path.Combine(runtimes, newBundled)), $"{folder}/{newBundled} missing\n{log}");
            Assert.Equal(oldBundledKept, Directory.Exists(Path.Combine(runtimes, oldBundled)));
        }

        Assert.False(Directory.Exists(Path.Combine(Target, "runtimes", "shared", "Microsoft.NETCore.App", StaleBackup)), log);
        Assert.False(Directory.Exists(Path.Combine(Var, "upgrade-backup", "runtimes")), log);
        // Each version is handled once: the install log is what a deployment review reads
        Assert.Equal(oldBundledKept ? 0 : 1, log.Split($"Dropped shared/Microsoft.NETCore.App/{oldBundled},").Length - 1);
    }

    [Fact]
    public async Task PostUpgrade_LeavesOutAnAspNetCoreVersion_WhoseRuntimeDidNotComeBack()
    {
        // Back alone, an ASP.NET Core version roll-forward picks fails every start, the interface's own included
        await InstallPackageAsync("10.0.14");

        foreach (var folder in FrameworkFolders)
        {
            Directory.CreateDirectory(Path.Combine(Target, "runtimes", folder, UserInstalled));
        }

        await RunScriptAsync("preupgrade");
        Directory.Delete(Target, true);
        await InstallPackageAsync("10.0.15");

        var netCore = Path.Combine(Target, "runtimes", "shared", "Microsoft.NETCore.App");
        File.SetUnixFileMode(netCore, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        try
        {
            // Root writes there anyway: the move would succeed and this test would prove nothing
            Assert.Throws<UnauthorizedAccessException>(() => Directory.CreateDirectory(Path.Combine(netCore, "probe")));
            await RunScriptAsync("postupgrade");
        }
        finally
        {
            File.SetUnixFileMode(netCore, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var log = await File.ReadAllTextAsync(Path.Combine(Var, "logs", "install.log"));

        Assert.False(Directory.Exists(Path.Combine(Target, "runtimes", "shared", "Microsoft.AspNetCore.App", UserInstalled)), log);
        Assert.True(Directory.Exists(Path.Combine(Var, "upgrade-backup", "runtimes")), log);
    }

    [Fact]
    public async Task PreUpgrade_RefusesTheUpgrade_WhenTheCopyIsIncomplete()
    {
        // A partial copy would come back as a broken runtime; refused, the upgrade leaves the old package as it was
        await InstallPackageAsync("10.0.14");
        var unreadable = Path.Combine(Target, "runtimes", "shared", "Microsoft.NETCore.App", UserInstalled, Marker);
        Directory.CreateDirectory(Path.GetDirectoryName(unreadable)!);
        await File.WriteAllTextAsync(unreadable, UserInstalled);
        File.SetUnixFileMode(unreadable, UnixFileMode.None);

        // Root reads it anyway: the copy would succeed and this test would prove nothing
        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(unreadable));

        var (exitCode, output) = await RunAsync("preupgrade");

        Assert.NotEqual(0, exitCode);
        Assert.True(File.Exists(unreadable), output);
        // cp's own reason, in the log the refusal message names
        Assert.Contains(Path.Combine(UserInstalled, Marker), await File.ReadAllTextAsync(Path.Combine(Var, "logs", "install.log")), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(Var, "upgrade-backup", "runtimes")), output);
    }

    /// <summary>
    /// What DSM leaves in target before postinst runs, plus the runtime postinst extracts from the bundled archive.
    /// </summary>
    private async Task InstallPackageAsync(string bundled)
    {
        var downloads = Directory.CreateDirectory(Path.Combine(Target, "runtimes", "downloads")).FullName;

        foreach (var name in new[] { "aspnetcore-runtime-linux-x64.tar.gz", "aspnetcore-runtime-linux-arm64.tar.gz", "aspnetcore-runtime-linux-arm.tar.gz" })
        {
            WriteRuntimeArchive(Path.Combine(downloads, name), bundled);
        }

        await RunScriptAsync("postinst");
    }

    /// <summary>
    /// The layout of Microsoft's archives: entries under "./", a dotnet host postinst can run.
    /// </summary>
    private static void WriteRuntimeArchive(string path, string version)
    {
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.Fastest);
        using var tar = new TarWriter(gzip);

        var host = new PaxTarEntry(TarEntryType.RegularFile, "./dotnet")
        {
            DataStream = new MemoryStream("#!/bin/sh\nexit 0\n"u8.ToArray()),
            Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.OtherRead
        };

        tar.WriteEntry(host);

        foreach (var folder in FrameworkFolders)
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, $"./{folder}/{version}/"));
        }
    }

    private async Task RunScriptAsync(string script)
    {
        var (exitCode, output) = await RunAsync(script);

        Assert.True(exitCode == 0, $"{script} exited {exitCode}\n{output}");
    }

    private async Task<(int ExitCode, string Output)> RunAsync(string script)
    {
        // A copy without INFO beside it: in release mode log_debug writes into var, not /tmp/adwh-debug.log
        var scripts = Path.Combine(_work, "package", "scripts");

        if (!Directory.Exists(scripts))
        {
            Directory.CreateDirectory(scripts);

            foreach (var source in Directory.EnumerateFiles(Path.Combine(UiSourceAuditTests.SourceRoot(), "spk-project", "scripts")))
            {
                var copy = Path.Combine(scripts, Path.GetFileName(source));
                File.Copy(source, copy);
                // A start-stop-status that is not executable makes preupgrade fall back to pkill -f on this machine
                File.SetUnixFileMode(copy, File.GetUnixFileMode(source) | UnixFileMode.UserExecute);
            }
        }

        var startInfo = new ProcessStartInfo("bash") { RedirectStandardError = true, RedirectStandardOutput = true };
        startInfo.ArgumentList.Add(Path.Combine(scripts, script));
        startInfo.Environment["SYNOPKG_PKGDEST"] = Target;
        startInfo.Environment["SYNOPKG_PKGVAR"] = Var;
        // Inherited, it would take the scripts' log out of the test's folder
        startInfo.Environment.Remove("LOG_FILE");

        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var log = Path.Combine(Var, "logs", "install.log");

        return (process.ExitCode, $"{await output}\n{await error}\n{(File.Exists(log) ? await File.ReadAllTextAsync(log) : String.Empty)}");
    }
}

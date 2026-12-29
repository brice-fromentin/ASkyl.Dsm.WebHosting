using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Tools.Diagnostics;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// The application log as compare-logs.sh and the log download read it: where the host writes it, and the line format.
/// </summary>
public partial class ApplicationLogFileTests : IDisposable
{
    #region Constants

    /// <summary>
    /// Under the package's var folder, beside the scripts' logs, as on the NAS.
    /// </summary>
    const string LogsFolder = "logs";

    const string TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff zzz";

    #endregion

    /// <summary>
    /// A var folder of the test's own, which outlives the host, unlike the factory's.
    /// </summary>
    readonly string _varDirectory = Directory.CreateTempSubdirectory("adwh-var-").FullName;

    public void Dispose() => Directory.Delete(_varDirectory, true);

    [Fact]
    public async Task Host_WritesTheDailyLogFile_InTheVarFolder_InTheFormatTheLogReviewParses()
    {
        // Beside the binaries, the log went with target at every upgrade
        // Disposed too: the factory a derived host comes from keeps a state folder of its own until then
        await using var factory = new ApplicationHostFactory();

        await using (var host = factory.WithWebHostBuilder(builder => builder.UseSetting(ApplicationConstants.VarDirectoryVariable, _varDirectory)))
        {
            await host.CreateClient().GetAsync(ApplicationConstants.ApplicationUrlSubPath);
        }

        var lines = Directory.GetFiles(Path.Combine(_varDirectory, LogsFolder))
            .SelectMany(path => ReadShared(path).Select(line => (File: Path.GetFileName(path), Line: line)))
            .Select(entry => (entry.File, entry.Line, Match: LogLine().Match(entry.Line)))
            .Where(entry => entry.Match.Success)
            .Select(entry => (entry.File, entry.Line, Time: DateTimeOffset.ParseExact(entry.Match.Groups["time"].Value, TimestampFormat, CultureInfo.InvariantCulture)))
            .ToList();

        var expectedStart = $"[INF] [EventId:{{ Id: 3000001, Name: \"LogApplicationStarting\" }}] Application starting, version {ApplicationVersion.Current}";
        Assert.Contains(lines, entry => entry.Line.EndsWith(expectedStart, StringComparison.Ordinal));
        var starting = lines.First(entry => entry.Line.EndsWith(expectedStart, StringComparison.Ordinal));

        // One file a day, named after the local date of its lines
        Assert.Matches(DailyFileName(), starting.File);
        Assert.StartsWith($"adwh-{starting.Time:yyyyMMdd}", starting.File, StringComparison.Ordinal);

        // The application's own categories log from Debug, the framework's from Warning
        Assert.Contains(lines, entry => entry.Line.Contains("[DBG] [EventId:{ Id: 2800004, Name: \"LogResolvingConfigPath\" }]", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, entry => entry.Line.Contains("Request starting", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Host_KeepsTheLogsFolderToItsOwner()
    {
        // The logs name accounts and client addresses and carry the sites' output; an upgrade finds the folder open to
        // every account, as DSM's umask made it
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var logs = Directory.CreateDirectory(Path.Combine(_varDirectory, LogsFolder)).FullName;
        File.SetUnixFileMode(logs, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        await using var factory = new ApplicationHostFactory();

        await using (var host = factory.WithWebHostBuilder(builder => builder.UseSetting(ApplicationConstants.VarDirectoryVariable, _varDirectory)))
        {
            await host.CreateClient().GetAsync(ApplicationConstants.ApplicationUrlSubPath);
        }

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(logs));
    }

    [Fact]
    public async Task SiteOutput_GoesToTheSitesFile_AndNotToTheInterfaceLog()
    {
        // A verbose site rotated the interface's own events away: its output now has a file and a size cap of its own
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var marker = $"site-output-{Guid.NewGuid():N}";
        await using var factory = new ApplicationHostFactory();

        await using (var host = factory.WithWebHostBuilder(builder => builder.UseSetting(ApplicationConstants.VarDirectoryVariable, _varDirectory)))
        {
            var runner = host.Services.GetRequiredService<IProcessRunner>();
            var startInfo = new ProcessStartInfo("/bin/sh") { ArgumentList = { "-c", $"echo {marker}; echo {marker} >&2" }, RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = runner.Start(startInfo);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));

            // Waits for the end of both redirected streams too, so every line is logged before the host flushes
            await process.WaitForExitAsync(timeout.Token);
        }

        var files = Directory.GetFiles(Path.Combine(_varDirectory, LogsFolder)).Select(path => (Name: Path.GetFileName(path), Lines: ReadShared(path).ToList())).ToList();
        var interfaceLines = files.Where(file => DailyFileName().IsMatch(file.Name)).SelectMany(file => file.Lines).ToList();
        var siteLines = files.Where(file => SitesFileName().IsMatch(file.Name)).SelectMany(file => file.Lines).ToList();

        Assert.Contains(siteLines, line => line.Contains("[EventId:{ Id: 2500002,", StringComparison.Ordinal) && line.EndsWith($"stdout: {marker}", StringComparison.Ordinal));
        Assert.Contains(siteLines, line => line.Contains("[EventId:{ Id: 2500003,", StringComparison.Ordinal) && line.EndsWith($"stderr: {marker}", StringComparison.Ordinal));
        Assert.DoesNotContain(interfaceLines, line => line.Contains($"stdout: {marker}", StringComparison.Ordinal) || line.Contains($"stderr: {marker}", StringComparison.Ordinal));

        // The runner's other events stay with the interface: the spawn names the command, marker included
        Assert.Contains(interfaceLines, line => line.Contains("[EventId:{ Id: 2500001,", StringComparison.Ordinal) && line.Contains(marker, StringComparison.Ordinal));
        Assert.DoesNotContain(siteLines, line => line.Contains("[EventId:{ Id: 2500001,", StringComparison.Ordinal));
    }

    // Serilog keeps the file open for writing
    static IEnumerable<string> ReadShared(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));

        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    /// <summary>
    /// The output template: timestamp with milliseconds and offset, three-letter level, event id, message.
    /// </summary>
    [GeneratedRegex(@"^(?<time>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} [+-]\d{2}:\d{2}) \[[A-Z]{3}\] \[EventId:[^\]]*\] ")]
    private static partial Regex LogLine();

    [GeneratedRegex(@"^adwh-\d{8}(_\d{3})?\.txt$")]
    private static partial Regex DailyFileName();

    [GeneratedRegex(@"^sites-\d{8}(_\d{3})?\.txt$")]
    private static partial Regex SitesFileName();
}

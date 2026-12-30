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
    public async Task ASitesOutput_GoesToItsOwnFile_AndNotToTheInterfaceLog()
    {
        // A verbose site rotated the interface's own events away, then the other sites': each has files of its own
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var marker = $"site-output-{Guid.NewGuid():N}";

        foreach (var account in (string[])["adwh-blog", "adwh-shop"])
        {
            var folder = Path.Combine(_varDirectory, SiteKeepers.SitesFolder, account);
            Directory.CreateDirectory(Path.Combine(folder, SiteKeeper.HomeFolder));
            SiteKeepers.CreatePipes(folder);
        }

        await using var factory = new ApplicationHostFactory();

        await using (var host = factory.WithWebHostBuilder(builder => builder.UseSetting(ApplicationConstants.VarDirectoryVariable, _varDirectory)))
        {
            var keepers = host.Services.GetRequiredService<ISiteKeepers>();
            using var blog = keepers.Open("adwh-blog");
            using var shop = keepers.Open("adwh-shop");

            foreach (var account in (string[])["adwh-blog", "adwh-shop"])
            {
                await File.WriteAllTextAsync(Path.Combine(_varDirectory, SiteKeepers.SitesFolder, account, SiteKeeper.OutputPipe), $"{marker} {account}\n");
            }

            Assert.True(SpinWait.SpinUntil(() => SiteLines("adwh-blog").Any() && SiteLines("adwh-shop").Any(), TimeSpan.FromSeconds(15)));
        }

        Assert.EndsWith($"adwh-blog: {marker} adwh-blog", Assert.Single(SiteLines("adwh-blog")), StringComparison.Ordinal);
        Assert.EndsWith($"adwh-shop: {marker} adwh-shop", Assert.Single(SiteLines("adwh-shop")), StringComparison.Ordinal);
        Assert.DoesNotContain(Directory.GetFiles(Path.Combine(_varDirectory, LogsFolder)).SelectMany(ReadShared), line => line.Contains(marker, StringComparison.Ordinal));
    }

    IEnumerable<string> SiteLines(string account)
        => Path.Combine(_varDirectory, LogsFolder, "sites") is var folder && Directory.Exists(folder)
            ? Directory.GetFiles(folder, $"{account}-*.txt").SelectMany(ReadShared)
            : [];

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
}

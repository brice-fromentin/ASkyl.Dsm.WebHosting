using System.Globalization;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Tools.Diagnostics;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// The application log as compare-logs.sh and the log download read it: where the host writes it, and the line format.
/// </summary>
public partial class ApplicationLogFileTests
{
    /// <summary>
    /// Relative to the working directory, as on the NAS, where start-stop-status starts the host from its folder.
    /// </summary>
    const string LogsFolder = "logs";

    const string TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff zzz";

    [Fact]
    public async Task Host_WritesTheDailyLogFile_InTheFormatTheLogReviewParses()
    {
        var now = DateTimeOffset.Now;
        var started = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));

        // A host of its own: the fixture's may have started before this test
        await using (var host = new ApplicationHostFactory())
        {
            await host.CreateClient().GetAsync(ApplicationConstants.ApplicationUrlSubPath);
        }

        // Other hosts of this run share the file, in the same format: only lines written since this test began count
        var lines = Directory.GetFiles(Path.Combine(Environment.CurrentDirectory, LogsFolder))
            .SelectMany(path => ReadShared(path).Select(line => (File: Path.GetFileName(path), Line: line)))
            .Select(entry => (entry.File, entry.Line, Match: LogLine().Match(entry.Line)))
            .Where(entry => entry.Match.Success)
            .Select(entry => (entry.File, entry.Line, Time: DateTimeOffset.ParseExact(entry.Match.Groups["time"].Value, TimestampFormat, CultureInfo.InvariantCulture)))
            .Where(entry => entry.Time >= started)
            .ToList();

        var expectedStart = $"[INF] [EventId:{{ Id: 3000001, Name: \"ApplicationStarting\" }}] Application starting, version {ApplicationVersion.Current}";
        Assert.Contains(lines, entry => entry.Line.EndsWith(expectedStart, StringComparison.Ordinal));
        var starting = lines.First(entry => entry.Line.EndsWith(expectedStart, StringComparison.Ordinal));

        // One file a day, named after the local date of its lines
        Assert.Matches(DailyFileName(), starting.File);
        Assert.StartsWith($"adwh-{starting.Time:yyyyMMdd}", starting.File, StringComparison.Ordinal);

        // The application's own categories log from Debug, the framework's from Warning
        Assert.Contains(lines, entry => entry.Line.Contains("[DBG] [EventId:{ Id: 2800004, Name: \"ResolvingConfigPath\" }]", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, entry => entry.Line.Contains("Request starting", StringComparison.Ordinal));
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
}

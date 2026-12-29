using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Ui.Services;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;
using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Tests;

public partial class LogEventIdTests
{
    #region Constants

    // compare-logs.sh brackets a boot from the first to the second: Program's ApplicationStarting, the hosting
    // service's HostingServiceStarted
    private const int BootStartEventId = 3000001;

    private const int BootEndEventId = 1800010;

    #endregion

    /// <summary>
    /// A class declaration as compare-logs.sh reads it: its indentation and its name.
    /// </summary>
    [GeneratedRegex(@"^(?<indent>\s*)([a-z]+\s+)*class\s+(?<name>[A-Za-z_]\w*)")]
    private static partial Regex ClassDeclaration();

    [GeneratedRegex(@"EventId = (?<id>\d+)")]
    private static partial Regex EventIdArgument();

    /// <summary>
    /// Every log method of the application, instance and static alike.
    /// </summary>
    static List<(Type Type, string Name, LoggerMessageAttribute Attribute)> LogMethods() => [.. typeof(DsmSession).Assembly
        .GetTypes()
        .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        .Select(method => (Type: method.DeclaringType!, method.Name, Attribute: method.GetCustomAttribute<LoggerMessageAttribute>()!))
        .Where(entry => entry.Attribute is not null)];

    [Fact]
    public void NoTwoLogMethods_ShareAnEventId()
    {
        var methods = LogMethods();

        // compare-logs.sh matches log lines across versions by id: a shared id merges two events
        var duplicates = methods
            .GroupBy(entry => entry.Attribute.EventId)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key}: {String.Join(", ", group.Select(entry => $"{entry.Type.Name}.{entry.Name}"))}")
            .ToList();

        // Finding no method at all would pass the check below
        Assert.NotEmpty(methods);
        Assert.Empty(duplicates);
    }

    [Fact]
    public void EveryLogMethod_IsDeclaredWhereTheLogReviewReadsIt()
    {
        // compare-logs.sh credits `EventId = N`, in any .cs file of the application, to the class declared nearest above it
        // and less indented: an id written another way, or declared where that rule names another type, would be credited
        // to a neighbour without a word
        Dictionary<int, string> owners = [];

        foreach (var path in Directory.EnumerateFiles(Path.Combine(Ui.UiSourceAuditTests.SourceRoot(), "Askyl.Dsm.WebHosting.Ui"), "*.cs", SearchOption.AllDirectories))
        {
            List<(int Indent, string Name)> classes = [];

            foreach (var line in File.ReadLines(path))
            {
                var indent = line.Length - line.TrimStart().Length;

                if (ClassDeclaration().Match(line) is { Success: true } declaration)
                {
                    classes.RemoveAll(entry => entry.Indent >= indent);
                    classes.Add((indent, declaration.Groups["name"].Value));
                }
                else if (EventIdArgument().Match(line) is { Success: true } argument && classes.LastOrDefault(entry => entry.Indent < indent) is { Name: not null } owner)
                {
                    owners[Int32.Parse(argument.Groups["id"].Value)] = owner.Name;
                }
            }
        }

        var misplaced = LogMethods()
            .Where(entry => !(owners.TryGetValue(entry.Attribute.EventId, out var owner) && String.Equals(owner, entry.Type.Name, StringComparison.Ordinal)))
            .Select(entry => $"{entry.Type.Name}.{entry.Name} ({entry.Attribute.EventId})")
            .ToList();

        Assert.NotEmpty(owners);
        Assert.Empty(misplaced);
    }

    /// <summary>
    /// Runs compare-logs.sh from the repository root on two logs given as text, as the deployment review does.
    /// </summary>
    static async Task<(int ExitCode, string Output)> RunTheLogReviewAsync(string previous, string current)
    {
        var folder = Directory.CreateTempSubdirectory("adwh-compare-logs-").FullName;

        try
        {
            File.WriteAllText(Path.Combine(folder, "old.txt"), previous);
            File.WriteAllText(Path.Combine(folder, "new.txt"), current);
            var startInfo = new ProcessStartInfo("bash")
            {
                WorkingDirectory = Path.GetDirectoryName(Ui.UiSourceAuditTests.SourceRoot())!,
                RedirectStandardOutput = true,
                ArgumentList = { Path.Combine("src", "scripts", "compare-logs.sh"), Path.Combine(folder, "old.txt"), Path.Combine(folder, "new.txt") }
            };

            using var process = Process.Start(startInfo)!;
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            return (process.ExitCode, output);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    static string LogLine(int id, string name) => $"2026-12-19 00:00:00.000 +01:00 [INF] [EventId:{{ Id: {id}, Name: \"{name}\" }}] step\n";

    [Theory]
    [InlineData(typeof(SystemProcessRunner), "LogProcessOutputReceived")]
    // Its nested SiteEntry class is declared above its log methods, and owns none of them
    [InlineData(typeof(WebSiteHostingService), "LogReverseProxyCreationFailedAdd")]
    public async Task TheLogReview_NamesAnEventsOwner_AsTheCodeDeclaresIt(Type type, string methodName)
    {
        // compare-logs.sh reads the owners with awk: an offset one off would misname every owner, and its own check
        // compares counts only
        var method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance)!;
        var id = method.GetCustomAttribute<LoggerMessageAttribute>()!.EventId;
        var owner = method.DeclaringType!.Name;
        var line = LogLine(id, method.Name);

        var (exitCode, output) = await RunTheLogReviewAsync(line, String.Concat(Enumerable.Repeat(line, 3)));

        Assert.Equal(0, exitCode);
        Assert.Matches($@"{id}\s+{owner}\s+1 -> 3\s", output);
    }

    [Fact]
    public async Task TheLogReview_ComparesTheStartupSequenceById_ShowingItsNames()
    {
        // 0.9.0 prefixed every log method with Log, and so every event name: a boot compared by name came out wholly removed
        // then added, burying the one step that really changed. A continuation line, such as an exception's, carries no
        // EventId and must add no step, whatever "Id: N" its text holds
        var previous = LogLine(BootStartEventId, "ApplicationStarting") + LogLine(1800012, "InstanceCreated") + LogLine(BootEndEventId, "HostingServiceStarted");
        var current = LogLine(BootStartEventId, "LogApplicationStarting") + LogLine(1800012, "LogInstanceCreated") + "System.IO.IOException: failed for SiteId: 77\n"
            + LogLine(1900006, "LogConfigurationLoaded") + LogLine(BootEndEventId, "LogHostingServiceStarted");

        var (exitCode, output) = await RunTheLogReviewAsync(previous, current);
        var startup = output[output.IndexOf("── 4.", StringComparison.Ordinal)..output.IndexOf("── 5.", StringComparison.Ordinal)];

        Assert.Equal(0, exitCode);
        Assert.Equal(["added:   LogConfigurationLoaded"], startup.Split('\n').Select(line => line.Trim()).Where(line => line.StartsWith("added:", StringComparison.Ordinal)));
        Assert.DoesNotContain("removed:", startup, StringComparison.Ordinal);
        // Nor any other section: no event id 77, a new one or a count, comes out of the continuation line
        Assert.DoesNotMatch(@"(?m)^\s*77\s", output);
    }
}

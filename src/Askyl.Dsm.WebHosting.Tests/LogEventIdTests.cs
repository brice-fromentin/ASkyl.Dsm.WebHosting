using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Tests;

public class LogEventIdTests
{
    [Fact]
    public void NoTwoLogMethods_ShareAnEventId()
    {
        var methods = typeof(DsmSession).Assembly
            .GetTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Select(method => (Name: $"{method.DeclaringType!.Name}.{method.Name}", Attribute: method.GetCustomAttribute<LoggerMessageAttribute>()))
            .Where(entry => entry.Attribute is not null)
            .ToList();

        // compare-logs.sh matches log lines across versions by id: a shared id merges two events
        var duplicates = methods
            .GroupBy(entry => entry.Attribute!.EventId)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key}: {String.Join(", ", group.Select(entry => entry.Name))}")
            .ToList();

        // Finding no method at all would pass the check below
        Assert.NotEmpty(methods);
        Assert.Empty(duplicates);
    }

    [Fact]
    public void EveryLogMethod_IsDeclaredWhereTheLogReviewReadsIt()
    {
        // compare-logs.sh names an event's owner from the <Name>Log class whose <Name>Log.cs holds `EventId = N`: an id
        // written another way, or declared elsewhere, would be credited to a neighbour without a word
        var sources = Directory.EnumerateFiles(Path.Combine(Ui.UiSourceAuditTests.SourceRoot(), "Askyl.Dsm.WebHosting.Ui"), "*Log.cs", SearchOption.AllDirectories)
            .GroupBy(Path.GetFileNameWithoutExtension)
            .ToDictionary(group => group.Key!, group => String.Concat(group.Select(File.ReadAllText)));

        var misplaced = typeof(DsmSession).Assembly
            .GetTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Select(method => (Type: method.DeclaringType!, method.Name, Attribute: method.GetCustomAttribute<LoggerMessageAttribute>()))
            .Where(entry => entry.Attribute is not null)
            .Where(entry => !(sources.TryGetValue(entry.Type.Name, out var text) && Regex.IsMatch(text, $@"EventId = {entry.Attribute!.EventId}\b")))
            .Select(entry => $"{entry.Type.Name}.{entry.Name} ({entry.Attribute!.EventId})")
            .ToList();

        Assert.NotEmpty(sources);
        Assert.Empty(misplaced);
    }

    [Fact]
    public async Task TheLogReview_NamesAnEventsOwner_AsTheCodeDeclaresIt()
    {
        // compare-logs.sh reads the owners with awk: an offset one off would misname every owner, and its own check
        // compares counts only
        var method = typeof(SystemProcessRunnerLog).GetMethod(nameof(SystemProcessRunnerLog.ProcessOutputReceived))!;
        var id = method.GetCustomAttribute<LoggerMessageAttribute>()!.EventId;
        var owner = method.DeclaringType!.Name[..^"Log".Length];
        var folder = Directory.CreateTempSubdirectory("adwh-compare-logs-").FullName;

        try
        {
            var line = $"2026-12-19 00:00:00.000 +01:00 [INF] [EventId:{{ Id: {id}, Name: \"{method.Name}\" }}] output\n";
            File.WriteAllText(Path.Combine(folder, "old.txt"), line);
            File.WriteAllText(Path.Combine(folder, "new.txt"), String.Concat(Enumerable.Repeat(line, 3)));
            var startInfo = new ProcessStartInfo("bash")
            {
                WorkingDirectory = Path.GetDirectoryName(Ui.UiSourceAuditTests.SourceRoot())!,
                RedirectStandardOutput = true,
                ArgumentList = { Path.Combine("src", "scripts", "compare-logs.sh"), Path.Combine(folder, "old.txt"), Path.Combine(folder, "new.txt") }
            };

            using var process = Process.Start(startInfo)!;
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            Assert.Equal(0, process.ExitCode);
            Assert.Matches($@"{id}\s+{owner}\s+1 -> 3\s", output);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

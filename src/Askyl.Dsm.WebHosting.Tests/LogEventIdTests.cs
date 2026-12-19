using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using Askyl.Dsm.WebHosting.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Tests;

public partial class LogEventIdTests
{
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

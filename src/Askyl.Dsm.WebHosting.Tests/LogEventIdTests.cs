using System.Reflection;
using System.Text.RegularExpressions;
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
}

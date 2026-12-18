using System.Reflection;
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
}

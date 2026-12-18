using System.Reflection;
using Askyl.Dsm.WebHosting.Constants.Logging;
using Askyl.Dsm.WebHosting.Logging;
using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Tests;

/// <summary>
/// Holds the assembly to what <see cref="LogEventIds"/> claims about it.
/// </summary>
public class LogEventIdRegistryTests
{
    /// <summary>
    /// Width of the block each service owns. Every <c>Base</c> sits on a multiple of it.
    /// </summary>
    const int BlockSize = 1000;

    /// <summary>
    /// The declared ranges, discovered by pairing each <c>XxxBase</c> constant with its <c>XxxLast</c>.
    /// </summary>
    static IReadOnlyList<(string Owner, int Base, int Last)> DeclaredRanges()
    {
        var constants = typeof(LogEventIds)
            .GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(int))
            .ToDictionary(field => field.Name, field => (int)field.GetRawConstantValue()!);

        return [.. constants.Keys
            .Where(name => name.EndsWith("Base", StringComparison.Ordinal))
            .Select(name => name[..^"Base".Length])
            .Select(owner => (Owner: owner, Base: constants[owner + "Base"], Last: constants[owner + "Last"]))
            .OrderBy(range => range.Base)];
    }

    /// <summary>
    /// Every EventId the application assembly actually declares, read from the attribute rather than the source.
    /// </summary>
    static IReadOnlyList<(string Method, int EventId)> DeclaredEventIds()
    {
        return [.. typeof(ILogDsmSession).Assembly
            .GetTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Select(method => (method.Name, Attribute: method.GetCustomAttribute<LoggerMessageAttribute>()))
            .Where(entry => entry.Attribute is not null)
            .Select(entry => (Method: entry.Name, entry.Attribute!.EventId))];
    }

    [Fact]
    public void TheRegistryAndTheAssembly_AreBothNonEmpty()
    {
        // Every assertion below discovers its own inputs: finding nothing would pass them all
        Assert.NotEmpty(DeclaredRanges());
        Assert.NotEmpty(DeclaredEventIds());
    }

    [Fact]
    public void NoTwoLogMethods_ShareAnEventId()
    {
        // compare-logs.sh groups log lines by owning service through these ids: a shared id misgroups them
        var duplicates = DeclaredEventIds()
            .GroupBy(entry => entry.EventId)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key}: {String.Join(", ", group.Select(entry => entry.Method))}")
            .ToList();

        Assert.Empty(duplicates);
    }

    [Fact]
    public void EveryEventId_FallsInsideExactlyOneDeclaredRange()
    {
        var ranges = DeclaredRanges();

        var orphans = DeclaredEventIds()
            .Where(entry => ranges.Count(range => entry.EventId > range.Base && entry.EventId <= range.Last) != 1)
            .Select(entry => $"{entry.EventId} ({entry.Method})")
            .ToList();

        // An id above its range's Last lands here: a log method added without raising Last
        Assert.Empty(orphans);
    }

    [Fact]
    public void NoTwoRanges_Overlap()
    {
        var ranges = DeclaredRanges();

        var overlaps = ranges
            .SelectMany(left => ranges.Where(right => right.Owner != left.Owner
                                                      && right.Base <= left.Last
                                                      && left.Base <= right.Last)
                                      .Select(right => $"{left.Owner} and {right.Owner}"))
            .ToList();

        Assert.Empty(overlaps);
    }

    [Fact]
    public void EveryRange_StaysInsideTheBlockItsBaseNames()
    {
        // One thousand-wide block per service: a lowered Base passes every other check here
        var wrong = DeclaredRanges()
            .Where(range => range.Base % BlockSize != 0 || range.Last <= range.Base || range.Last - range.Base >= BlockSize)
            .Select(range => $"{range.Owner}: {range.Base}..{range.Last}")
            .ToList();

        Assert.Empty(wrong);
    }

    [Fact]
    public void EveryRange_EndsAtTheHighestIdItActuallyUses()
    {
        var ids = DeclaredEventIds();

        var wrong = DeclaredRanges()
            .Select(range => (range.Owner, range.Last, Used: ids.Where(entry => entry.EventId > range.Base && entry.EventId <= range.Last)
                                                                .Select(entry => entry.EventId)
                                                                .ToList()))
            .Where(range => range.Used.Count == 0 || range.Used.Max() != range.Last)
            .Select(range => range.Used.Count == 0
                ? $"{range.Owner}: declared through {range.Last}, uses nothing"
                : $"{range.Owner}: declared through {range.Last}, highest used is {range.Used.Max()}")
            .ToList();

        // Catches a deleted log method, whose range would still claim ids that no longer exist
        Assert.Empty(wrong);
    }
}

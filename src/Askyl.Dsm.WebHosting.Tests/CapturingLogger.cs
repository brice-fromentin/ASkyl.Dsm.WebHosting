using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Tests;

/// <summary>
/// Records the messages a service logs, so a test can assert on what a log reader would see.
/// </summary>
/// <remarks>
/// Not a mock: a mock's <c>IsEnabled</c> is false, so nothing is logged.
/// </remarks>
public sealed class CapturingLogger<T> : ILogger<T>
{
    // The level too: a log review counts severities
    public List<(LogLevel Level, int EventId, string Message)> Entries { get; } = [];

    public List<string> Messages => [.. Entries.Select(entry => entry.Message)];

    public List<int> EventIds => [.. Entries.Select(entry => entry.EventId)];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => Entries.Add((logLevel, eventId.Id, formatter(state, exception)));
}

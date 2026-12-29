using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Askyl.Dsm.WebHosting.Tests;

/// <summary>
/// Every exception thrown whose message holds a text, caught or not: a debugger stops on some of those the code handles.
/// </summary>
public sealed class ThrownExceptions : IDisposable
{
    private readonly string _text;

    public ConcurrentQueue<Exception> Seen { get; } = [];

    public ThrownExceptions(string text)
    {
        _text = text;
        AppDomain.CurrentDomain.FirstChanceException += Note;
    }

    public void Dispose() => AppDomain.CurrentDomain.FirstChanceException -= Note;

    private void Note(object? sender, FirstChanceExceptionEventArgs thrown)
    {
        if (thrown.Exception.Message.Contains(_text, StringComparison.Ordinal))
        {
            Seen.Enqueue(thrown.Exception);
        }
    }
}

using System.Collections.Concurrent;
using Serilog.Core;
using Serilog.Events;

namespace Askyl.Dsm.WebHosting.Ui.Infrastructure;

/// <summary>
/// Sends each hosted site's output to a log of its own, opened at its first line.
/// </summary>
/// <param name="openLog">Opens the log of the account it is given.</param>
internal sealed class SiteLogSink(Func<string, Logger> openLog) : ILogEventSink, IDisposable
{
    #region Constants

    /// <summary>
    /// The property naming the site's account, as the keeper's output event carries it.
    /// </summary>
    private const string AccountProperty = "Account";

    #endregion

    private readonly ConcurrentDictionary<string, Lazy<Logger>> _logs = new(StringComparer.Ordinal);

    public void Emit(LogEvent logEvent)
    {
        if (logEvent.Properties.GetValueOrDefault(AccountProperty) is ScalarValue { Value: string account })
        {
            _logs.GetOrAdd(account, name => new(() => openLog(name))).Value.Write(logEvent);
        }
    }

    public void Dispose()
    {
        foreach (var log in _logs.Values)
        {
            log.Value.Dispose();
        }
    }
}

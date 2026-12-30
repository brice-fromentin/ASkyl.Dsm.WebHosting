using System.Globalization;
using System.IO.Pipes;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;

/// <summary>
/// The package's end of the three named pipes it shares with a site's keeper (<c>site.sh</c>). The site's account can
/// write, read and fill them all, so nothing here is trusted or waited for long: it can only misreport that one site.
/// </summary>
/// <remarks>
/// All it logs goes to the site's own file, which <paramref name="log"/> writes and which closes with it: what that
/// account can cause without end must not push the interface's own events out.
/// </remarks>
internal sealed partial class SiteKeeper : ISiteKeeper
{
    #region Constants

    internal const string OrdersPipe = "orders";

    internal const string EventsPipe = "events";

    internal const string OutputPipe = "output";

    internal const string CommandFile = "command";

    /// <summary>
    /// The site's home, where .NET keeps what must outlive a restart: its data protection keys above all.
    /// </summary>
    internal const string HomeFolder = "home";

    private const string HomeVariable = "HOME";

    private const string StartOrder = "start";

    private const string StopOrder = "stop";

    private const string KillOrder = "kill";

    private const string EndOrder = "end";

    private const string ReadyEvent = "ready";

    private const string ExitEvent = "exit";

    private const int EventMaxLength = 64;

    /// <summary>
    /// Longer lines of a site's output are cut into pieces: read whole, one without end would fill the memory.
    /// </summary>
    private const int OutputLineMaxLength = 8 * 1024;

    private const char WordEnd = '\0';

    /// <summary>
    /// An order fits in the pipe at once, unless the site's account filled it.
    /// </summary>
    private const int OrderTimeoutSeconds = 1;

    /// <summary>
    /// Between two reads of the events: a keeper writes a few in its life, its site could write millions.
    /// </summary>
    private const int EventsPauseMilliseconds = 100;

    /// <summary>
    /// Between two reads of the output: never empty, the pipe of a site that writes without end would hold a thread of the
    /// pool, and two such sites the whole interface of a NAS with two cores.
    /// </summary>
    private const int OutputPauseMilliseconds = 1;

    /// <summary>
    /// Between two looks at a site's keeper, which may be killed along with the site: nobody then reports its end.
    /// </summary>
    private const int KeeperCheckSeconds = 5;

    /// <summary>
    /// Given to a process whose end nobody reported, its keeper having gone first.
    /// </summary>
    internal const int UnknownExitCode = -1;

    #endregion

    private readonly ILoggerFactory _log;
    private readonly ILogger<SiteKeeper> _logger;
    private readonly string _account;
    private readonly string _folder;
    private readonly PipeStream? _orders;
    private readonly PipeStream? _events;
    private readonly PipeStream? _output;
    private readonly CancellationTokenSource _closed = new();
    private volatile SiteProcess? _process;
    private volatile int _keeperId;
    private int _lastRun;

    internal SiteKeeper(ILoggerFactory log, string account, string folder)
    {
        _log = log;
        _logger = log.CreateLogger<SiteKeeper>();
        _account = account;
        _folder = folder;

        if (!Directory.Exists(folder))
        {
            return;
        }

        // The orders last: opening them is what a waiting keeper waits for, and it reports at once
        _events = OpenPipe(EventsPipe, PipeDirection.In);
        _output = OpenPipe(OutputPipe, PipeDirection.In);
        _orders = OpenPipe(OrdersPipe, PipeDirection.Out);

        // They read as long as the site exists: not with the session and culture of whoever opened it, nor on its thread,
        // which a site that writes without end would never give back
        using (ExecutionContext.SuppressFlow())
        {
            _ = Task.Run(() => ReadLinesAsync(_events, EventMaxLength, EventsPauseMilliseconds, OnEvent));
            _ = Task.Run(() => ReadLinesAsync(_output, OutputLineMaxLength, OutputPauseMilliseconds, LogOutput));
        }
    }

    public event EventHandler? Ready;

    /// <summary>
    /// Asked of the kernel each time: a keeper killed by hand, or by its own site, says nothing.
    /// </summary>
    public bool IsReady => PosixCalls.ProcessExists(_keeperId);

    public IProcessHandle Start(SiteCommand command)
    {
        ThrowIfGone();
        WriteCommand(command);

        var process = new SiteProcess(this, _keeperId, ++_lastRun);
        _process = process;
        Order($"{StartOrder} {process.Run}");

        return process;
    }

    public void Dismiss()
    {
        try
        {
            Order(EndOrder);
        }
        catch (IOException ex)
        {
            LogKeeperLost(ex, _account);
        }

        _keeperId = 0;
    }

    /// <summary>
    /// Lets go of the pipes: a keeper still there stops its site, and waits for the package to open them again.
    /// </summary>
    public void Dispose()
    {
        _closed.Cancel();
        _orders?.Dispose();
        _events?.Dispose();
        _output?.Dispose();
        _log.Dispose();
    }

    /// <summary>
    /// Opened both ways, so neither the opening nor a read waits for a keeper that is not there. The other end sees the
    /// pipe closed when this process ends, however it does.
    /// </summary>
    private AnonymousPipeClientStream OpenPipe(string name, PipeDirection direction)
    {
        using var file = File.OpenHandle(Path.Combine(_folder, name), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        var pipe = new SafePipeHandle(file.DangerousGetHandle(), ownsHandle: true);
        file.SetHandleAsInvalid();

        return new(direction, pipe);
    }

    /// <summary>
    /// The keeper reads the command at each start: renamed into place, it is never read half written.
    /// </summary>
    private void WriteCommand(SiteCommand command)
    {
        var content = new StringBuilder();

        foreach (var word in (string[])[
            command.WorkingDirectory,
            command.Program,
            command.Application,
            $"{HomeVariable}={Path.Combine(_folder, HomeFolder)}",
            .. command.Environment.Select(variable => $"{variable.Key}={variable.Value}")])
        {
            // It ends a word: one inside a value would start another
            content.Append(word.Replace(WordEnd.ToString(), String.Empty, StringComparison.Ordinal)).Append(WordEnd);
        }

        var path = Path.Combine(_folder, CommandFile);
        var written = $"{path}.new";
        File.WriteAllText(written, content.ToString());
        File.Move(written, path, overwrite: true);
    }

    /// <summary>
    /// Bounded: the site's account can stop its keeper and fill the pipe, and a write would then hold the site's lock, and
    /// the package's stop, for ever. That keeper is one that is gone.
    /// </summary>
    private void Order(string order)
    {
        ThrowIfGone();
        LogOrderSent(order, _account);
        using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(OrderTimeoutSeconds));

        try
        {
            _orders!.WriteAsync(Encoding.ASCII.GetBytes($"{order}\n"), patience.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (OperationCanceledException ex)
        {
            _keeperId = 0;
            throw new IOException($"The keeper of {_account} takes no order", ex);
        }
    }

    private void ThrowIfGone()
    {
        if (!IsReady)
        {
            throw new IOException($"The keeper of {_account} is not there");
        }
    }

    private void OnEvent(string line)
    {
        switch (line.Split(' '))
        {
            // One that is not there is the site's invention: each would run a start again, in the interface's own log
            case [ReadyEvent, var id] when Int32.TryParse(id, out var keeperId) && PosixCalls.ProcessExists(keeperId):
                LogKeeperReady(_account, keeperId);
                // A keeper that arrives has no site yet: the one before it, gone, took its own along. Ended before this one
                // counts as there, or a site it was just given would end instead
                _process?.EndWith(UnknownExitCode);
                _keeperId = keeperId;
                Ready?.Invoke(this, EventArgs.Empty);
                break;
            case [ExitEvent, var run, var code] when Int32.TryParse(code, out var exitCode):
                // The end of an earlier run can still be on its way when the next one starts
                if (_process is { } process && run == process.Run.ToString(CultureInfo.InvariantCulture))
                {
                    process.EndWith(exitCode);
                }

                break;
            default:
                LogUnknownEvent(_account, line);
                break;
        }
    }

    /// <summary>
    /// Hands over each line, cut past its longest allowed length, until the pipe is closed.
    /// </summary>
    private async Task ReadLinesAsync(PipeStream pipe, int maxLength, int pauseMilliseconds, Action<string> onLine)
    {
        var buffer = new byte[maxLength];
        var used = 0;

        try
        {
            while (true)
            {
                var read = await pipe.ReadAsync(buffer.AsMemory(used), _closed.Token).ConfigureAwait(false);

                if (read == 0)
                {
                    return;
                }

                used += read;
                var start = 0;

                while (buffer.AsSpan(start, used - start).IndexOf((byte)'\n') is >= 0 and var length)
                {
                    onLine(Encoding.UTF8.GetString(buffer, start, length));
                    start += length + 1;
                }

                if (start == 0 && used == maxLength)
                {
                    onLine(Encoding.UTF8.GetString(buffer));
                    start = used;
                }

                used -= start;
                Buffer.BlockCopy(buffer, start, buffer, 0, used);
                await Task.Delay(pauseMilliseconds, _closed.Token).ConfigureAwait(false);
            }
        }
        catch (Exception) when (_closed.IsCancellationRequested)
        {
            // Closed by Dispose
        }
        catch (Exception ex)
        {
            LogPipeFailed(ex, _account);
        }
    }

    /// <summary>
    /// The site the keeper last started, as the package sees it: from what the keeper reports, and nothing else.
    /// </summary>
    private sealed class SiteProcess(SiteKeeper keeper, int keeperId, int run) : IProcessHandle
    {
        private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal int Run => run;

        public bool HasExited => _exit.Task.IsCompleted || !PosixCalls.ProcessExists(keeperId);

        public int ExitCode => _exit.Task.IsCompleted ? _exit.Task.Result : UnknownExitCode;

        public void SendGracefulShutdownSignal() => keeper.Order(StopOrder);

        public async Task WaitForExitAsync(CancellationToken cancellationToken)
        {
            while (!HasExited)
            {
                await ((Task)_exit.Task).WaitAsync(TimeSpan.FromSeconds(KeeperCheckSeconds), cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        public void Kill() => keeper.Order(KillOrder);

        internal void EndWith(int exitCode) => _exit.TrySetResult(exitCode);
    }

    #region Logging

    /// <summary>
    /// Logs a line a hosted site wrote, on its standard output or error.
    /// </summary>
    [LoggerMessage(EventId = 2500002, Level = LogLevel.Information, Message = "{Account}: {Line}")]
    private partial void LogSiteOutput(string account, string line);

    private void LogOutput(string line) => LogSiteOutput(_account, line);

    /// <summary>
    /// Logs a keeper DSM started, or that found the package back.
    /// </summary>
    [LoggerMessage(EventId = 2500004, Level = LogLevel.Information, Message = "The keeper of {Account} is ready (process {ProcessId})")]
    private partial void LogKeeperReady(string account, int processId);

    /// <summary>
    /// Logs an order sent to a keeper.
    /// </summary>
    [LoggerMessage(EventId = 2500005, Level = LogLevel.Debug, Message = "Order '{Order}' to the keeper of {Account}")]
    private partial void LogOrderSent(string order, string account);

    /// <summary>
    /// Logs a line no keeper writes, so one the site itself wrote.
    /// </summary>
    [LoggerMessage(EventId = 2500006, Level = LogLevel.Warning, Message = "Unknown event from the keeper of {Account}: {Line}")]
    private partial void LogUnknownEvent(string account, string line);

    /// <summary>
    /// Logs that a keeper's pipe can no longer be read: the site's state is unknown from then on.
    /// </summary>
    [LoggerMessage(EventId = 2500007, Level = LogLevel.Error, Message = "The pipes of {Account} can no longer be read")]
    private partial void LogPipeFailed(Exception ex, string account);

    /// <summary>
    /// Logs a keeper that went away, or stopped listening, before it was sent away.
    /// </summary>
    [LoggerMessage(EventId = 2500008, Level = LogLevel.Debug, Message = "The keeper of {Account} was already gone")]
    private partial void LogKeeperLost(Exception ex, string account);

    #endregion
}

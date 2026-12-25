using System.Globalization;
using System.IO.Pipes;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Askyl.Dsm.WebHosting.Tools.Infrastructure;

/// <summary>
/// The package's end of the three named pipes it shares with a site's keeper (<c>site.sh</c>). What comes back is
/// written under the site's account, so nothing in it is trusted: it can only misreport that one site.
/// </summary>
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
    /// The id of the output event below: the application's logging writes it to the site's own file.
    /// </summary>
    internal const int SiteOutputEventId = 2500002;

    /// <summary>
    /// Given to a process whose end nobody reported, its keeper having gone first.
    /// </summary>
    internal const int UnknownExitCode = -1;

    #endregion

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

    internal SiteKeeper(ILogger<SiteKeeper> logger, string account, string folder)
    {
        _logger = logger;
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

        // They read as long as the site exists: not with the session and culture of whoever opened it
        using (ExecutionContext.SuppressFlow())
        {
            _ = ReadLinesAsync(_events, EventMaxLength, OnEvent);
            _ = ReadLinesAsync(_output, OutputLineMaxLength, LogOutput);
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
        Order(EndOrder);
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

    private void Order(string order)
    {
        ThrowIfGone();
        LogOrderSent(order, _account);
        _orders!.Write(Encoding.ASCII.GetBytes($"{order}\n"));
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
            case [ReadyEvent, var id] when Int32.TryParse(id, out var keeperId):
                LogKeeperReady(_account, keeperId);
                _keeperId = keeperId;
                // A keeper that arrives has no site yet: the one before it, gone, took its own along
                _process?.EndWith(UnknownExitCode);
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
    private async Task ReadLinesAsync(PipeStream pipe, int maxLength, Action<string> onLine)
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

        public event EventHandler? Exited
        {
            add => _ = RaiseAsync(value);
            remove { }
        }

        internal int Run => run;

        /// <summary>
        /// The keeper's: the site's own is not known here.
        /// </summary>
        public int Id => keeperId;

        public bool HasExited => _exit.Task.IsCompleted || !PosixCalls.ProcessExists(keeperId);

        public int ExitCode => _exit.Task.IsCompleted ? _exit.Task.Result : UnknownExitCode;

        public void SendGracefulShutdownSignal() => keeper.Order(StopOrder);

        public Task WaitForExitAsync(CancellationToken cancellationToken) => _exit.Task.WaitAsync(cancellationToken);

        public void Kill() => keeper.Order(KillOrder);

        public void Dispose()
        {
        }

        internal void EndWith(int exitCode) => _exit.TrySetResult(exitCode);

        private async Task RaiseAsync(EventHandler? handler)
        {
            await _exit.Task.ConfigureAwait(false);
            handler?.Invoke(this, EventArgs.Empty);
        }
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

    #endregion
}

using System.Diagnostics;
using Askyl.Dsm.WebHosting.Constants.Application;

namespace Askyl.Dsm.WebHosting.Tools.Infrastructure;

/// <summary>
/// The sites' folders, under the package's var: <c>sites/&lt;account&gt;</c>, which only the package and that account can
/// enter, DSM's own access control saying so.
/// </summary>
/// <param name="logger">The interface's own.</param>
/// <param name="openLog">Opens the log of the account it is given, in <see cref="LogsFolder"/>.</param>
/// <param name="varDirectory">The package's var folder on the NAS, null elsewhere.</param>
public sealed partial class SiteKeepers(ILogger<SiteKeepers> logger, Func<string, ILoggerFactory> openLog, string? varDirectory) : ISiteKeepers
{
    #region Constants

    internal const string SitesFolder = "sites";

    /// <summary>
    /// One log per site, <c>&lt;account&gt;-&lt;date&gt;.txt</c>.
    /// </summary>
    internal const string LogsFolder = $"{LogConstants.LogsDirectoryName}/{SitesFolder}";

    private const char LogDateSeparator = '-';

    /// <summary>
    /// A folder still being made: renamed once whole, so an interrupted creation is never taken for a folder.
    /// </summary>
    private const string UnfinishedExtension = ".new";

    /// <summary>
    /// Of what a tool says when it fails: rm has a line for each file, and a site can leave millions.
    /// </summary>
    private const int ToolMessageMaxLength = 1024;

    private const string AclTool = "/usr/syno/bin/synoacltool";

    private const string DeleteTool = "/bin/rm";

    private const int DeleteTimeoutSeconds = 30;

    private const string AccountsFile = "/etc/passwd";

    private const char AccountFieldSeparator = ':';

    /// <summary>
    /// Everything but changing the permissions, on the folder and all it holds.
    /// </summary>
    private const string FullAccess = "allow:rwxpdDaARWc--:fd--";

    private const string ReadAccess = "allow:r-x---a-R-c--:fd--";

    /// <summary>
    /// Entered by every site's account, each of which then reaches its own folder only; listed by none.
    /// </summary>
    private const UnixFileMode SitesFolderMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    #endregion

    /// <summary>
    /// How long a deletion is waited for, the other sites being locked meanwhile: a site can fill its home, or go on writing
    /// in it. The folder is out of the way by then, and what is left of it goes at the package's next start (start-stop-status).
    /// </summary>
    internal TimeSpan DeleteTimeout { get; init; } = TimeSpan.FromSeconds(DeleteTimeoutSeconds);

    public bool IsAvailable => varDirectory is not null && File.Exists(AclTool);

    public bool HasAccount(string account)
        => account.Length != 0 && File.ReadLines(AccountsFile).Any(line => line.StartsWith($"{account}{AccountFieldSeparator}", StringComparison.Ordinal));

    public async Task CreateFolderAsync(string account, CancellationToken cancellationToken = default)
    {
        var folder = GetFolder(account);

        if (Directory.Exists(folder))
        {
            return;
        }

        var unfinished = folder + UnfinishedExtension;
        await DeleteAsync(unfinished, cancellationToken);

        var sites = Directory.CreateDirectory(Path.GetDirectoryName(folder)!).FullName;

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(sites, SitesFolderMode);
        }

        Directory.CreateDirectory(unfinished);
        CreatePipes(unfinished);

        var home = Directory.CreateDirectory(Path.Combine(unfinished, SiteKeeper.HomeFolder)).FullName;

        // The package first: a folder's first entry puts it under DSM's control, and shuts out whoever has none
        await AllowAsync(home, Environment.UserName, FullAccess, cancellationToken);
        await AllowAsync(home, account, FullAccess, cancellationToken);
        await AllowAsync(unfinished, Environment.UserName, FullAccess, cancellationToken);
        await AllowAsync(unfinished, account, ReadAccess, cancellationToken);

        Directory.Move(unfinished, folder);
        LogFolderCreated(account);
    }

    public async Task DeleteFolderAsync(string account)
    {
        // Without a name, it would be every site's
        ArgumentException.ThrowIfNullOrEmpty(account);

        var folder = GetFolder(account);
        var logs = Path.Combine(varDirectory ?? String.Empty, LogsFolder);

        // Another account's name may start with this whole one: only the date may follow it
        foreach (var file in Directory.Exists(logs) ? Directory.GetFiles(logs, $"{account}{LogDateSeparator}*") : [])
        {
            if (Path.GetFileName(file).LastIndexOf(LogDateSeparator) == account.Length)
            {
                File.Delete(file);
            }
        }

        using var patience = new CancellationTokenSource(DeleteTimeout);

        if (Directory.Exists(folder))
        {
            // Out of the way at once, whatever the site closed in it with chmod, which then stays on disk
            var deleted = $"{folder}.{Guid.NewGuid():N}";
            Directory.Move(folder, deleted);
            await DeleteAsync(deleted, patience.Token);
        }

        // Left by a creation that failed: nothing else would come back to it, as no account's name is given twice
        await DeleteAsync(folder + UnfinishedExtension, patience.Token);
    }

    public ISiteKeeper Open(string account)
        => new SiteKeeper(openLog(account), account, account.Length == 0 ? String.Empty : GetFolder(account));

    internal static void CreatePipes(string folder)
    {
        PosixCalls.CreateNamedPipe(Path.Combine(folder, SiteKeeper.OrdersPipe));
        PosixCalls.CreateNamedPipe(Path.Combine(folder, SiteKeeper.EventsPipe));
        PosixCalls.CreateNamedPipe(Path.Combine(folder, SiteKeeper.OutputPipe));
    }

    private string GetFolder(string account) => Path.Combine(varDirectory ?? String.Empty, SitesFolder, account);

    /// <summary>
    /// With rm, never Directory.Delete: a process of the site's account can swap a folder of its home for a link while it
    /// is being deleted, and .NET would follow it into the package's own files.
    /// </summary>
    private static Task DeleteAsync(string folder, CancellationToken cancellationToken) => RunAsync(DeleteTool, ["-rf", "--", folder], cancellationToken);

    private static Task AllowAsync(string path, string account, string access, CancellationToken cancellationToken)
        => RunAsync(AclTool, ["-add", path, $"user:{account}:{access}"], cancellationToken);

    private static async Task RunAsync(string tool, string[] arguments, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = Process.Start(new ProcessStartInfo(tool, arguments) { RedirectStandardOutput = true, RedirectStandardError = true }) ?? throw new InvalidOperationException($"{tool} did not start");
        var output = ReadStartAsync(process.StandardOutput, cancellationToken);
        var error = ReadStartAsync(process.StandardError, cancellationToken);
        await process.WaitForExitAsync(cancellationToken);

        if (process.ExitCode != 0)
        {
            throw new IOException($"{tool} {String.Join(' ', arguments)} failed (exit code {process.ExitCode}): {await output}{await error}");
        }
    }

    /// <summary>
    /// Reads to the end, or the tool would wait for a reader, and keeps the start.
    /// </summary>
    private static async Task<string> ReadStartAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var start = new char[ToolMessageMaxLength];
        var length = await reader.ReadBlockAsync(start, cancellationToken);
        await reader.BaseStream.CopyToAsync(Stream.Null, cancellationToken);

        return new(start, 0, length);
    }

    #region Logging

    /// <summary>
    /// Logs the creation of the folder shared with a site's keeper.
    /// </summary>
    [LoggerMessage(EventId = 2600005, Level = LogLevel.Information, Message = "Folder of {Account} created")]
    private partial void LogFolderCreated(string account);

    #endregion
}

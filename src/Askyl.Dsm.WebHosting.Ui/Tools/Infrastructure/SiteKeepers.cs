using System.Diagnostics;
using System.Globalization;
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

    private const string KeeperScript = ApplicationConstants.PackageDirectory + "/target/bin/site.sh";

    private const string AclTool = "/usr/syno/bin/synoacltool";

    private const string DeleteTool = "/bin/rm";

    private const string AccountsFile = "/etc/passwd";

    private const char AccountFieldSeparator = ':';

    private const int AccountIdField = 2;

    private const string ProcessesFolder = "/proc";

    private const string ProcessStatusFile = "status";

    /// <summary>
    /// The first process, which is always there and never this account's.
    /// </summary>
    private const string FirstProcess = "1";

    /// <summary>
    /// The line of a process's status naming its accounts: real, effective, saved, and for files.
    /// </summary>
    private const string ProcessAccountsField = "Uid:";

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

    public bool IsAvailable => varDirectory is not null && File.Exists(AclTool);

    public int? FindAccountId(string account)
    {
        foreach (var line in File.ReadLines(AccountsFile))
        {
            var fields = line.Split(AccountFieldSeparator);

            if (fields.Length > AccountIdField && fields[0] == account && Int32.TryParse(fields[AccountIdField], out var id))
            {
                return id;
            }
        }

        return null;
    }

    public IReadOnlyList<int> FindProcesses(string account)
        => FindAccountId(account) is { } accountId ? FindProcesses(ProcessesFolder, accountId) : [];

    internal static List<int> FindProcesses(string processesFolder, int accountId)
    {
        // Linux can be set to show an account its own processes only: finding none would then prove nothing
        if (!File.Exists(Path.Combine(processesFolder, FirstProcess, ProcessStatusFile)))
        {
            throw new IOException($"{processesFolder} does not show the processes of other accounts");
        }

        List<int> found = [];
        var id = accountId.ToString(CultureInfo.InvariantCulture);

        foreach (var folder in Directory.EnumerateDirectories(processesFolder))
        {
            if (!Int32.TryParse(Path.GetFileName(folder), out var processId))
            {
                continue;
            }

            try
            {
                var accounts = File.ReadLines(Path.Combine(folder, ProcessStatusFile)).FirstOrDefault(line => line.StartsWith(ProcessAccountsField, StringComparison.Ordinal));

                if (accounts?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains(id) == true)
                {
                    found.Add(processId);
                }
            }
            catch (IOException)
            {
                // Ended since it was listed
            }
        }

        return found;
    }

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

        if (Directory.Exists(folder))
        {
            // Out of the way at once, whatever the site closed in it with chmod, which then stays on disk
            var deleted = $"{folder}.{Guid.NewGuid():N}";
            Directory.Move(folder, deleted);
            await DeleteAsync(deleted, CancellationToken.None);
        }

        // Left by a creation that failed: nothing else would come back to it, as no account's name is given twice
        await DeleteAsync(folder + UnfinishedExtension, CancellationToken.None);
    }

    /// <summary>
    /// By the package's link rather than its path on the volume, which moving the package changes. Silent once the package
    /// is gone: its uninstall cannot remove DSM's task.
    /// </summary>
    /// <remarks>
    /// DSM runs it with the environment of the web request that asked for it, the administrator's session cookie included
    /// (measured on DSM 7.2.2). The keeper gets none of it, and comes once DSM's own shell, which holds it too and runs as
    /// the same account, is gone.
    /// </remarks>
    public string GetTaskScript(string account)
        => $"( [ -f {KeeperScript} ] || exit; while kill -0 $PPID; do sleep 0.05; done; exec env -i PATH=\"$PATH\" setsid nohup /bin/bash {KeeperScript} {ApplicationConstants.PackageDirectory}/var/{SitesFolder}/{account} ) < /dev/null > /dev/null 2>&1 &";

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
        using var process = Process.Start(new ProcessStartInfo(tool, arguments) { RedirectStandardOutput = true, RedirectStandardError = true }) ?? throw new InvalidOperationException($"{tool} did not start");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);

        if (process.ExitCode != 0)
        {
            throw new IOException($"{tool} {String.Join(' ', arguments)} failed (exit code {process.ExitCode}): {await output}{await error}");
        }
    }

    #region Logging

    /// <summary>
    /// Logs the creation of the folder shared with a site's keeper.
    /// </summary>
    [LoggerMessage(EventId = 2600005, Level = LogLevel.Information, Message = "Folder of {Account} created")]
    private partial void LogFolderCreated(string account);

    #endregion
}

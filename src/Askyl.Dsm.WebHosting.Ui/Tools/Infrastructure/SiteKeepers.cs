using System.Diagnostics;
using Askyl.Dsm.WebHosting.Constants.Application;

namespace Askyl.Dsm.WebHosting.Tools.Infrastructure;

/// <summary>
/// The sites' folders, under the package's var: <c>sites/&lt;account&gt;</c>, which only the package and that account can
/// enter, DSM's own access control saying so.
/// </summary>
public sealed partial class SiteKeepers(ILogger<SiteKeepers> logger, ILoggerFactory loggerFactory, string? varDirectory) : ISiteKeepers
{
    #region Constants

    internal const string SitesFolder = "sites";

    /// <summary>
    /// A folder still being made: renamed once whole, so an interrupted creation is never taken for a folder.
    /// </summary>
    private const string UnfinishedExtension = ".new";

    private const string KeeperScript = ApplicationConstants.PackageDirectory + "/target/bin/site.sh";

    private const string AclTool = "/usr/syno/bin/synoacltool";

    private const string AccountsFile = "/etc/passwd";

    private const char AccountFieldSeparator = ':';

    private const int AccountIdField = 2;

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

    public async Task CreateFolderAsync(string account, bool renew, CancellationToken cancellationToken = default)
    {
        var folder = GetFolder(account);

        if (Directory.Exists(folder) && !renew)
        {
            return;
        }

        var unfinished = folder + UnfinishedExtension;
        Delete(folder);
        Delete(unfinished);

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

    public void DeleteFolder(string account) => Delete(GetFolder(account));

    /// <summary>
    /// By the package's link rather than its path on the volume, which moving the package changes. Silent once the package
    /// is gone: its uninstall cannot remove DSM's task. Replaced by the keeper, no shell of DSM's stays behind it.
    /// </summary>
    public string GetTaskScript(string account)
        => $"( [ ! -f {KeeperScript} ] || exec setsid nohup /bin/bash {KeeperScript} {ApplicationConstants.PackageDirectory}/var/{SitesFolder}/{account} ) < /dev/null > /dev/null 2>&1 &";

    public ISiteKeeper Open(string account)
        => new SiteKeeper(loggerFactory.CreateLogger<SiteKeeper>(), account, account.Length == 0 ? String.Empty : GetFolder(account));

    internal static void CreatePipes(string folder)
    {
        PosixCalls.CreateNamedPipe(Path.Combine(folder, SiteKeeper.OrdersPipe));
        PosixCalls.CreateNamedPipe(Path.Combine(folder, SiteKeeper.EventsPipe));
        PosixCalls.CreateNamedPipe(Path.Combine(folder, SiteKeeper.OutputPipe));
    }

    private string GetFolder(string account) => Path.Combine(varDirectory ?? String.Empty, SitesFolder, account);

    private static void Delete(string folder)
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task AllowAsync(string path, string account, string access, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(AclTool, ["-add", path, $"user:{account}:{access}"]) { RedirectStandardOutput = true, RedirectStandardError = true };
        using var tool = Process.Start(start) ?? throw new InvalidOperationException($"{AclTool} did not start");
        var output = tool.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = tool.StandardError.ReadToEndAsync(cancellationToken);
        await tool.WaitForExitAsync(cancellationToken);

        if (tool.ExitCode != 0)
        {
            throw new IOException($"{AclTool} refused {account} on {path} (exit code {tool.ExitCode}): {await output}{await error}");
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

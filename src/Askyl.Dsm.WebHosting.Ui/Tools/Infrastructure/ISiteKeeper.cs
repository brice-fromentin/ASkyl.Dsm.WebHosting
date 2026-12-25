namespace Askyl.Dsm.WebHosting.Tools.Infrastructure;

/// <summary>
/// What a site runs: the program, the one argument it gets whatever that holds, its folder and its variables.
/// </summary>
public sealed record SiteCommand(string Program, string Application, string WorkingDirectory, IReadOnlyDictionary<string, string> Environment);

/// <summary>
/// One site's keeper, the script DSM runs as the site's own account: the package cannot start or signal a process of
/// another account, so it asks the keeper.
/// </summary>
public interface ISiteKeeper : IDisposable
{
    /// <summary>
    /// Whether the keeper is there, waiting for orders.
    /// </summary>
    bool IsReady { get; }

    /// <summary>
    /// Raised each time a keeper arrives: when DSM runs its task, and when it finds the package back.
    /// </summary>
    event EventHandler? Ready;

    /// <summary>
    /// Has the keeper start the site. One that cannot start exits at once.
    /// </summary>
    IProcessHandle Start(SiteCommand command);

    /// <summary>
    /// Ends the keeper, and the site with it, if it is still there: only DSM's task brings another.
    /// </summary>
    void Dismiss();
}

/// <summary>
/// The folders the package shares with its sites' keepers, one per account.
/// </summary>
public interface ISiteKeepers
{
    /// <summary>
    /// False outside DSM, where a site has no account to run under.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>
    /// The id of a local DSM account, or null when there is none of that name.
    /// </summary>
    int? FindAccountId(string account);

    /// <summary>
    /// The processes running as an account, its keeper's included.
    /// </summary>
    IReadOnlyList<int> FindProcesses(string account);

    /// <summary>
    /// Creates the folder only this package and the account can enter; one already there is kept, unless
    /// <paramref name="renew"/> asks for a new one, as an account created again needs.
    /// </summary>
    Task CreateFolderAsync(string account, bool renew, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes the folder and the site's own log files.
    /// </summary>
    Task DeleteFolderAsync(string account);

    /// <summary>
    /// What the account's DSM task runs: its keeper, detached so the task ends at once.
    /// </summary>
    string GetTaskScript(string account);

    /// <summary>
    /// Opens the way to an account's keeper; without an account or its folder, one that is never ready.
    /// </summary>
    ISiteKeeper Open(string account);
}

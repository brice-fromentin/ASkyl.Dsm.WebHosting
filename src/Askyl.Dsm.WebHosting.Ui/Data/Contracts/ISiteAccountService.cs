using Askyl.Dsm.WebHosting.Ui.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Ui.Data.Results;

namespace Askyl.Dsm.WebHosting.Ui.Data.Contracts;

/// <summary>
/// The DSM account each site runs as, with an administrator's session: DSM alone can create one, and start a process
/// under it.
/// </summary>
public interface ISiteAccountService
{
    /// <summary>
    /// Makes the account the site's configuration names, with all it needs to run: the folder it shares with the package,
    /// and its application's folder and no other. Creates only what is missing, so each start and each save of an enabled
    /// site ask for it again: a folder replaced since is closed to its site.
    /// </summary>
    Task<ApiResult> PrepareAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default);

    /// <summary>
    /// Has DSM run the task that brings every site's keeper, this one's account once prepared. DSM answers success whatever
    /// becomes of it: only the keeper's arrival tells. Fails when DSM has no such task.
    /// </summary>
    Task<ApiResult> LaunchAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes the previous application's folder from the site's account and gives it the new one's.
    /// </summary>
    Task<ApiResult> MoveAsync(WebSiteConfiguration previous, WebSiteConfiguration site, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the account and all that was made for it, its site ended, going on past what DSM refuses; false when something is left.
    /// </summary>
    Task<bool> RemoveAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default);
}

using Askyl.Dsm.WebHosting.Data.Domain.WebSites;
using Askyl.Dsm.WebHosting.Data.Results;

namespace Askyl.Dsm.WebHosting.Data.Contracts;

/// <summary>
/// The DSM account each site runs as, with an administrator's session: DSM alone can create one, and start a process
/// under it.
/// </summary>
public interface ISiteAccountService
{
    /// <summary>
    /// Makes the account the site's configuration names, with all it needs to run: the folder it shares with the package,
    /// its application's folder and no other, and the DSM task that starts it. Creates only what is missing, so each start
    /// and each save of an enabled site ask for it again: a folder replaced since is closed to its site.
    /// </summary>
    Task<ApiResult> PrepareAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default);

    /// <summary>
    /// Has DSM run the site's task now, once prepared. DSM answers success whatever becomes of it: only the keeper's arrival tells.
    /// </summary>
    Task<ApiResult> LaunchAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fails while a process still runs as the site's account, once its keeper has had time to end them all.
    /// </summary>
    Task<ApiResult> CheckEndedAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes the previous application's folder from the site's account and gives it the new one's.
    /// </summary>
    Task<ApiResult> MoveAsync(WebSiteConfiguration previous, WebSiteConfiguration site, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the account and all that was made for it, its site ended, going on past what DSM refuses; false when something is left.
    /// </summary>
    Task<bool> RemoveAsync(WebSiteConfiguration site, CancellationToken cancellationToken = default);
}

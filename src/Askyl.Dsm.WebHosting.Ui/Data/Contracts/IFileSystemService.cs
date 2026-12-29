using Askyl.Dsm.WebHosting.Ui.Data.Domain.FileSystem;
using Askyl.Dsm.WebHosting.Ui.Data.Results;

namespace Askyl.Dsm.WebHosting.Ui.Data.Contracts;

/// <summary>
/// Facade service for file system operations via Synology FileStation API.
/// </summary>
public interface IFileSystemService
{
    /// <summary>
    /// Gets DSM's shared folders.
    /// </summary>
    Task<ApiResult<List<FsEntry>>> GetSharedFoldersAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a directory's contents, or only its subdirectories with <paramref name="directoryOnly"/>.
    /// </summary>
    Task<ApiResult<List<FsEntry>>> GetDirectoryContentsAsync(string path, bool directoryOnly, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lets the site's account read and write in the application's folder and nowhere else in its shared folder, whatever
    /// the account's groups may do there, and this package read that folder. Everyone else's entries are kept: a folder
    /// beside it with an entry of its own for those groups stays open to the account.
    /// Refused for a dll at the root of its share.
    /// </summary>
    Task<ApiResult> GrantSiteAccessAsync(SiteAccessRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes back what <see cref="GrantSiteAccessAsync"/> gave; false when DSM refused, folders already gone aside.
    /// </summary>
    Task<bool> RevokeSiteAccessAsync(SiteAccessRequest request, CancellationToken cancellationToken = default);
}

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
    /// Gives DSM's http group Read on the application's folder and passage only through each folder up to its share, keeping
    /// other entries; an explicit http entry stays as it is, unless it is this method's passage-only one on the site's folder.
    /// Refused for a dll at the root of its share. Called only once the user has agreed.
    /// </summary>
    Task<ApiResult> GrantSiteAccessAsync(SiteAccessRequest request, CancellationToken cancellationToken = default);
}

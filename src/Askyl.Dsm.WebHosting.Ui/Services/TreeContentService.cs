using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Extensions;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Loads directory content from the server as TreeViewItem objects, with lazy loading support.
/// </summary>
public class TreeContentService(IFileSystemService fileSystemService, ILocalizer localizer)
{
    /// <summary>
    /// Loads a path's child directories as tree items whose own children load on expand.
    /// </summary>
    public async Task<List<TreeViewItem>> LoadChildDirectoriesAsync(string path, Func<string, Task> errorHandler, Func<string, Task<List<TreeViewItem>>> loadChildrenAsync)
    {
        try
        {
            // Directories only: the server filters
            var contentsResult = await fileSystemService.GetDirectoryContentsAsync(path, true);

            if (!contentsResult.Success)
            {
                await errorHandler($"{localizer[LK.Error.FailedToLoadDirectoryContents]}: {contentsResult.Message}");
                return [];
            }

            var contents = contentsResult.Value;

            if (contents is null or { Count: 0 })
            {
                return [];
            }

            var loadingMessage = localizer[LK.Loading.DirectoryContents];

            return contents.ToTreeViewItems(loadChildrenAsync, loadingMessage);
        }
        catch (Exception ex)
        {
            await errorHandler($"{localizer[LK.Error.FailedToLoadDirectoryContents]}: {ex.Message}");

            return [];
        }
    }
}

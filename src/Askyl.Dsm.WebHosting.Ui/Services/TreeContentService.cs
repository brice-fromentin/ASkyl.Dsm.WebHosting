using Askyl.Dsm.WebHosting.Data.Contracts;
using Askyl.Dsm.WebHosting.Globalization;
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

            return [.. contents.Select(f => CreateTreeViewItemWithLazyLoading(f.Path, f.Name, loadChildrenAsync, loadingMessage))];
        }
        catch (Exception ex)
        {
            await errorHandler($"{localizer[LK.Error.FailedToLoadDirectoryContents]}: {ex.Message}");

            return [];
        }
    }

    private static TreeViewItem CreateTreeViewItemWithLazyLoading(string path, string name, Func<string, Task<List<TreeViewItem>>> loadChildrenAsync, string loadingMessage)
    {
        return new(path, name, TreeViewItem.LoadingTreeViewItems(loadingMessage))
        {
            OnExpandedAsync = async args =>
            {
                var result = await loadChildrenAsync(args.CurrentItem.Id);
                args.CurrentItem.Items = result ?? TreeViewItem.LoadingTreeViewItems(loadingMessage);
            }
        };
    }
}

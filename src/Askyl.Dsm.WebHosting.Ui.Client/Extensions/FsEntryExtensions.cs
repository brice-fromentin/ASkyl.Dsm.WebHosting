using Askyl.Dsm.WebHosting.Data.Domain.FileSystem;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Client.Extensions;

/// <summary>
/// Converts FsEntry to TreeViewItem whose children load on expand.
/// </summary>
public static class FsEntryExtensions
{
    extension(List<FsEntry> items)
    {
        /// <summary>
        /// Converts entries to FluentTreeView items whose children load on expand.
        /// </summary>
        /// <param name="loadChildrenAsync">Callback to load child directories when folder is expanded.</param>
        /// <param name="loadingMessage">Text of the placeholder item shown until the children are loaded.</param>
        public List<TreeViewItem> ToTreeViewItems(Func<string, Task<List<TreeViewItem>>> loadChildrenAsync, string loadingMessage)
            => [.. items.Select(f => f.ToTreeViewItemWithLazyLoading(loadChildrenAsync, loadingMessage))];
    }

    extension(FsEntry item)
    {
        /// <summary>
        /// Converts a single FsEntry to a TreeViewItem configured for lazy loading.
        /// </summary>
        /// <param name="loadChildrenAsync">Callback to load child directories when folder is expanded.</param>
        /// <param name="loadingMessage">Text of the placeholder item shown until the children are loaded.</param>
        public TreeViewItem ToTreeViewItemWithLazyLoading(Func<string, Task<List<TreeViewItem>>> loadChildrenAsync, string loadingMessage)
            => new(item.Path, item.Name, TreeViewItem.LoadingTreeViewItems(loadingMessage))
            {
                OnExpandedAsync = async args =>
                {
                    var result = await loadChildrenAsync(args.CurrentItem.Id!);

                    if (result is not null)
                    {
                        args.CurrentItem.Items = [.. result];
                    }
                }
            };
    }
}

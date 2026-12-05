using Microsoft.FluentUI.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Client.Interfaces;

/// <summary>
/// Service for loading directory content as TreeViewItem objects with lazy loading support.
/// </summary>
public interface ITreeContentService
{
    /// <summary>
    /// Loads a path's child directories as tree items whose own children load on expand.
    /// </summary>
    Task<List<TreeViewItem>> LoadChildDirectoriesAsync(string path, Func<string, Task> errorHandler, Func<string, Task<List<TreeViewItem>>> loadChildrenAsync);
}

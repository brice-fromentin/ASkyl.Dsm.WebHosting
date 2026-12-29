using System.Collections.Immutable;
using Askyl.Dsm.WebHosting.Ui.Components.Controls;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.FileSystem;
using Askyl.Dsm.WebHosting.Ui.Extensions;
using Askyl.Dsm.WebHosting.Ui.Globalization;
using Askyl.Dsm.WebHosting.Ui.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.FluentUI.AspNetCore.Components;
using Microsoft.JSInterop;
using IconsRegular16 = Askyl.Dsm.WebHosting.Ui.Icons.Regular.Size16;

namespace Askyl.Dsm.WebHosting.Ui.Components.Dialogs;

public partial class FileSelectionDialog(
    IDialogService dialogService,
    IFileSystemService fileSystemService,
    TreeContentService treeContentService,
    IJSRuntime jsRuntime,
    ILogger<FileSelectionDialog> logger,
    ILocalizer localizer)
{
    #region Constants

    private const long BytesPerKibibyte = 1024L;

    private const long BytesPerMebibyte = BytesPerKibibyte * 1024L;

    private const long BytesPerGibibyte = BytesPerMebibyte * 1024L;

    private const string BytesSuffix = "B";

    private const string KibibytesSuffix = "KiB";

    private const string MebibytesSuffix = "MiB";

    private const string GibibytesSuffix = "GiB";

    /// <summary>
    /// Culture-aware, with thousands grouping.
    /// </summary>
    private const string DecimalFormat = "N2";

    private static readonly ImmutableDictionary<string, Icon> FileIcons = new Dictionary<string, Icon>(StringComparer.Ordinal)
    {
        { ".css", new IconsRegular16.Code() },
        { ".htm", new IconsRegular16.Code() },
        { ".html", new IconsRegular16.Code() },
        { ".js", new IconsRegular16.Code() },
        { ".json", new IconsRegular16.Code() },
        { ".ts", new IconsRegular16.Code() },
        { ".c", new IconsRegular16.CodeBlock() },
        { ".cpp", new IconsRegular16.CodeBlock() },
        { ".cs", new IconsRegular16.CodeBlock() },
        { ".h", new IconsRegular16.CodeBlock() },
        { ".java", new IconsRegular16.CodeBlock() },
        { ".php", new IconsRegular16.CodeBlock() },
        { ".py", new IconsRegular16.CodeBlock() },
        { ".vb", new IconsRegular16.CodeBlock() },
        { ".log", new IconsRegular16.Document() },
        { ".md", new IconsRegular16.Document() },
        { ".txt", new IconsRegular16.Document() },
        { ".pdf", new IconsRegular16.DocumentPdf() },
        { ".cfg", new IconsRegular16.DocumentSettings() },
        { ".config", new IconsRegular16.DocumentSettings() },
        { ".ini", new IconsRegular16.DocumentSettings() },
        { ".xml", new IconsRegular16.DocumentSettings() },
        { ".doc", new IconsRegular16.DocumentText() },
        { ".docx", new IconsRegular16.DocumentText() },
        { ".xls", new IconsRegular16.DocumentTable() },
        { ".xlsx", new IconsRegular16.DocumentTable() },
        { ".bmp", new IconsRegular16.Image() },
        { ".gif", new IconsRegular16.Image() },
        { ".jpeg", new IconsRegular16.Image() },
        { ".jpg", new IconsRegular16.Image() },
        { ".png", new IconsRegular16.Image() },
        { ".webp", new IconsRegular16.Image() },
        { ".aac", new IconsRegular16.MusicNote2() },
        { ".flac", new IconsRegular16.MusicNote2() },
        { ".mp3", new IconsRegular16.MusicNote2() },
        { ".ogg", new IconsRegular16.MusicNote2() },
        { ".wav", new IconsRegular16.MusicNote2() },
        { ".ppt", new IconsRegular16.SlideText() },
        { ".pptx", new IconsRegular16.SlideText() },
        { ".avi", new IconsRegular16.Video() },
        { ".flv", new IconsRegular16.Video() },
        { ".mkv", new IconsRegular16.Video() },
        { ".mov", new IconsRegular16.Video() },
        { ".mp4", new IconsRegular16.Video() },
        { ".wmv", new IconsRegular16.Video() },
        { ".7z", new IconsRegular16.FolderZip() },
        { ".gz", new IconsRegular16.FolderZip() },
        { ".rar", new IconsRegular16.FolderZip() },
        { ".tar", new IconsRegular16.FolderZip() },
        { ".zip", new IconsRegular16.FolderZip() }
    }.ToImmutableDictionary();

    private static readonly Icon FolderIcon = new IconsRegular16.Folder();
    private static readonly Icon DefaultIcon = new IconsRegular16.Document();

    #endregion

    #region Parameters

    [CascadingParameter]
    public IDialogInstance Dialog { get; set; } = default!;

    [Parameter]
    public EventCallback<FsEntry> OnFileSelected { get; set; }

    #endregion

    #region Private Fields

    private List<TreeViewItem> TreeItems { get; set; } = [];
    private IQueryable<FsEntry> _files = AutoDataGrid<FsEntry>.Empty();
    private string? _selectedPath;
    private FsEntry? _selectedFile;
    private ITreeViewItem? SelectedTreeItem { get; set; }

    #endregion

    #region Lifecycle

    protected override async Task OnInitializedAsync() => await LoadSharedFoldersAsync();

    #endregion

    #region Tree Management

    private async Task LoadSharedFoldersAsync()
    {
        using var worker = this.CreateWorkingState(localizer[LK.Loading.SharedFolders]);

        try
        {
            var sharedFoldersResult = await fileSystemService.GetSharedFoldersAsync();

            if (!sharedFoldersResult.Success)
            {
                // Ends before the message box: the overlay cannot be dismissed, and would cover the box had it opened second
                worker.Dispose();
                await ShowErrorAsync(sharedFoldersResult.Message ?? localizer[LK.Error.FailedToLoadSharedFolders]);
                TreeItems = [];
                return;
            }

            var sharedFolders = sharedFoldersResult.Value ?? [];
            TreeItems = sharedFolders.ToTreeViewItems(LoadChildDirectoriesAsync, localizer[LK.Loading.DirectoryContents]);
        }
        catch (Exception ex)
        {
            worker.Dispose();
            await ShowErrorAsync(ex.Message);
            TreeItems = [];
        }
    }

    private async Task<List<TreeViewItem>> LoadChildDirectoriesAsync(string path)
    {
        try
        {
            return await treeContentService.LoadChildDirectoriesAsync(path, ShowErrorAsync, LoadChildDirectoriesAsync);
        }
        catch
        {
            return [];
        }
    }

    private async Task OnTreeItemSelectionChanged(FluentTreeItem selectedItem)
    {
        // v5 raises OnSelectedChanged for the newly selected item only, so there is no deselection to filter out
        if (selectedItem.Id is not string path)
        {
            return;
        }

        await LoadDirectoryContentsAsync(path);
    }

    #endregion

    #region File Management

    private async Task LoadDirectoryContentsAsync(string? selectedPath)
    {
        _selectedPath = selectedPath;
        _selectedFile = null;

        if (String.IsNullOrEmpty(selectedPath))
        {
            _files = AutoDataGrid<FsEntry>.Empty();
            return;
        }

        using var worker = this.CreateWorkingState(localizer[LK.Loading.DirectoryContents]);

        try
        {
            var contentsResult = await fileSystemService.GetDirectoryContentsAsync(selectedPath, false);

            if (!contentsResult.Success)
            {
                // Ends before the message box, as for the shared folders
                worker.Dispose();
                await HandleDirectoryLoadErrorAsync(contentsResult.Message ?? localizer[LK.Error.FailedToLoadDirectoryContents]);
                return;
            }

            _files = contentsResult.Value!.AsQueryable();
        }
        catch (Exception ex)
        {
            worker.Dispose();
            await HandleDirectoryLoadErrorAsync($"{localizer[LK.Error.FailedToLoadDirectoryContents]}: {ex.Message}");
        }
    }

    private void OnFileClick(FsEntry file)
    {
        if (file.IsDirectory)
        {
            return;
        }

        _selectedFile = file;
        StateHasChanged();
    }

    private async Task OnFileDoubleClick(FsEntry file)
    {
        if (file.IsDirectory)
        {
            try
            {
                await jsRuntime.InvokeVoidAsync("selectChildItem", file.Path, Path.GetDirectoryName(file.Path));
            }
            catch (JSException ex)
            {
                LogJsInteropFailed(ex);
            }

            return;
        }

        _selectedFile = file;
        await ConfirmAsync();
    }

    private async Task NavigateToDirectoryAsync(string directoryPath)
    {
        await LoadDirectoryContentsAsync(directoryPath);
    }

    private async Task ReloadCurrentDirectory() => await LoadDirectoryContentsAsync(_selectedPath);

    #endregion

    #region Error Handling

    private async Task ShowErrorAsync(string error) => await dialogService.ShowErrorTextAsync(error);

    private async Task HandleDirectoryLoadErrorAsync(string errorMessage)
    {
        _files = AutoDataGrid<FsEntry>.Empty();
        await ShowErrorAsync(errorMessage);
    }

    #endregion

    #region Dialog Actions

    private async Task ConfirmAsync()
    {
        if (_selectedFile is not null)
        {
            await OnFileSelected.InvokeAsync(_selectedFile);
            await Dialog.CloseAsync(_selectedFile);
        }
    }

    private async Task CancelAsync() => await Dialog.CancelAsync();

    #endregion

    #region Display Helpers

    private static string GetFileSize(FsEntry file, ILocalizer localizer)
    {
        if (file.IsDirectory || file.Size is null)
        {
            return localizer[LK.Common.Dash];
        }

        var bytes = file.Size.Value;

        if (bytes < BytesPerKibibyte)
        {
            return $"{bytes} {BytesSuffix}";
        }

        if (bytes < BytesPerMebibyte)
        {
            return $"{((double)bytes / BytesPerKibibyte).ToString(DecimalFormat)} {KibibytesSuffix}";
        }

        if (bytes < BytesPerGibibyte)
        {
            return $"{((double)bytes / BytesPerMebibyte).ToString(DecimalFormat)} {MebibytesSuffix}";
        }

        return $"{((double)bytes / BytesPerGibibyte).ToString(DecimalFormat)} {GibibytesSuffix}";
    }

    private static string GetFileType(FsEntry file, ILocalizer localizer) => file.IsDirectory ? localizer[LK.FileSelection.Directory] : localizer[LK.FileSelection.File];

    private static Icon GetFileIcon(FsEntry file)
    {
        if (file.IsDirectory)
        {
            return FolderIcon;
        }

        var extension = Path.GetExtension(file.Name).ToLowerInvariant();
        return FileIcons.GetValueOrDefault(extension, DefaultIcon);
    }

    #endregion

    #region Logging

    /// <summary>
    /// Logs a failed JS interop call.
    /// </summary>
    [LoggerMessage(EventId = 7100001, Level = LogLevel.Warning, Message = "JS interop call failed")]
    private partial void LogJsInteropFailed(Exception exception);

    #endregion
}

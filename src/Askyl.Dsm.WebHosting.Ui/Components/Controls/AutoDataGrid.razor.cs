using Askyl.Dsm.WebHosting.Ui.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Components.Controls;

public partial class AutoDataGrid<TItem>(ILocalizer localizer) where TItem : class
{
    #region Constants

    private const int DoubleClickTimeoutMilliseconds = 400;

    #endregion

    [Parameter, EditorRequired]
    public IQueryable<TItem>? Items { get; set; }

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    [Parameter]
    public RenderFragment? EmptyContent { get; set; }

    [Parameter, EditorRequired]
    public string GridTemplateColumns { get; set; } = default!;

    [Parameter]
    public EventCallback OnReload { get; set; }

    [Parameter]
    public EventCallback<TItem> OnRowClick { get; set; }

    [Parameter]
    public EventCallback<TItem> OnRowDoubleClick { get; set; }

    // Double-click emulated by timestamps: FluentDataGrid's OnRowDoubleClick never fires
    private TItem? SelectedItem { get; set; }
    private TItem? LastClickedItem { get; set; }
    private DateTime LastClickTime { get; set; }

    public static IQueryable<TItem> Empty() => Enumerable.Empty<TItem>().AsQueryable();

    private string? GetRowClass(TItem item) => SelectedItem is not null && SelectedItem.Equals(item) ? "selected-row" : null;

    private async Task HandleReloadClick()
    {
        if (OnReload.HasDelegate)
        {
            await OnReload.InvokeAsync();
        }
    }

    private async Task HandleRowClick(FluentDataGridRow<TItem> row)
    {
        if (row.Item is null)
        {
            return;
        }

        SelectedItem = row.Item;

        var isDoubleClick = await TryHandleDoubleClickAsync(row.Item);
        if (isDoubleClick)
        {
            return;
        }

        if (OnRowClick.HasDelegate)
        {
            await OnRowClick.InvokeAsync(row.Item);
        }

        LastClickedItem = SelectedItem;
        LastClickTime = DateTime.UtcNow;
    }

    private async Task<bool> TryHandleDoubleClickAsync(TItem item)
    {
        var timeSinceLastClick = (DateTime.UtcNow - LastClickTime).TotalMilliseconds;

        if (LastClickedItem is null || timeSinceLastClick > DoubleClickTimeoutMilliseconds || false == SelectedItem?.Equals(LastClickedItem))
        {
            return false;
        }

        LastClickedItem = null;

        if (!OnRowDoubleClick.HasDelegate)
        {
            return false;
        }

        await OnRowDoubleClick.InvokeAsync(SelectedItem);
        return true;
    }
}

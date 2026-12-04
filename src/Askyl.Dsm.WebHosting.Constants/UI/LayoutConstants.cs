namespace Askyl.Dsm.WebHosting.Constants.UI;

public static class LayoutConstants
{
    /// <summary>
    /// FluentStack's item gap: FluentUI 4 applied it by default, FluentUI 5 applies none.
    /// </summary>
    public const string StackGap = "10px";

    /// <summary>
    /// A fluent-tab reserves its bold label width from it, filled on connect before Blazor inserts the label: left empty,
    /// selecting the widest tab widens the tab list.
    /// </summary>
    public const string TabLabelProperty = "--textContent";
}

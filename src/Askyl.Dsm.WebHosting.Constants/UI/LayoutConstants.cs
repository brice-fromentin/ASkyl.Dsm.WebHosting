namespace Askyl.Dsm.WebHosting.Constants.UI;

public static class LayoutConstants
{
    /// <summary>
    /// FluentStack's item gap: FluentUI 4 applied it by default, FluentUI 5 applies none.
    /// </summary>
    public const string StackGap = "10px";

    /// <summary>
    /// Between a form's sections, and before its buttons: Fluent 2's 24px step, <see cref="FieldGap"/> spacing inside a section.
    /// </summary>
    public const string SectionGap = "var(--spacingVerticalXXL)";

    /// <summary>
    /// Between the fields of a form section: the 12px FluentUI 5 puts around a labelled field as a margin, which the
    /// application turns off (<c>DefaultStyles.FluentFieldClass</c>), given by the stack instead, so headings and texts
    /// get it too.
    /// </summary>
    public const string FieldGap = "var(--spacingVerticalM)";

    /// <summary>
    /// Between a label placed apart and its field: the gap a FluentUI field keeps between its own label and input.
    /// </summary>
    public const string LabelGap = "var(--spacingVerticalXXS)";

    /// <summary>
    /// A fluent-tab reserves its bold label width from it, filled on connect before Blazor inserts the label: left empty,
    /// selecting the widest tab widens the tab list.
    /// </summary>
    public const string TabLabelProperty = "--textContent";
}

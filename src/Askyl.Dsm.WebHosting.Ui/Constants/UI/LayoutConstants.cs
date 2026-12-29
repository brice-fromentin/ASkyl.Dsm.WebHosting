namespace Askyl.Dsm.WebHosting.Ui.Constants.UI;

public static class LayoutConstants
{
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
}

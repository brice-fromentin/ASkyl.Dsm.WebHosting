using System.Linq.Expressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.FluentUI.AspNetCore.Components;

namespace Askyl.Dsm.WebHosting.Ui.Components.Controls;

public partial class RealTimeTextField
{
    #region Parameters

    [Parameter]
    public string? Value { get; set; }

    [Parameter, EditorRequired]
    public EventCallback<string?> ValueChanged { get; set; }

    /// <summary>
    /// Supplied by <c>@bind-Value</c>: the field the enclosing form validates when this one changes.
    /// </summary>
    [Parameter]
    public Expression<Func<string?>>? ValueExpression { get; set; }

    [Parameter]
    public string? Label { get; set; }

    [Parameter]
    public string? Class { get; set; }

    [Parameter]
    public bool Autofocus { get; set; }

    [Parameter]
    public TextInputType TextInputType { get; set; } = TextInputType.Text;

    [Parameter]
    public string? Name { get; set; }

    [Parameter]
    public bool ReadOnly { get; set; }

    /// <summary>
    /// The field's accessible name when its visible label is a separate element.
    /// </summary>
    [Parameter]
    public string? AriaLabel { get; set; }

    /// <summary>
    /// Help shown under the field.
    /// </summary>
    [Parameter]
    public string? Message { get; set; }

    [CascadingParameter]
    private EditContext? EditContext { get; set; }

    #endregion

    #region Properties

    private string? BoundValue => Value;

    #endregion

    #region Event Handlers

    private async Task HandleInput(ChangeEventArgs args)
    {
        if (args.Value is string newValue && newValue != Value)
        {
            await ValueChanged.InvokeAsync(newValue);

            // An error already shown follows the typing and goes once the value is right; a new one waits for the field
            // to be left
            FieldValidation.Notify(EditContext, ValueExpression, onlyWhenShowingErrors: true);
        }
    }

    /// <summary>
    /// Fallback for password managers, which may not fire @oninput; also fires when the edited field is left.
    /// </summary>
    private async Task HandleChange(ChangeEventArgs args)
    {
        if (args.Value is string newValue && newValue != Value)
        {
            await ValueChanged.InvokeAsync(newValue);
        }

        FieldValidation.Notify(EditContext, ValueExpression, onlyWhenShowingErrors: false);
    }

    #endregion
}

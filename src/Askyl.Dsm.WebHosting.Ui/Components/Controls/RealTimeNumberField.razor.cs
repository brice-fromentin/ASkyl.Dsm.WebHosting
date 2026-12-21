using System.Globalization;
using System.Linq.Expressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace Askyl.Dsm.WebHosting.Ui.Components.Controls;

public partial class RealTimeNumberField
{
    #region Parameters

    [Parameter]
    public int Value { get; set; }

    [Parameter, EditorRequired]
    public EventCallback<int> ValueChanged { get; set; }

    /// <summary>
    /// Supplied by <c>@bind-Value</c>: the field the enclosing form validates when this one changes.
    /// </summary>
    [Parameter]
    public Expression<Func<int>>? ValueExpression { get; set; }

    [Parameter]
    public string? Label { get; set; }

    [Parameter]
    public string? Class { get; set; }

    [Parameter]
    public string? Name { get; set; }

    /// <summary>
    /// Help shown under the field.
    /// </summary>
    [Parameter]
    public string? Message { get; set; }

    [CascadingParameter]
    private EditContext? EditContext { get; set; }

    #endregion

    #region Properties

    private string BoundValue => Value.ToString(CultureInfo.InvariantCulture);

    #endregion

    #region Event Handlers

    private async Task HandleInput(ChangeEventArgs args)
    {
        if (args.Value is string valueString && Int32.TryParse(valueString, out int newValue) && newValue != Value)
        {
            await ValueChanged.InvokeAsync(newValue);

            // An error already shown follows the typing and goes once the value is right
            FieldValidation.Notify(EditContext, ValueExpression, onlyWhenShowingErrors: true);
        }
    }

    /// <summary>
    /// Fallback for password managers, which may not fire @oninput; also fires when the edited field is left.
    /// </summary>
    private async Task HandleChange(ChangeEventArgs args)
    {
        if (args.Value is string valueString && Int32.TryParse(valueString, out int newValue) && newValue != Value)
        {
            await ValueChanged.InvokeAsync(newValue);
        }

        FieldValidation.Notify(EditContext, ValueExpression, onlyWhenShowingErrors: false);
    }

    #endregion
}

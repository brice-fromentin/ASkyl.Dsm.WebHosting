using System.Linq.Expressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace Askyl.Dsm.WebHosting.Ui.Components.Controls;

/// <summary>
/// A site's environment variables, edited as text: one per line, <c>NAME=value</c>. Validated as the real-time fields
/// are: when left, then while typing once an error shows.
/// </summary>
public partial class EnvironmentVariablesField
{
    #region Constants

    private const char LineSeparator = '\n';

    private const char CarriageReturn = '\r';

    private const char NameValueSeparator = '=';

    #endregion

    #region Parameters

    [Parameter]
    public Dictionary<string, string> Value { get; set; } = [];

    [Parameter, EditorRequired]
    public EventCallback<Dictionary<string, string>> ValueChanged { get; set; }

    /// <summary>
    /// Supplied by <c>@bind-Value</c>: the field the enclosing form validates when this one changes.
    /// </summary>
    [Parameter]
    public Expression<Func<Dictionary<string, string>>>? ValueExpression { get; set; }

    [Parameter]
    public string? Label { get; set; }

    [Parameter]
    public string? Class { get; set; }

    /// <summary>
    /// Help shown under the field.
    /// </summary>
    [Parameter]
    public string? Message { get; set; }

    [CascadingParameter]
    private EditContext? EditContext { get; set; }

    #endregion

    #region Fields

    /// <summary>
    /// The text as typed, blank lines included: rebuilt from <see cref="Value"/> only when another dictionary comes in.
    /// </summary>
    private string _text = String.Empty;

    /// <summary>
    /// The dictionary this field last produced from <see cref="_text"/>.
    /// </summary>
    private Dictionary<string, string>? _parsed;

    #endregion

    #region Lifecycle

    protected override void OnParametersSet()
    {
        if (!ReferenceEquals(Value, _parsed))
        {
            _text = Format(Value);
            _parsed = Value;
        }
    }

    #endregion

    #region Event Handlers

    private async Task HandleInput(ChangeEventArgs args)
    {
        if (args.Value is string text && text != _text)
        {
            await SetTextAsync(text);

            // An error already shown follows the typing and goes once the text is right; a new one waits for the field to
            // be left
            FieldValidation.Notify(EditContext, ValueExpression, onlyWhenShowingErrors: true);
        }
    }

    /// <summary>
    /// Also fires when the edited field is left.
    /// </summary>
    private async Task HandleChange(ChangeEventArgs args)
    {
        if (args.Value is string text && text != _text)
        {
            await SetTextAsync(text);
        }

        FieldValidation.Notify(EditContext, ValueExpression, onlyWhenShowingErrors: false);
    }

    private async Task SetTextAsync(string text)
    {
        // Kept before the parent renders again, so the dictionary it hands back keeps the text as typed
        _text = text;
        _parsed = Parse(text);
        await ValueChanged.InvokeAsync(_parsed);
    }

    #endregion

    #region Conversion

    /// <summary>
    /// The variables in their order, one per line; a blank line is skipped. The name ends at the first <c>=</c>, its
    /// spaces trimmed; the value is the rest of the line as typed, a line without <c>=</c> naming an empty one. A later
    /// line naming the same variable wins, as in a shell.
    /// </summary>
    internal static Dictionary<string, string> Parse(string text)
    {
        var variables = new Dictionary<string, string>();

        foreach (var line in text.Split(LineSeparator).Select(line => line.TrimEnd(CarriageReturn)))
        {
            if (String.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var separator = line.IndexOf(NameValueSeparator);

            variables[(separator < 0 ? line : line[..separator]).Trim()] = separator < 0 ? String.Empty : line[(separator + 1)..];
        }

        return variables;
    }

    /// <summary>
    /// The text <see cref="Parse"/> reads back as <paramref name="variables"/>, in their order.
    /// </summary>
    internal static string Format(Dictionary<string, string> variables)
        => String.Join(LineSeparator, variables.Select(variable => $"{variable.Key}{NameValueSeparator}{variable.Value}"));

    #endregion
}

using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace Askyl.Dsm.WebHosting.Ui.Components.Controls;

/// <summary>
/// Shows the form model's own rules (<see cref="IValidatableObject"/>) under its fields: every field on submit, a field
/// when it changes. <see cref="DataAnnotationsValidator"/> runs those rules on submit only, so a field left wrong would
/// say nothing until then.
/// </summary>
public sealed class ModelValidator : ComponentBase, IDisposable
{
    #region Fields

    private ValidationMessageStore _messages = default!;

    #endregion

    #region Parameters

    [CascadingParameter]
    private EditContext EditContext { get; set; } = default!;

    #endregion

    #region Lifecycle

    protected override void OnInitialized()
    {
        _messages = new(EditContext);
        EditContext.OnValidationRequested += ValidateModel;
        EditContext.OnFieldChanged += ValidateField;
    }

    public void Dispose()
    {
        EditContext.OnValidationRequested -= ValidateModel;
        EditContext.OnFieldChanged -= ValidateField;
    }

    #endregion

    #region Validation

    private void ValidateModel(object? sender, ValidationRequestedEventArgs args)
    {
        _messages.Clear();

        foreach (var refusal in Refusals())
        {
            foreach (var member in refusal.MemberNames)
            {
                _messages.Add(EditContext.Field(member), refusal.ErrorMessage!);
            }
        }

        EditContext.NotifyValidationStateChanged();
    }

    private void ValidateField(object? sender, FieldChangedEventArgs args)
    {
        var field = args.FieldIdentifier;

        // A value the page keeps beside the model has no rule here
        if (!ReferenceEquals(field.Model, EditContext.Model))
        {
            return;
        }

        _messages.Clear(field);
        _messages.Add(field, Refusals().Where(refusal => refusal.MemberNames.Contains(field.FieldName)).Select(refusal => refusal.ErrorMessage!));
        EditContext.NotifyValidationStateChanged();
    }

    private List<ValidationResult> Refusals()
    {
        List<ValidationResult> refusals = [];
        Validator.TryValidateObject(EditContext.Model, new(EditContext.Model), refusals);

        return refusals;
    }

    #endregion
}

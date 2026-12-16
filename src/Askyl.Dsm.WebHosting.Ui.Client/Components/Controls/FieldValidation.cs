using System.Linq.Expressions;
using Microsoft.AspNetCore.Components.Forms;

namespace Askyl.Dsm.WebHosting.Ui.Client.Components.Controls;

/// <summary>
/// Tells the enclosing form that a field changed, so its validator checks it again: the real-time fields wrap a Fluent
/// input without binding it, and the form would otherwise only validate on submit, its messages then going stale.
/// </summary>
internal static class FieldValidation
{
    public static void Notify<T>(EditContext? editContext, Expression<Func<T>>? valueExpression, bool onlyWhenShowingErrors)
    {
        if (editContext is null || valueExpression is null)
        {
            return;
        }

        var field = FieldIdentifier.Create(valueExpression);

        if (!onlyWhenShowingErrors || editContext.GetValidationMessages(field).Any())
        {
            editContext.NotifyFieldChanged(field);
        }
    }
}

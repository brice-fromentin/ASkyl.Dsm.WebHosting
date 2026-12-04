using System.Globalization;
using FluentValidation;

namespace Askyl.Dsm.WebHosting.Globalization.Validators;

public static class DeferredMessageExtensions
{
    extension<T, TValue>(IRuleBuilderOptions<T, TValue> ruleOptions)
    {
        /// <summary>
        /// Resolved at validation time, unlike <c>.WithMessage(localizer[key])</c>, so a culture switch applies.
        /// </summary>
        public IRuleBuilderOptions<T, TValue> WithLocalizedMessage(string resourceKey)
        {
            // The Func overload defers resolution to validation time
            return ruleOptions.WithMessage(_ => ResolveResource(resourceKey));
        }
    }

    static string ResolveResource(string key)
    {
        var culture = CultureInfo.CurrentUICulture;
        return Localizer.SharedResource.GetString(key, culture) ?? $"[{key}]";
    }
}

using Askyl.Dsm.WebHosting.Constants.Application;
using FluentValidation.Results;

namespace Askyl.Dsm.WebHosting.Globalization.Validators;

public static class ValidationResultExtensions
{
    extension(ValidationResult result)
    {
        /// <summary>
        /// Joins every failure into one message, already localized by <see cref="DeferredMessageExtensions"/>.
        /// </summary>
        public string ToMessage()
            => String.Join(ValidationConstants.MessageSeparator, result.Errors.Select(failure => failure.ErrorMessage));
    }
}

using FluentValidation.Results;

namespace Askyl.Dsm.WebHosting.Globalization.Validators;

public static class ValidationResultExtensions
{
    /// <summary>
    /// Joins several validation failures into one message.
    /// </summary>
    private const string MessageSeparator = "; ";

    extension(ValidationResult result)
    {
        /// <summary>
        /// Joins every failure into one message, already localized by <see cref="DeferredMessageExtensions"/>.
        /// </summary>
        public string ToMessage()
            => String.Join(MessageSeparator, result.Errors.Select(failure => failure.ErrorMessage));
    }
}

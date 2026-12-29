using System.ComponentModel.DataAnnotations;

namespace Askyl.Dsm.WebHosting.Ui.Globalization.Validators;

public static class ValidationResultExtensions
{
    #region Constants

    /// <summary>
    /// Joins several validation failures into one message.
    /// </summary>
    private const string MessageSeparator = "; ";

    #endregion

    extension(IEnumerable<ValidationResult> refusals)
    {
        /// <summary>
        /// Joins every refusal into one message, each already worded in the culture current when its rule ran.
        /// </summary>
        public string ToMessage()
            => String.Join(MessageSeparator, refusals.Select(refusal => refusal.ErrorMessage));
    }
}

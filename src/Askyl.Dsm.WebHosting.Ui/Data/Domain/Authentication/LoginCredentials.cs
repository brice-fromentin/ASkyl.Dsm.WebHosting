using System.ComponentModel.DataAnnotations;
using Askyl.Dsm.WebHosting.Ui.Globalization;

namespace Askyl.Dsm.WebHosting.Ui.Data.Domain.Authentication;

/// <summary>
/// Mutable because Login.razor binds every property two-way.
/// </summary>
public class LoginCredentials(string login, string password, string? otpCode) : IValidatableObject
{
    #region Constants

    /// <summary>
    /// Reads the culture current when a rule runs, not when the type loaded: a culture switch applies.
    /// </summary>
    private static readonly Localizer Messages = new();

    #endregion

    public string Login { get; set; } = login;

    public string Password { get; set; } = password;

    public string? OtpCode { get; set; } = otpCode;

    // Parameterless constructor for Razor page binding
    public LoginCredentials() : this(String.Empty, String.Empty, null) { }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (String.IsNullOrWhiteSpace(Login))
        {
            yield return new(Messages[LK.LoginCredentials.LoginRequired], [nameof(Login)]);
        }

        if (String.IsNullOrWhiteSpace(Password))
        {
            yield return new(Messages[LK.LoginCredentials.PasswordRequired], [nameof(Password)]);
        }
    }
}

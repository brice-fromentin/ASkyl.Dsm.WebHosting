using System.ComponentModel.DataAnnotations;
using Askyl.Dsm.WebHosting.Ui.Data.Domain.Authentication;

namespace Askyl.Dsm.WebHosting.Tests.Data.Domain.Authentication;

public class LoginCredentialsTests
{
    [Theory]
    [InlineData("", "password", nameof(LoginCredentials.Login))]
    [InlineData(null, "password", nameof(LoginCredentials.Login))]
    [InlineData("admin", "", nameof(LoginCredentials.Password))]
    [InlineData("admin", null, nameof(LoginCredentials.Password))]
    public void Validate_AMissingLoginOrPassword_Fails(string? login, string? password, string property)
    {
        var credentials = new LoginCredentials(login!, password!, null);
        List<ValidationResult> refusals = [];

        Assert.False(Validator.TryValidateObject(credentials, new(credentials), refusals));
        Assert.Contains(refusals, refusal => refusal.MemberNames.Contains(property));
    }

    // The one-time code is optional: only accounts with two-step verification have one
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("123456")]
    public void Validate_ALoginAndPassword_PassWithOrWithoutOtpCode(string? otpCode)
    {
        var credentials = new LoginCredentials("admin", "password", otpCode);

        Assert.True(Validator.TryValidateObject(credentials, new(credentials), null));
    }
}

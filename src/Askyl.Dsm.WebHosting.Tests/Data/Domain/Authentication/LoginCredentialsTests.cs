using Askyl.Dsm.WebHosting.Data.Domain.Authentication;
using Askyl.Dsm.WebHosting.Globalization.Validators;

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
        var result = new LoginCredentialsValidator().Validate(new LoginCredentials(login!, password!, null));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == property);
    }

    // The one-time code is optional: only accounts with two-step verification have one
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("123456")]
    public void Validate_ALoginAndPassword_PassWithOrWithoutOtpCode(string? otpCode)
    {
        Assert.True(new LoginCredentialsValidator().Validate(new LoginCredentials("admin", "password", otpCode)).IsValid);
    }
}

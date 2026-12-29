using System.Text.Json.Serialization;

namespace Askyl.Dsm.WebHosting.Ui.Data.DsmApi.Models.Auth;

public record AuthenticateLogin
{
    [JsonPropertyName("account")]
    public string Account { get; init; } = default!;

    [JsonPropertyName("passwd")]
    public string Password { get; init; } = default!;

    [JsonPropertyName("format")]
    public string Format { get; } = "cookie";

    [JsonPropertyName("otp_code")]
    public string? OtpCode { get; init; }

    public AuthenticateLogin()
    {
    }

    public AuthenticateLogin(string account, string password, string? otpCode = null)
    {
        Account = account;
        Password = password;
        OtpCode = otpCode;
    }
}

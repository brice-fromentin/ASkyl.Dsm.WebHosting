namespace Askyl.Dsm.WebHosting.Constants.Application;

public static class SecurityHeaders
{
    public const string XContentTypeOptionsName = "X-Content-Type-Options";

    public const string XContentTypeOptions = "nosniff";

    public const string XFrameOptionsName = "X-Frame-Options";

    public const string XFrameOptions = "SAMEORIGIN";

    public const string ReferrerPolicyName = "Referrer-Policy";

    public const string ReferrerPolicy = "strict-origin-when-cross-origin";

    public const string ContentSecurityPolicyName = "Content-Security-Policy";

    /// <summary>
    /// 'wasm-unsafe-eval' is the narrow grant Mono WASM needs; both 'unsafe-inline' grants are load-bearing: App.razor's
    /// inline Blazor.start() bootstrap injects the DSM culture, and FluentUI renders inline styles.
    /// </summary>
    public const string ContentSecurityPolicy = "default-src 'self'; script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self' data:;";

    public const string XXssProtectionName = "X-XSS-Protection";

    /// <summary>
    /// Legacy: Chrome and Edge 87+ and Safari 16.4+ ignore it.
    /// </summary>
    public const string XXssProtection = "1; mode=block";
}

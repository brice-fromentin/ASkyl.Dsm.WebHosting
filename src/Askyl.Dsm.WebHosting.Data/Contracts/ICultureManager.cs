using System.Globalization;

namespace Askyl.Dsm.WebHosting.Data.Contracts;

/// <summary>
/// The application's culture, kept on the WASM client and sent to the server in <c>Accept-Language</c>.
/// Resolved from DSM's system settings, then overridden by the user's preference at login.
/// </summary>
public interface ICultureManager
{
    CultureInfo CurrentUICulture { get; }

    /// <summary>
    /// Gets the currently active culture (same as <see cref="CurrentUICulture"/> for this use case).
    /// </summary>
    CultureInfo CurrentCulture { get; }

    /// <summary>
    /// Applies the login's culture and date/time formats; a null or unsupported culture falls back to DSM's, then the
    /// browser's, and a null format to the culture's own.
    /// </summary>
    void InitializeFromLogin(string? culture, string? dateFormat, string? timeFormat);

    /// <summary>
    /// Resets the culture to the DSM system resolution (system → browser → default). Called on logout.
    /// </summary>
    void ResetToSystem();
}

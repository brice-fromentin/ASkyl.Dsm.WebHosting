using System.Globalization;

namespace Askyl.Dsm.WebHosting.Data.Contracts;

/// <summary>
/// Provides globalization settings discovered at server startup.
/// </summary>
public interface IGlobalizationSettings
{
    /// <summary>
    /// Discovered from the embedded satellite resources.
    /// </summary>
    CultureInfo[] SupportedCultures { get; }

    /// <summary>
    /// A JSON array, injected into the WASM environment.
    /// </summary>
    string SupportedCultureNamesJson { get; }

    /// <summary>
    /// DSM's system culture, set once at startup by <see cref="Extensions.GlobalizationExtensions.ApplyDsmSystemCulture"/>.
    /// </summary>
    string? SystemCulture { get; set; }
}

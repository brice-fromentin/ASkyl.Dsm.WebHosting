namespace Askyl.Dsm.WebHosting.Data.Domain.DsmSystem;

/// <summary>
/// The DSM endpoint the application uses, and the system language in raw DSM format.
/// </summary>
public sealed class DsmSystemPreferences(
    string server,
    int port,
    string language)
{
    /// <summary>
    /// The address the application connects to: 127.0.0.1 on the NAS, the host of ADWH_DSM_URL on a developer machine.
    /// </summary>
    public string Server { get; init; } = server;

    /// <summary>
    /// DSM's HTTPS port at <see cref="Server"/>.
    /// </summary>
    public int Port { get; init; } = port;

    /// <summary>
    /// DSM language code; "def" means the browser's language.
    /// </summary>
    public string Language { get; init; } = language;
}

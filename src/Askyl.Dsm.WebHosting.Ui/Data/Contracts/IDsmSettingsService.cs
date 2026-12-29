namespace Askyl.Dsm.WebHosting.Ui.Data.Contracts;

/// <summary>
/// The DSM endpoint, read at startup and on <see cref="Reload"/>, and the system language, read once at startup.
/// On the NAS, loopback on the HTTPS port of DSM.json; on a developer machine, the URL in ADWH_DSM_URL.
/// </summary>
public interface IDsmSettingsService
{
    /// <summary>
    /// The address the application connects to: 127.0.0.1, or the host of ADWH_DSM_URL when it is set.
    /// </summary>
    string Server { get; }

    /// <summary>
    /// The DSM HTTPS port (e.g. 5001).
    /// </summary>
    int Port { get; }

    /// <summary>
    /// The system language in DSM format (e.g. "enu", "fra"), or the default when synoinfo.conf cannot be read.
    /// </summary>
    string Language { get; }

    /// <summary>
    /// Re-reads the settings, so a port changed in DSM applies without a restart.
    /// Throws <see cref="InvalidOperationException"/> when ADWH_DSM_URL is not an absolute https URL, keeping the previous values.
    /// </summary>
    void Reload();
}

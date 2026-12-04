using Askyl.Dsm.WebHosting.Data.Domain.Licensing;

namespace Askyl.Dsm.WebHosting.Ui.Client.Interfaces;

/// <summary>
/// The third-party licenses, from the static files in wwwroot/licenses/.
/// </summary>
public interface ILicenseService
{
    /// <summary>
    /// Loads the licenses on first call, then returns them.
    /// </summary>
    Task<IReadOnlyList<LicenseInfo>> GetLicensesAsync();
}

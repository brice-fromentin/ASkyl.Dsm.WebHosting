using Askyl.Dsm.WebHosting.Data.Domain.Licensing;
using Askyl.Dsm.WebHosting.Ui.Interfaces;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Reads the license texts from wwwroot/licenses on the server, where the WebAssembly client fetched them over HTTP.
/// </summary>
public sealed class LicenseFileService(IWebHostEnvironment environment, ILogger<LicenseFileService> logger) : ILicenseService
{
    #region Constants

    /// <summary>
    /// The folder of wwwroot holding the license texts the licenses dialog shows.
    /// </summary>
    internal const string LicensesFolder = "licenses";

    #endregion

    /// <inheritdoc/>
    public async Task<IReadOnlyList<LicenseInfo>> GetLicensesAsync()
    {
        List<LicenseInfo> licenses = [];

        foreach (var file in environment.WebRootFileProvider.GetDirectoryContents(LicensesFolder).Where(f => !f.IsDirectory).OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            // One unreadable file must not hide the others, as before
            try
            {
                using var reader = new StreamReader(file.CreateReadStream());
                licenses.Add(new(Path.GetFileNameWithoutExtension(file.Name), await reader.ReadToEndAsync()));
            }
            catch (IOException exception)
            {
                logger.FailedToLoadLicenseFile(exception, file.Name);
            }
        }

        return licenses;
    }
}

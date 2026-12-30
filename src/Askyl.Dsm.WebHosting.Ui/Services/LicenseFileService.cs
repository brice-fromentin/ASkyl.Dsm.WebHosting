using Askyl.Dsm.WebHosting.Ui.Data.Domain.Licensing;
using Askyl.Dsm.WebHosting.Ui.Interfaces;

namespace Askyl.Dsm.WebHosting.Ui.Services;

/// <summary>
/// Reads the license texts from wwwroot/licenses on the server, where the WebAssembly client fetched them over HTTP.
/// </summary>
public sealed partial class LicenseFileService(IWebHostEnvironment environment, ILogger<LicenseFileService> logger) : ILicenseService
{
    #region Constants

    /// <summary>
    /// The folder of wwwroot holding the license texts the licenses dialog shows.
    /// </summary>
    internal const string LicensesFolder = "licenses";

    /// <summary>
    /// A license's own file: a publication puts its compressed copies (.br, .gz) beside it.
    /// </summary>
    private const string LicenseExtension = ".txt";

    #endregion

    /// <inheritdoc/>
    public async Task<IReadOnlyList<LicenseInfo>> GetLicensesAsync()
    {
        List<LicenseInfo> licenses = [];

        var files = environment.WebRootFileProvider.GetDirectoryContents(LicensesFolder)
            .Where(f => !f.IsDirectory && f.Name.EndsWith(LicenseExtension, StringComparison.Ordinal))
            .OrderBy(f => f.Name, StringComparer.Ordinal);

        foreach (var file in files)
        {
            // One unreadable file must not hide the others, as before
            try
            {
                using var reader = new StreamReader(file.CreateReadStream());
                licenses.Add(new(Path.GetFileNameWithoutExtension(file.Name), await reader.ReadToEndAsync()));
            }
            catch (IOException exception)
            {
                LogFailedToLoadLicenseFile(exception, file.Name);
            }
        }

        return licenses;
    }

    #region Logging

    /// <summary>
    /// Logs failure to load the license file.
    /// </summary>
    [LoggerMessage(EventId = 7000001, Level = LogLevel.Warning, Message = "Failed to load license file: {FileName}")]
    private partial void LogFailedToLoadLicenseFile(Exception ex, string fileName);

    #endregion
}

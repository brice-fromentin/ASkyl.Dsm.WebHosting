using Askyl.Dsm.WebHosting.Constants.Application;
using Askyl.Dsm.WebHosting.Data.Domain.Licensing;
using Askyl.Dsm.WebHosting.Logging;
using Askyl.Dsm.WebHosting.Ui.Client.Interfaces;

namespace Askyl.Dsm.WebHosting.Ui.Client.Services;

/// <summary>
/// Fetches the license files from wwwroot on demand, in parallel.
/// </summary>
public class LicenseService(IHttpClientFactory httpClientFactory, ILogger<ILogLicenseService> logger) : ILicenseService
{
    private static readonly string[] LicenseFileNames =
    [
        "Application.txt",
        "FluentUI Blazor.txt",
        "NET.txt",
        "Serilog.txt"
    ];

    private readonly HttpClient _httpClient = httpClientFactory.CreateClient(ApplicationConstants.HttpClientName);

    private Task<IReadOnlyList<LicenseInfo>>? _loadLicensesTask;

    private IReadOnlyList<LicenseInfo>? _licenses;

    /// <inheritdoc/>
    public async Task<IReadOnlyList<LicenseInfo>> GetLicensesAsync()
        => _licenses ?? await LazyInitializeLicensesAsync();

    private async Task<IReadOnlyList<LicenseInfo>> LazyInitializeLicensesAsync()
    {
        var loadTask = _loadLicensesTask ??= LoadLicensesInternalAsync();
        _licenses = await loadTask;
        return _licenses;
    }

    private async Task<IReadOnlyList<LicenseInfo>> LoadLicensesInternalAsync()
    {
        var tasks = LicenseFileNames.Select(async fileName => await LoadLicenseAsync(fileName));
        var results = await Task.WhenAll(tasks);

        return results.Where(result => result is not null).Cast<LicenseInfo>().ToList().AsReadOnly();
    }

    private async Task<LicenseInfo?> LoadLicenseAsync(string fileName)
    {
        try
        {
            var content = await FetchLicenseContentAsync(fileName);

            if (!String.IsNullOrEmpty(content))
            {
                return new(Path.GetFileNameWithoutExtension(fileName), content);
            }
        }
        catch (Exception exception)
        {
            logger.FailedToLoadLicenseFile(exception, fileName);
        }

        return null;
    }

    private async Task<string> FetchLicenseContentAsync(string fileName)
        => await _httpClient.GetStringAsync($"licenses/{fileName}");
}

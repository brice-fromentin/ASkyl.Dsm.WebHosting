using Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Components;
using Askyl.Dsm.WebHosting.Ui.Constants.Application;
using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Askyl.Dsm.WebHosting.Tests.Ui;

/// <summary>
/// Boots the real <c>Program.cs</c> in memory, with all mutable state in one throwaway directory: a test run neither
/// reads the machine's <c>/etc/synoinfo.conf</c> nor writes a <c>websites.json</c> next to the test binaries.
/// </summary>
/// <remarks>
/// Typed on <see cref="App"/>, the host's own component, rather than its top-level <c>Program</c>.
/// </remarks>
public sealed class ApplicationHostFactory : WebApplicationFactory<App>
{
    #region Constants

    internal const string ConfigPathSettingKey = DsmSettingsService.ConfigKeySynoInfoPath;

    internal const string WebConfigPathSettingKey = DsmSettingsService.ConfigKeyWebConfigPath;

    #endregion

    #region Fields

    readonly string _stateDirectory = Path.Combine(Path.GetTempPath(), $"adwh-runtime-gate-{Guid.NewGuid():N}");

    #endregion

    #region Properties

    /// <summary>
    /// The throwaway directory holding every file this factory writes; deleted with the factory.
    /// </summary>
    public string StateDirectory => _stateDirectory;

    /// <summary>
    /// Absolute path of the synthetic DSM settings file this factory writes for the host to read.
    /// </summary>
    public string SynoInfoPath => Path.Combine(_stateDirectory, Path.GetFileName(DsmSettingsService.SynoInfoConfPath));

    #endregion

    #region Host Configuration

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        WriteSyntheticDsmSettings();

        builder.UseEnvironment(Program.TestingEnvironmentName);

        // The package's var folder, read before the host is built: websites.json and the logs go to the throwaway
        // directory through the real registrations. Empty, so the hosted WebSiteHostingService has no site to start and
        // spawns no real process.
        builder.UseSetting(ApplicationConstants.VarDirectoryVariable, _stateDirectory);

        // Added last, so it wins over appsettings.json (/etc/synoinfo.conf) and over a developer's ADWH_DSM_URL, which
        // names a real NAS: null hides it, so the host runs in loopback mode as on the NAS.
        builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                [ConfigPathSettingKey] = SynoInfoPath,
                // Never written: no machine's real DSM.json may give the tests a port
                [WebConfigPathSettingKey] = Path.Combine(_stateDirectory, "DSM.json"),
                [DsmSettingsService.DsmUrlEnvironmentVariable] = null
            }));
    }

    void WriteSyntheticDsmSettings()
    {
        Directory.CreateDirectory(_stateDirectory);

        File.WriteAllLines(SynoInfoPath, [$"{DsmSettingsService.KeyLanguage}=\"{FakeDsmSettings.Language}\""]);
    }

    #endregion

    #region Cleanup

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing && Directory.Exists(_stateDirectory))
        {
            Directory.Delete(_stateDirectory, recursive: true);
        }
    }

    #endregion
}

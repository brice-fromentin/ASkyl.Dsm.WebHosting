using Askyl.Dsm.WebHosting.Ui.Tools.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Askyl.Dsm.WebHosting.Tests.Tools.Infrastructure;

/// <summary>
/// Builds a <see cref="DsmSettingsService"/> over an in-memory synoinfo.conf and a synthetic ADWH_DSM_URL. Never use
/// <see cref="SystemFileReader"/> or the process environment in tests: they can carry live NAS details.
/// </summary>
internal static class FakeDsmSettings
{
    #region Constants

    internal const string Server = "dsm.test";
    internal const int Port = 5001;
    internal const string Language = "enu";

    #endregion

    /// <summary>
    /// Creates a settings service returning fixed, synthetic DSM preferences.
    /// </summary>
    internal static DsmSettingsService Create() => Create($"https://{Server}:{Port}");

    /// <summary>
    /// As on a NAS: DSM on 127.0.0.1, on its default HTTPS port.
    /// </summary>
    internal static DsmSettingsService CreateOnNas() => Create(dsmUrl: null);

    static DsmSettingsService Create(string? dsmUrl)
    {
        var fileReader = new Mock<IFileReader>();
        fileReader.Setup(f => f.FileExists(DsmSettingsService.SynoInfoConfPath)).Returns(true);
        fileReader.Setup(f => f.ReadAllLines(DsmSettingsService.SynoInfoConfPath)).Returns([$"{DsmSettingsService.KeyLanguage}=\"{Language}\""]);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [DsmSettingsService.DsmUrlEnvironmentVariable] = dsmUrl })
            .Build();

        return new DsmSettingsService(NullLogger<DsmSettingsService>.Instance, fileReader.Object, configuration);
    }
}

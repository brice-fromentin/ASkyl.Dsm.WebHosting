using System.Globalization;
using Askyl.Dsm.WebHosting.Ui.Constants.Globalization;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Globalization.Resources;

namespace Askyl.Dsm.WebHosting.Ui.Infrastructure;

/// <summary>
/// Server-only globalization settings — discovers supported cultures from satellite resources at construction time.
/// </summary>
public partial class GlobalizationSettings(ILogger<GlobalizationSettings> logger) : IGlobalizationSettings
{
    public CultureInfo[] SupportedCultures { get; } = DiscoverSupportedCultures(logger);

    public string? SystemCulture { get; set; }

    private static CultureInfo[] DiscoverSupportedCultures(ILogger<GlobalizationSettings> log)
    {
        var assembly = typeof(SharedResource).Assembly;
        var assemblyName = assembly.GetName().Name!;

        LogDiscoveringCultures(log, assemblyName);

        var assemblyPath = assembly.Location;

        if (String.IsNullOrWhiteSpace(assemblyPath))
        {
            throw new InvalidOperationException($"Cannot determine assembly location for '{assemblyName}'.");
        }

        var assemblyDirectory = Path.GetDirectoryName(assemblyPath)!;
        var satelliteAssemblyName = $"{assemblyName}.resources.dll";

        var validCultures = CultureInfo.GetCultures(CultureTypes.AllCultures)
                                        .Select(c => c.Name)
                                        .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var cultureNames = Directory.GetDirectories(assemblyDirectory)
                                    .Select(dir => Path.GetFileName(dir)!)
                                    .Where(name => !name.StartsWith('.')
                                                   && validCultures.Contains(name)
                                                   && File.Exists(Path.Combine(assemblyDirectory, name, satelliteAssemblyName)))
                                    .Concat([GlobalizationConstants.DefaultCulture])
                                    .Distinct(StringComparer.OrdinalIgnoreCase)
                                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase);

        var cultures = new List<CultureInfo>();

        foreach (var name in cultureNames)
        {
            try
            {
                cultures.Add(new(name));
            }
            catch (CultureNotFoundException)
            {
                LogCultureSkippedNotSupported(log, name);
            }
        }

        LogCulturesDiscovered(log, cultures.Count);

        return [.. cultures];
    }

    #region Logging

    /// <summary>
    /// Logs the start of supported culture discovery from satellite resources.
    /// </summary>
    [LoggerMessage(EventId = 2700001, Level = LogLevel.Information, Message = "Discovering supported cultures from assembly {AssemblyName}")]
    private static partial void LogDiscoveringCultures(ILogger logger, string assemblyName);

    /// <summary>
    /// Logs a culture skipped because it exists in the file system but not in the runtime.
    /// </summary>
    [LoggerMessage(EventId = 2700002, Level = LogLevel.Debug, Message = "Culture '{CultureName}' exists in file system but not supported by runtime — skipping")]
    private static partial void LogCultureSkippedNotSupported(ILogger logger, string cultureName);

    /// <summary>
    /// Logs the total number of supported cultures discovered.
    /// </summary>
    [LoggerMessage(EventId = 2700003, Level = LogLevel.Information, Message = "Discovered {CultureCount} supported cultures")]
    private static partial void LogCulturesDiscovered(ILogger logger, int cultureCount);

    #endregion
}

using Askyl.Dsm.WebHosting.Ui.Constants.Globalization;
using Askyl.Dsm.WebHosting.Ui.Data.Contracts;
using Askyl.Dsm.WebHosting.Ui.Infrastructure;
using Askyl.Dsm.WebHosting.Ui.Tools.Converters;

namespace Askyl.Dsm.WebHosting.Ui.Extensions;

/// <summary>
/// ASP.NET Core extensions for globalization request localization.
/// </summary>
public static partial class GlobalizationExtensions
{
    /// <summary>
    /// Fetches the DSM system language and applies it to <see cref="IGlobalizationSettings.SystemCulture"/>.
    /// Call once after <see cref="WebApplication.Build"/> before any middleware.
    /// </summary>
    public static void ApplyDsmSystemCulture(this IApplicationBuilder app)
    {
        // Synchronous scope: both services are root Singletons. A Scoped one would need CreateAsyncScope, as
        // IDsmSession is IAsyncDisposable-only and a synchronous Dispose of its scope throws.
        using var scope = app.ApplicationServices.CreateScope();
        var serviceProvider = scope.ServiceProvider;

        var dsmSettings = serviceProvider.GetRequiredService<IDsmSettingsService>();
        var settings = serviceProvider.GetRequiredService<IGlobalizationSettings>();
        var systemCulture = DsmLanguageToCultureConverter.Convert(dsmSettings.Language);
        settings.SystemCulture = systemCulture;

        if (!String.IsNullOrWhiteSpace(systemCulture))
        {
            // A static class cannot be a logger category: the settings it writes name it
            var logger = serviceProvider.GetRequiredService<ILogger<GlobalizationSettings>>();
            LogSystemCultureSet(logger, systemCulture);
        }
    }

    /// <summary>
    /// Adds request localization with the cultures of <see cref="IGlobalizationSettings"/>.
    /// </summary>
    public static IApplicationBuilder UseGlobalizationRequestLocalization(this IApplicationBuilder app)
    {
        var settings = app.ApplicationServices.GetRequiredService<IGlobalizationSettings>();

        var options = new RequestLocalizationOptions
        {
            DefaultRequestCulture = new(GlobalizationConstants.DefaultCultureInfo),
            SupportedCultures = settings.SupportedCultures,
            SupportedUICultures = settings.SupportedCultures
        };

        return app.UseRequestLocalization(options);
    }

    #region Logging

    /// <summary>
    /// Logs that the DSM system culture has been set.
    /// </summary>
    [LoggerMessage(EventId = 2700004, Level = LogLevel.Information, Message = "System culture set to '{CultureName}'")]
    private static partial void LogSystemCultureSet(ILogger logger, string cultureName);

    #endregion
}

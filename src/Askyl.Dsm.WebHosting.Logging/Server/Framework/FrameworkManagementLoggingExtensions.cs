using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Logging;

/// <summary>Category marker for ILogger&lt;T&gt; — no implementation required.</summary>
public interface ILogFrameworkManagementService { }

public static partial class FrameworkManagementLoggingExtensions
{
    /// <summary>
    /// Logs a failed install attempt due to missing version parameter.
    /// </summary>
    [LoggerMessage(EventId = 1400001, Level = LogLevel.Warning, Message = "Install failed - Version is required")]
    public static partial void InstallFailedVersionRequired(this ILogger<ILogFrameworkManagementService> logger);

    /// <summary>
    /// Logs successful ASP.NET Core installation.
    /// </summary>
    [LoggerMessage(EventId = 1400002, Level = LogLevel.Information, Message = "ASP.NET Core {Version} installed successfully")]
    public static partial void FrameworkInstalled(this ILogger<ILogFrameworkManagementService> logger, string version);

    /// <summary>
    /// Logs an error during ASP.NET Core installation.
    /// </summary>
    [LoggerMessage(EventId = 1400003, Level = LogLevel.Error, Message = "Error while installing ASP.NET Core {Version}")]
    public static partial void FrameworkInstallError(this ILogger<ILogFrameworkManagementService> logger, Exception ex, string version);

    /// <summary>
    /// Logs a failed uninstall attempt due to missing version parameter.
    /// </summary>
    [LoggerMessage(EventId = 1400004, Level = LogLevel.Warning, Message = "Uninstall failed - Version is required")]
    public static partial void UninstallFailedVersionRequired(this ILogger<ILogFrameworkManagementService> logger);

    /// <summary>
    /// Logs successful ASP.NET Core uninstallation.
    /// </summary>
    [LoggerMessage(EventId = 1400005, Level = LogLevel.Information, Message = "ASP.NET Core {Version} uninstalled successfully")]
    public static partial void FrameworkUninstalled(this ILogger<ILogFrameworkManagementService> logger, string version);

    /// <summary>
    /// Logs an uninstall refused because the version is its channel's only installed release.
    /// </summary>
    [LoggerMessage(EventId = 1400006, Level = LogLevel.Warning, Message = "Cannot uninstall ASP.NET Core {Version}: it is the only installed release of channel {Channel}")]
    public static partial void LastReleaseUninstallRefused(this ILogger<ILogFrameworkManagementService> logger, string version, string channel);

    /// <summary>
    /// Logs an error during ASP.NET Core uninstallation.
    /// </summary>
    [LoggerMessage(EventId = 1400007, Level = LogLevel.Error, Message = "Error while uninstalling ASP.NET Core {Version}")]
    public static partial void FrameworkUninstallError(this ILogger<ILogFrameworkManagementService> logger, Exception ex, string version);

    /// <summary>
    /// Logs a downloaded runtime archive left on disk because it could not be deleted after the installation.
    /// </summary>
    [LoggerMessage(EventId = 1400008, Level = LogLevel.Warning, Message = "Could not delete the runtime archive {Archive}")]
    public static partial void ArchiveDeletionFailed(this ILogger<ILogFrameworkManagementService> logger, Exception exception, string archive);
}

using Microsoft.Extensions.Logging;

namespace Askyl.Dsm.WebHosting.Logging;

/// <summary>Category marker for ILogger&lt;T&gt; — no implementation required.</summary>
public interface ILogLicenseService { }

/// <summary>Category marker for ILogger&lt;T&gt; — no implementation required.</summary>
public interface ILogCultureManager { }

/// <summary>Category marker for ILogger&lt;T&gt; — no implementation required.</summary>
public interface ILogClient { }

public static partial class ClientLoggingExtensions
{
    #region Client Utilities — 7100001–7100010

    /// <summary>
    /// Logs a failed JS interop call.
    /// </summary>
    [LoggerMessage(EventId = 7100001, Level = LogLevel.Warning, Message = "JS interop call failed")]
    public static partial void JsInteropFailed(this ILogger<ILogClient> logger, Exception exception);

    #endregion

    #region LicenseService — 7000001

    /// <summary>
    /// Logs failure to load the license file.
    /// </summary>
    [LoggerMessage(EventId = 7000001, Level = LogLevel.Warning, Message = "Failed to load license file: {FileName}")]
    public static partial void FailedToLoadLicenseFile(this ILogger<ILogLicenseService> logger, Exception ex, string fileName);

    #endregion

    #region CultureManager — 7600006

    /// <summary>
    /// Logs that the user's culture from login was not supported and fell back to system resolution.
    /// </summary>
    [LoggerMessage(EventId = 7600006, Level = LogLevel.Warning, Message = "User culture '{UserCulture}' not supported, falling back to '{FallbackCulture}'")]
    public static partial void UserCultureUnsupported(this ILogger<ILogCultureManager> logger, string userCulture, string fallbackCulture);

    #endregion
}

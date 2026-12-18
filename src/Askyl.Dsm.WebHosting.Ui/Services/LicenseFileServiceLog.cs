namespace Askyl.Dsm.WebHosting.Ui.Services;

public static partial class LicenseFileServiceLog
{
    /// <summary>
    /// Logs failure to load the license file.
    /// </summary>
    [LoggerMessage(EventId = 7000001, Level = LogLevel.Warning, Message = "Failed to load license file: {FileName}")]
    public static partial void FailedToLoadLicenseFile(this ILogger<LicenseFileService> logger, Exception ex, string fileName);
}
